using Microsoft.Extensions.Logging;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Lib.Animation;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Model;

namespace VL.Skia.Renderer.CrossPlatform.Windows;

/// <summary>
/// Renderer (Cross-Platform) on Windows without WinForms: a <see cref="Win32Window"/> on the app's VL.Skia render
/// context (ANGLE, Direct3D 11) and its frame: pump the messages (console app), clear, draw the layer in its space,
/// present. Same pins and behaviour as on the Mac and Linux (Clear, Color, Space, F11 or Alt+Enter for full screen,
/// notifications into the layer, Background FPS, timer catch-up with a phase lock to DWM's vblanks). A frame allocates
/// nothing.
/// </summary>
internal sealed class WindowsRenderer : IDisposable, Win32Window.IFrameDrawer
{
    string? _defaultTitle, _titleRenderer; // the descriptive window title (Title pin left at its default) and the GPU it names
    readonly AppHost _appHost;
    readonly ILogger _logger;
    readonly Win32Window _window;
    readonly SetSpaceUpstream2 _spaceLayer = new();
    readonly CallerInfoCache _callerInfos = new();
    readonly RenderStopwatch _stopwatch = new();
    readonly IDisposable _subscription;
    readonly RendererPacing _pacing;
    readonly FrameErrorLog _frameErrors;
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
    (ILayer? Input, Color4 Color, bool Clear, CommonSpace Space) _frame; // what Draw draws, during Render

    public WindowsRenderer(AppHost appHost, ILogger logger, RectangleF bounds)
    {
        _appHost = appHost;
        _logger = logger;
        var provider = appHost.GetRenderContextProvider();
        _window = new Win32Window(provider.GetRenderContext, provider.OnDeviceLost, bounds, "Skia");
        Capture.Clipboard = png => WindowsClipboard.SetPng(_window.Handle, png);
        try
        {
            _subscription = _window.Notifications.Subscribe(OnNotification);
            _pacing = new RendererPacing(appHost.Services.GetService(typeof(IFrameClock)) as IFrameClock, logger);
            _frameErrors = new FrameErrorLog(logger, "The window");
        }
        catch
        {
            _window.Dispose(); // no window left behind by a node that could not start
            throw;
        }
    }

    public Win32Window Window => _window;
    public Mouse Mouse => _window.Mouse;
    public Keyboard Keyboard => _window.Keyboard;
    public RendererInfo Info => _info;
    public bool IsOpen => _window.IsOpen;
    public RectangleF ClientBounds => _window.IsOpen ? _window.ClientBounds : default;

    /// <summary>Test hook: called with the frame's surface after the layer drew into it, before it is presented.</summary>
    internal Action<SKSurface>? AfterRender { get; set; }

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
        var updateStart = FrameLog.Now();
        _window.Log?.BeginStep();
        WindowsApplication.Pump();
        _window.Log?.EndPump();
        _spaceLayer.Update(input, out var spaced, space);
        _spaced = input != null ? spaced : null;
        _enableKeyboardShortcuts = enableKeyboardShortcuts;
        if (!ReferenceEquals(_titleRenderer, _window.Renderer))
            (_titleRenderer, _defaultTitle) = (_window.Renderer, WindowTitle.ForWindows(_window.Renderer)); // the GPU is known after the first frame
        _window.Title = WindowTitle.Choose(title, _defaultTitle!);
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
        // Background FPS while no window of the app is in the foreground; timer catch-up with VSync, phase locked to
        // DWM's vblanks (the composition clock is the QPC, as FrameLog.Now on Windows)
        // DWM's last vblank is old while it composes nothing (an idle desktop): the vblank grid goes on from it
        // DWM's timing is the primary screen's: no phase lock for a window on a screen with another rate
        var lastVsync = Win32.DwmTiming.TryGet(out var vblank, out var period, out var dwmRate)
            && Math.Abs(dwmRate - _window.RefreshRate) < 1
            ? vblank + Math.Floor((updateStart - vblank) / period) * period : 0;
        _window.Log?.BeginStep();
        var phase = _pacing.Update(WindowsApplication.IsActive && _window.IsVisible, backgroundFps, vSync, _window.CanDraw,
            _info.RefreshRate, updateStart, lastVsync);
        _window.Log?.EndPacing();
        _window.Log?.SetPhase(phase);
        if (!enabled)
        {
            _stopwatch.Reset();
            return;
        }
        _frame = (input, color, clear, space);
        _stopwatch.StartRender();
        var drawn = _window.Render(this);
        _frame = default;
        _frameErrors.Report(_window.FrameError);
        if (!drawn)
            return;
        _stopwatch.EndRender();
        renderTime = _stopwatch.RenderTime;
    }

    void Win32Window.IFrameDrawer.Draw(SKSurface surface)
    {
        var (input, color, clear, space) = _frame;
        var canvas = surface.Canvas;
        var saveCount = canvas.Save();
        try
        {
            canvas.ResetMatrix();
            if (clear)
                canvas.Clear(new SKColor(ToByte(color.R), ToByte(color.G), ToByte(color.B), ToByte(color.A)));
            ref readonly var entry = ref _callerInfos.Get(surface, _window.SizeInPixels, _window.Scaling, space, _window.Context!.SkiaContext, _spaceLayer);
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
            && i.VSync == vSync && i.RefreshRate == hz && (i.Device.Length > 0 || _window.Renderer.Length == 0))
            return;
        _info = new RendererInfo(RendererInfo.OperatingSystemName(), "Win32", "OpenGL ES (ANGLE, Direct3D 11, VL.Skia's render context)",
            _window.Renderer, pixels, size, scale, "RGBA 8 bit", "sRGB", vSync, hz, RendererInfo.SkiaVersions());
        if (ReferenceEquals(i, RendererInfo.None))
            _logger.LogInformation("Window \"{Title}\" opened: {Info}", _window.Title, _info.ToString().Replace(Environment.NewLine, "; "));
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
                CallerInfo.Default.Canvas, _window.Context?.SkiaContext, _window.Scaling);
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
