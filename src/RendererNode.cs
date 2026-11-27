using System.ComponentModel;
using System.Diagnostics;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Core.Import;
using VL.Lib.IO;
using VL.Lib.Animation;
using VL.Lib.IO.Notifications;
using Microsoft.Extensions.Logging;
using VL.Model;
using VL.Skia.CrossPlatform.Logging;
using VL.Skia.CrossPlatform.Windows;
using VL.Skia.CrossPlatform.Mac;
using static VL.Skia.CrossPlatform.Interop.ObjC;

namespace VL.Skia.CrossPlatform;

/// <summary>
/// Renders a Layer into a native window with the GPU (Metal on macOS). The cross-platform counterpart of VL.Skia's
/// Renderer: same Clear, Color and Space behaviour, mouse and keyboard notifications go into the layer, so cameras and
/// UI work as there. Works in exported console apps: the app stays alive while the window is open.
/// </summary>
[ProcessNode(Name = "Renderer (Cross-Platform)")]
public sealed class RendererNode : IDisposable
{
    readonly NodeContext _nodeContext;
    readonly AppHost _appHost;
    readonly MacWindow? _native;
    MacWindow _window => _native!;
    readonly SetSpaceUpstream2 _spaceLayer = new();
    readonly RenderStopwatch _stopwatch = new();
    readonly IDisposable _subscription;
    readonly CallerInfoCache _callerInfos = new();
    IDisposable? _keepAlive;
    ILayer? _layer;
    ILayer? _input;
    Color4 _color;
    bool _clear;
    CommonSpace _spaceKind;
    bool _enabled = true;
    CallerInfo? _lastCallerInfo;
    bool _enableKeyboardShortcuts = true;
    bool _disposed;
    readonly IFrameClock? _clock;
    double _frameFallback;
    RendererInfo _info = RendererInfo.None;
    readonly ILogger _logger;
    readonly WindowsRenderer? _windows;
    bool _windowsWasOpen;
    bool _wasOpen, _wasFullScreen, _wasPaced;
    bool _timerPaced;

    /// <param name="nodeContext"></param>
    /// <param name="bounds">Initial client bounds in DIP from the top left of the primary screen. Empty: 600x400, centered.</param>
    public RendererNode(NodeContext nodeContext, RectangleF bounds = default)
    {
        _nodeContext = nodeContext;
        _appHost = nodeContext.AppHost;
        _logger = ConsoleMirrorLogger.Create<RendererNode>(_appHost);
        if (!OperatingSystem.IsMacOS())
        {
            // The macOS path below is not used: on Windows VL.Skia's own renderer window does the job (WindowsRenderer),
            // so a patch previews in the vvvv editor as it runs in a macOS export. Linux comes later: inert there.
            _subscription = System.Reactive.Disposables.Disposable.Empty;
            _disposed = true;
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    _windows = new WindowsRenderer(nodeContext, bounds);
                    _keepAlive = _appHost.KeepAlive(); // a console export ends when nothing keeps it alive
                    _logger.LogInformation("Renderer (Cross-Platform) on Windows: VL.Skia's renderer window{Pump}", _windows.PumpsMessages ? " (pumps the window messages: console app)" : "");
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Renderer (Cross-Platform) could not open VL.Skia's renderer window on Windows: {Reason}", e.Message);
                }
            }
            return;
        }
        try
        {
            _native = new MacWindow(_appHost, bounds, "Skia");
        }
        catch (Exception e)
        {
            // No Metal device, no window server (e.g. over SSH), not on the main thread: say why, stay inert
            _logger.LogError(e, "Renderer (Cross-Platform) could not open its window: {Reason}", e.Message);
            _subscription = System.Reactive.Disposables.Disposable.Empty;
            _disposed = true;
            return;
        }
        _subscription = _window.Notifications.Subscribe(OnNotification);
        _window.LiveResize = OnLiveResize;
        _keepAlive = _appHost.KeepAlive();
        _clock = _appHost.Services.GetService(typeof(IFrameClock)) as IFrameClock;
    }

    /// <summary>Test hook: called with the frame's surface after the layer drew into it, before it is presented.</summary>
    internal Action<SKSurface>? AfterRender { get; set; }

    /// <summary>The native window (null where the node does not run yet: Windows, Linux).</summary>
    public SkiaWindow? Window => _native;

    /// <summary>The window's mouse (pixels of the client area).</summary>
    public Mouse Mouse => _native?.Mouse ?? _windows?.Mouse ?? Mouse.Empty;

    /// <summary>The window's keyboard.</summary>
    public Keyboard Keyboard => _native?.Keyboard ?? _windows?.Keyboard ?? Keyboard.Empty;

    /// <summary>What the renderer runs on: OS, windowing, graphics backend and GPU, sizes, color format, VSync, display
    /// refresh rate, Skia version. A new object only when something changed; ToString gives a readable summary.</summary>
    public RendererInfo Info => _windows?.Info ?? _info;

    /// <summary>The client area in DIP, from the top left of the primary screen.</summary>
    public RectangleF ClientBounds => _native is { IsOpen: true } w ? w.ClientBounds : _windows is { IsOpen: true } v ? v.ClientBounds : default;

    /// <param name="input">The layer to show.</param>
    /// <param name="title">Window title.</param>
    /// <param name="color">Clear color.</param>
    /// <param name="clear">Clear with Color before drawing the layer.</param>
    /// <param name="space">The space the layer is drawn in, as in VL.Skia's Renderer.</param>
    /// <param name="showCursor">Show the mouse cursor over the window.</param>
    /// <param name="vSync">Present in sync with the display.</param>
    /// <param name="enableKeyboardShortcuts">F11 or Alt+Enter toggle full screen (Ctrl+Cmd+F always does).</param>
    /// <param name="enabled">Render. When off the window keeps its last image and still delivers input.</param>
    /// <param name="backgroundFps">Frame rate of the whole app while it is in the background: the app inactive, or the
    /// window minimized or covered. -1: the same as in the foreground (MainLoop).</param>
    /// <param name="logToConsole">Log messages (Information and above) also go to the console (stdout), for exported apps.</param>
    /// <param name="isOpen">False once the user closed the window.</param>
    /// <param name="renderTime">Time to draw the layer in µs.</param>
    public void Update(
        ILayer? input,
        [DefaultValue("Skia")] string title,
        [DefaultValue(typeof(Color4), "R:0 G:0 B:0 A:1")] Color4 color,
        [DefaultValue(true)] bool clear,
        CommonSpace space,
        [DefaultValue(true)] bool showCursor,
        [DefaultValue(true)] bool vSync,
        [DefaultValue(true)] bool enableKeyboardShortcuts,
        [DefaultValue(true)] bool enabled,
        [Pin(Name = "Background FPS", Visibility = PinVisibility.Optional)][DefaultValue(-1f)] float backgroundFps,
        [Pin(Name = "Log To Console", Visibility = PinVisibility.Optional)][DefaultValue(true)] bool logToConsole,
        out bool isOpen,
        out float renderTime)
    {
        renderTime = 0;
        isOpen = false;
        ConsoleMirrorLogger.Enabled = logToConsole;
        if (_windows != null)
        {
            _spaceLayer.Update(input, out var spacedOnWindows, space);
            _windows.Update(input != null ? spacedOnWindows : null, title, color, clear, showCursor, vSync, enableKeyboardShortcuts,
                enabled, out isOpen, out renderTime);
            UpdateKeepAlive(isOpen);
            if (isOpen != _windowsWasOpen)
            {
                _windowsWasOpen = isOpen;
                if (isOpen)
                    _logger.LogInformation("Window \"{Title}\" opened: {Info}", title, _windows.Info.ToString().Replace(Environment.NewLine, "; "));
                else
                    _logger.LogInformation("Window \"{Title}\" closed", title);
            }
            return;
        }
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
            MacApplication.Pump();
            _window.Update();
            _window.Title = title ?? "";
            _window.VSync = vSync;
            _window.ShowCursor = showCursor;
            UpdateKeepAlive(_window.IsOpen);

            isOpen = _window.IsOpen;
            if (isOpen != _wasOpen)
            {
                _wasOpen = isOpen;
                if (!isOpen)
                    _logger.LogInformation("Window \"{Title}\" closed", _window.Title);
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
                // Background FPS: the first renderer of a frame may hold the mainloop back (BackgroundPacer)
                var foreground = MacApplication.IsActive && _window.CanDraw;
                var paced = !foreground && backgroundFps > 0;
                if (paced != _wasPaced)
                {
                    _wasPaced = paced;
                    if (_logger.IsEnabled(LogLevel.Debug))
                        _logger.LogDebug(paced ? "In the background: Background FPS {Fps}" : "In the foreground again (Background FPS {Fps})", backgroundFps);
                }
                var frame = _clock != null ? _clock.Time.Seconds : ++_frameFallback;
                BackgroundPacer.WaitUntil(BackgroundPacer.Shared.Report(frame, Stopwatch.GetTimestamp(), foreground, backgroundFps));
                // Timer-paced with VSync in the foreground: keep the mainloop's average rate (late ticks are caught up)
                _timerPaced = IsTimerPaced(_info.RefreshRate);
                if (s_catchUp && _clock is FrameClock fc)
                {
                    // Phase lock: this Update starts at a fixed point between two vsyncs (half a period after one by default)
                    var vsync = _window.LastVsync;
                    var hz = _info.RefreshRate;
                    var phaseError = s_phaseLock && vsync > 0 && hz > 0 && updateStart - vsync < 1
                        && TimerCatchUp.IsMultipleOfPeriod(TimerCatchUp.Shared.IsAdjusting ? TimerCatchUp.Shared.Base : fc.DesiredTimeDifference, 1.0 / hz)
                        ? TimerCatchUp.PhaseError(updateStart, vsync, 1.0 / hz, double.IsNaN(s_phaseOffsetMs) ? 0.5 / hz : s_phaseOffsetMs / 1000) : double.NaN;
                    log?.SetPhase(phaseError);
                    var interval = TimerCatchUp.Shared.Update(frame, frame, fc.DesiredTimeDifference, vSync && foreground && !paced && _timerPaced, phaseError);
                    if (!double.IsNaN(interval))
                        fc.DesiredTimeDifference = interval;
                }
            }
            else if (_clock is FrameClock closedClock && TimerCatchUp.Shared.Release() is var rate && !double.IsNaN(rate))
                closedClock.DesiredTimeDifference = rate; // the patch's own rate again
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
            _logger.LogInformation("Window \"{Title}\" opened: {Info}", _window.Title, _info.ToString().Replace(Environment.NewLine, "; "));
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

    // Whether the mainloop's timer paces the frames (MainLoop Max FPS at most about the display's rate) rather than the
    // display (Max FPS 0 or above the refresh rate): then a frame never waits for a drawable
    bool IsTimerPaced(float refreshRate)
        => refreshRate > 0 && _clock is FrameClock clock
        && (TimerCatchUp.Shared.IsAdjusting ? TimerCatchUp.Shared.Base : clock.DesiredTimeDifference) >= 0.9 / refreshRate;

    static readonly bool s_catchUp = Environment.GetEnvironmentVariable("VL_SKIA_CATCHUP") != "0";
    static readonly bool s_phaseLock = Environment.GetEnvironmentVariable("VL_SKIA_PHASE") != "off";
    // Where in the display period this Update starts (VL_SKIA_PHASE in ms overrides): half a period after a vsync had the
    // fewest frames shown twice on an M1 (a start right after the vsync collides with the compositor's own work)
    static readonly double s_phaseOffsetMs = double.TryParse(Environment.GetEnvironmentVariable("VL_SKIA_PHASE"),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ms) ? ms : double.NaN;

    /// <summary>Draws the current layer into the next drawable and presents it. Inside an autorelease pool.</summary>
    bool RenderFrame()
    {
        var surface = _window.BeginFrame(out var drawable, _timerPaced);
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

    // The export stays alive while the window is open; closing it lets the app end (as closing VL.Skia's Renderer
    // window ends a Windows export)
    void UpdateKeepAlive(bool open)
    {
        if (open && _keepAlive == null)
            _keepAlive = _appHost.KeepAlive();
        else if (!open && _keepAlive != null)
        {
            _keepAlive.Dispose();
            _keepAlive = null;
        }
    }

    void OnNotification(INotification n)
    {
        using var _ = _appHost.MakeCurrentIfNone();
        try
        {
            if (_enableKeyboardShortcuts && n is KeyDownNotification k && IsFullScreenShortcut(k))
            {
                _window.FullScreen = !_window.FullScreen;
                n.Handled = true;
                return;
            }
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

    static bool IsFullScreenShortcut(KeyDownNotification k)
        => (k.KeyCode == Keys.F11 && k.ModifierKeys == Keys.None) || (k.KeyCode == Keys.Enter && k.ModifierKeys == Keys.Alt);

    static SKColor ToSKColor(Color4 c)
        => new(ToByte(c.R), ToByte(c.G), ToByte(c.B), ToByte(c.A));

    static byte ToByte(float v) => (byte)Math.Clamp(MathF.Round(v * 255f), 0f, 255f);

    public void Dispose()
    {
        if (_windows != null)
        {
            _windows.Dispose(); // VL.Skia's own node ignores a second Dispose
            _keepAlive?.Dispose();
            _keepAlive = null;
        }
        if (_disposed)
            return;
        _disposed = true;
        if (_clock is FrameClock clock && TimerCatchUp.Shared.Release() is var rate && !double.IsNaN(rate))
            clock.DesiredTimeDifference = rate;
        _subscription.Dispose();
        _native?.Dispose();
        _keepAlive?.Dispose();
        _keepAlive = null;
    }

    /// <summary>
    /// CallerInfos per drawable surface (the renderer's own, and the one in the chosen space), rebuilt only when the
    /// size, scale or space change, so a frame does not allocate.
    /// </summary>
    sealed class CallerInfoCache
    {
        public struct Entry
        {
            public SKSurface? Surface;
            public CallerInfo Base, Spaced;
        }

        readonly Entry[] _entries = new Entry[4];
        Int2 _size;
        float _scale;
        CommonSpace _spaceKind;

        public ref readonly Entry Get(SKSurface surface, Int2 size, float scale, CommonSpace space, GRContext context, SetSpaceUpstream2 spaceLayer)
        {
            if (size != _size || scale != _scale || space != _spaceKind)
            {
                Array.Clear(_entries);
                (_size, _scale, _spaceKind) = (size, scale, space);
            }
            var free = -1;
            for (int i = 0; i < _entries.Length; i++)
            {
                if (ReferenceEquals(_entries[i].Surface, surface))
                    return ref _entries[i];
                if (free < 0 && _entries[i].Surface == null)
                    free = i;
            }
            if (free < 0)
            {
                Array.Clear(_entries);
                free = 0;
            }
            ref var e = ref _entries[free];
            e.Surface = surface;
            e.Base = CallerInfo.InRenderer(size.X, size.Y, surface, context, scale);
            spaceLayer.UpdateTransformation(e.Base.ViewportBounds, space, scale);
            e.Spaced = e.Base.WithTransformation(spaceLayer.Transformation);
            return ref e;
        }
    }
}
