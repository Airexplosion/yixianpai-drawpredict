#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <wrl.h>
#include <memory>
#include <string>
#include <WebView2.h>

using Microsoft::WRL::Callback;
using Microsoft::WRL::ComPtr;
#define API extern "C" __declspec(dllexport)

struct View {
    ComPtr<ICoreWebView2Controller> controller;
    ComPtr<ICoreWebView2> browser;
    EventRegistrationToken token{};
    HRESULT status = E_PENDING;
    bool cancelled = false;
    void close() {
        cancelled = true;
        if (browser) browser->remove_WebMessageReceived(token);
        if (controller) controller->Close();
        browser.Reset();
        controller.Reset();
    }
};
using Handle = std::shared_ptr<View>;

static HRESULT configure(View& view, HWND parent, ICoreWebView2Controller* controller, const wchar_t* url) {
    view.controller = controller;
    ComPtr<ICoreWebView2Controller2> c2;
    if (SUCCEEDED(view.controller.As(&c2)))
        c2->put_DefaultBackgroundColor(COREWEBVIEW2_COLOR{255,14,18,22});
    HRESULT hr = controller->get_CoreWebView2(&view.browser);
    if (FAILED(hr) || !view.browser) return E_FAIL;
    ComPtr<ICoreWebView2Settings> settings;
    if (FAILED(view.browser->get_Settings(&settings))) return E_FAIL;
    settings->put_AreDevToolsEnabled(FALSE);
    settings->put_IsStatusBarEnabled(FALSE);
    settings->put_AreDefaultContextMenusEnabled(FALSE);
    settings->put_IsWebMessageEnabled(TRUE);
    hr = view.browser->add_WebMessageReceived(
        Callback<ICoreWebView2WebMessageReceivedEventHandler>(
        [parent](ICoreWebView2*, ICoreWebView2WebMessageReceivedEventArgs* args) -> HRESULT {
            LPWSTR text = nullptr;
            if (SUCCEEDED(args->TryGetWebMessageAsString(&text)) && text) {
                // Defer the modal drag loop until the COM callback has returned.
                if (!wcscmp(text,L"drag")) PostMessageW(parent,WM_APP+1,0,0);
                // The in-game close button hides the UI. WM_CLOSE stops the host.
                else if (!wcscmp(text,L"close")) PostMessageW(parent,WM_APP+7,0,0);
                else if (!wcscmp(text,L"left") || !wcscmp(text,L"right"))
                    PostMessageW(parent,WM_APP+2,!wcscmp(text,L"left"),0);
                else if (!wcscmp(text,L"pin:1") || !wcscmp(text,L"pin:0"))
                    PostMessageW(parent,WM_APP+3,text[4]==L'1',0);
                else if (!wcscmp(text,L"lock:1") || !wcscmp(text,L"lock:0"))
                    PostMessageW(parent,WM_APP+4,text[5]==L'1',0);
                else if (!wcscmp(text,L"ready"))
                    PostMessageW(parent,WM_APP+5,0,0);
            }
            CoTaskMemFree(text);
            return S_OK;
        }).Get(), &view.token);
    if (FAILED(hr)) return hr;
    // Keep the original page's two pywebview controls usable without changing the page.
    hr = view.browser->AddScriptToExecuteOnDocumentCreated(
        LR"(window.pywebview={api:{set_dock_side:s=>chrome.webview.postMessage(s),
          set_pinned:v=>chrome.webview.postMessage(v?'pin:1':'pin:0'),
          close_window:()=>chrome.webview.postMessage('close')}};)",nullptr);
    if (FAILED(hr)) return hr;
    RECT r{};
    GetClientRect(parent,&r);
    controller->put_Bounds(r);
    controller->put_IsVisible(IsWindowVisible(parent));
    return view.browser->Navigate(url);
}

API int wv_create(HWND parent, const wchar_t* url, const wchar_t* data, void** out) {
    if (!out || !parent || !url || !data) return -1;
    *out = nullptr;
    if (FAILED(CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED))) return -2;
    int error = -3;
    Handle v;
    try {
        v = std::make_shared<View>();
        HRESULT hr = CreateCoreWebView2EnvironmentWithOptions(nullptr,data,nullptr,
            Callback<ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler>(
            [v,parent,target=std::wstring(url)](HRESULT result, ICoreWebView2Environment* env) -> HRESULT {
                if (v->cancelled) return S_OK;
                if (FAILED(result) || !env) { v->status = E_FAIL; return S_OK; }
                HRESULT start = env->CreateCoreWebView2Controller(parent,
                    Callback<ICoreWebView2CreateCoreWebView2ControllerCompletedHandler>(
                    [v,parent,target](HRESULT status, ICoreWebView2Controller* controller) -> HRESULT {
                        if (!v->cancelled)
                            v->status = SUCCEEDED(status) && controller ? configure(*v,parent,controller,target.c_str()) : E_FAIL;
                        else if (controller) controller->Close();
                        return S_OK;
                    }).Get());
                if (FAILED(start)) v->status = start;
                return S_OK;
            }).Get());
        if (SUCCEEDED(hr)) {
            const ULONGLONG deadline = GetTickCount64()+20000;
            while (v->status == E_PENDING && GetTickCount64() < deadline) {
                MsgWaitForMultipleObjectsEx(0,nullptr,100,QS_ALLINPUT,MWMO_INPUTAVAILABLE);
                MSG msg{};
                while (PeekMessageW(&msg,nullptr,0,0,PM_REMOVE)) {
                    if (msg.message == WM_QUIT || (msg.hwnd == parent && msg.message == WM_CLOSE)) {
                        v->status = E_ABORT;
                        error = -4;
                        break;
                    }
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
            }
            if (SUCCEEDED(v->status)) {
                *out = new Handle(v);
                return 0;
            }
        }
    } catch (...) { error = -5; }
    if (v) v->close();
    v.reset();
    CoUninitialize();
    return error;
}

API void wv_resize(void* h, int width, int height) {
    if (h) (*static_cast<Handle*>(h))->controller->put_Bounds(RECT{0,0,width,height});
}
API void wv_set_visible(void* h, int visible) {
    if (h) (*static_cast<Handle*>(h))->controller->put_IsVisible(visible != 0);
}
API DWORD wv_browser_pid(void* h) {
    UINT32 pid = 0;
    if (h) (*static_cast<Handle*>(h))->browser->get_BrowserProcessId(&pid);
    return pid;
}
API void wv_drag(HWND parent) {
    ReleaseCapture();
    SendMessageW(parent,WM_NCLBUTTONDOWN,HTCAPTION,0);
}
API void wv_eval(void* h, const wchar_t* script) {
    if (h && script && (*static_cast<Handle*>(h))->browser)
        (*static_cast<Handle*>(h))->browser->ExecuteScript(script,nullptr);
}
API void wv_destroy(void* h) {
    if (!h) return;
    auto handle = static_cast<Handle*>(h);
    (*handle)->close();
    delete handle;
    CoUninitialize();
}
