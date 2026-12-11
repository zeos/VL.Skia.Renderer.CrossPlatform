using Microsoft.Extensions.Logging;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Lib.Animation;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Model;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace VL.Skia.Renderer.CrossPlatform.Mac;

/// <summary>
/// Renderer (Cross-Platform) on macOS: a <see cref="MacWindow"/> (AppKit, CAMetalLayer, Metal) and its frame: pump the
/// events, pace the mainloop (Background FPS, timer catch-up with the phase locked to the display's vsyncs), clear, draw
/// the layer in its space, present. Each frame inside an autorelease pool. A frame allocates nothing.
/// </summary>
internal sealed class MacRenderer : IDisposable
{
    static string? s_defaultTitle; // the descriptive window title (Title pin left at its default)
    readonly AppHost _appHost;
    readonly ILogger _logger;
    readonly MacWindow _window;
    readonly SetSpaceUpstream2 _spaceLayer = new();
    readonly RenderStopwatch _stopwatch = new();
    readonly IDisposable _subscription;
    readonly CallerInfoCache _callerInfos = new();
    readonly RendererPacing _pacing;
    ILayer? _layer;
    ILayer? _input;
    Color4 _color;
    bool _clear;
    CommonSpace _spaceKind;
    bool _enabled = true;
    CallerInfo? _lastCallerInfo;
    bool _enableKeyboardShortcuts = true;

    /// <summary>Commands and shortcuts handled before the layer (set by the node).</summary>
    internal KeyboardShortcuts Shortcuts { get; } = new();

    /// <summary>The F2 performance meter over the layer.</summary>
    internal PerfMeterOverlay PerfMeter { get; } = new();

    /// <summary>The screenshot of the next frame: Ctrl+2 onto the clipboard, Shift+Ctrl+2 into a file.</summary>
    internal FrameCapture Capture { get; } = new();
    bool _disposed;
    RendererInfo _info = RendererInfo.None;
    bool _wasOpen, _wasFullScreen;

    /// <summary>Opens the window; throws when there is no Metal device or window server, or not on the main thread.</summary>
    public MacRenderer(AppHost appHost, ILogger logger, RectangleF bounds)
    {
        _appHost = appHost;
        _logger = logger;
        _window = new MacWindow(appHost, bounds, "Skia");
        Capture.Clipboard = MacClipboard.SetPng;
        _subscription = _window.Notifications.Subscribe(OnNotification);
        _window.LiveResize = OnLiveResize;
        _pacing = new RendererPacing(appHost.Services.GetService(typeof(IFrameClock)) as IFrameClock, logger);
    }

    public MacWindow Window => _window;
    public Mouse Mouse => _window.Mouse;
    public Keyboard Keyboard => _window.Keyboard;
    public RendererInfo Info => _info;
    public RectangleF ClientBounds => _window.IsOpen ? _window.ClientBounds : default;

    /// <summary>Test hook: called with the frame's surface after the layer drew into it, before it is presented.</summary>
    internal Action<SKSurface>? AfterRender { get; set; }

    public void Update(ILayer? input, string title, Color4 color, bool clear, CommonSpace space, bool showCursor, bool vSync,
        bool enableKeyboardShortcuts, bool enabled, float backgroundFps, out bool isOpen, out float renderTime)
    {
        renderTime = 0;
        Capture.Tick(_logger); // a screenshot onto the clipboard; a request no frame takes (closed, minimized, not enabled) is dropped, logged
        isOpen = false;
        if (_disposed)
            return;
        _enabled = enabled;

        _spaceLayer.Update(input, out var spaced, space);
        _layer = input != null ? spaced : null;
        (_input, _color, _clear, _spaceKind) = (input, color, clear, space);
        _enableKeyboardShortcuts = enableKeyboardShortcuts;

        var pool = objc_autoreleasePoolPush();
        var log = _window.Log;
        log?.BeginUpdate();
        var updateStart = FrameLog.CACurrentMediaTime();
        try
        {
            log?.BeginStep();
            MacApplication.Pump();
            log?.EndPump();
            _window.Update();
            _window.Title = WindowTitle.Choose(title, s_defaultTitle ??= WindowTitle.ForMac());
            _window.VSync = vSync;
            _window.ShowCursor = showCursor;

            isOpen = _window.IsOpen;
            if (isOpen != _wasOpen)
            {
                _wasOpen = isOpen;
                if (!isOpen)
                {
                    _logger.LogInformation("Window \"{Title}\" closed", _window.Title);
                    // The patch's own rate again, once (as on Linux): every frame would restart the catch-up of
                    // another window that is still open
                    _pacing.Release();
                }
                else if (!ReferenceEquals(_info, RendererInfo.None))
                    _logger.LogInformation("Window \"{Title}\" shown again", _window.Title);
            }
            if (isOpen)
            {
                UpdateInfo(vSync);
                var fullScreen = _window.FullScreen;
                if (fullScreen != _wasFullScreen)
                {
                    _wasFullScreen = fullScreen;
                    _logger.LogInformation("Full screen {State}", fullScreen ? "on" : "off");
                }
                // Background FPS (the first renderer of a frame may hold the mainloop back), timer catch-up, phase lock
                log?.BeginStep();
                var phaseError = _pacing.Update(MacApplication.IsActive && _window.CanDraw, backgroundFps, vSync, _window.CanDraw,
                    _info.RefreshRate, updateStart, _window.LastVsync);
                log?.EndPacing();
                if (RendererPacing.CatchUp)
                    log?.SetPhase(phaseError);
            }
            if (!enabled || !isOpen)
            {
                _stopwatch.Reset();
                return;
            }
            if (RenderFrame())
                renderTime = _stopwatch.RenderTime;
        }
        finally
        {
            log?.EndUpdate();
            objc_autoreleasePoolPop(pool);
        }
    }

    // A new RendererInfo only when something it shows changed: no allocation per frame
    void UpdateInfo(bool vSync)
    {
        var pixels = _window.SizeInPixels;
        var size = _window.ViewSize;
        var scale = _window.Scaling;
        var hz = _window.RefreshRate;
        var i = _info;
        if (!ReferenceEquals(i, RendererInfo.None) && i.SizeInPixels == pixels && i.WindowSize == size && i.Scaling == scale
            && i.VSync == vSync && i.RefreshRate == hz)
            return;
        var first = ReferenceEquals(i, RendererInfo.None);
        _window.Log?.SetRefreshRate(hz);
        _info = new RendererInfo(RendererInfo.OperatingSystemName(), "AppKit", "Metal", _window.DeviceName, pixels, size, scale,
            "BGRA 8 bit", "sRGB", vSync, hz, RendererInfo.SkiaVersions());
        if (first)
        {
            _logger.LogInformation("Window \"{Title}\" opened" + Environment.NewLine + "{Info}", _window.Title, _info.ToString().TrimEnd());
            if (!double.IsNaN(_window.Gpu.WarmUpMilliseconds))
                _logger.LogInformation("Shader warm-up: {Ms:F1} ms", _window.Gpu.WarmUpMilliseconds);
        }
        else if (scale != i.Scaling || hz != i.RefreshRate)
            _logger.LogInformation("Screen changed: scale {Scale}, {Hz} Hz, {Width} x {Height} px", scale, hz, pixels.X, pixels.Y);
        else if (vSync != i.VSync)
            _logger.LogInformation("VSync {State}", vSync ? "on" : "off");
        else if (_logger.IsEnabled(LogLevel.Debug))
            _logger.LogDebug("Resized: {Width} x {Height} px ({PointsWidth} x {PointsHeight} pt)", pixels.X, pixels.Y, size.X, size.Y);
    }

    /// <summary>Draws the current layer into the next drawable and presents it. Inside an autorelease pool.</summary>
    bool RenderFrame()
    {
        var surface = _window.BeginFrame(out var drawable, _pacing.TimerPaced);
        if (surface == null)
            return false;
        _stopwatch.StartRender();
        var canvas = surface.Canvas;
        var saveCount = canvas.Save();
        try
        {
            canvas.ResetMatrix();
            if (_clear)
                canvas.Clear(ToSKColor(_color));
            // What VL.Skia's WithinCommonSpace layer does, without its per-frame CallerInfo: the space's transformation
            // and the CallerInfo with it are cached per surface and rebuilt only when size, scale or space change
            ref readonly var entry = ref _callerInfos.Get(surface, _window.SizeInPixels, _window.Scaling, _spaceKind, _window.Gpu.GRContext, _spaceLayer);
            _lastCallerInfo = entry.Base;
            if (_input != null)
            {
                canvas.SetMatrix(entry.Spaced.Transformation);
                _input.Render(entry.Spaced);
                ImGuiFontHook.AfterRender(_input, _logger); // VL.ImGui.CrossPlatform's font swap, when loaded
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
        _window.Log?.EndLayer();
        PerfMeter.Draw(surface.Canvas, _window.Scaling); // F2
        Capture.AfterRender(surface, _window.Title, _logger); // Ctrl+2 / Shift+Ctrl+2: the PNG of this frame
        AfterRender?.Invoke(surface);
        _window.EndFrame(surface, drawable);
        _stopwatch.EndRender();
        return true;
    }

    // During a live resize the mainloop stands still (AppKit's own loop runs inside Pump): draw the last layer
    void OnLiveResize()
    {
        if (!_enabled || _disposed)
            return;
        using var _ = _appHost.MakeCurrentIfNone();
        RenderFrame();
    }

    void OnNotification(INotification n)
    {
        using var _ = _appHost.MakeCurrentIfNone();
        try
        {
            if (Shortcuts.Handle(_window, n, _enableKeyboardShortcuts))
                return;
            var layer = _layer;
            if (layer == null || !_window.IsOpen)
                return;
            var callerInfo = _lastCallerInfo ??= CallerInfo.InRenderer(_window.SizeInPixels.X, _window.SizeInPixels.Y,
                CallerInfo.Default.Canvas, _window.Gpu.GRContext, _window.Scaling);
            n.Handled = layer.Notify(n, callerInfo);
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
        _pacing.Release();
        _subscription.Dispose();
        PerfMeter.Dispose();
        Capture.WaitForSave(TimeSpan.FromSeconds(2)); // a screenshot taken just before the app ends is still written
        _window.Dispose();
    }
}
