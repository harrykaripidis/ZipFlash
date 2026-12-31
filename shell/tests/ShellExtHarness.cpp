// ShellExtHarness.exe - test harness for ZipFlash.ShellExtension.dll (IExplorerCommand).
//
// Modes:
//   ShellExtHarness.exe --dll <ZipFlash.ShellExtension.dll> --stub-exe <stub\ZipFlash.exe>
//                       --stub-log <stub-invocations.log> --samples <samples dir> --work <scratch dir>
//       Loads the DLL directly (LoadLibrary + DllGetClassObject -> IClassFactory -> IExplorerCommand),
//       builds synthetic IShellItemArrays for real files/folders and asserts titles, flags, states,
//       icons and the exact argv ZipFlash.exe receives on Invoke (captured by the stub executable).
//
//   ShellExtHarness.exe --cocreate [--archive <archive path>]
//       Tries packaged COM activation of the registered CLSID (CoCreateInstance) and prints the
//       title / subcommand titles returned by the surrogate-hosted server.

#include <windows.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <wrl/client.h>

#include <chrono>
#include <cstdio>
#include <fstream>
#include <string>
#include <thread>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace {

// {C4F1D2B8-7A55-4E63-9B0D-2F6E8A1C5D42}
const GUID kClsid = {0xC4F1D2B8, 0x7A55, 0x4E63, {0x9B, 0x0D, 0x2F, 0x6E, 0x8A, 0x1C, 0x5D, 0x42}};

std::string Utf8(const std::wstring& text) {
    if (text.empty()) return {};
    const int size = WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), nullptr, 0, nullptr, nullptr);
    std::string result(static_cast<size_t>(size), '\0');
    WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), result.data(), size, nullptr, nullptr);
    return result;
}

void Print(const std::wstring& line) {
    const std::string utf8 = Utf8(line);
    fwrite(utf8.data(), 1, utf8.size(), stdout);
    fputc('\n', stdout);
    fflush(stdout);
}

int g_passed = 0;
int g_failed = 0;

void Check(bool condition, const std::wstring& what, const std::wstring& detail = L"") {
    if (condition) {
        ++g_passed;
        Print(L"  [PASS] " + what);
    } else {
        ++g_failed;
        Print(L"  [FAIL] " + what + (detail.empty() ? L"" : L"  --> " + detail));
    }
}

std::wstring Join(const std::vector<std::wstring>& items, const wchar_t* separator = L" | ") {
    std::wstring result;
    for (size_t i = 0; i < items.size(); ++i) {
        if (i) result += separator;
        result += items[i];
    }
    return result;
}

std::wstring HrString(HRESULT hr) {
    wchar_t buffer[32] = {};
    swprintf_s(buffer, L"0x%08X", static_cast<unsigned>(hr));
    return buffer;
}

// ---------------------------------------------------------------------------
// DLL plumbing
// ---------------------------------------------------------------------------

HMODULE g_dll = nullptr;
HRESULT(STDAPICALLTYPE* g_dllGetClassObject)(REFCLSID, REFIID, void**) = nullptr;
HRESULT(STDAPICALLTYPE* g_dllCanUnloadNow)() = nullptr;

HRESULT LoadExtensionDll(const std::wstring& path) {
    g_dll = LoadLibraryW(path.c_str());
    if (!g_dll) return HRESULT_FROM_WIN32(GetLastError());
    g_dllGetClassObject = reinterpret_cast<decltype(g_dllGetClassObject)>(GetProcAddress(g_dll, "DllGetClassObject"));
    g_dllCanUnloadNow = reinterpret_cast<decltype(g_dllCanUnloadNow)>(GetProcAddress(g_dll, "DllCanUnloadNow"));
    if (!g_dllGetClassObject || !g_dllCanUnloadNow) return E_FAIL;
    return S_OK;
}

HRESULT SetRootSite(ComPtr<IExplorerCommand>& root, IUnknown* site) {
    ComPtr<IObjectWithSite> withSite;
    HRESULT hr = root->QueryInterface(IID_PPV_ARGS(&withSite));
    if (FAILED(hr) || !withSite) return FAILED(hr) ? hr : E_NOINTERFACE;
    return withSite->SetSite(site);
}

HRESULT CreateRoot(ComPtr<IExplorerCommand>& root) {
    ComPtr<IClassFactory> factory;
    HRESULT hr = g_dllGetClassObject(kClsid, IID_PPV_ARGS(&factory));
    if (FAILED(hr) || !factory) return FAILED(hr) ? hr : E_FAIL;
    hr = factory->CreateInstance(nullptr, IID_PPV_ARGS(&root));
    return hr;
}

// ---------------------------------------------------------------------------
// Synthetic shell items
// ---------------------------------------------------------------------------

HRESULT BuildItemArray(const std::vector<std::wstring>& paths, ComPtr<IShellItemArray>& array) {
    array.Reset();
    if (paths.empty()) return S_OK;

    std::vector<PIDLIST_ABSOLUTE> pidls;
    pidls.reserve(paths.size());
    HRESULT hr = S_OK;
    for (const std::wstring& path : paths) {
        PIDLIST_ABSOLUTE pidl = nullptr;
        hr = SHParseDisplayName(path.c_str(), nullptr, &pidl, 0, nullptr);
        if (FAILED(hr) || !pidl) break;
        pidls.push_back(pidl);
    }
    if (SUCCEEDED(hr) && pidls.size() == paths.size()) {
        std::vector<LPCITEMIDLIST> pidlPointers(pidls.begin(), pidls.end());
        hr = SHCreateShellItemArrayFromIDLists(static_cast<UINT>(pidlPointers.size()), pidlPointers.data(), &array);
    } else if (SUCCEEDED(hr)) {
        hr = E_FAIL;
    }
    for (PIDLIST_ABSOLUTE pidl : pidls) CoTaskMemFree(pidl);
    return hr;
}

// ---------------------------------------------------------------------------
// Fake IObjectWithSite host (IServiceProvider -> IFolderView) for background clicks
// ---------------------------------------------------------------------------

class FakeFolderView final : public IFolderView {
public:
    explicit FakeFolderView(IShellItemArray* folder) : m_folder(folder) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IFolderView)) {
            *ppv = static_cast<IFolderView*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return static_cast<ULONG>(InterlockedIncrement(&m_refs)); }
    ULONG STDMETHODCALLTYPE Release() override {
        const LONG remaining = InterlockedDecrement(&m_refs);
        if (remaining == 0) delete this;
        return static_cast<ULONG>(remaining);
    }

    HRESULT STDMETHODCALLTYPE GetCurrentViewMode(UINT*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetCurrentViewMode(UINT) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetFolder(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (!m_folder) return E_FAIL;
        // Like Explorer's folder view, hand out the folder itself as an IShellItem when asked.
        if (IsEqualIID(riid, IID_IShellItem)) {
            return m_folder->GetItemAt(0, reinterpret_cast<IShellItem**>(ppv));
        }
        return m_folder->QueryInterface(riid, ppv);
    }
    HRESULT STDMETHODCALLTYPE Item(int, PITEMID_CHILD*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE ItemCount(UINT, int*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE Items(UINT, REFIID, void**) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetSelectionMarkedItem(int*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetFocusedItem(int*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetItemPosition(PCUITEMID_CHILD, POINT*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetSpacing(POINT*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetDefaultSpacing(POINT*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetAutoArrange() override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SelectItem(int, DWORD) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SelectAndPositionItems(UINT, PCUITEMID_CHILD_ARRAY, POINT*, DWORD) override { return E_NOTIMPL; }

private:
    ~FakeFolderView() = default;
    ComPtr<IShellItemArray> m_folder;
    LONG m_refs = 1;
};

class FakeSite final : public IServiceProvider {
public:
    explicit FakeSite(IFolderView* view) : m_view(view) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IServiceProvider)) {
            *ppv = static_cast<IServiceProvider*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return static_cast<ULONG>(InterlockedIncrement(&m_refs)); }
    ULONG STDMETHODCALLTYPE Release() override {
        const LONG remaining = InterlockedDecrement(&m_refs);
        if (remaining == 0) delete this;
        return static_cast<ULONG>(remaining);
    }

    // Only the IFolderView service is provided; the extension falls back to it when
    // SID_STopLevelBrowser/IShellBrowser is not available.
    HRESULT STDMETHODCALLTYPE QueryService(REFGUID, REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (IsEqualIID(riid, IID_IFolderView) && m_view) {
            *ppv = static_cast<IFolderView*>(m_view.Get());
            m_view->AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }

private:
    ~FakeSite() = default;
    ComPtr<IFolderView> m_view;
    LONG m_refs = 1;
};

// Minimal IShellItemArray with zero items (SHCreateShellItemArrayFromIDLists rejects count 0).
class FakeEmptyItemArray final : public IShellItemArray {
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IShellItemArray)) {
            *ppv = static_cast<IShellItemArray*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return static_cast<ULONG>(InterlockedIncrement(&m_refs)); }
    ULONG STDMETHODCALLTYPE Release() override {
        const LONG remaining = InterlockedDecrement(&m_refs);
        if (remaining == 0) delete this;
        return static_cast<ULONG>(remaining);
    }
    HRESULT STDMETHODCALLTYPE BindToHandler(IBindCtx*, REFGUID, REFIID, void** ppv) override {
        if (ppv) *ppv = nullptr;
        return E_NOTIMPL;
    }
    HRESULT STDMETHODCALLTYPE GetPropertyStore(GETPROPERTYSTOREFLAGS, REFIID, void** ppv) override {
        if (ppv) *ppv = nullptr;
        return E_NOTIMPL;
    }
    HRESULT STDMETHODCALLTYPE GetPropertyDescriptionList(REFPROPERTYKEY, REFIID, void** ppv) override {
        if (ppv) *ppv = nullptr;
        return E_NOTIMPL;
    }
    HRESULT STDMETHODCALLTYPE GetAttributes(SIATTRIBFLAGS, SFGAOF, SFGAOF* attributes) override {
        if (attributes) *attributes = 0;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetCount(DWORD* count) override {
        if (!count) return E_POINTER;
        *count = 0;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetItemAt(DWORD, IShellItem** item) override {
        if (item) *item = nullptr;
        return E_FAIL;
    }
    HRESULT STDMETHODCALLTYPE EnumItems(IEnumShellItems** enumerator) override {
        if (enumerator) *enumerator = nullptr;
        return E_NOTIMPL;
    }

private:
    ~FakeEmptyItemArray() = default;
    LONG m_refs = 1;
};

// Returns an IUnknown* site whose view folder is `viewFolder` (empty = no site).
ComPtr<IUnknown> MakeSite(const std::wstring& viewFolder) {
    if (viewFolder.empty()) return nullptr;
    ComPtr<IShellItemArray> folderArray;
    if (FAILED(BuildItemArray({viewFolder}, folderArray)) || !folderArray) return nullptr;
    auto* view = new FakeFolderView(folderArray.Get());
    auto* site = new FakeSite(view);
    view->Release();
    ComPtr<IUnknown> unknown;
    site->QueryInterface(IID_PPV_ARGS(&unknown));
    site->Release();
    return unknown;
}

// ---------------------------------------------------------------------------
// Inspecting commands
// ---------------------------------------------------------------------------

struct ChildInfo {
    ComPtr<IExplorerCommand> command;
    std::wstring title;
    EXPCMDFLAGS flags = 0;
    EXPCMDSTATE state = 0;
};

struct RootInfo {
    std::wstring title;
    std::wstring tooltip;
    std::wstring icon;
    EXPCMDFLAGS flags = 0;
    EXPCMDSTATE state = 0;
    std::vector<ChildInfo> children;
};

HRESULT Inspect(ComPtr<IExplorerCommand>& root, IShellItemArray* items, RootInfo& info) {
    PWSTR text = nullptr;
    HRESULT hr = root->GetTitle(items, &text);
    if (SUCCEEDED(hr) && text) info.title = text;
    CoTaskMemFree(text);
    text = nullptr;
    hr = root->GetIcon(items, &text);
    if (SUCCEEDED(hr) && text) info.icon = text;
    CoTaskMemFree(text);
    text = nullptr;
    hr = root->GetToolTip(items, &text);
    if (SUCCEEDED(hr) && text) info.tooltip = text;
    CoTaskMemFree(text);

    root->GetFlags(&info.flags);
    hr = root->GetState(items, TRUE, &info.state);
    if (FAILED(hr)) return hr;

    ComPtr<IEnumExplorerCommand> enumerator;
    hr = root->EnumSubCommands(&enumerator);
    if (FAILED(hr)) return hr;
    if (!enumerator) return S_OK;

    for (;;) {
        ChildInfo child;
        ULONG fetched = 0;
        hr = enumerator->Next(1, &child.command, &fetched);
        if (hr != S_OK || fetched != 1 || !child.command) break;
        text = nullptr;
        child.command->GetTitle(items, &text);
        if (text) child.title = text;
        CoTaskMemFree(text);
        child.command->GetFlags(&child.flags);
        child.command->GetState(items, TRUE, &child.state);
        info.children.push_back(std::move(child));
    }
    return S_OK;
}

std::vector<std::wstring> ChildTitles(const RootInfo& info) {
    std::vector<std::wstring> titles;
    for (const ChildInfo& child : info.children) titles.push_back(child.title);
    return titles;
}

// ---------------------------------------------------------------------------
// Stub invocation log
// ---------------------------------------------------------------------------

struct StubBlock {
    std::wstring commandLine;
    std::vector<std::wstring> args;
};

std::wstring FromUtf8(const std::string& text) {
    if (text.empty()) return {};
    const int size = MultiByteToWideChar(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), nullptr, 0);
    std::wstring result(static_cast<size_t>(size), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), result.data(), size);
    return result;
}

std::vector<StubBlock> ReadStubBlocks(const std::wstring& logPath) {
    std::vector<StubBlock> blocks;
    std::ifstream file(logPath, std::ios::binary);
    if (!file) return blocks;
    std::string content((std::istreambuf_iterator<char>(file)), std::istreambuf_iterator<char>());
    file.close();

    StubBlock current;
    bool inBlock = false;
    size_t start = 0;
    while (start <= content.size()) {
        size_t end = content.find('\n', start);
        if (end == std::string::npos) end = content.size();
        std::string line = content.substr(start, end - start);
        if (!line.empty() && line.back() == '\r') line.pop_back();
        start = end + 1;
        if (line == "BEGIN") {
            inBlock = true;
            current = StubBlock();
        } else if (line == "END") {
            if (inBlock) blocks.push_back(current);
            inBlock = false;
        } else if (inBlock) {
            const size_t tab = line.find('\t');
            if (tab != std::string::npos) {
                const std::string key = line.substr(0, tab);
                const std::wstring value = FromUtf8(line.substr(tab + 1));
                if (key == "CMDLINE") current.commandLine = value;
                else if (key == "ARG") current.args.push_back(value);
            }
        }
        if (end == content.size()) break;
    }
    return blocks;
}

void InvokeAndExpect(const std::wstring& logPath, IExplorerCommand* command, IShellItemArray* items,
                     const std::wstring& what, const std::vector<std::wstring>& expectedArgs) {
    const size_t before = ReadStubBlocks(logPath).size();
    const HRESULT hr = command->Invoke(items, nullptr);

    std::vector<StubBlock> blocks;
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(10);
    while (std::chrono::steady_clock::now() < deadline) {
        blocks = ReadStubBlocks(logPath);
        if (blocks.size() > before) break;
        std::this_thread::sleep_for(std::chrono::milliseconds(25));
    }

    if (FAILED(hr)) {
        Check(false, what + L": Invoke returned success", L"HRESULT " + HrString(hr));
        return;
    }
    if (blocks.size() <= before) {
        Check(false, what + L": ZipFlash.exe was launched", L"no invocation recorded by the stub within 10s");
        return;
    }

    const StubBlock& block = blocks[before];
    const bool argsMatch = block.args == expectedArgs;
    Check(argsMatch, what + L": argv = [" + Join(expectedArgs) + L"]",
          L"got [" + Join(block.args) + L"] from " + block.commandLine);
}

// ---------------------------------------------------------------------------
// Test helpers
// ---------------------------------------------------------------------------

bool WriteTextFile(const std::wstring& path, const std::string& content) {
    std::ofstream file(path, std::ios::binary | std::ios::trunc);
    if (!file) return false;
    file << content;
    return file.good();
}

std::wstring QueryTitlesAndExpect(ComPtr<IExplorerCommand>& root, IShellItemArray* items,
                                  const std::vector<std::wstring>& expectedTitles, const std::wstring& label,
                                  RootInfo* outInfo = nullptr) {
    RootInfo info;
    const HRESULT hr = Inspect(root, items, info);
    Check(SUCCEEDED(hr), label + L": menu inspection succeeds", HrString(hr));
    Check(info.title == L"ZipFlash", label + L": root title is 'ZipFlash'", info.title);
    const std::vector<std::wstring> actual = ChildTitles(info);
    Check(actual == expectedTitles, label + L": children = [" + Join(expectedTitles) + L"]",
          L"got [" + Join(actual) + L"]");
    if (outInfo) *outInfo = info;
    return info.title;
}

// ---------------------------------------------------------------------------
// Main test suite (direct DLL load)
// ---------------------------------------------------------------------------

int RunSuite(const std::wstring& dllPath, const std::wstring& stubExe, const std::wstring& stubLog,
             const std::wstring& samplesDir, const std::wstring& workDir) {
    SetConsoleOutputCP(CP_UTF8);

    HRESULT hr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    Print(L"== ZipFlash.ShellExtension.dll COM harness ==");
    Print(L"DLL:     " + dllPath);
    Print(L"Stub:    " + stubExe);
    Print(L"Samples: " + samplesDir);

    hr = LoadExtensionDll(dllPath);
    Check(SUCCEEDED(hr), L"LoadLibrary + exports (DllGetClassObject, DllCanUnloadNow)", HrString(hr));
    if (FAILED(hr)) return 1;

    // Create work files.
    CreateDirectoryW(workDir.c_str(), nullptr);
    const std::wstring txtFile = workDir + L"\\plain-notes.txt";
    const std::wstring upperZip = workDir + L"\\UPPER.ZIP";
    const std::wstring fakeZipFolder = workDir + L"\\NotReallyAnArchive.zip";
    const std::wstring spacedDir = workDir + L"\\Folder With Spaces";
    const std::wstring spacedArchive = spacedDir + L"\\archive with spaces.7z";
    CreateDirectoryW(spacedDir.c_str(), nullptr);
    CreateDirectoryW(fakeZipFolder.c_str(), nullptr);
    WriteTextFile(txtFile, "hello");
    WriteTextFile(upperZip, "not really a zip");
    WriteTextFile(spacedArchive, "not really a 7z");

    const std::wstring archive = samplesDir + L"\\out\\project-aurora.zip";
    const std::wstring archive7z = samplesDir + L"\\out\\secure-vault.7z";
    const std::wstring folder = samplesDir + L"\\Project Aurora";

    // -----------------------------------------------------------------------
    Print(L"\n[Test] API surface, class factory, root metadata");
    {
        ComPtr<IClassFactory> factory;
        HRESULT classHr = g_dllGetClassObject(kClsid, IID_PPV_ARGS(&factory));
        Check(SUCCEEDED(classHr) && factory, L"DllGetClassObject(CLSID) returns IClassFactory", HrString(classHr));

        GUID bogus = {0x11111111, 0x2222, 0x3333, {0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA, 0xBB}};
        ComPtr<IClassFactory> none;
        HRESULT wrongClsid = g_dllGetClassObject(bogus, IID_PPV_ARGS(&none));
        Check(wrongClsid == CLASS_E_CLASSNOTAVAILABLE && !none, L"Unknown CLSID is rejected with CLASS_E_CLASSNOTAVAILABLE", HrString(wrongClsid));

        ComPtr<IExplorerCommand> root;
        if (factory) {
            HRESULT createHr = factory->CreateInstance(nullptr, IID_PPV_ARGS(&root));
            Check(SUCCEEDED(createHr) && root, L"IClassFactory::CreateInstance returns IExplorerCommand", HrString(createHr));
            ComPtr<IExplorerCommand> aggregated;
            HRESULT aggHr = factory->CreateInstance(reinterpret_cast<IUnknown*>(&bogus), IID_PPV_ARGS(&aggregated));
            Check(aggHr == CLASS_E_NOAGGREGATION, L"Aggregation is rejected with CLASS_E_NOAGGREGATION", HrString(aggHr));
        }
        factory.Reset();

        ComPtr<IShellItemArray> archiveItems;
        Check(SUCCEEDED(BuildItemArray({archive}, archiveItems)) && archiveItems, L"Created synthetic IShellItemArray for the archive");

        RootInfo info;
        Inspect(root, archiveItems.Get(), info);
        Check(info.title == L"ZipFlash", L"Root GetTitle = 'ZipFlash'", info.title);
        Check(info.tooltip == L"ZipFlash archive tools", L"Root GetToolTip = 'ZipFlash archive tools'", info.tooltip);
        Check(info.flags == ECF_HASSUBCOMMANDS, L"Root GetFlags = ECF_HASSUBCOMMANDS", std::to_wstring(info.flags));
        Check(info.state == ECS_ENABLED, L"Root GetState = ECS_ENABLED for the archive", std::to_wstring(info.state));
        Check(info.icon == stubExe + L",0", L"Root GetIcon resolves HKCU InstallPath -> '<exe>,0'", info.icon);
        Check(info.children.size() == 4, L"Archive cascade has 4 children", std::to_wstring(info.children.size()));

        GUID canonical = {1, 2, 3, {4, 5, 6, 7, 8, 9, 10, 11}};
        root->GetCanonicalName(&canonical);
        Check(IsEqualGUID(canonical, GUID_NULL), L"Root GetCanonicalName = GUID_NULL");
        Check(root->Invoke(archiveItems.Get(), nullptr) == E_NOTIMPL, L"Root Invoke = E_NOTIMPL (pure cascade)");

        // IObjectWithSite plumbing.
        hr = SetRootSite(root, nullptr);
        Check(SUCCEEDED(hr), L"Root SetSite(nullptr) succeeds");
        ComPtr<IObjectWithSite> withSite;
        hr = root->QueryInterface(IID_PPV_ARGS(&withSite));
        Check(SUCCEEDED(hr) && withSite, L"Root exposes IObjectWithSite");
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Single archive (project-aurora.zip)");
    {
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IShellItemArray> items;
        BuildItemArray({archive}, items);
        RootInfo info;
        QueryTitlesAndExpect(root, items.Get(), {L"Extract here with ZipFlash", L"Extract to folder\u2026", L"Open with ZipFlash", L"Compress with ZipFlash\u2026"},
                             L"Archive", &info);
        for (const ChildInfo& child : info.children) {
            Check(child.state == ECS_ENABLED, L"Child '" + child.title + L"' state = ECS_ENABLED", std::to_wstring(child.state));
            Check(child.flags == ECF_DEFAULT, L"Child '" + child.title + L"' flags = ECF_DEFAULT", std::to_wstring(child.flags));
        }
        Check(info.children.size() == 4 && info.children[0].title == L"Extract here with ZipFlash" && info.children[0].flags == ECF_DEFAULT,
              L"Extract here with ZipFlash is the first (default) child");
        // Icon of children.
        PWSTR icon = nullptr;
        if (!info.children.empty()) {
            info.children[0].command->GetIcon(items.Get(), &icon);
            Check(icon != nullptr && std::wstring(icon) == stubExe + L",0", L"Child GetIcon resolves '<exe>,0'", icon ? icon : L"nullptr");
            CoTaskMemFree(icon);
        }

        if (info.children.size() == 4) {
            InvokeAndExpect(stubLog, info.children[0].command.Get(), items.Get(), L"Extract here with ZipFlash",
                            {L"--extract-here", archive});
            InvokeAndExpect(stubLog, info.children[1].command.Get(), items.Get(), L"Extract to folder",
                            {L"--extract", archive});
            InvokeAndExpect(stubLog, info.children[2].command.Get(), items.Get(), L"Open with ZipFlash", {archive});
            InvokeAndExpect(stubLog, info.children[3].command.Get(), items.Get(), L"Compress with ZipFlash (archive)",
                            {L"--compress", archive});
            // Invoke without the cached item array: the child falls back to the snapshot captured at enumeration.
            InvokeAndExpect(stubLog, info.children[0].command.Get(), nullptr, L"Extract here with ZipFlash (null items, snapshot fallback)",
                            {L"--extract-here", archive});
        }
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Archive path with spaces and non-zip extension (.7z)");
    {
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IShellItemArray> items;
        BuildItemArray({spacedArchive}, items);
        RootInfo info;
        QueryTitlesAndExpect(root, items.Get(), {L"Extract here with ZipFlash", L"Extract to folder\u2026", L"Open with ZipFlash", L"Compress with ZipFlash\u2026"},
                             L"Spaced .7z", &info);
        if (info.children.size() == 4) {
            InvokeAndExpect(stubLog, info.children[0].command.Get(), items.Get(), L"Spaced archive extract-here",
                            {L"--extract-here", spacedArchive});
            InvokeAndExpect(stubLog, info.children[1].command.Get(), items.Get(), L"Spaced archive extract",
                            {L"--extract", spacedArchive});
        }
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Plain text file");
    {
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IShellItemArray> items;
        BuildItemArray({txtFile}, items);
        RootInfo info;
        QueryTitlesAndExpect(root, items.Get(), {L"Compress with ZipFlash\u2026"}, L"Plain .txt", &info);
        if (!info.children.empty()) {
            Check(info.children[0].state == ECS_ENABLED, L"Compress child is enabled", std::to_wstring(info.children[0].state));
            InvokeAndExpect(stubLog, info.children[0].command.Get(), items.Get(), L"Compress plain file", {L"--compress", txtFile});
        }
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Folder selection (no site -> not background)");
    {
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IShellItemArray> items;
        BuildItemArray({folder}, items);
        RootInfo info;
        QueryTitlesAndExpect(root, items.Get(), {L"Compress with ZipFlash\u2026"}, L"Folder selection", &info);
        if (!info.children.empty()) {
            InvokeAndExpect(stubLog, info.children[0].command.Get(), items.Get(), L"Compress folder", {L"--compress", folder});
        }
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Folder selection while the view shows another folder (site differs)");
    {
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IUnknown> site = MakeSite(samplesDir);
        SetRootSite(root, site.Get());
        ComPtr<IShellItemArray> items;
        BuildItemArray({folder}, items);
        RootInfo info;
        QueryTitlesAndExpect(root, items.Get(), {L"Compress with ZipFlash\u2026"}, L"Folder selection (parent view)", &info);
        if (!info.children.empty()) {
            InvokeAndExpect(stubLog, info.children[0].command.Get(), items.Get(), L"Compress folder (parent view)", {L"--compress", folder});
        }
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Directory\\Background (items = [view folder], site supplies the view folder)");
    {
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IUnknown> site = MakeSite(folder);
        SetRootSite(root, site.Get());
        ComPtr<IShellItemArray> items;
        BuildItemArray({folder}, items);
        RootInfo info;
        QueryTitlesAndExpect(root, items.Get(), {L"Compress this folder with ZipFlash\u2026"}, L"Background", &info);
        if (!info.children.empty()) {
            InvokeAndExpect(stubLog, info.children[0].command.Get(), items.Get(), L"Compress this folder", {L"--compress", folder});
        }
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Directory\\Background with an empty item array (classic menu quirk)");
    {
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IUnknown> site = MakeSite(folder);
        SetRootSite(root, site.Get());
        RootInfo info;
        Inspect(root, nullptr, info);
        const std::vector<std::wstring> titles = ChildTitles(info);
        Check(titles == std::vector<std::wstring>{L"Compress this folder with ZipFlash\u2026"},
              L"Empty array + site -> 'Compress this folder with ZipFlash…'", L"got [" + Join(titles) + L"]");
        Check(info.state == ECS_ENABLED, L"Root enabled for empty array + site", std::to_wstring(info.state));
        if (!info.children.empty()) {
            InvokeAndExpect(stubLog, info.children[0].command.Get(), nullptr, L"Compress this folder (empty array fallback)",
                            {L"--compress", folder});
        }
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Empty array without site -> background entry with no-argument fallback; null items -> hidden");
    {
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IShellItemArray> emptyArray;
        emptyArray.Attach(new FakeEmptyItemArray());

        RootInfo info;
        Inspect(root, emptyArray.Get(), info);
        const std::vector<std::wstring> titles = ChildTitles(info);
        Check(info.state == ECS_ENABLED && titles == std::vector<std::wstring>{L"Compress this folder with ZipFlash\u2026"},
              L"Empty array without site -> 'Compress this folder with ZipFlash…'", L"got [" + Join(titles) + L"]");
        if (!info.children.empty()) {
            InvokeAndExpect(stubLog, info.children[0].command.Get(), emptyArray.Get(), L"Compress this folder (no path fallback)",
                            {L"--compress"});
        }

        ComPtr<IExplorerCommand> freshRoot;
        CreateRoot(freshRoot);
        RootInfo nullInfo;
        Inspect(freshRoot, nullptr, nullInfo);
        Check(nullInfo.state == ECS_HIDDEN, L"Null items without site -> root ECS_HIDDEN", std::to_wstring(nullInfo.state));
        Check(nullInfo.children.empty(), L"Null items without site -> zero children", std::to_wstring(nullInfo.children.size()));
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Multi-selection: archive + text file + folder -> Compress only");
    {
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IShellItemArray> items;
        BuildItemArray({archive, txtFile, folder}, items);
        RootInfo info;
        QueryTitlesAndExpect(root, items.Get(), {L"Compress with ZipFlash\u2026"}, L"Multi-select", &info);
        if (!info.children.empty()) {
            InvokeAndExpect(stubLog, info.children[0].command.Get(), items.Get(), L"Compress multi-select",
                            {L"--compress", archive, txtFile, folder});
        }
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Multiple archives -> Compress only");
    {
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IShellItemArray> items;
        BuildItemArray({archive, archive7z}, items);
        RootInfo info;
        QueryTitlesAndExpect(root, items.Get(), {L"Compress with ZipFlash\u2026"}, L"Two archives", &info);
        if (!info.children.empty()) {
            InvokeAndExpect(stubLog, info.children[0].command.Get(), items.Get(), L"Compress two archives",
                            {L"--compress", archive, archive7z});
        }
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Multiple folders + files (quote escaping with spaces)");
    {
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IShellItemArray> items;
        BuildItemArray({spacedDir, txtFile, spacedArchive}, items);
        RootInfo info;
        QueryTitlesAndExpect(root, items.Get(), {L"Compress with ZipFlash\u2026"}, L"Multi folders/files", &info);
        if (!info.children.empty()) {
            InvokeAndExpect(stubLog, info.children[0].command.Get(), items.Get(), L"Compress spaced paths",
                            {L"--compress", spacedDir, txtFile, spacedArchive});
        }
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Folder with an archive-looking name is treated as a folder");
    {
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IShellItemArray> items;
        BuildItemArray({fakeZipFolder}, items);
        RootInfo info;
        QueryTitlesAndExpect(root, items.Get(), {L"Compress with ZipFlash\u2026"}, L"Folder named *.zip", &info);
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Drive root as folder selection (trailing backslash quoting)");
    {
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IShellItemArray> items;
        BuildItemArray({L"C:\\"}, items);
        RootInfo info;
        QueryTitlesAndExpect(root, items.Get(), {L"Compress with ZipFlash\u2026"}, L"Drive root", &info);
        if (!info.children.empty()) {
            InvokeAndExpect(stubLog, info.children[0].command.Get(), items.Get(), L"Compress drive root", {L"--compress", L"C:\\"});
        }
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Archive extension catalog (single files)");
    {
        const wchar_t* archiveNames[] = {
            L"a.7z", L"a.ZIP", L"a.zipx", L"a.rar", L"a.r00", L"a.tar", L"a.gz", L"a.tgz", L"a.bz2", L"a.tbz2",
            L"a.tbz", L"a.xz", L"a.txz", L"a.zst", L"a.tzst", L"a.wim", L"a.iso", L"a.udf", L"a.dmg", L"a.cab",
            L"a.msi", L"a.deb", L"a.rpm", L"a.cpio", L"a.xar", L"a.pkg", L"a.lzh", L"a.lha", L"a.z", L"a.apm",
            L"a.cramfs", L"a.ext2", L"a.ext3", L"a.ext4", L"a.fat", L"a.gpt", L"a.mbr", L"a.hfs", L"a.hfsx",
            L"a.ntfs", L"a.squashfs", L"a.sfs", L"a.vhd", L"a.vhdx", L"a.avhdx", L"a.vdi", L"a.vmdk", L"a.qcow",
            L"a.qcow2", L"a.swf", L"a.flv", L"a.b64", L"a.jar", L"a.apk", L"a.epub", L"a.odt", L"a.ods",
            L"a.tar.gz", L"a.TAR.GZ", L"a.ZipX",
        };
        const wchar_t* plainNames[] = {L"a.txt", L"a.exe", L"a.pdf", L"a.001", L"a.rar.txt", L"a.zip.part", L"a.docx", L"noextension"};

        const std::vector<std::wstring> archiveTitles = {L"Extract here with ZipFlash", L"Extract to folder\u2026", L"Open with ZipFlash", L"Compress with ZipFlash\u2026"};
        int archiveOk = 0, archiveBad = 0;
        std::wstring archiveFailures;
        for (const wchar_t* name : archiveNames) {
            const std::wstring filePath = workDir + L"\\ext-" + name;
            WriteTextFile(filePath, "x");
            ComPtr<IShellItemArray> items;
            BuildItemArray({filePath}, items);
            ComPtr<IExplorerCommand> root;
            CreateRoot(root);
            RootInfo info;
            Inspect(root, items.Get(), info);
            if (ChildTitles(info) == archiveTitles) ++archiveOk;
            else {
                ++archiveBad;
                archiveFailures += std::wstring(name) + L" ";
            }
        }
        Check(archiveBad == 0, L"All " + std::to_wstring(archiveOk + archiveBad) + L" archive extensions yield the 4-item extract cascade",
              L"not detected: " + archiveFailures);

        int plainOk = 0, plainBad = 0;
        std::wstring plainFailures;
        for (const wchar_t* name : plainNames) {
            const std::wstring filePath = workDir + L"\\plain-" + name;
            WriteTextFile(filePath, "x");
            ComPtr<IShellItemArray> items;
            BuildItemArray({filePath}, items);
            ComPtr<IExplorerCommand> root;
            CreateRoot(root);
            RootInfo info;
            Inspect(root, items.Get(), info);
            if (ChildTitles(info) == std::vector<std::wstring>{L"Compress with ZipFlash\u2026"}) ++plainOk;
            else {
                ++plainBad;
                plainFailures += std::wstring(name) + L" ";
            }
        }
        Check(plainBad == 0, L"All " + std::to_wstring(plainOk + plainBad) + L" non-archive extensions yield only Compress",
              L"misdetected: " + plainFailures);
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Non-archive selection hides extract children via ECS_HIDDEN");
    {
        // Enumerate children for an archive selection, then ask the extract child about a text file:
        // it must report ECS_HIDDEN (and refuse to launch ZipFlash).
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        ComPtr<IShellItemArray> archiveItems, txtItems;
        BuildItemArray({archive}, archiveItems);
        BuildItemArray({txtFile}, txtItems);
        RootInfo info;
        Inspect(root, archiveItems.Get(), info);
        if (!info.children.empty()) {
            EXPCMDSTATE state = ECS_ENABLED;
            info.children[0].command->GetState(txtItems.Get(), TRUE, &state);
            Check(state == ECS_HIDDEN, L"Extract child GetState on a non-archive = ECS_HIDDEN", std::to_wstring(state));
            const size_t before = ReadStubBlocks(stubLog).size();
            HRESULT invokeHr = info.children[0].command->Invoke(txtItems.Get(), nullptr);
            std::this_thread::sleep_for(std::chrono::milliseconds(300));
            Check(FAILED(invokeHr) && ReadStubBlocks(stubLog).size() == before,
                  L"Extract child Invoke on a non-archive fails without launching ZipFlash", HrString(invokeHr));
        }
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Lifetime: DllCanUnloadNow and repeated create/release cycles");
    {
        ComPtr<IExplorerCommand> held;
        CreateRoot(held);
        // The factory is alive while held; note: the test's own ComPtr<IClassFactory> is gone, so only
        // the root object keeps the module alive.
        Check(g_dllCanUnloadNow() == S_FALSE, L"DllCanUnloadNow = S_FALSE while a command object is alive");
        held.Reset();
        Check(g_dllCanUnloadNow() == S_OK, L"DllCanUnloadNow = S_OK after all objects are released");

        ComPtr<IShellItemArray> items;
        BuildItemArray({archive}, items);
        bool allOk = true;
        for (int i = 0; i < 250 && allOk; ++i) {
            ComPtr<IExplorerCommand> root;
            if (FAILED(CreateRoot(root))) { allOk = false; break; }
            RootInfo info;
            if (FAILED(Inspect(root, items.Get(), info)) || info.children.size() != 4) allOk = false;
            // Exercise Clone/Reset/Skip on a fresh enumerator.
            ComPtr<IEnumExplorerCommand> enumerator;
            if (SUCCEEDED(root->EnumSubCommands(&enumerator)) && enumerator) {
                ComPtr<IEnumExplorerCommand> clone;
                ULONG fetched = 0;
                ComPtr<IExplorerCommand> skipped;
                if (FAILED(enumerator->Clone(&clone)) || !clone) {
                    // Clone is optional; only validate it when implemented.
                } else {
                    if (clone->Skip(2) != S_OK) allOk = false;
                    if (clone->Next(1, &skipped, &fetched) != S_OK || fetched != 1) allOk = false;
                    if (skipped) {
                        PWSTR title = nullptr;
                        skipped->GetTitle(items.Get(), &title);
                        if (!title || std::wstring(title) != L"Open with ZipFlash") allOk = false;
                        CoTaskMemFree(title);
                    }
                    if (clone->Reset() != S_OK) allOk = false;
                }
            }
        }
        Check(allOk, L"250 create/enumerate/release cycles with Clone/Skip/Reset succeed");
        Check(g_dllCanUnloadNow() == S_OK, L"DllCanUnloadNow = S_OK after the stress loop");
    }

    // -----------------------------------------------------------------------
    Print(L"\n[Test] Registry lookup order for ZipFlash.exe");
    {
        // The harness runs with HKCU\Software\ZipFlash\InstallPath = stub exe (set by test-shell.ps1).
        ComPtr<IExplorerCommand> root;
        CreateRoot(root);
        PWSTR icon = nullptr;
        root->GetIcon(nullptr, &icon);
        Check(icon != nullptr && std::wstring(icon) == stubExe + L",0",
              L"InstallPath as full exe path resolves (HKCU\\Software\\ZipFlash)", icon ? icon : L"nullptr");
        CoTaskMemFree(icon);
    }

    g_dllCanUnloadNow();
    FreeLibrary(g_dll);
    g_dll = nullptr;

    Print(L"\n== Summary: " + std::to_wstring(g_passed) + L" passed, " + std::to_wstring(g_failed) + L" failed ==");
    CoUninitialize();
    return g_failed == 0 ? 0 : 1;
}

// ---------------------------------------------------------------------------
// Packaged COM activation check (CoCreateInstance)
// ---------------------------------------------------------------------------

int RunCoCreate(const std::wstring& archive, const std::wstring& stubLog) {
    SetConsoleOutputCP(CP_UTF8);
    Print(L"== Packaged COM activation (CoCreateInstance) ==");
    HRESULT hr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    Check(SUCCEEDED(hr), L"CoInitializeEx", HrString(hr));

    struct Attempt {
        DWORD clsctx;
        const wchar_t* name;
    };
    const Attempt attempts[] = {
        {CLSCTX_LOCAL_SERVER, L"CLSCTX_LOCAL_SERVER"},
        {CLSCTX_INPROC_SERVER, L"CLSCTX_INPROC_SERVER"},
        {CLSCTX_ALL, L"CLSCTX_ALL"},
    };

    ComPtr<IExplorerCommand> command;
    for (const Attempt& attempt : attempts) {
        ComPtr<IExplorerCommand> candidate;
        HRESULT createHr = CoCreateInstance(kClsid, nullptr, attempt.clsctx, IID_PPV_ARGS(&candidate));
        Print(L"  CoCreateInstance(" + std::wstring(attempt.name) + L") -> " + HrString(createHr));
        if (SUCCEEDED(createHr) && candidate) {
            command = candidate;
            Check(true, std::wstring(L"CoCreateInstance succeeded with ") + attempt.name);
            break;
        }
    }

    if (!command) {
        Check(false, L"CLSID could be activated through the packaged COM registration");
        CoUninitialize();
        return 1;
    }

    ComPtr<IShellItemArray> items;
    if (!archive.empty()) BuildItemArray({archive}, items);
    RootInfo info;
    HRESULT inspectHr = Inspect(command, items.Get(), info);
    Check(SUCCEEDED(inspectHr), L"Inspect surrogate-hosted command", HrString(inspectHr));
    Check(info.title == L"ZipFlash", L"Root title via surrogate = 'ZipFlash'", info.title);
    Check(info.tooltip == L"ZipFlash archive tools", L"Root tooltip via surrogate = 'ZipFlash archive tools'", info.tooltip);
    Check(info.state == ECS_ENABLED, L"Root state via surrogate = ECS_ENABLED", std::to_wstring(info.state));
    const std::vector<std::wstring> titles = ChildTitles(info);
    Print(L"  Subcommands: [" + Join(titles) + L"]");
    Check(titles == std::vector<std::wstring>{L"Extract here with ZipFlash", L"Extract to folder\u2026", L"Open with ZipFlash", L"Compress with ZipFlash\u2026"},
          L"Surrogate returns the 4 archive subcommands");
    Print(L"  Icon: " + info.icon);

    if (!stubLog.empty() && !archive.empty() && info.children.size() == 4) {
        InvokeAndExpect(stubLog, info.children[0].command.Get(), items.Get(), L"Surrogate 'Extract here with ZipFlash'",
                        {L"--extract-here", archive});
        InvokeAndExpect(stubLog, info.children[3].command.Get(), items.Get(), L"Surrogate 'Compress with ZipFlash'",
                        {L"--compress", archive});
    }

    command.Reset();
    CoUninitialize();
    Print(L"\n== Summary: " + std::to_wstring(g_passed) + L" passed, " + std::to_wstring(g_failed) + L" failed ==");
    return g_failed == 0 ? 0 : 1;
}

}  // namespace

int wmain(int argc, wchar_t** argv) {
    std::wstring dllPath, stubExe, stubLog, samplesDir, workDir, archive;
    bool coCreate = false;
    for (int i = 1; i < argc; ++i) {
        const std::wstring arg = argv[i];
        auto next = [&]() -> std::wstring { return (i + 1 < argc) ? std::wstring(argv[++i]) : std::wstring(); };
        if (arg == L"--dll") dllPath = next();
        else if (arg == L"--stub-exe") stubExe = next();
        else if (arg == L"--stub-log") stubLog = next();
        else if (arg == L"--samples") samplesDir = next();
        else if (arg == L"--work") workDir = next();
        else if (arg == L"--archive") archive = next();
        else if (arg == L"--cocreate") coCreate = true;
    }

    if (coCreate) return RunCoCreate(archive, stubLog);
    if (dllPath.empty() || stubExe.empty() || stubLog.empty() || samplesDir.empty() || workDir.empty()) {
        Print(L"Usage: ShellExtHarness.exe --dll <dll> --stub-exe <exe> --stub-log <log> --samples <dir> --work <dir>");
        Print(L"       ShellExtHarness.exe --cocreate [--archive <path>] [--stub-log <log>]");
        return 2;
    }
    return RunSuite(dllPath, stubExe, stubLog, samplesDir, workDir);
}
