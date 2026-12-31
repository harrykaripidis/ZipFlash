// ZipFlashStub.exe - test double for ZipFlash.exe used by the shell extension test harness.
// It records each launch (raw command line + parsed argv) as UTF-8 lines in
// stub-invocations.log next to the executable, then exits immediately.
#include <windows.h>
#include <shellapi.h>

#include <cstdio>
#include <string>

namespace {

std::string ToUtf8(const std::wstring& text) {
    if (text.empty()) return {};
    const int size = WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), nullptr, 0, nullptr, nullptr);
    std::string result(static_cast<size_t>(size), '\0');
    WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), result.data(), size, nullptr, nullptr);
    return result;
}

}  // namespace

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    wchar_t modulePath[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, modulePath, MAX_PATH);
    std::wstring logPath(modulePath);
    const size_t slash = logPath.find_last_of(L"\\/");
    logPath = (slash == std::wstring::npos ? std::wstring() : logPath.substr(0, slash + 1)) + L"stub-invocations.log";

    std::wstring output;
    output += L"BEGIN\n";
    output += L"CMDLINE\t";
    output += GetCommandLineW();
    output += L"\n";

    int argc = 0;
    wchar_t** argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (argv != nullptr) {
        // argv[0] is the executable itself (it is part of CMDLINE already); log only the arguments.
        for (int i = 1; i < argc; ++i) {
            output += L"ARG\t";
            output += argv[i];
            output += L"\n";
        }
        LocalFree(argv);
    }
    output += L"END\n";

    const std::string utf8 = ToUtf8(output);
    FILE* file = nullptr;
    if (_wfopen_s(&file, logPath.c_str(), L"ab") == 0 && file != nullptr) {
        fwrite(utf8.data(), 1, utf8.size(), file);
        fclose(file);
    }
    return 0;
}
