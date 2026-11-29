using System.Runtime.InteropServices;
using SkiaSharp;
using VL.Core;
using VL.Skia.Renderer.CrossPlatform.Offscreen;
using VL.Skia.Egl;
using VL.Skia.Renderer.CrossPlatform.Gl;
using static VL.Skia.Renderer.CrossPlatform.Gl.Gles;

namespace VL.Skia.Renderer.CrossPlatform.Windows;

/// <summary>
/// The GPU target on Windows: the GL ring (<see cref="GlTarget"/>, BGRA) on VL.Skia's own render context (ANGLE on
/// Direct3D 11, the GRContext the app's VL.Skia renderers, Renderer (OffScreen) and the Windows Renderer
/// (Cross-Platform) share): drawing Result in any renderer of the app copies nothing, and VL.Skia's nodes take it as one
/// of their own. A frame allocates nothing (VL.Skia's Renderer (OffScreen) makes a snapshot image per frame).
/// <para>Every call that touches the GPU runs between <see cref="MakeCurrent"/> and the end of its scope.</para>
/// </summary>
internal sealed unsafe class AngleTarget : GlTarget
{
    readonly Func<RenderContext> _getContext;
    readonly IDisposable? _lostSubscription;
    readonly D3D11Readback? _d3d = OperatingSystem.IsWindowsVersionAtLeast(6, 1) ? new D3D11Readback() : null;
    RenderContext? _context;
    // VL_SKIA_READBACK_GL=1: the GL readback (main thread) instead, for comparison
    bool _d3dFailed = Environment.GetEnvironmentVariable("VL_SKIA_READBACK_GL") == "1";

    /// <summary>Why the readback off the main thread is off (the GL readback on the main thread is used), or null.</summary>
    public string? ReadbackFailure { get; private set; }

    /// <param name="getContext">The render context to draw with, asked for each frame (a new one after a device loss).</param>
    /// <param name="deviceLost">Fires before the render context goes (VL.Skia's RenderContextProvider.OnDeviceLost).</param>
    public AngleTarget(Func<RenderContext> getContext, IObservable<System.Reactive.Unit>? deviceLost)
        : base(BGRA8_EXT, BGRA_EXT, SKColorType.Bgra8888)
    {
        _getContext = getContext;
        using (MakeCurrent())
        {
            var renderer = glGetString(RENDERER);
            Description = renderer != null ? Marshal.PtrToStringAnsi((IntPtr)renderer)! : "ANGLE";
        }
        _lostSubscription = deviceLost?.Subscribe(_ => Lost());
    }

    /// <summary>On VL.Skia's render context of the app (on this thread), as VL.Skia's own renderers.</summary>
    public static AngleTarget ForApp(AppHost app)
    {
        var provider = app.GetRenderContextProvider();
        return new AngleTarget(provider.GetRenderContext, provider.OnDeviceLost);
    }

    public override GRContext? Context => _context?.SkiaContext;

    /// <summary>VL.Skia's colour space switch: linear sRGB when its render context is set to it, else sRGB.</summary>
    public override SKColorSpace ColorSpace => _context?.UseLinearColorspace == true ? SKColorSpace.CreateSrgbLinear() : SKColorSpace.CreateSrgb();

    public override int MaxReads => _d3d != null && !_d3dFailed && OperatingSystem.IsWindowsVersionAtLeast(6, 1) ? _d3d.MaxReads : base.MaxReads;

    /// <summary>
    /// Readback off the main thread (<see cref="D3D11Readback"/>): the main thread only blits the frame into a transfer
    /// texture. When that cannot work (no D3D11 device, no EGLImage), the GL readback of <see cref="GlTarget"/> for
    /// the rest of this target's life. Render context current.
    /// </summary>
    public override bool BeginRead(IntPtr destination, int rowBytes, SKColorType colorType, out long token)
    {
        if (_d3d == null || _d3dFailed || !OperatingSystem.IsWindowsVersionAtLeast(6, 1))
            return base.BeginRead(destination, rowBytes, colorType, out token);
        token = 0;
        if (!CanRead(destination, rowBytes, colorType) || _context == null)
            return false;
        try
        {
            return _d3d.BeginRead(_context, CurrentFramebuffer, Size.X, Size.Y, destination, rowBytes, colorType, out token);
        }
        catch (Exception e)
        {
            _d3dFailed = true;
            ReadbackFailure = e.Message;
            return base.BeginRead(destination, rowBytes, colorType, out token);
        }
    }

    public override OffscreenReadStatus PollRead(long token)
    {
        if (_d3d != null && OperatingSystem.IsWindowsVersionAtLeast(6, 1) && _d3d.Owns(token))
            return _d3d.Poll(token);
        if (_context == null || _context.IsDisposed || _context.IsLost)
            return base.PollRead(token);
        using (MakeCurrent())
            return base.PollRead(token); // the GL readback maps its buffer on the context
    }

    protected override void CancelReads()
    {
        base.CancelReads();
        if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
            _d3d?.Cancel();
    }

    /// <summary>"ANGLE (NVIDIA, NVIDIA GeForce ... Direct3D11 ...)": the GL renderer string.</summary>
    public override string Description { get; }

    /// <summary>
    /// Makes the render context current for drawing (with its own Direct3D 11 device context state, as VL.Skia's
    /// Renderer (OffScreen) does) until the scope ends; the context that was current before comes back then.
    /// </summary>
    public EglContext.Scope MakeCurrent()
    {
        var context = _getContext();
        if (!ReferenceEquals(context, _context))
        {
            if (_context != null)
                Lost(); // a new context without OnDeviceLost: the old ring is gone with the old context
            _context = context;
        }
        return context.MakeCurrent(forRendering: true);
    }

    /// <summary>
    /// The ring's context goes. Still alive (a new context without a device loss): the ring is released on it.
    /// Lost: the GL names die with the context, only Skia's wrappers are released (as VL.Skia's Renderer (OffScreen) does).
    /// </summary>
    void Lost()
    {
        var old = _context;
        if (old != null && !old.IsDisposed && !old.IsLost)
        {
            try
            {
                using (old.MakeCurrent(forRendering: false))
                {
                    ReleaseNow();
                    if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
                        _d3d?.ReleaseIdle(glAlive: true);
                }
                return;
            }
            catch (Exception)
            {
                // lost meanwhile: forget the GL names below
            }
        }
        Forget();
        if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
            _d3d?.ReleaseIdle(glAlive: false);
    }

    public override void Dispose()
    {
        _lostSubscription?.Dispose();
        if (_context != null && !_context.IsDisposed && !_context.IsLost)
        {
            try
            {
                using (_context.MakeCurrent(forRendering: false))
                {
                    base.Dispose();
                    if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
                        _d3d?.Dispose(glAlive: true);
                }
            }
            catch (Exception)
            {
                Forget(); // the context went meanwhile
                if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
                    _d3d?.Dispose(glAlive: false);
            }
        }
        else
        {
            Forget();
            if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
                _d3d?.Dispose(glAlive: false);
        }
        DisposeReadback();
    }
}
