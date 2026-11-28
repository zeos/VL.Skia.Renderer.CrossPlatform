using System.ComponentModel;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Core.Import;
using VL.Model;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Skia.CrossPlatform.Logging;
using VL.Skia.CrossPlatform.Mac;
using VL.Skia.CrossPlatform.Offscreen;
using static VL.Skia.CrossPlatform.Mac.ObjC;

namespace VL.Skia.CrossPlatform;

/// <summary>How Renderer (OffScreen Cross-Platform) hands its image to the CPU.</summary>
public enum OffScreenReadback
{
    /// <summary>No raster image: Result only (on the GPU).</summary>
    Off,
    /// <summary>Raster Image is this frame: waits for the GPU each frame.</summary>
    Sync,
    /// <summary>Raster Image is the newest frame the GPU has finished, usually one or two frames old: no waiting.</summary>
    Async,
}

/// <summary>
/// Renders a Layer into an image without a window, on the GPU: Metal on macOS and OpenGL ES (EGL) on Linux (the GPU
/// context the app's Renderer (Cross-Platform) windows share), ANGLE on Windows (VL.Skia's own render context, the one
/// of its Renderer, Renderer (OffScreen) and the Windows Renderer (Cross-Platform)). The cross-platform counterpart of VL.Skia's
/// Renderer (OffScreen): same Clear, Color and Space as Renderer (Cross-Platform), Mouse and Keyboard go into the layer.
/// Result stays on the GPU: drawing it in a renderer of the app copies nothing. Raster Image (Readback) is a CPU copy,
/// for nodes that need pixels (saving, video, nodes that read images). Without a GPU it draws on the CPU.
/// </summary>
[ProcessNode(Name = "Renderer (OffScreen Cross-Platform)")]
public sealed class OffscreenRendererNode : IDisposable
{
    readonly AppHost _appHost;
    readonly ILogger _logger;
    readonly FrameErrorLog _frameErrors;
    readonly OffscreenTarget _target;
    readonly SetSpaceUpstream2 _spaceLayer = new();
    readonly CallerInfoCache _callerInfos = new();
    readonly RenderStopwatch _stopwatch = new();
    IMouse? _mouse;
    IKeyboard? _keyboard;
    IDisposable? _mouseSubscription, _keyboardSubscription;
    ILayer? _spaced;
    CommonSpace _space;
    SKImage? _result, _raster;
    bool _disposed;

    public OffscreenRendererNode(NodeContext nodeContext)
    {
        _appHost = nodeContext.AppHost;
        _logger = ConsoleMirrorLogger.Create<OffscreenRendererNode>(_appHost);
        _target = CreateTarget(_appHost, _logger);
        _frameErrors = new FrameErrorLog(_logger, "Renderer (OffScreen Cross-Platform)");
    }

    static OffscreenTarget CreateTarget(AppHost app, ILogger logger)
    {
        if (Environment.GetEnvironmentVariable("VL_SKIA_OFFSCREEN_CPU") == "1")
            return new RasterTarget();
        if (OperatingSystem.IsMacOS())
        {
            try
            {
                return new MetalTarget(app);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Renderer (OffScreen Cross-Platform): no Metal ({Reason}), drawing on the CPU", e.Message);
            }
        }
        else if (OperatingSystem.IsWindows())
        {
            try
            {
                return CreateAngleTarget(app);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Renderer (OffScreen Cross-Platform): no ANGLE ({Reason}), drawing on the CPU", e.Message);
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            try
            {
                return new Linux.LinuxGlTarget(app);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Renderer (OffScreen Cross-Platform): no GL context ({Reason}), drawing on the CPU", e.Message);
            }
        }
        return new RasterTarget();
    }

    // Own method: VL.Core.Skia's EGL types are only touched on Windows
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static OffscreenTarget CreateAngleTarget(AppHost app) => Windows.AngleTarget.ForApp(app);

    /// <summary>"Metal on Apple M1", "ANGLE (NVIDIA, ...)", "OpenGL ES on ..." (Linux) or "CPU (raster)".</summary>
    public string Backend => _target.Description;

    /// <summary>Test hook: the GRContext of Result (null on the CPU).</summary>
    internal GRContext? Context => _target.Context;

    /// <param name="input">The layer to draw.</param>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    /// <param name="color">Clear color.</param>
    /// <param name="clear">Clear with Color before drawing the layer.</param>
    /// <param name="space">The space the layer is drawn in, as in Renderer (Cross-Platform).</param>
    /// <param name="mouse">Mouse whose notifications go into the layer (positions in pixels of this image).</param>
    /// <param name="keyboard">Keyboard whose notifications go into the layer.</param>
    /// <param name="enabled">Draw. When off, Result keeps the last image.</param>
    /// <param name="readback">Raster Image: off, this frame (waits for the GPU) or the newest finished one (no waiting).</param>
    /// <param name="rasterImage">A CPU copy of the image (Readback), null when off.</param>
    /// <param name="renderTime">Time to draw the layer in µs (CPU).</param>
    /// <returns>The image, on the GPU (a texture of the app's Metal or ANGLE context) or on the CPU. Valid until two frames later:
    /// the renderer draws into a ring of two.</returns>
    public SKImage? Update(
        ILayer? input,
        [DefaultValue(400)] int width,
        [DefaultValue(300)] int height,
        [DefaultValue(typeof(Color4), "R:0 G:0 B:0 A:0")] Color4 color,
        [DefaultValue(true)] bool clear,
        CommonSpace space,
        IMouse? mouse,
        IKeyboard? keyboard,
        [DefaultValue(true)] bool enabled,
        [Pin(Visibility = PinVisibility.Optional)] OffScreenReadback readback,
        [Pin(Name = "Raster Image")] out SKImage? rasterImage,
        out float renderTime)
    {
        renderTime = 0;
        rasterImage = _raster;
        if (_disposed)
            return null;
        Mouse = mouse;
        Keyboard = keyboard;
        _spaceLayer.Update(input, out var spaced, space);
        _spaced = input != null ? spaced : null;
        _space = space;
        if (!enabled)
        {
            if (_target.Current < 0)
                rasterImage = _raster = _result = null; // the ring went (device lost): its images are disposed
            return _result;
        }

        var size = new Int2(Math.Clamp(width, 1, 16384), Math.Clamp(height, 1, 16384));
        if (_target is Windows.AngleTarget angle)
        {
            Egl.EglContext.Scope current;
            try
            {
                current = angle.MakeCurrent();
            }
            catch (Exception e)
            {
                return NoContext(e, out rasterImage);
            }
            _frameErrors.Report(null);
            using (current)
                return Render(input, size, color, clear, space, readback, out rasterImage, out renderTime);
        }
        if (_target is Linux.LinuxGlTarget gl)
        {
            try
            {
                gl.MakeCurrent();
            }
            catch (Exception e)
            {
                return NoContext(e, out rasterImage);
            }
            _frameErrors.Report(null);
        }
        var pool = OperatingSystem.IsMacOS() ? objc_autoreleasePoolPush() : IntPtr.Zero;
        try
        {
            return Render(input, size, color, clear, space, readback, out rasterImage, out renderTime);
        }
        finally
        {
            if (pool != IntPtr.Zero)
                objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>The GPU context cannot be made current (device removed, driver reset): no images this frame (those of
    /// the ring may be gone with it), logged once, tried again next frame.</summary>
    SKImage? NoContext(Exception error, out SKImage? rasterImage)
    {
        _frameErrors.Report(error);
        rasterImage = _raster = null;
        return _result = null;
    }

    SKImage? Render(ILayer? input, Int2 size, Color4 color, bool clear, CommonSpace space, OffScreenReadback readback,
        out SKImage? rasterImage, out float renderTime)
    {
        renderTime = 0;
        rasterImage = _raster;
        var surface = _target.Begin(size);
        if (surface == null)
        {
            rasterImage = _raster = null; // the old ring and its copies are gone
            return _result = null;
        }
        _stopwatch.StartRender();
        var canvas = surface.Canvas;
        var saveCount = canvas.Save();
        try
        {
            canvas.ResetMatrix();
            if (clear)
                canvas.Clear(ToSKColor(color));
            if (input != null)
            {
                ref readonly var entry = ref _callerInfos.Get(surface, size, 1, space, _target.Context!, _spaceLayer);
                canvas.SetMatrix(entry.Spaced.Transformation);
                input.Render(entry.Spaced);
            }
        }
        catch (Exception e)
        {
            RuntimeGraph.ReportException(e, _appHost);
        }
        finally
        {
            canvas.RestoreToCount(saveCount);
        }
        _result = _target.End();
        _stopwatch.EndRender();
        renderTime = _stopwatch.RenderTime;

        _raster = readback switch
        {
            OffScreenReadback.Off => null,
            OffScreenReadback.Sync => _target.ReadSync(),
            _ => _target.ReadAsync(),
        };
        rasterImage = _raster;
        return _result;
    }

    IMouse? Mouse
    {
        set
        {
            if (ReferenceEquals(value, _mouse))
                return;
            _mouseSubscription?.Dispose();
            _mouse = value;
            _mouseSubscription = value?.Notifications.Subscribe(Notify);
        }
    }

    IKeyboard? Keyboard
    {
        set
        {
            if (ReferenceEquals(value, _keyboard))
                return;
            _keyboardSubscription?.Dispose();
            _keyboard = value;
            _keyboardSubscription = value?.Notifications.Subscribe(Notify);
        }
    }

    void Notify(INotification n)
    {
        var layer = _spaced;
        var surface = _target.Current >= 0 ? _target.Surface(_target.Current) : null;
        if (layer == null || surface == null)
            return;
        try
        {
            ref readonly var entry = ref _callerInfos.Get(surface, _target.Size, 1, _space, _target.Context!, _spaceLayer);
            n.Handled = layer.Notify(n, entry.Base);
        }
        catch (Exception e)
        {
            RuntimeGraph.ReportException(e, _appHost);
        }
    }

    static SKColor ToSKColor(Color4 c)
        => new(ToByte(c.R), ToByte(c.G), ToByte(c.B), ToByte(c.A));

    static byte ToByte(float v) => (byte)Math.Clamp(MathF.Round(v * 255f), 0f, 255f);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _mouseSubscription?.Dispose();
        _keyboardSubscription?.Dispose();
        _result = _raster = null;
        _target.Dispose();
    }
}
