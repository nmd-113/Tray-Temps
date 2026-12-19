#define WIN32_LEAN_AND_MEAN
#include <Windows.h>
#include <GL/gl.h>
#include <cerrno>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace
{
    struct DisplayMode
    {
        MONITORINFOEXW monitor = {};
        DEVMODEW mode = {};
        bool active = false;

        bool ReadPrimary()
        {
            monitor.cbSize = sizeof(monitor);
            mode.dmSize = sizeof(mode);
            return GetMonitorInfoW(MonitorFromPoint({ 0, 0 }, MONITOR_DEFAULTTOPRIMARY), &monitor) &&
                EnumDisplaySettingsW(monitor.szDevice, ENUM_CURRENT_SETTINGS, &mode);
        }

        bool Apply()
        {
            DEVMODEW fullscreenMode = mode;
            fullscreenMode.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_BITSPERPEL | DM_DISPLAYFREQUENCY;
            LONG result = ChangeDisplaySettingsExW(monitor.szDevice, &fullscreenMode, nullptr, CDS_FULLSCREEN, nullptr);
            active = result == DISP_CHANGE_SUCCESSFUL;
            std::printf("PRESENTATION api=OpenGL mode=exclusive state=%s result=%ld\n",
                active ? "mode-set" : "mode-failed", result);
            std::fflush(stdout);
            return active;
        }

        bool Restore()
        {
            if (!active)
                return true;
            LONG result = ChangeDisplaySettingsExW(monitor.szDevice, &mode, nullptr, 0, nullptr);
            if (result != DISP_CHANGE_SUCCESSFUL)
            {
                std::fprintf(stderr, "OpenGL display mode restore failed: %ld\n", result);
                return false;
            }
            active = false;
            return true;
        }

        ~DisplayMode() { Restore(); }
    };

    struct OpenGlWindow
    {
        HWND handle = nullptr;
        HDC dc = nullptr;
        HGLRC context = nullptr;

        ~OpenGlWindow()
        {
            if (context)
            {
                wglMakeCurrent(nullptr, nullptr);
                wglDeleteContext(context);
            }
            if (dc)
                ReleaseDC(handle, dc);
            if (handle)
                DestroyWindow(handle);
        }

        bool Open()
        {
            dc = GetDC(handle);
            PIXELFORMATDESCRIPTOR descriptor = {};
            descriptor.nSize = sizeof(descriptor);
            descriptor.nVersion = 1;
            descriptor.dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER;
            descriptor.iPixelType = PFD_TYPE_RGBA;
            descriptor.cColorBits = 32;
            int format = dc ? ChoosePixelFormat(dc, &descriptor) : 0;
            if (!format || !SetPixelFormat(dc, format, &descriptor))
                return false;
            context = wglCreateContext(dc);
            return context && wglMakeCurrent(dc, context);
        }
    };

    LRESULT CALLBACK WindowProc(HWND window, UINT message, WPARAM wParam, LPARAM lParam)
    {
        if (message == WM_CLOSE || (message == WM_KEYDOWN && wParam == VK_ESCAPE))
        {
            PostQuitMessage(0);
            return 0;
        }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    bool PumpMessages()
    {
        MSG message;
        while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE))
        {
            if (message.message == WM_QUIT)
                return false;
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
        return true;
    }
}

int main(int argc, char** argv)
{
    bool exclusive = false, borderless = false;
    unsigned long duration = 16000;
    for (int i = 1; i < argc; ++i)
    {
        if (std::strcmp(argv[i], "--exclusive") == 0)
            exclusive = true;
        else if (std::strcmp(argv[i], "--borderless") == 0)
            borderless = true;
        else if (std::strcmp(argv[i], "--duration-ms") == 0 && i + 1 < argc)
        {
            char* end = nullptr;
            errno = 0;
            duration = std::strtoul(argv[++i], &end, 10);
            if (errno || end == argv[i] || *end || duration == 0 || duration > 300000)
                return 2;
        }
        else
            return 2;
    }
    if (exclusive && borderless)
        return 2;

    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    DisplayMode display;
    if (!display.ReadPrimary())
        return 3;
    OpenGlWindow window;
    HINSTANCE application = GetModuleHandleW(nullptr);
    WNDCLASSW wc = {};
    wc.style = CS_OWNDC;
    wc.hInstance = application;
    wc.lpszClassName = L"TrayTemps.OpenGl.Test";
    wc.lpfnWndProc = WindowProc;
    if (!RegisterClassW(&wc))
        return 3;
    bool fullscreen = exclusive || borderless;
    RECT bounds = fullscreen ? display.monitor.rcMonitor : RECT{ 100, 100, 900, 700 };
    window.handle = CreateWindowW(wc.lpszClassName, L"TrayTemps OpenGL controlled target",
        fullscreen ? WS_POPUP : WS_OVERLAPPEDWINDOW, bounds.left, bounds.top, bounds.right - bounds.left,
        bounds.bottom - bounds.top, nullptr, nullptr, application, nullptr);
    if (!window.handle || !window.Open())
        return 3;
    ShowWindow(window.handle, SW_SHOW);
    const auto* renderer = reinterpret_cast<const char*>(glGetString(GL_RENDERER));
    std::printf("RENDERER api=OpenGL pid=%lu name=%s\n", GetCurrentProcessId(), renderer ? renderer : "unknown");
    std::fflush(stdout);

    ULONGLONG start = GetTickCount64();
    unsigned frame = 0;
    bool presented = false;
    bool reportedFullscreenFrame = false;
    while (GetTickCount64() - start < duration && PumpMessages())
    {
        bool foreground = GetForegroundWindow() == window.handle;
        if (exclusive && foreground && !display.active && !display.Apply())
            return 4;
        if (!foreground)
        {
            if (!display.Restore())
                return 6;
            reportedFullscreenFrame = false;
            Sleep(20);
            continue;
        }
        RECT client;
        GetClientRect(window.handle, &client);
        glViewport(0, 0, client.right, client.bottom);
        glClearColor(0.05f, 0.18f + (frame++ % 120) / 400.0f, 0.3f, 1.0f);
        glClear(GL_COLOR_BUFFER_BIT);
        if (!SwapBuffers(window.dc))
            return 5;
        presented = true;
        if (exclusive && display.active && !reportedFullscreenFrame)
        {
            std::puts("PRESENTATION api=OpenGL mode=exclusive state=swapped");
            std::fflush(stdout);
            reportedFullscreenFrame = true;
        }
        Sleep(1);
    }
    if (!display.Restore())
        return 6;
    return presented ? 0 : 5;
}
