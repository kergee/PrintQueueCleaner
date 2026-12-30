// 单独链接测试入口。只模拟系统检测结果和浏览器，显示实际的下载对话框。
#include <windows.h>

int Launch(LSTATUS status, DWORD release, bool (*openPage)(LPCWSTR));
static int requests, starts, clicks;
static bool browserAvailable, download, validUrl, sawFallback;

static bool CheckUrl(LPCWSTR url)
{
    validUrl = !wcscmp(url, L"https://dotnet.microsoft.com/zh-cn/download/dotnet-framework/net48");
    ++requests;
    return browserAvailable;
}

HRESULT RunWpf(bool&)
{
    ++starts;
    return E_FAIL;
}

// 只操作本测试线程的窗口，确认按钮可用，并核对浏览器不可用时的手动下载地址。
static BOOL CALLBACK CheckControl(HWND control, LPARAM)
{
    wchar_t text[512] = {};
    GetWindowTextW(control, text, ARRAYSIZE(text));
    if (!clicks && !wcscmp(text, download ? L"打开微软下载页" : L"退出")) {
        ++clicks;
        PostMessageW(control, BM_CLICK, 0, 0);
    }
    if (wcsstr(text, L"https://dotnet.microsoft.com/zh-cn/download/dotnet-framework/net48"))
        sawFallback = true;
    return TRUE;
}

static BOOL CALLBACK CheckDialog(HWND window, LPARAM)
{
    wchar_t caption[64] = {};
    GetWindowTextW(window, caption, ARRAYSIZE(caption));
    if (!wcscmp(caption, L"清理打印队列")) {
        EnumChildWindows(window, CheckControl, 0);
        if (sawFallback) PostMessageW(window, WM_CLOSE, 0, 0);
    }
    return TRUE;
}

static void CALLBACK CheckWindows(HWND, UINT, UINT_PTR, DWORD)
{
    EnumThreadWindows(GetCurrentThreadId(), CheckDialog, 0);
}

int wmain(int argc, wchar_t** argv)
{
    if (argc != 2) return 2;
    LPCWSTR scenario = argv[1];
    bool broken = !wcscmp(scenario, L"broken");
    bool old = !wcscmp(scenario, L"old");
    browserAvailable = wcscmp(scenario, L"failed") != 0;
    download = !browserAvailable || !wcscmp(scenario, L"open");
    HRESULT hr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    UINT_PTR timer = SetTimer(nullptr, 0, 80, CheckWindows);
    if (!timer) return 3;
    int result = Launch(broken || old ? ERROR_SUCCESS : ERROR_FILE_NOT_FOUND,
                        broken ? 528040 : old ? 378388 : 0, CheckUrl);
    KillTimer(nullptr, timer);
    if (SUCCEEDED(hr)) CoUninitialize();
    return result == 1 && starts == int(broken) && clicks == 1 && requests == int(download)
        && validUrl == download && sawFallback == !browserAvailable ? 0 : 1;
}
