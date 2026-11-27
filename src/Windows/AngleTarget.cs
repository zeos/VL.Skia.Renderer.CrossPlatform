using System.Runtime.InteropServices;
using SkiaSharp;
using VL.Core;
using VL.Skia.CrossPlatform.Offscreen;
using VL.Skia.Egl;
using VL.Skia.CrossPlatform.Gl;
using static VL.Skia.CrossPlatform.Gl.Gles;

namespace VL.Skia.CrossPlatform.Windows;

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
    RenderContext? _context;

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
                    ReleaseNow();
                return;
            }
            catch (Exception)
            {
                // lost meanwhile: forget the GL names below
            }
        }
        Forget();
    }

    public override void Dispose()
    {
        _lostSubscription?.Dispose();
        if (_context != null && !_context.IsDisposed && !_context.IsLost)
        {
            try
            {
                using (_context.MakeCurrent(forRendering: false))
                    base.Dispose();
            }
            catch (Exception)
            {
                Forget(); // the context went meanwhile
            }
        }
        else
            Forget();
        DisposeReadback();
    }
}
