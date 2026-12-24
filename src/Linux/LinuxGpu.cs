using System.Runtime.InteropServices;
using SkiaSharp;

namespace VL.Skia.Renderer.CrossPlatform.Linux;

/// <summary>
/// The GPU context of an app on Linux: one OpenGL ES 3 context through EGL (SDL creates it, on X11, Wayland and KMS/DRM
/// alike), desktop OpenGL 3.3 core through EGL when a driver has no GLES, and Skia's GRContext on it. Shared by all
/// windows and off-screen renderers of one app (so images go between them without a copy), reference counted, used on
/// the mainloop's thread only. A hidden 1x1 window owns the context, so an off-screen renderer needs no visible one.
/// </summary>
internal sealed unsafe class LinuxGpu
{
    static readonly Dictionary<object, LinuxGpu> s_byApp = new();

    readonly object _key;
    readonly IntPtr _helperWindow;
    int _refCount;
    IntPtr _currentWindow;

    public IntPtr GLContext { get; }
    public GRContext GRContext { get; }

    /// <summary>The GL renderer string, e.g. "D3D12 (NVIDIA GeForce ...)" or "llvmpipe (LLVM ...)" (software).</summary>
    public string Renderer { get; }

    /// <summary>"OpenGL ES 3.2 Mesa ..." or "4.6 (Core Profile) ...".</summary>
    public string Version { get; }

    public bool IsGles { get; }

    /// <summary>"OpenGL ES" or "OpenGL".</summary>
    public string Api => IsGles ? "OpenGL ES" : "OpenGL";

    LinuxGpu(object key)
    {
        _key = key;
        LinuxApplication.EnsureStarted();
        IsGles = true;
        (_helperWindow, GLContext) = Create(gles: true);
        if (GLContext == IntPtr.Zero && Environment.GetEnvironmentVariable("VL_SKIA_GL") != "es")
        {
            var reason = Sdl.Error();
            (_helperWindow, GLContext) = Create(gles: false);
            IsGles = false;
            if (GLContext == IntPtr.Zero)
                throw new InvalidOperationException($"No OpenGL ES 3 ({reason}) and no OpenGL 3.3 context: {Sdl.Error()}");
        }
        else if (GLContext == IntPtr.Zero)
            throw new InvalidOperationException($"No OpenGL ES 3 context: {Sdl.Error()}");
        MakeCurrent(_helperWindow);
        Renderer = GetString(0x1F01);
        Version = GetString(0x1F02);
        using var glInterface = IsGles ? GRGlInterface.CreateGles(GetProcAddress) : GRGlInterface.CreateOpenGl(GetProcAddress);
        GRContext = GRContext.CreateGl(glInterface)
            ?? throw new InvalidOperationException($"Skia could not use the {Api} context ({Renderer}, {Version})");
        GRContext.SetResourceCacheLimit(512 * 1024 * 1024); // as VL.Skia
    }

    static (IntPtr Window, IntPtr Context) Create(bool gles)
    {
        // These attributes hold for every window made after: windows and context share one EGL config
        Sdl.SDL_GL_ResetAttributes();
        Sdl.SDL_GL_SetAttribute(Sdl.GL_CONTEXT_PROFILE_MASK, gles ? Sdl.GL_CONTEXT_PROFILE_ES : Sdl.GL_CONTEXT_PROFILE_CORE);
        Sdl.SDL_GL_SetAttribute(Sdl.GL_CONTEXT_MAJOR_VERSION, 3);
        Sdl.SDL_GL_SetAttribute(Sdl.GL_CONTEXT_MINOR_VERSION, gles ? 0 : 3);
        Sdl.SDL_GL_SetAttribute(Sdl.GL_RED_SIZE, 8);
        Sdl.SDL_GL_SetAttribute(Sdl.GL_GREEN_SIZE, 8);
        Sdl.SDL_GL_SetAttribute(Sdl.GL_BLUE_SIZE, 8);
        Sdl.SDL_GL_SetAttribute(Sdl.GL_ALPHA_SIZE, 0); // an opaque window, also under a compositor
        Sdl.SDL_GL_SetAttribute(Sdl.GL_STENCIL_SIZE, 8);
        Sdl.SDL_GL_SetAttribute(Sdl.GL_DEPTH_SIZE, 0);
        Sdl.SDL_GL_SetAttribute(Sdl.GL_DOUBLEBUFFER, 1);
        var title = stackalloc byte[1];
        var window = Sdl.SDL_CreateWindow(title, 1, 1, Sdl.WINDOW_OPENGL | Sdl.WINDOW_HIDDEN);
        if (window == IntPtr.Zero)
            return default;
        var context = Sdl.SDL_GL_CreateContext(window);
        if (context == IntPtr.Zero)
        {
            Sdl.SDL_DestroyWindow(window);
            return default;
        }
        return (window, context);
    }

    static IntPtr GetProcAddress(string name)
    {
        var bytes = Sdl.Utf8(name); // only while Skia builds its GL interface
        fixed (byte* p = bytes)
            return Sdl.SDL_GL_GetProcAddress(p);
    }

    static string GetString(uint name)
    {
        var getString = (delegate* unmanaged<uint, byte*>)GetProcAddress("glGetString");
        return getString == null ? "" : Marshal.PtrToStringUTF8((IntPtr)getString(name)) ?? "";
    }

    /// <summary>Makes the context current with this window's drawable (the hidden helper window for off-screen work).</summary>
    public void MakeCurrent(IntPtr window)
    {
        if (window == _currentWindow && Sdl.SDL_GL_GetCurrentContext() == GLContext)
            return;
        if (!Sdl.SDL_GL_MakeCurrent(window, GLContext))
            throw new InvalidOperationException($"SDL_GL_MakeCurrent failed: {Sdl.Error()}");
        _currentWindow = window;
    }

    /// <summary>Makes the context current for work without a window of its own (off-screen).</summary>
    public void MakeCurrent() => MakeCurrent(_currentWindow != IntPtr.Zero ? _currentWindow : _helperWindow);

    /// <summary>A window goes: the context must not stay current with its drawable.</summary>
    public void Forget(IntPtr window)
    {
        if (_currentWindow != window)
            return;
        _currentWindow = IntPtr.Zero; // never made current with a destroyed window, also when the call below fails
        MakeCurrent(_helperWindow);
    }

    /// <summary>The context of the given app, created on first use. Dispose the handle when done.</summary>
    public static Handle Acquire(object app)
    {
        if (!s_byApp.TryGetValue(app, out var gpu))
        {
            s_byApp[app] = gpu = new LinuxGpu(app);
            SharedContext.Share(app, () =>
            {
                if (!s_byApp.TryGetValue(app, out var g)) return null;
                g.MakeCurrent();
                return g.GRContext;
            });
        }
        gpu._refCount++;
        return new Handle(gpu);
    }

    void ReleaseRef()
    {
        if (--_refCount > 0)
            return;
        s_byApp.Remove(_key);
        MakeCurrent(_helperWindow);
        GRContext.Flush();
        GRContext.Submit(synchronous: true);
        GRContext.Dispose();
        Sdl.SDL_GL_MakeCurrent(_helperWindow, IntPtr.Zero);
        Sdl.SDL_GL_DestroyContext(GLContext);
        Sdl.SDL_DestroyWindow(_helperWindow);
        _currentWindow = IntPtr.Zero;
    }

    public sealed class Handle(LinuxGpu gpu) : IDisposable
    {
        LinuxGpu? _gpu = gpu;

        public LinuxGpu Gpu => _gpu ?? throw new ObjectDisposedException(nameof(LinuxGpu));

        public void Dispose()
        {
            _gpu?.ReleaseRef();
            _gpu = null;
        }
    }
}
