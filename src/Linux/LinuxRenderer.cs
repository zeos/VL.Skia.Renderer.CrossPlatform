using Microsoft.Extensions.Logging;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Model;

namespace VL.Skia.CrossPlatform.Linux;

/// <summary>
/// Renderer (Cross-Platform) on Linux: a <see cref="LinuxWindow"/> (SDL 3, EGL, OpenGL ES 3) and its frame: pump the
/// events, clear, draw the layer in its space, present. Same pins and behaviour as on the Mac (Clear, Color, Space, F11
/// or Alt+Enter for full screen, notifications into the layer). A frame allocates nothing.
/// Not yet as on the Mac: frame pacing beyond VSync (timer catch-up, phase lock), Background FPS.
/// </summary>
internal sealed class LinuxRenderer : IDisposable
{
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
    RendererInfo _info = RendererInfo.None;

    public LinuxRenderer(AppHost appHost, ILogger logger, RectangleF bounds)
    {
        _appHost = appHost;
        _logger = logger;
        _window = new LinuxWindow(appHost, bounds, "Skia");
        _subscription = _window.Notifications.Subscribe(OnNotification);
    }

    public LinuxWindow Window => _window;
    public Mouse Mouse => _window.Mouse;
    public Keyboard Keyboard => _window.Keyboard;
    public RendererInfo Info => _info;
    public bool IsOpen => _window.IsOpen;
    public RectangleF ClientBounds => _window.IsOpen ? _window.ClientBounds : default;

    public void Update(ILayer? input, string title, Color4 color, bool clear, CommonSpace space, bool showCursor, bool vSync,
        bool enableKeyboardShortcuts, bool enabled, out bool isOpen, out float renderTime)
    {
        renderTime = 0;
        LinuxApplication.Pump();
        _spaceLayer.Update(input, out var spaced, space);
        _spaced = input != null ? spaced : null;
        _enableKeyboardShortcuts = enableKeyboardShortcuts;
        _window.Title = title ?? "";
        _window.VSync = vSync;
        _window.ShowCursor = showCursor;
        _window.Update();

        isOpen = _window.IsOpen;
        if (isOpen != _wasOpen)
        {
            _wasOpen = isOpen;
            _logger.LogInformation(isOpen ? "Window \"{Title}\" shown again" : "Window \"{Title}\" closed", _window.Title);
        }
        if (!isOpen)
            return;
        UpdateInfo(vSync);
        if (_window.FullScreen != _wasFullScreen)
        {
            _wasFullScreen = _window.FullScreen;
            _logger.LogInformation("Full screen {State}", _wasFullScreen ? "on" : "off");
        }
        if (!enabled)
        {
            _stopwatch.Reset();
            return;
        }
        var surface = _window.BeginFrame();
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
        _window.EndFrame();
        _stopwatch.EndRender();
        renderTime = _stopwatch.RenderTime;
    }

    /// <summary>Test hook: called with the frame's surface after the layer drew into it, before it is presented.</summary>
    internal Action<SKSurface>? AfterRender { get; set; }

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
            if (_enableKeyboardShortcuts && n is KeyDownNotification k
                && ((k.KeyCode == Keys.F11 && k.ModifierKeys == Keys.None) || (k.KeyCode == Keys.Enter && k.ModifierKeys == Keys.Alt)))
            {
                _window.FullScreen = !_window.FullScreen;
                n.Handled = true;
                return;
            }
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
        _subscription.Dispose();
        _window.Dispose();
    }
}
