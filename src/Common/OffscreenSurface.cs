using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Skia.Renderer.CrossPlatform.Offscreen;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// Off-screen rendering for code (not a node): draw into a GPU surface of any size and get its image, optionally read
/// back into memory of the caller's own without waiting. The type under Renderer (OffScreen Cross-Platform), for
/// libraries such as VL.WebRenderer. Every instance of an app shares the app's one GPU context (Metal on macOS, OpenGL
/// ES on Linux, VL.Skia's own ANGLE render context on Windows), so its images draw in the app's renderers without a
/// copy, and images of VL.Skia (video, Stride textures) draw into it. Without a GPU it draws on the CPU.
/// <para>
/// A frame: <c>using (s.MakeCurrent()) { var surface = s.Begin(w, h); draw into surface.Canvas; var image = s.End();
/// s.BeginRead(memory, rowBytes, SKColorType.Rgba8888, out var token); }</c>, later (next frame)
/// <c>s.TryCompleteRead(token)</c> until it says Done or Failed. Main thread (the VL main loop) only.
/// </para>
/// <para>
/// The surfaces are a ring of two: an image stays valid until two frames later (it may be drawn into the next frame:
/// feedback), also across a size change. A frame allocates nothing in steady state, a readback neither.
/// </para>
/// </summary>
public sealed class OffscreenSurface : IDisposable
{
    readonly OffscreenTarget _target;
    readonly IDisposable? _owned;
    bool _disposed;

    internal OffscreenSurface(OffscreenTarget target, IDisposable? owned = null)
    {
        _target = target;
        _owned = owned;
    }

    /// <summary>On the GPU context of <paramref name="app"/> (the one its renderers use). Falls back to the CPU when
    /// there is no GPU (logged as a warning). Environment variable VL_SKIA_OFFSCREEN_CPU=1: always the CPU.</summary>
    public static OffscreenSurface Create(AppHost app, ILogger? logger = null)
        => new(OffscreenTargets.Create(app, logger ?? NullLogger.Instance));

    /// <summary>
    /// Without an app (tests, tools): on Windows on a render context of its own (a Direct3D 11 device with ANGLE, as
    /// VL.Skia makes one for an app), on macOS and Linux on the GPU context shared by every surface made this way. Its
    /// images do not draw in an app's renderers on Windows (another context).
    /// </summary>
    public static OffscreenSurface CreateWithoutApp(ILogger? logger = null)
    {
        logger ??= NullLogger.Instance;
        if (OperatingSystem.IsWindowsVersionAtLeast(6, 1) && Environment.GetEnvironmentVariable("VL_SKIA_OFFSCREEN_CPU") != "1")
        {
            try
            {
                return OwnWindowsContext();
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Off-screen surface: no ANGLE ({Reason}), drawing on the CPU", e.Message);
                return new OffscreenSurface(new RasterTarget());
            }
        }
        return new(OffscreenTargets.Create(s_noApp, logger));
    }

    static readonly object s_noApp = new(); // the key of the GPU context shared by surfaces without an app (macOS, Linux)

    /// <summary>On the CPU (raster), no GPU at all.</summary>
    public static OffscreenSurface CreateRaster() => new(new RasterTarget());

    [MethodImpl(MethodImplOptions.NoInlining)] // VL.Core.Skia's EGL types only on Windows
    [System.Runtime.Versioning.SupportedOSPlatform("windows6.1")]
    static OffscreenSurface OwnWindowsContext()
    {
        var device = Egl.EglDevice.NewD3D11();
        var display = Egl.EglDisplay.FromDevice(device);
        var context = RenderContext.New(Egl.EglContext.New(display));
        var owned = new OwnedContext(context, display, device);
        return new OffscreenSurface(new Windows.AngleTarget(() => context, null), owned);
    }

    sealed class OwnedContext(RenderContext context, Egl.EglDisplay display, Egl.EglDevice device) : IDisposable
    {
        public void Dispose()
        {
            context.Dispose();
            display.Dispose();
            device.Dispose();
        }
    }

    /// <summary>"Metal on Apple M1", "ANGLE (NVIDIA, ...)", "OpenGL ES on ..." (Linux) or "CPU (raster)".</summary>
    public string Backend => _target.Description;

    /// <summary>The GPU context of the images (null on the CPU). Use it only with the context current (<see cref="MakeCurrent"/>).</summary>
    public GRContext? Context => _target.Context;

    /// <summary>True when drawing on the GPU.</summary>
    public bool IsGpu => _target.Context != null;

    /// <summary>The colour space of the surfaces and images: sRGB (on Windows linear sRGB when VL.Skia is set to a linear colour space).</summary>
    public SKColorSpace ColorSpace => _target.ColorSpace;

    /// <summary>The size of the current frame in pixels.</summary>
    public Int2 Size => _target.Size;

    /// <summary>The ring index of the current frame; -1 before the first and after a device loss (the images are gone:
    /// drop the ones you hold).</summary>
    public int Current => _target.Current;

    /// <summary>The image of the current frame (after <see cref="End"/>), null before the first.</summary>
    public SKImage? Image => _target.Image;

    /// <summary>Readbacks that may be in flight at once.</summary>
    public int MaxPendingReads => _target.MaxReads;

    /// <summary>
    /// Makes the GPU context current for this thread until the scope ends (Windows: VL.Skia's render context, with
    /// the one before coming back; macOS: also an autorelease pool; Linux: the app's GL context). Around
    /// <see cref="Begin"/>, drawing, <see cref="End"/> and <see cref="BeginRead"/>. Allocates nothing.
    /// </summary>
    public CurrentScope MakeCurrent()
    {
        var scope = new CurrentScope();
        if (_target is Windows.AngleTarget angle)
            scope.SetEgl(angle.MakeCurrent());
        else if (_target is Linux.LinuxGlTarget gl)
            gl.MakeCurrent();
        else if (OperatingSystem.IsMacOS() && _target is Mac.MetalTarget)
            scope.SetPool(objc_autoreleasePoolPush());
        return scope;
    }

    /// <summary>The scope of <see cref="MakeCurrent"/>.</summary>
    public ref struct CurrentScope
    {
        Egl.EglContext.Scope _egl;
        bool _hasEgl;
        IntPtr _pool;

        internal void SetEgl(Egl.EglContext.Scope egl)
        {
            _egl = egl;
            _hasEgl = true;
        }
        internal void SetPool(IntPtr pool) => _pool = pool;

        public void Dispose()
        {
            if (_hasEgl)
            {
                _hasEgl = false;
                _egl.Dispose();
            }
            if (_pool != IntPtr.Zero)
            {
                objc_autoreleasePoolPop(_pool);
                _pool = IntPtr.Zero;
            }
        }
    }

    /// <summary>
    /// Starts a frame: the next surface of the ring (a new ring when the size changed), cleared to nothing only when
    /// new. Null when no surface can be made (0 x 0, larger than the GPU allows: tried again only for another size; or
    /// the GPU context is gone). Context current.
    /// </summary>
    public SKSurface? Begin(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _target.Begin(new Int2(width, height));
    }

    /// <summary>Sends the frame's drawing to the GPU and returns its image (texture-backed on the GPU). Context current.</summary>
    public SKImage? End() => _disposed ? null : _target.End();

    /// <summary>
    /// Starts copying the current frame (after <see cref="End"/>) into <paramref name="destination"/>: <see cref="Size"/>,
    /// rows of <paramref name="rowBytes"/> (at least width x 4), RGBA or BGRA 8 bit premultiplied, top row first. Does
    /// not wait for the GPU: the copy completes on a readback thread (Windows, macOS) or when polled (Linux, the CPU at
    /// once). The memory must stay valid and untouched until <see cref="TryCompleteRead"/> says Done or Failed.
    /// False: nothing started (no frame, all <see cref="MaxPendingReads"/> busy, an unsupported colour type or too few
    /// row bytes). Context current.
    /// </summary>
    public bool BeginRead(IntPtr destination, int rowBytes, SKColorType colorType, out long token)
    {
        token = 0;
        return !_disposed && _target.BeginRead(destination, rowBytes, colorType, out token);
    }

    /// <summary>
    /// Where the readback of <paramref name="token"/> stands, without waiting. Done: the pixels are in the memory;
    /// Failed: they are not (device lost, a failed copy, an unknown token); both use the token up. Ask until it is not
    /// Pending: a finished read keeps its slot until asked. Main thread.
    /// </summary>
    public OffscreenReadStatus TryCompleteRead(long token)
    {
        if (_disposed)
            return OffscreenReadStatus.Failed;
        if (_target is Linux.LinuxGlTarget gl)
            gl.MakeCurrent(); // the GL readback maps its buffer on the context
        return _target.PollRead(token);
    }

    internal OffscreenTarget Target => _target;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _target.Dispose();
        _owned?.Dispose();
    }
}

/// <summary>Picks the target of an off-screen surface: the platform's GPU, else the CPU.</summary>
internal static class OffscreenTargets
{
    public static OffscreenTarget Create(object app, ILogger logger)
    {
        if (Environment.GetEnvironmentVariable("VL_SKIA_OFFSCREEN_CPU") == "1")
            return new RasterTarget();
        if (OperatingSystem.IsMacOS())
        {
            try
            {
                return new Mac.MetalTarget(app);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Off-screen rendering: no Metal ({Reason}), drawing on the CPU", e.Message);
            }
        }
        else if (OperatingSystem.IsWindows())
        {
            try
            {
                return CreateAngleTarget((AppHost)app);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Off-screen rendering: no ANGLE ({Reason}), drawing on the CPU", e.Message);
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            try
            {
                var target = new Linux.LinuxGlTarget(app);
                logger.LogInformation("Off-screen rendering: {Backend} (video driver {Driver})", target.Description, Linux.LinuxApplication.VideoDriver);
                return target;
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Off-screen rendering: no GL context ({Reason}), drawing on the CPU", e.Message);
            }
        }
        return new RasterTarget();
    }

    // Own method: VL.Core.Skia's EGL types are only touched on Windows
    [MethodImpl(MethodImplOptions.NoInlining)]
    static OffscreenTarget CreateAngleTarget(AppHost app) => Windows.AngleTarget.ForApp(app);
}

/// <summary>Where a readback of <see cref="OffscreenSurface"/> stands (<see cref="OffscreenSurface.TryCompleteRead"/>).</summary>
public enum OffscreenReadStatus
{
    /// <summary>The GPU or the readback thread is still copying: ask again later (next frame). Keep the memory untouched.</summary>
    Pending,
    /// <summary>The pixels are in the memory. The token is used up.</summary>
    Done,
    /// <summary>No pixels: the GPU context went (device lost), the copy failed, or the token is unknown or used up. The
    /// memory is free again; read this frame another way (on the CPU) if needed.</summary>
    Failed,
}
