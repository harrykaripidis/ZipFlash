// ZipFlash.ShellExtension.dll
// ---------------------------------------------------------------------------
// Windows 11 modern (top-level) File Explorer context menu for ZipFlash.
//
// This is an in-proc COM server that exposes a single cocreatable class (the
// root "ZipFlash" cascading command) implementing IExplorerCommand. The class is
// registered as a packaged COM surrogate server through the sparse package
// manifest in shell/package/AppxManifest.xml, so Explorer activates it inside
// DllHost.exe when it builds the Windows 11 context menu.
//
// The root command enumerates child IExplorerCommand objects (extract / open /
// compress). Everything that runs on the menu-building path is fast: no
// process launches, no disk scans, only a few registry reads to locate
// ZipFlash.exe. The ZipFlash process is started from Invoke().
//
// Layout expected at runtime (external location = the folder with ZipFlash.exe):
//   <app>\ZipFlash.exe
//   <app>\integration\ZipFlash.ShellExtension.dll   (this DLL)
//
// The ZipFlash executable is located through (in order):
//   HKCU\Software\ZipFlash "InstallPath" (file or directory)
//   HKLM\Software\ZipFlash "InstallPath" (file or directory)
//   HKCU\Software\Microsoft\Windows\CurrentVersion\App Paths\ZipFlash.exe (default)
//   HKLM\Software\Microsoft\Windows\CurrentVersion\App Paths\ZipFlash.exe (default)
//   %ProgramFiles%\ZipFlash\ZipFlash.exe
// ---------------------------------------------------------------------------

#include <windows.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <shlguid.h>
#include <shlwapi.h>
#include <wrl/client.h>

#include <atomic>
#include <new>
#include <string>
#include <utility>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace zipflash_shell {

// {C4F1D2B8-7A55-4E63-9B0D-2F6E8A1C5D42}
constexpr GUID kClsidShellExtension = {
    0xC4F1D2B8, 0x7A55, 0x4E63, {0x9B, 0x0D, 0x2F, 0x6E, 0x8A, 0x1C, 0x5D, 0x42}};

constexpr wchar_t kTitleRoot[] = L"ZipFlash";
constexpr wchar_t kToolTipRoot[] = L"ZipFlash archive tools";

constexpr wchar_t kTitleExtractHere[] = L"Extract here with ZipFlash";
constexpr wchar_t kTitleExtractTo[] = L"Extract to folder\u2026";
constexpr wchar_t kTitleOpen[] = L"Open with ZipFlash";
constexpr wchar_t kTitleCompress[] = L"Compress with ZipFlash\u2026";
constexpr wchar_t kTitleCompressHere[] = L"Compress this folder with ZipFlash\u2026";

// ---------------------------------------------------------------------------
// Module lifetime tracking
// ---------------------------------------------------------------------------

std::atomic<LONG> g_objectCount{0};
std::atomic<LONG> g_lockCount{0};
HINSTANCE g_instance = nullptr;

class RefCounted {
public:
    RefCounted() noexcept { g_objectCount.fetch_add(1, std::memory_order_relaxed); }
    RefCounted(const RefCounted&) = delete;
    RefCounted& operator=(const RefCounted&) = delete;

    // Named *Impl so the IUnknown AddRef/Release overrides in the COM classes do not collide.
    ULONG AddRefImpl() noexcept {
        return static_cast<ULONG>(m_refs.fetch_add(1, std::memory_order_relaxed) + 1);
    }

    ULONG ReleaseImpl() noexcept {
        const LONG remaining = m_refs.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (remaining == 0) {
            delete this;
            return 0;
        }
        return static_cast<ULONG>(remaining);
    }

protected:
    virtual ~RefCounted() { g_objectCount.fetch_sub(1, std::memory_order_relaxed); }

private:
    std::atomic<LONG> m_refs{1};
};

// ---------------------------------------------------------------------------
// Small string / path helpers
// ---------------------------------------------------------------------------

bool EndsWithIgnoreCase(const std::wstring& value, const wchar_t* suffix) {
    const size_t suffixLength = wcslen(suffix);
    if (value.size() < suffixLength) return false;
    return _wcsicmp(value.c_str() + value.size() - suffixLength, suffix) == 0;
}

std::wstring TrimWhitespace(const std::wstring& value) {
    size_t begin = 0;
    size_t end = value.size();
    while (begin < end && iswspace(value[begin])) ++begin;
    while (end > begin && iswspace(value[end - 1])) --end;
    return value.substr(begin, end - begin);
}

// Removes surrounding double quotes and whitespace and expands %VARIABLES%.
std::wstring CleanPathValue(std::wstring value) {
    for (int pass = 0; pass < 2; ++pass) {
        value = TrimWhitespace(value);
        if (value.size() >= 2 && value.front() == L'"' && value.back() == L'"') {
            value = value.substr(1, value.size() - 2);
        }
    }
    value = TrimWhitespace(value);
    if (value.empty()) return value;

    const DWORD needed = ExpandEnvironmentStringsW(value.c_str(), nullptr, 0);
    if (needed > 1) {
        std::wstring expanded(needed, L'\0');
        const DWORD written = ExpandEnvironmentStringsW(value.c_str(), expanded.data(), needed);
        if (written > 0 && written <= needed) {
            expanded.resize(wcslen(expanded.c_str()));
            value = expanded;
        }
    }
    return value;
}

bool FileExistsOnDisk(const std::wstring& path) {
    if (path.empty()) return false;
    const DWORD attributes = GetFileAttributesW(path.c_str());
    return attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY) == 0;
}

bool DirectoryExistsOnDisk(const std::wstring& path) {
    if (path.empty()) return false;
    const DWORD attributes = GetFileAttributesW(path.c_str());
    return attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
}

// Compares two filesystem paths ignoring case, trailing separators and forward/back slashes.
bool PathsEqual(std::wstring a, std::wstring b) {
    auto normalize = [](std::wstring& value) {
        for (auto& c : value) {
            if (c == L'/') c = L'\\';
        }
        while (value.size() > 1 && value.back() == L'\\') {
            if (value.size() == 3 && value[1] == L':') break;  // keep "C:\"
            value.pop_back();
        }
    };
    normalize(a);
    normalize(b);
    return CompareStringOrdinal(a.c_str(), -1, b.c_str(), -1, TRUE) == CSTR_EQUAL;
}

std::wstring ParentDirectory(const std::wstring& path) {
    const size_t slash = path.find_last_of(L"\\/");
    if (slash == std::wstring::npos) return {};
    if (slash == 2 && path[1] == L':') return path.substr(0, 3);  // "C:\"
    return path.substr(0, slash);
}

// Wraps one argument in double quotes using the CommandLineToArgvW / CRT rules
// (backslashes that precede a quote, or the closing quote, are doubled).
std::wstring QuoteArgument(const std::wstring& argument) {
    std::wstring quoted;
    quoted.reserve(argument.size() + 2);
    quoted.push_back(L'"');
    size_t backslashes = 0;
    for (const wchar_t c : argument) {
        if (c == L'\\') {
            ++backslashes;
        } else if (c == L'"') {
            quoted.append(backslashes * 2 + 1, L'\\');
            quoted.push_back(L'"');
            backslashes = 0;
        } else {
            quoted.append(backslashes, L'\\');
            backslashes = 0;
            quoted.push_back(c);
        }
    }
    quoted.append(backslashes * 2, L'\\');
    quoted.push_back(L'"');
    return quoted;
}

// ---------------------------------------------------------------------------
// Archive detection (matches ZipFlash's supported archive extensions)
// ---------------------------------------------------------------------------

bool IsArchivePath(const std::wstring& path) {
    static const wchar_t* const kArchiveExtensions[] = {
        L".7z",      L".zip",     L".zipx",   L".rar",     L".r00",     L".tar",
        L".gz",      L".tgz",     L".bz2",    L".tbz2",    L".tbz",     L".xz",
        L".txz",     L".zst",     L".tzst",   L".wim",     L".iso",     L".udf",
        L".dmg",     L".cab",     L".msi",    L".deb",     L".rpm",     L".cpio",
        L".xar",     L".pkg",     L".lzh",    L".lha",     L".z",       L".apm",
        L".cramfs",  L".ext2",    L".ext3",   L".ext4",    L".fat",     L".gpt",
        L".mbr",     L".hfs",     L".hfsx",   L".ntfs",    L".squashfs", L".sfs",
        L".vhd",     L".vhdx",    L".avhdx",  L".vdi",     L".vmdk",    L".qcow",
        L".qcow2",   L".swf",     L".flv",    L".b64",     L".jar",     L".apk",
        L".epub",    L".odt",     L".ods",
    };

    const wchar_t* extension = PathFindExtensionW(path.c_str());
    if (extension == nullptr || extension[0] != L'.' || extension[1] == L'\0') return false;
    for (const wchar_t* candidate : kArchiveExtensions) {
        if (_wcsicmp(extension, candidate) == 0) return true;
    }
    return false;
}

// ---------------------------------------------------------------------------
// Locating ZipFlash.exe
// ---------------------------------------------------------------------------

bool ReadRegistryString(HKEY root, const wchar_t* subKey, const wchar_t* valueName, std::wstring& value) {
    DWORD type = 0;
    DWORD size = 0;
    LSTATUS status = RegGetValueW(root, subKey, valueName, RRF_RT_REG_SZ | RRF_RT_REG_EXPAND_SZ,
                                  &type, nullptr, &size);
    if (status != ERROR_SUCCESS || size <= sizeof(wchar_t)) return false;

    std::wstring buffer(size / sizeof(wchar_t) + 1, L'\0');
    status = RegGetValueW(root, subKey, valueName, RRF_RT_REG_SZ | RRF_RT_REG_EXPAND_SZ, &type,
                          buffer.data(), &size);
    if (status != ERROR_SUCCESS) return false;

    buffer.resize(wcslen(buffer.c_str()));
    value = std::move(buffer);
    return !value.empty();
}

// Accepts either a full path to ZipFlash.exe or a directory that contains it.
std::wstring NormalizeInstallPath(std::wstring value) {
    value = CleanPathValue(std::move(value));
    if (value.empty()) return value;
    if (!EndsWithIgnoreCase(value, L".exe")) {
        while (!value.empty() && (value.back() == L'\\' || value.back() == L'/')) value.pop_back();
        if (value.empty()) return value;
        value.push_back(L'\\');
        value += L"ZipFlash.exe";
    }
    return value;
}

std::wstring FindZipFlashExecutable() {
    static constexpr wchar_t kZipFlashKey[] = L"Software\\ZipFlash";
    static constexpr wchar_t kInstallPathValue[] = L"InstallPath";
    static constexpr wchar_t kAppPathsKey[] =
        L"Software\\Microsoft\\Windows\\CurrentVersion\\App Paths\\ZipFlash.exe";

    struct Probe {
        HKEY root;
        const wchar_t* key;
        const wchar_t* valueName;
    };
    // Order: HKCU\Software\ZipFlash, HKLM\Software\ZipFlash, HKCU App Paths, HKLM App Paths.
    const Probe probes[] = {
        {HKEY_CURRENT_USER, kZipFlashKey, kInstallPathValue},
        {HKEY_LOCAL_MACHINE, kZipFlashKey, kInstallPathValue},
        {HKEY_CURRENT_USER, kAppPathsKey, L""},
        {HKEY_LOCAL_MACHINE, kAppPathsKey, L""},
    };

    std::wstring raw;
    for (const Probe& probe : probes) {
        if (!ReadRegistryString(probe.root, probe.key, probe.valueName, raw)) continue;
        const std::wstring candidate = NormalizeInstallPath(raw);
        if (FileExistsOnDisk(candidate)) return candidate;
    }

    wchar_t programFiles[MAX_PATH] = {};
    if (GetEnvironmentVariableW(L"ProgramFiles", programFiles, ARRAYSIZE(programFiles)) > 0) {
        std::wstring candidate = programFiles;
        if (!candidate.empty() && candidate.back() != L'\\') candidate.push_back(L'\\');
        candidate += L"ZipFlash\\ZipFlash.exe";
        if (FileExistsOnDisk(candidate)) return candidate;
    }
    return {};
}

std::wstring BuildIconLocation(const std::wstring& executable) {
    if (executable.empty()) return {};
    return executable + L",0";
}

// ---------------------------------------------------------------------------
// Launching ZipFlash.exe
// ---------------------------------------------------------------------------

HRESULT LaunchZipFlash(const std::wstring& arguments) {
    const std::wstring executable = FindZipFlashExecutable();
    if (executable.empty()) return HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);

    const std::wstring workingDirectory = ParentDirectory(executable);

    SHELLEXECUTEINFOW info = {};
    info.cbSize = sizeof(info);
    // SEE_MASK_NOASYNC: wait until the launch has been dispatched, the surrogate may exit right after Invoke.
    info.fMask = SEE_MASK_FLAG_NO_UI | SEE_MASK_NOASYNC | SEE_MASK_UNICODE;
    info.lpVerb = L"open";
    info.lpFile = executable.c_str();
    info.lpParameters = arguments.empty() ? nullptr : arguments.c_str();
    info.lpDirectory = workingDirectory.empty() ? nullptr : workingDirectory.c_str();
    info.nShow = SW_SHOWNORMAL;

    if (!ShellExecuteExW(&info)) {
        const DWORD error = GetLastError();
        return HRESULT_FROM_WIN32(error != ERROR_SUCCESS ? error : ERROR_GEN_FAILURE);
    }
    return S_OK;
}

// ---------------------------------------------------------------------------
// Selection / context resolution
// ---------------------------------------------------------------------------

enum class ActionKind {
    ExtractHere,
    ExtractTo,
    Open,
    Compress,
    CompressHere,
};

const wchar_t* TitleForAction(ActionKind kind) {
    switch (kind) {
        case ActionKind::ExtractHere: return kTitleExtractHere;
        case ActionKind::ExtractTo: return kTitleExtractTo;
        case ActionKind::Open: return kTitleOpen;
        case ActionKind::Compress: return kTitleCompress;
        case ActionKind::CompressHere: return kTitleCompressHere;
    }
    return L"";
}

struct SelectionContext {
    std::vector<std::wstring> paths;  // Resolved filesystem paths, in selection order.
    std::vector<bool> isFolder;       // Parallel to paths.
    std::vector<bool> isArchive;      // Parallel to paths (files with a known archive extension).
    bool background = false;          // Directory\Background invocation.
    std::wstring backgroundFolder;    // Folder shown in the view (for Directory\Background).
};

// Directory\Background and a selected folder both deliver an item array with the
// folder itself, so the view folder obtained from IObjectWithSite is what tells
// them apart: when the single folder item is the folder currently shown in the
// view, the user right-clicked the background.
bool GetViewFolderPath(IUnknown* site, std::wstring& folderPath) {
    folderPath.clear();
    if (site == nullptr) return false;

    ComPtr<IServiceProvider> provider;
    if (FAILED(site->QueryInterface(IID_PPV_ARGS(&provider))) || !provider) return false;

    ComPtr<IFolderView> folderView;
    ComPtr<IShellBrowser> browser;
    if (SUCCEEDED(provider->QueryService(SID_STopLevelBrowser, IID_PPV_ARGS(&browser))) && browser) {
        ComPtr<IShellView> view;
        if (SUCCEEDED(browser->QueryActiveShellView(&view)) && view) {
            view.As(&folderView);
        }
    }
    if (!folderView) {
        // Some hosts expose the folder view directly under the IFolderView service.
        provider->QueryService(__uuidof(IFolderView), IID_PPV_ARGS(&folderView));
    }
    if (!folderView) return false;

    ComPtr<IShellItem> folder;
    if (FAILED(folderView->GetFolder(IID_PPV_ARGS(&folder))) || !folder) return false;

    PWSTR raw = nullptr;
    const HRESULT hr = folder->GetDisplayName(SIGDN_FILESYSPATH, &raw);
    if (SUCCEEDED(hr) && raw != nullptr) folderPath = raw;
    if (raw != nullptr) CoTaskMemFree(raw);
    return !folderPath.empty();
}

SelectionContext ResolveContext(IShellItemArray* items, IUnknown* site) {
    SelectionContext context;

    DWORD count = 0;
    if (items != nullptr) items->GetCount(&count);

    for (DWORD index = 0; index < count; ++index) {
        ComPtr<IShellItem> item;
        if (FAILED(items->GetItemAt(index, &item)) || !item) continue;

        PWSTR raw = nullptr;
        const HRESULT hr = item->GetDisplayName(SIGDN_FILESYSPATH, &raw);
        std::wstring path;
        if (SUCCEEDED(hr) && raw != nullptr) path = raw;
        if (raw != nullptr) CoTaskMemFree(raw);
        if (path.empty()) continue;

        bool isFolder = false;
        const DWORD attributes = GetFileAttributesW(path.c_str());
        if (attributes != INVALID_FILE_ATTRIBUTES) {
            isFolder = (attributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
        } else {
            SFGAOF shellAttributes = 0;
            if (SUCCEEDED(item->GetAttributes(SFGAO_FOLDER, &shellAttributes))) {
                isFolder = (shellAttributes & SFGAO_FOLDER) != 0;
            }
        }

        context.paths.push_back(path);
        context.isFolder.push_back(isFolder);
        context.isArchive.push_back(!isFolder && IsArchivePath(path));
    }

    std::wstring viewFolder;
    const bool haveViewFolder = GetViewFolderPath(site, viewFolder);

    if (context.paths.empty()) {
        if (haveViewFolder) {
            // Classic menu background clicks can deliver an empty array; fall back to the folder shown in the view.
            context.background = true;
            context.backgroundFolder = viewFolder;
        } else if (items != nullptr && count == 0) {
            // Explicit empty array and no view folder: still offer the background entry; Invoke falls
            // back to "--compress" without a path (opens ZipFlash's Create page).
            context.background = true;
        }
        return context;
    }

    if (context.paths.size() == 1 && context.isFolder[0] && haveViewFolder &&
        PathsEqual(viewFolder, context.paths[0])) {
        context.background = true;
        context.backgroundFolder = viewFolder;
    }
    return context;
}

bool IsSingleArchive(const SelectionContext& context) {
    return !context.background && context.paths.size() == 1 && !context.isFolder[0] && context.isArchive[0];
}

std::vector<ActionKind> ComputeActions(const SelectionContext& context) {
    std::vector<ActionKind> actions;
    if (context.background) {
        // Background of a folder: offer compressing the current folder (with a no-argument fallback).
        actions.push_back(ActionKind::CompressHere);
        return actions;
    }
    if (context.paths.empty()) return actions;

    if (IsSingleArchive(context)) {
        actions.push_back(ActionKind::ExtractHere);
        actions.push_back(ActionKind::ExtractTo);
        actions.push_back(ActionKind::Open);
        actions.push_back(ActionKind::Compress);
    } else {
        // Files, folders, multiple items, or an archive mixed with other items: compress only.
        actions.push_back(ActionKind::Compress);
    }
    return actions;
}

// Builds the ZipFlash.exe argument string for one child action. When Explorer passes an item array to
// the child, that array is authoritative (so a child whose action no longer applies reports
// ECS_HIDDEN / fails Invoke). When the array is null, the snapshot captured by the root command when
// the cascade was enumerated is used instead (e.g. background clicks that deliver no items).
bool TryBuildArguments(ActionKind kind, IShellItemArray* items, const SelectionContext& snapshot,
                       std::wstring& arguments) {
    SelectionContext fresh;
    if (items != nullptr) fresh = ResolveContext(items, nullptr);
    const SelectionContext& context = items != nullptr ? fresh : snapshot;

    switch (kind) {
        case ActionKind::ExtractHere:
        case ActionKind::ExtractTo:
        case ActionKind::Open: {
            if (!IsSingleArchive(context)) return false;
            const std::wstring& archivePath = context.paths[0];
            if (kind == ActionKind::ExtractHere) {
                arguments = L"--extract-here " + QuoteArgument(archivePath);
            } else if (kind == ActionKind::ExtractTo) {
                arguments = L"--extract " + QuoteArgument(archivePath);
            } else {
                arguments = QuoteArgument(archivePath);
            }
            return true;
        }
        case ActionKind::Compress: {
            // A background context compresses the view folder, not the folder as a selected item.
            if (context.background) return false;
            arguments = L"--compress";
            for (const std::wstring& path : context.paths) {
                arguments.push_back(L' ');
                arguments += QuoteArgument(path);
            }
            return true;  // With no paths this opens ZipFlash's Create page.
        }
        case ActionKind::CompressHere: {
            // Valid for a background context, or for an item array holding one folder (which is what
            // Explorer passes for a background click).
            const bool singleFolder = context.paths.size() == 1 && context.isFolder[0];
            if (!context.background && !singleFolder) return false;
            std::wstring folder;
            if (!context.backgroundFolder.empty()) {
                folder = context.backgroundFolder;
            } else if (singleFolder) {
                folder = context.paths[0];
            }
            if (folder.empty()) {
                // Background without a resolvable folder: open ZipFlash's Create page without a path.
                arguments = L"--compress";
                return true;
            }
            arguments = L"--compress " + QuoteArgument(folder);
            return true;
        }
    }
    return false;
}

// ---------------------------------------------------------------------------
// Child command ("Extract here with ZipFlash", "Compress with ZipFlash...", ...)
// ---------------------------------------------------------------------------

class ChildCommand final : public IExplorerCommand, public RefCounted {
public:
    ChildCommand(ActionKind kind, SelectionContext snapshot)
        : m_kind(kind), m_snapshot(std::move(snapshot)) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) noexcept override {
        if (ppv == nullptr) return E_POINTER;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IExplorerCommand)) {
            *ppv = static_cast<IExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() noexcept override { return AddRefImpl(); }
    ULONG STDMETHODCALLTYPE Release() noexcept override { return ReleaseImpl(); }

    HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray*, PWSTR* name) noexcept override {
        if (name == nullptr) return E_POINTER;
        *name = nullptr;
        return SHStrDupW(TitleForAction(m_kind), name);
    }

    HRESULT STDMETHODCALLTYPE GetIcon(IShellItemArray*, PWSTR* icon) noexcept override {
        if (icon == nullptr) return E_POINTER;
        *icon = nullptr;
        try {
            const std::wstring location = BuildIconLocation(FindZipFlashExecutable());
            if (location.empty()) return S_OK;
            return SHStrDupW(location.c_str(), icon);
        } catch (...) {
            return S_OK;
        }
    }

    HRESULT STDMETHODCALLTYPE GetToolTip(IShellItemArray*, PWSTR* toolTip) noexcept override {
        if (toolTip == nullptr) return E_POINTER;
        *toolTip = nullptr;
        return E_NOTIMPL;
    }

    HRESULT STDMETHODCALLTYPE GetCanonicalName(GUID* canonicalName) noexcept override {
        if (canonicalName == nullptr) return E_POINTER;
        *canonicalName = GUID_NULL;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* state) noexcept override {
        if (state == nullptr) return E_POINTER;
        try {
            std::wstring arguments;
            *state = TryBuildArguments(m_kind, items, m_snapshot, arguments) ? ECS_ENABLED : ECS_HIDDEN;
            return S_OK;
        } catch (...) {
            *state = ECS_HIDDEN;
            return S_OK;
        }
    }

    HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray* items, IBindCtx*) noexcept override {
        try {
            std::wstring arguments;
            if (!TryBuildArguments(m_kind, items, m_snapshot, arguments)) return E_FAIL;
            return LaunchZipFlash(arguments);
        } catch (...) {
            return E_FAIL;
        }
    }

    HRESULT STDMETHODCALLTYPE GetFlags(EXPCMDFLAGS* flags) noexcept override {
        if (flags == nullptr) return E_POINTER;
        // ECF_DEFAULT (0) is the only "normal item" value the interface has; "Extract here with ZipFlash"
        // is listed first so it is the first (default) entry of the archive cascade.
        *flags = ECF_DEFAULT;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE EnumSubCommands(IEnumExplorerCommand** commands) noexcept override {
        if (commands == nullptr) return E_POINTER;
        *commands = nullptr;
        return E_NOTIMPL;
    }

private:
    ActionKind m_kind;
    SelectionContext m_snapshot;
};

// ---------------------------------------------------------------------------
// Enumeration of child commands
// ---------------------------------------------------------------------------

class EnumCommands final : public IEnumExplorerCommand, public RefCounted {
public:
    EnumCommands() = default;

    void Add(ComPtr<IExplorerCommand> command) { m_commands.push_back(std::move(command)); }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) noexcept override {
        if (ppv == nullptr) return E_POINTER;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IEnumExplorerCommand)) {
            *ppv = static_cast<IEnumExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() noexcept override { return AddRefImpl(); }
    ULONG STDMETHODCALLTYPE Release() noexcept override { return ReleaseImpl(); }

    HRESULT STDMETHODCALLTYPE Next(ULONG count, IExplorerCommand** commands, ULONG* fetched) noexcept override {
        if (commands == nullptr) return E_POINTER;
        if (count != 1 && fetched == nullptr) return E_INVALIDARG;
        if (fetched != nullptr) *fetched = 0;
        if (count == 0) return S_OK;

        ULONG produced = 0;
        while (produced < count && m_index < m_commands.size()) {
            IExplorerCommand* command = m_commands[m_index].Get();
            command->AddRef();
            commands[produced] = command;
            ++produced;
            ++m_index;
        }
        if (fetched != nullptr) *fetched = produced;
        return produced == count ? S_OK : S_FALSE;
    }

    HRESULT STDMETHODCALLTYPE Skip(ULONG count) noexcept override {
        const size_t remaining = m_commands.size() - m_index;
        const size_t step = count < remaining ? count : remaining;
        m_index += step;
        return step == count ? S_OK : S_FALSE;
    }

    HRESULT STDMETHODCALLTYPE Reset() noexcept override {
        m_index = 0;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Clone(IEnumExplorerCommand** clone) noexcept override {
        if (clone == nullptr) return E_POINTER;
        *clone = nullptr;
        try {
            auto* copy = new (std::nothrow) EnumCommands();
            if (copy == nullptr) return E_OUTOFMEMORY;
            copy->m_commands = m_commands;
            copy->m_index = m_index;
            const HRESULT hr = copy->QueryInterface(IID_PPV_ARGS(clone));
            copy->Release();
            return hr;
        } catch (...) {
            return E_OUTOFMEMORY;
        }
    }

private:
    std::vector<ComPtr<IExplorerCommand>> m_commands;
    size_t m_index = 0;
};

// ---------------------------------------------------------------------------
// Root command: the top-level "ZipFlash" cascade
// ---------------------------------------------------------------------------

class RootCommand final : public IExplorerCommand, public IObjectWithSite, public RefCounted {
public:
    RootCommand() = default;

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) noexcept override {
        if (ppv == nullptr) return E_POINTER;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IExplorerCommand)) {
            *ppv = static_cast<IExplorerCommand*>(this);
        } else if (IsEqualIID(riid, IID_IObjectWithSite)) {
            *ppv = static_cast<IObjectWithSite*>(this);
        } else {
            *ppv = nullptr;
            return E_NOINTERFACE;
        }
        AddRef();
        return S_OK;
    }

    ULONG STDMETHODCALLTYPE AddRef() noexcept override { return AddRefImpl(); }
    ULONG STDMETHODCALLTYPE Release() noexcept override { return ReleaseImpl(); }

    // ---- IExplorerCommand ----------------------------------------------------------------

    HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray* items, PWSTR* name) noexcept override {
        if (name == nullptr) return E_POINTER;
        *name = nullptr;
        UpdateContext(items);
        return SHStrDupW(kTitleRoot, name);
    }

    HRESULT STDMETHODCALLTYPE GetIcon(IShellItemArray*, PWSTR* icon) noexcept override {
        if (icon == nullptr) return E_POINTER;
        *icon = nullptr;
        try {
            const std::wstring location = BuildIconLocation(FindZipFlashExecutable());
            if (location.empty()) return S_OK;
            return SHStrDupW(location.c_str(), icon);
        } catch (...) {
            return S_OK;
        }
    }

    HRESULT STDMETHODCALLTYPE GetToolTip(IShellItemArray*, PWSTR* toolTip) noexcept override {
        if (toolTip == nullptr) return E_POINTER;
        *toolTip = nullptr;
        return SHStrDupW(kToolTipRoot, toolTip);
    }

    HRESULT STDMETHODCALLTYPE GetCanonicalName(GUID* canonicalName) noexcept override {
        if (canonicalName == nullptr) return E_POINTER;
        *canonicalName = GUID_NULL;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* state) noexcept override {
        if (state == nullptr) return E_POINTER;
        try {
            UpdateContext(items);
            *state = ComputeActions(m_context).empty() ? ECS_HIDDEN : ECS_ENABLED;
            return S_OK;
        } catch (...) {
            *state = ECS_HIDDEN;
            return S_OK;
        }
    }

    HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray*, IBindCtx*) noexcept override {
        // The root is a pure cascade: actions live on the enumerated child commands.
        return E_NOTIMPL;
    }

    HRESULT STDMETHODCALLTYPE GetFlags(EXPCMDFLAGS* flags) noexcept override {
        if (flags == nullptr) return E_POINTER;
        *flags = ECF_HASSUBCOMMANDS;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE EnumSubCommands(IEnumExplorerCommand** commands) noexcept override {
        if (commands == nullptr) return E_POINTER;
        *commands = nullptr;
        try {
            auto* enumerator = new (std::nothrow) EnumCommands();
            if (enumerator == nullptr) return E_OUTOFMEMORY;

            for (const ActionKind kind : ComputeActions(m_context)) {
                auto* child = new (std::nothrow) ChildCommand(kind, m_context);
                if (child == nullptr) {
                    enumerator->Release();
                    return E_OUTOFMEMORY;
                }
                ComPtr<IExplorerCommand> command;
                const HRESULT hr = child->QueryInterface(IID_PPV_ARGS(&command));
                child->Release();
                if (FAILED(hr)) {
                    enumerator->Release();
                    return hr;
                }
                enumerator->Add(std::move(command));
            }

            const HRESULT hr = enumerator->QueryInterface(IID_PPV_ARGS(commands));
            enumerator->Release();
            return hr;
        } catch (...) {
            return E_OUTOFMEMORY;
        }
    }

    // ---- IObjectWithSite -----------------------------------------------------------------

    HRESULT STDMETHODCALLTYPE SetSite(IUnknown* site) noexcept override {
        try {
            m_site = site;
            m_hasContext = false;  // The view may have changed; resolve again on the next call.
            return S_OK;
        } catch (...) {
            return E_OUTOFMEMORY;
        }
    }

    HRESULT STDMETHODCALLTYPE GetSite(REFIID riid, void** site) noexcept override {
        if (site == nullptr) return E_POINTER;
        *site = nullptr;
        if (!m_site) return E_FAIL;
        return m_site->QueryInterface(riid, site);
    }

private:
    // Explorer passes the selected items to GetTitle/GetState/GetIcon; EnumSubCommands has no item
    // parameter, so the last resolved context is kept for it.
    void UpdateContext(IShellItemArray* items) {
        if (items == nullptr && m_hasContext) return;
        try {
            m_context = ResolveContext(items, m_site.Get());
            m_hasContext = true;
        } catch (...) {
            m_context = SelectionContext();
            m_hasContext = false;
        }
    }

    SelectionContext m_context;
    bool m_hasContext = false;
    ComPtr<IUnknown> m_site;
};

// ---------------------------------------------------------------------------
// Class factory and DLL exports
// ---------------------------------------------------------------------------

class ClassFactory final : public IClassFactory, public RefCounted {
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) noexcept override {
        if (ppv == nullptr) return E_POINTER;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IClassFactory)) {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() noexcept override { return AddRefImpl(); }
    ULONG STDMETHODCALLTYPE Release() noexcept override { return ReleaseImpl(); }

    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID riid, void** ppv) noexcept override {
        if (ppv == nullptr) return E_POINTER;
        *ppv = nullptr;
        if (outer != nullptr) return CLASS_E_NOAGGREGATION;
        try {
            auto* root = new (std::nothrow) RootCommand();
            if (root == nullptr) return E_OUTOFMEMORY;
            const HRESULT hr = root->QueryInterface(riid, ppv);
            root->Release();
            return hr;
        } catch (...) {
            return E_OUTOFMEMORY;
        }
    }

    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) noexcept override {
        if (lock) {
            g_lockCount.fetch_add(1, std::memory_order_relaxed);
        } else {
            g_lockCount.fetch_sub(1, std::memory_order_relaxed);
        }
        return S_OK;
    }
};

}  // namespace zipflash_shell

using namespace zipflash_shell;

extern "C" HRESULT STDAPICALLTYPE DllGetClassObject(REFCLSID clsid, REFIID riid, void** ppv) {
    if (ppv == nullptr) return E_POINTER;
    *ppv = nullptr;
    if (clsid != kClsidShellExtension) return CLASS_E_CLASSNOTAVAILABLE;
    if (!IsEqualIID(riid, IID_IClassFactory) && !IsEqualIID(riid, IID_IUnknown)) return E_NOINTERFACE;
    try {
        auto* factory = new (std::nothrow) ClassFactory();
        if (factory == nullptr) return E_OUTOFMEMORY;
        const HRESULT hr = factory->QueryInterface(riid, ppv);
        factory->Release();
        return hr;
    } catch (...) {
        return E_OUTOFMEMORY;
    }
}

extern "C" HRESULT STDAPICALLTYPE DllCanUnloadNow() {
    return (g_objectCount.load(std::memory_order_relaxed) == 0 &&
            g_lockCount.load(std::memory_order_relaxed) == 0)
               ? S_OK
               : S_FALSE;
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_instance = instance;
        DisableThreadLibraryCalls(instance);
    }
    return TRUE;
}
