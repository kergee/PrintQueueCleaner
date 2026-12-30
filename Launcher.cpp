// 入口只依赖 Windows。缺少 .NET Framework 时，WPF 的 Main 还不能执行。
#define UNICODE
#define _UNICODE
#include <windows.h>
#include <commctrl.h>
#include <shellapi.h>
#include <strsafe.h>

#pragma comment(linker, "/manifestdependency:\"type='win32' name='Microsoft.Windows.Common-Controls' version='6.0.0.0' processorArchitecture='*' publicKeyToken='6595b64144ccf1df' language='*'\"")

constexpr wchar_t title[] = L"清理打印队列";
constexpr wchar_t downloadPage[] = L"https://dotnet.microsoft.com/zh-cn/download/dotnet-framework/net48";
HRESULT RunWpf(bool& runtimeReady);

// Task.Run 等 API 从 4.5 开始可用。推荐下载 4.8，同时保留旧版能运行的环境。
constexpr bool NeedsDownload(LSTATUS status, DWORD release)
{
    return status == ERROR_FILE_NOT_FOUND || status == ERROR_PATH_NOT_FOUND ||
           (status == ERROR_SUCCESS && release < 378389);
}

static_assert(NeedsDownload(ERROR_FILE_NOT_FOUND, 0), "Missing Release");
static_assert(NeedsDownload(ERROR_SUCCESS, 378388), "Below 4.5");
static_assert(!NeedsDownload(ERROR_SUCCESS, 378389), "4.5");
static_assert(!NeedsDownload(ERROR_SUCCESS, 528040), "4.8");
static_assert(!NeedsDownload(ERROR_SUCCESS, 533320), "4.8.1");
static_assert(!NeedsDownload(ERROR_ACCESS_DENIED, 0), "Try the runtime when detection is inconclusive");

static bool OpenPage(LPCWSTR url)
{
    SHELLEXECUTEINFOW open = { sizeof(open) };
    open.fMask = SEE_MASK_FLAG_NO_UI | SEE_MASK_NOASYNC;
    open.lpVerb = L"open";
    open.lpFile = url;
    open.nShow = SW_SHOWNORMAL;
    return ShellExecuteExW(&open) != FALSE;
}

using Browser = bool (*)(LPCWSTR);

static void ShowDownload(LPCWSTR reason, Browser openPage)
{
    constexpr wchar_t steps[] =
        L"请在微软官网选择“下载 .NET Framework 4.8 运行时”。\n"
        L"安装完成后，重新打开“清理打印队列”。";
    const TASKDIALOG_BUTTON buttons[] = { { IDOK, L"打开微软下载页" }, { IDCANCEL, L"退出" } };
    TASKDIALOGCONFIG dialog = {};
    dialog.cbSize = sizeof(dialog);
    dialog.dwFlags = TDF_ALLOW_DIALOG_CANCELLATION | TDF_SIZE_TO_CONTENT;
    dialog.pszWindowTitle = title;
    dialog.pszMainIcon = TD_INFORMATION_ICON;
    dialog.pszMainInstruction = reason;
    dialog.pszContent = steps;
    dialog.cButtons = ARRAYSIZE(buttons);
    dialog.pButtons = buttons;
    int choice = IDCANCEL;
    if (FAILED(TaskDialogIndirect(&dialog, &choice, nullptr, nullptr))) {
        wchar_t message[256];
        StringCchPrintfW(message, ARRAYSIZE(message), L"%s\n\n%s\n\n现在打开微软下载页吗？", reason, steps);
        if (MessageBoxW(nullptr, message, title, MB_YESNO | MB_ICONINFORMATION) != IDYES) return;
    } else if (choice != IDOK) return;

    if (!openPage(downloadPage)) {
        wchar_t message[256];
        StringCchPrintfW(message, ARRAYSIZE(message),
            L"无法打开浏览器，请手动访问微软下载页。\n\n%s\n\n按 Ctrl+C 可复制此提示。", downloadPage);
        MessageBoxW(nullptr, message, title, MB_ICONWARNING);
    }
}

int Launch(LSTATUS status, DWORD release, Browser openPage)
{
    if (NeedsDownload(status, release)) {
        ShowDownload(L"未检测到可用的 .NET Framework", openPage);
        return 1;
    }

    // 注册表访问受限时仍尝试运行，避免误报为未安装。
    bool runtimeReady = false;
    HRESULT hr = RunWpf(runtimeReady);
    if (SUCCEEDED(hr)) return 0;
    if (!runtimeReady) {
        ShowDownload(L"无法启动 .NET Framework，请安装或修复运行时", openPage);
        return 1;
    }
    wchar_t message[256];
    StringCchPrintfW(message, ARRAYSIZE(message),
        L"无法打开清理窗口（错误代码 0x%08X）。\n请检查程序文件和 Windows 桌面组件。", (unsigned)hr);
    MessageBoxW(nullptr, message, title, MB_ICONERROR);
    return 2;
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    HRESULT hr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    DWORD release = 0, size = sizeof(release);
    LSTATUS status = RegGetValueW(HKEY_LOCAL_MACHINE,
        L"SOFTWARE\\Microsoft\\NET Framework Setup\\NDP\\v4\\Full", L"Release",
        RRF_RT_REG_DWORD, nullptr, &release, &size);
    int result = Launch(status, release, OpenPage);
    if (SUCCEEDED(hr)) CoUninitialize();
    return result;
}
