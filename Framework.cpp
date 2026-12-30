#define UNICODE
#include <windows.h>
#include <metahost.h>
#include <wrl/client.h>
#import "mscorlib.tlb" raw_interfaces_only rename("ReportEvent", "ReportEvent_")

using Microsoft::WRL::ComPtr;

// 将编译好的 WPF 主程序作为资源随单个 EXE 分发，不创建临时程序或启动子进程。
static HRESULT RunEmbeddedApp(mscorlib::_AppDomain* domain)
{
    HRSRC resource = FindResourceW(nullptr, L"APPLICATION", RT_RCDATA);
    if (!resource) return HRESULT_FROM_WIN32(GetLastError());
    DWORD length = SizeofResource(nullptr, resource);
    const void* bytes = LockResource(LoadResource(nullptr, resource));
    if (!length || !bytes) return E_FAIL;

    SAFEARRAY* image = SafeArrayCreateVector(VT_UI1, 0, length);
    if (!image) return E_OUTOFMEMORY;
    memcpy(image->pvData, bytes, length);
    ComPtr<mscorlib::_Assembly> app;
    HRESULT hr = domain->Load_3(image, &app);
    SafeArrayDestroy(image);
    if (FAILED(hr)) return hr;

    ComPtr<mscorlib::_MethodInfo> main;
    hr = app->get_EntryPoint(&main);
    if (FAILED(hr) || !main) return FAILED(hr) ? hr : E_FAIL;
    VARIANT result = {};
    hr = main->Invoke_3(VARIANT{}, nullptr, &result);
    VariantClear(&result);
    return hr;
}

HRESULT RunWpf(bool& runtimeReady)
{
    // 延迟加载系统目录中的 CLR 入口，不能让 Windows 在启动检查前就要求 mscoree.dll。
    HMODULE shim = LoadLibraryExW(L"mscoree.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!shim) return HRESULT_FROM_WIN32(GetLastError());
    auto create = reinterpret_cast<decltype(&CLRCreateInstance)>(GetProcAddress(shim, "CLRCreateInstance"));
    if (!create) return HRESULT_FROM_WIN32(GetLastError());
    ComPtr<ICLRMetaHost> meta;
    ComPtr<ICLRRuntimeInfo> info;
    ComPtr<ICorRuntimeHost> host;
    ComPtr<IUnknown> unknown;
    ComPtr<mscorlib::_AppDomain> domain;
    HRESULT hr = create(CLSID_CLRMetaHost, IID_PPV_ARGS(&meta));
    if (FAILED(hr)) return hr;
    hr = meta->GetRuntime(L"v4.0.30319", IID_PPV_ARGS(&info));
    if (FAILED(hr)) return hr;
    hr = info->GetInterface(CLSID_CorRuntimeHost, IID_PPV_ARGS(&host));
    if (FAILED(hr)) return hr;
    hr = host->Start();
    if (FAILED(hr)) return hr;
    hr = host->GetDefaultDomain(&unknown);
    if (FAILED(hr)) return hr;
    hr = unknown.As(&domain);
    if (FAILED(hr)) return hr;
    runtimeReady = true;
    return RunEmbeddedApp(domain.Get());
}
