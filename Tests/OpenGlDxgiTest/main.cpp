#define WIN32_LEAN_AND_MEAN
#include <Windows.h>
#include <GL/gl.h>
#include <d3d11.h>
#include <dxgi.h>
#include <wrl/client.h>
#include <cstdio>
#include <cstdint>
#include <cstdlib>
#include <cstring>

using Microsoft::WRL::ComPtr;
static constexpr GLenum DrawFramebuffer = 0x8D40, ColorAttachment = 0x8CE0, FramebufferComplete = 0x8CD5;
static constexpr GLenum Renderbuffer = 0x8D41;
static constexpr GLenum WriteDiscard = 0x0002; // WGL_ACCESS_WRITE_DISCARD_NV
using OpenDevice = HANDLE(WINAPI*)(void*);
using CloseDevice = BOOL(WINAPI*)(HANDLE);
using RegisterObject = HANDLE(WINAPI*)(HANDLE, void*, GLuint, GLenum, GLenum);
using UnregisterObject = BOOL(WINAPI*)(HANDLE, HANDLE);
using LockObjects = BOOL(WINAPI*)(HANDLE, GLint, HANDLE*);
using GlGen = void(APIENTRY*)(GLsizei, GLuint*);
using GlDelete = void(APIENTRY*)(GLsizei, const GLuint*);
using GlBind = void(APIENTRY*)(GLenum, GLuint);
using GlAttach = void(APIENTRY*)(GLenum, GLenum, GLenum, GLuint);
using GlStatus = GLenum(APIENTRY*)(GLenum);

template<class T>
T Address(const char* function)
{
    PROC ptr = wglGetProcAddress(function);
    const auto value = reinterpret_cast<std::intptr_t>(ptr);
    return value == 0 || value == 1 || value == 2 || value == 3 || value == -1 ? nullptr : reinterpret_cast<T>(ptr);
}

struct Renderer
{
    HWND window = nullptr;
    HDC dc = nullptr;
    HGLRC gl = nullptr;
    ComPtr<ID3D11Device> d3d;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGISwapChain> swap;
    ComPtr<ID3D11Texture2D> texture, back;
    HANDLE interop = nullptr, object = nullptr;
    GLuint frame = 0, renderbuffer = 0;

    ~Renderer()
    {
        Leave();
        if (interop && object)
            Address<UnregisterObject>("wglDXUnregisterObjectNV")(interop, object);
        if (interop)
            Address<CloseDevice>("wglDXCloseDeviceNV")(interop);
        if (frame)
            Address<GlDelete>("glDeleteFramebuffers")(1, &frame);
        if (renderbuffer)
            Address<GlDelete>("glDeleteRenderbuffers")(1, &renderbuffer);
        swap.Reset();
        if (gl)
        {
            wglMakeCurrent(nullptr, nullptr);
            wglDeleteContext(gl);
        }
        if (dc)
            ReleaseDC(window, dc);
        if (window)
            DestroyWindow(window);
    }

    bool StartGl()
    {
        dc = GetDC(window);
        PIXELFORMATDESCRIPTOR descriptor = {};
        descriptor.nSize = sizeof(descriptor);
        descriptor.nVersion = 1;
        descriptor.dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER;
        descriptor.iPixelType = PFD_TYPE_RGBA;
        descriptor.cColorBits = 32;
        int format = dc ? ChoosePixelFormat(dc, &descriptor) : 0;
        if (!format || !SetPixelFormat(dc, format, &descriptor))
            return false;
        gl = wglCreateContext(dc);
        if (!gl || !wglMakeCurrent(dc, gl))
            return false;
        const auto* renderer = reinterpret_cast<const char*>(glGetString(GL_RENDERER));
        if (!renderer)
            return false;
        std::printf("OpenGL renderer: %s\n", renderer);
        return true;
    }

    bool StartDxgi(UINT width, UINT height)
    {
        DXGI_SWAP_CHAIN_DESC info = {};
        info.BufferDesc.Width = width;
        info.BufferDesc.Height = height;
        info.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        info.SampleDesc.Count = 1;
        info.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        info.BufferCount = 2;
        info.OutputWindow = window;
        info.Windowed = TRUE;
        info.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
        HRESULT status = D3D11CreateDeviceAndSwapChain(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0,
            nullptr, 0, D3D11_SDK_VERSION, &info, &swap, &d3d, nullptr, &context);
        if (FAILED(status))
        {
            std::fprintf(stderr, "D3D11CreateDeviceAndSwapChain: 0x%08lx\n", status);
            return false;
        }
        D3D11_TEXTURE2D_DESC shared = {};
        shared.Width = width;
        shared.Height = height;
        shared.MipLevels = shared.ArraySize = 1;
        shared.Format = info.BufferDesc.Format;
        shared.SampleDesc.Count = 1;
        shared.Usage = D3D11_USAGE_DEFAULT;
        shared.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        return SUCCEEDED(d3d->CreateTexture2D(&shared, nullptr, &texture));
    }

    bool StartInterop()
    {
        auto openDevice = Address<OpenDevice>("wglDXOpenDeviceNV");
        auto registerObject = Address<RegisterObject>("wglDXRegisterObjectNV");
        auto genFrames = Address<GlGen>("glGenFramebuffers");
        auto genRenderbuffers = Address<GlGen>("glGenRenderbuffers");
        if (!openDevice || !registerObject || !genFrames || !genRenderbuffers ||
            !Address<CloseDevice>("wglDXCloseDeviceNV") || !Address<UnregisterObject>("wglDXUnregisterObjectNV") ||
            !Address<GlDelete>("glDeleteFramebuffers") || !Address<GlDelete>("glDeleteRenderbuffers") ||
            !Address<GlBind>("glBindFramebuffer") || !Address<GlAttach>("glFramebufferRenderbuffer") ||
            !Address<GlStatus>("glCheckFramebufferStatus") || !Address<LockObjects>("wglDXLockObjectsNV") ||
            !Address<LockObjects>("wglDXUnlockObjectsNV"))
            return false;
        interop = openDevice(d3d.Get());
        if (!interop)
            return false;
        genFrames(1, &frame);
        genRenderbuffers(1, &renderbuffer);
        object = registerObject(interop, texture.Get(), renderbuffer, Renderbuffer, WriteDiscard);
        if (!object)
            return false;
        std::puts("WGL interop registered the D3D11 texture");
        return true;
    }

    bool Enter()
    {
        if (back)
            return true;
        HRESULT status = swap->SetFullscreenState(TRUE, nullptr);
        if (status != S_OK)
            return false;
        status = swap->GetBuffer(0, IID_PPV_ARGS(&back));
        if (FAILED(status))
        {
            std::fprintf(stderr, "GetBuffer failed: 0x%08lx\n", status);
            Leave();
            return false;
        }
        BOOL fullscreen = FALSE;
        if (FAILED(swap->GetFullscreenState(&fullscreen, nullptr)) || !fullscreen)
        {
            Leave();
            return false;
        }
        std::puts("DXGI reports fullscreen ownership");
        std::fflush(stdout);
        return true;
    }

    bool Leave()
    {
        back.Reset();
        if (!swap)
            return true;
        BOOL fullscreen = FALSE;
        HRESULT status = swap->GetFullscreenState(&fullscreen, nullptr);
        if (SUCCEEDED(status) && fullscreen)
            status = swap->SetFullscreenState(FALSE, nullptr);
        if (FAILED(status))
            std::fprintf(stderr, "Could not release DXGI fullscreen: 0x%08lx\n", status);
        return SUCCEEDED(status);
    }

    bool Render(UINT width, UINT height, unsigned index)
    {
        auto lock = Address<LockObjects>("wglDXLockObjectsNV");
        auto unlock = Address<LockObjects>("wglDXUnlockObjectsNV");
        if (!lock(interop, 1, &object))
            return false;
        Address<GlBind>("glBindFramebuffer")(DrawFramebuffer, frame);
        Address<GlAttach>("glFramebufferRenderbuffer")(DrawFramebuffer, ColorAttachment, Renderbuffer, renderbuffer);
        const bool valid = Address<GlStatus>("glCheckFramebufferStatus")(DrawFramebuffer) == FramebufferComplete;
        if (valid)
        {
            glViewport(0, 0, width, height);
            glClearColor(0.06f, 0.1f + (index % 140) / 425.0f, 0.37f, 1.0f);
            glClear(GL_COLOR_BUFFER_BIT);
        }
        Address<GlBind>("glBindFramebuffer")(DrawFramebuffer, 0);
        if (!unlock(interop, 1, &object) || !valid)
            return false;
        context->CopyResource(back.Get(), texture.Get());
        HRESULT status = swap->Present(1, 0);
        if (status != S_OK)
            std::fprintf(stderr, "DXGI Present returned 0x%08lx\n", status);
        return status == S_OK;
    }
};

LRESULT CALLBACK WindowProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam)
{
    if (message == WM_CLOSE || (message == WM_KEYDOWN && wParam == VK_ESCAPE))
    {
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hwnd, message, wParam, lParam);
}

int main(int argc, char** argv)
{
    unsigned long durationMs = 100000;
    if (argc != 1)
    {
        char* end = nullptr;
        if (argc == 3 && std::strcmp(argv[1], "--duration-ms") == 0)
            durationMs = std::strtoul(argv[2], &end, 10);
        if (!end || *end || argv[2][0] < '0' || argv[2][0] > '9' ||
            durationMs == 0 || durationMs > 300000)
        {
            std::fprintf(stderr, "Usage: OpenGlDxgiTest [--duration-ms 1..300000]\n");
            return 2;
        }
    }

    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    MONITORINFO monitor = {};
    monitor.cbSize = sizeof(monitor);
    if (!GetMonitorInfoW(MonitorFromPoint({0, 0}, MONITOR_DEFAULTTOPRIMARY), &monitor))
        return 2;
    const auto bounds = monitor.rcMonitor;
    const UINT width = bounds.right - bounds.left, height = bounds.bottom - bounds.top;
    auto module = GetModuleHandleW(nullptr);
    WNDCLASSW cls = {};
    cls.style = CS_OWNDC;
    cls.hInstance = module;
    cls.lpfnWndProc = WindowProc;
    cls.lpszClassName = L"TrayTemps.OpenGL.Dxgi.Test";
    if (!RegisterClassW(&cls))
        return 2;
    Renderer draw;
    draw.window = CreateWindowW(cls.lpszClassName, L"TrayTemps OpenGL DXGI controlled target",
        WS_POPUP | WS_CLIPSIBLINGS | WS_CLIPCHILDREN, bounds.left,bounds.top,width,height,
        nullptr,nullptr,module,nullptr);
    if (!draw.window || !draw.StartGl() || !draw.StartDxgi(width,height) || !draw.StartInterop())
    {
        std::fprintf(stderr, "OpenGL/DXGI initialization failed (Win32 %lu)\n", GetLastError());
        return 3;
    }
    ShowWindow(draw.window, SW_SHOW);
    const auto end = GetTickCount64() + durationMs;
    unsigned frames = 0;
    while (GetTickCount64() < end)
    {
        MSG message;
        while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE))
        {
            if (message.message == WM_QUIT)
                return draw.Leave() && frames ? 0 : 4;
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
        if (GetForegroundWindow() != draw.window)
        {
            if (!draw.Leave())
                return 6;
            Sleep(25);
            continue;
        }
        if (!draw.Enter())
        {
            Sleep(50);
            continue;
        }
        if (!draw.Render(width, height, frames))
        {
            std::fprintf(stderr, "OpenGL/DXGI frame failed (Win32 %lu)\n", GetLastError());
            return 5;
        }
        if (++frames == 1)
        {
            std::puts("OpenGL drawing and DXGI presentation succeeded");
            std::fflush(stdout);
        }
        Sleep(1);
    }
    return draw.Leave() && frames ? 0 : 4;
}
