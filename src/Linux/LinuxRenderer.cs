using Microsoft.Extensions.Logging;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Lib.Animation;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Model;

namespace VL.Skia.Renderer.CrossPlatform.Linux;

/// <summary>
/// Renderer (Cross-Platform) on Linux: a <see cref="LinuxWindow"/> (SDL 3, EGL, OpenGL ES 3) and its frame: pump the
/// events, clear, draw the layer in its space, present. Same pins and behaviour as on the Mac (Clear, Color, Space, F11
/// or Alt+Enter for full screen, notifications into the layer, Background FPS, timer catch-up). A frame allocates nothing.
/// Not yet as on the Mac: the phase lock to the display's vsyncs (EGL gives no presentation times).
/// </summary>
internal sealed class LinuxRenderer : IDisposable
{
    string? _defaultTitle; // the descriptive window title (Title pin left at its default)
    readonly AppHost _appHost;
    readonly ILogger _logger;
    readonly LinuxWindow _window;
    readonly SetSpaceUpstream2 _spaceLayer = new();
    readonly CallerInfoCache _callerInfos = new();
    readonly RenderStopwatch _stopwatch = new();
    readonly IDisposable _subscription;
    ILayer? _spaced;
    CallerInfo? _lastCallerInfo;
    bool _enableKeyboardShortcuts = true, _wasOpen = true, _wasFullScreen;

    /// <summary>Commands and shortcuts handled before the layer (set by the node).</summary>
    internal KeyboardShortcuts Shortcuts { get; } = new();

    /// <summary>The F2 performance meter over the layer.</summary>
    internal PerfMeterOverlay PerfMeter { get; } = new();

    /// <summary>The screenshot of the next frame: Ctrl+2 onto the clipboard, Shift+Ctrl+2 into a file.</summary>
    internal FrameCapture Capture { get; } = new();
    RendererInfo _info = RendererInfo.None;
    readonly RendererPacing _pacing;
    readonly FrameErrorLog _frameErrors;

    public LinuxRenderer(AppHost appHost, ILogger logger, RectangleF bounds)
    {
        _appHost = appHost;
        _logger = logger;
        _window = new LinuxWindow(appHost, bounds, "Skia");
        Capture.Clipboard = LinuxClipboard.SetPng;
        try
        {
            _subscription = _window.Notifications.Subscribe(OnNotification);
            _pacing = new RendererPacing(appHost.Services.GetService(typeof(IFrameClock)) as IFrameClock, logger);
            _frameErrors = new FrameErrorLog(logger, "The window");
        }
        catch
        {
            _subscription?.Dispose();
            _window.Dispose(); // no window left behind by a renderer that could not start
            throw;
        }
    }

    public LinuxWindow Window => _window;
    public Mouse Mouse => _window.Mouse;
    public Keyboard Keyboard => _window.Keyboard;
    public RendererInfo Info => _info;
    public bool IsOpen => _window.IsOpen;
    public RectangleF ClientBounds => _window.IsOpen ? _window.ClientBounds : default;

    public void Update(ILayer? input, string title, Color4 color, bool clear, CommonSpace space, bool showCursor, bool vSync,
        bool enableKeyboardShortcuts, bool enabled, float backgroundFps, out bool isOpen, out float renderTime)
    {
        var log = _window.Log;
        log?.BeginUpdate();
        try
        {
            Frame(input, title, color, clear, space, showCursor, vSync, enableKeyboardShortcuts, enabled, backgroundFps, out isOpen, out renderTime);
        }
        finally
        {
            log?.EndUpdate();
        }
    }

    void Frame(ILayer? input, string title, Color4 color, bool clear, CommonSpace space, bool showCursor, bool vSync,
        bool enableKeyboardShortcuts, bool enabled, float backgroundFps, out bool isOpen, out float renderTime)
    {
        renderTime = 0;
        Capture.Tick(_logger); // a screenshot onto the clipboard; a request no frame takes (closed, minimized, not enabled) is dropped, logged
        _window.Log?.BeginStep();
        LinuxApplication.Pump();
        _window.Log?.EndPump();
        _spaceLayer.Update(input, out var spaced, space);
        _spaced = input != null ? spaced : null;
        _enableKeyboardShortcuts = enableKeyboardShortcuts;
        _window.Title = WindowTitle.Choose(title, _defaultTitle ??= WindowTitle.ForLinux(_window.Gpu.Api, _window.Gpu.Renderer, LinuxApplication.VideoDriver));
        _window.VSync = vSync;
        _window.ShowCursor = showCursor;
        _window.Update();

        isOpen = _window.IsOpen;
        if (isOpen != _wasOpen)
        {
            _wasOpen = isOpen;
            _logger.LogInformation(isOpen ? "Window \"{Title}\" shown again" : "Window \"{Title}\" closed", _window.Title);
            if (!isOpen)
                _pacing.Release(); // the patch's own rate again
        }
        if (!isOpen)
            return;
        UpdateInfo(vSync);
        if (_window.FullScreen != _wasFullScreen)
        {
            _wasFullScreen = _window.FullScreen;
            _logger.LogInformation("Full screen {State}", _wasFullScreen ? "on" : "off");
        }
        // Background FPS while no window of the app is in the foreground; timer catch-up with VSync
        _window.Log?.BeginStep();
        _pacing.Update(LinuxApplication.IsActive && _window.IsVisible, backgroundFps, vSync, _window.CanDraw, _info.RefreshRate);
        _window.Log?.EndPacing();
        if (!enabled)
        {
            _stopwatch.Reset();
            return;
        }
        var surface = _window.BeginFrame();
        _frameErrors.Report(_window.FrameError);
        if (surface == null)
            return;
        _stopwatch.StartRender();
        var canvas = surface.Canvas;
        var saveCount = canvas.Save();
        try
        {
            canvas.ResetMatrix();
            if (clear)
                canvas.Clear(new SKColor(ToByte(color.R), ToByte(color.G), ToByte(color.B), ToByte(color.A)));
            ref readonly var entry = ref _callerInfos.Get(surface, _window.SizeInPixels, _window.Scaling, space, _window.Gpu.GRContext, _spaceLayer);
            _lastCallerInfo = entry.Base;
            if (input != null)
            {
                canvas.SetMatrix(entry.Spaced.Transformation);
                input.Render(entry.Spaced);
                ImGuiFontHook.AfterRender(input, _logger); // VL.ImGui.CrossPlatform's font swap, when loaded
            }
            _window.Log?.EndLayer();
        }
        catch (Exception e)
        {
            RuntimeGraph.ReportException(e, _appHost);
        }
        finally
        {
            canvas.RestoreToCount(saveCount);
        }
        PerfMeter.Draw(surface.Canvas, _window.Scaling); // F2
        Capture.AfterRender(surface, _window.Title, _logger); // Ctrl+2 / Shift+Ctrl+2: the PNG of this frame
        AfterRender?.Invoke(surface);
        _window.EndFrame();
        _stopwatch.EndRender();
        renderTime = _stopwatch.RenderTime;
    }

    /// <summary>Test hook: called with the frame's surface after the layer drew into it, before it is presented.</summary>
    internal Action<SKSurface>? AfterRender { get; set; }

    static bool s_cursorNoteLogged;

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
        var gpu = _window.Gpu;
        _info = new RendererInfo(RendererInfo.OperatingSystemName(), $"SDL {Sdl.Version()} ({LinuxApplication.VideoDriver})",
            $"{gpu.Api} (EGL), {gpu.Version}", gpu.Renderer, pixels, size, scale, "RGB 8 bit", "sRGB", vSync, hz, RendererInfo.SkiaVersions());
        if (ReferenceEquals(i, RendererInfo.None))
        {
            _logger.LogInformation("Window \"{Title}\" opened: {Info}", _window.Title, _info.ToString().Replace(Environment.NewLine, "; "));
            if (LinuxApplication.CursorNote is { } note && !s_cursorNoteLogged)
            {
                s_cursorNoteLogged = true;
                _logger.LogInformation("Cursor: {Note}", note);
            }
        }
        else if (scale != i.Scaling || hz != i.RefreshRate)
            _logger.LogInformation("Screen changed: scale {Scale}, {Hz} Hz, {Width} x {Height} px", scale, hz, pixels.X, pixels.Y);
        else if (vSync != i.VSync)
            _logger.LogInformation("VSync {State}", vSync ? "on" : "off");
    }

    void OnNotification(INotification n)
    {
        using var _ = _appHost.MakeCurrentIfNone();
        try
        {
            if (Shortcuts.Handle(_window, n, _enableKeyboardShortcuts))
                return;
            var layer = _spaced;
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

    static byte ToByte(float v) => (byte)Math.Clamp(MathF.Round(v * 255f), 0f, 255f);

    public void Dispose()
    {
        _pacing.Release();
        _subscription.Dispose();
        PerfMeter.Dispose();
        Capture.WaitForSave(TimeSpan.FromSeconds(2)); // a screenshot taken just before the app ends is still written
        _window.Dispose();
    }
}
