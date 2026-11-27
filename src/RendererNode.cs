using System.ComponentModel;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Core.Import;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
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
    readonly MacWindow _window;
    readonly SetSpaceUpstream2 _space = new();
    readonly RenderStopwatch _stopwatch = new();
    readonly IDisposable _subscription;
    readonly CallerInfoCache _callerInfos = new();
    IDisposable? _keepAlive;
    ILayer? _layer;
    CallerInfo? _lastCallerInfo;
    bool _enableKeyboardShortcuts = true;
    bool _disposed;

    /// <param name="nodeContext"></param>
    /// <param name="bounds">Initial client bounds in DIP from the top left of the primary screen. Empty: 600x400, centered.</param>
    public RendererNode(NodeContext nodeContext, RectangleF bounds = default)
    {
        _nodeContext = nodeContext;
        _appHost = nodeContext.AppHost;
        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("Renderer (Cross-Platform) runs on macOS for now; use VL.Skia's Renderer on Windows");
        _window = new MacWindow(_appHost, bounds, "Skia");
        _subscription = _window.Notifications.Subscribe(OnNotification);
        _keepAlive = _appHost.KeepAlive();
    }

    /// <summary>Test hook: called with the frame's surface after the layer drew into it, before it is presented.</summary>
    internal Action<SKSurface>? AfterRender { get; set; }

    /// <summary>The native window.</summary>
    public SkiaWindow Window => _window;

    /// <summary>The window's mouse (pixels of the client area).</summary>
    public Mouse Mouse => _window.Mouse;

    /// <summary>The window's keyboard.</summary>
    public Keyboard Keyboard => _window.Keyboard;

    /// <summary>The client area in DIP, from the top left of the primary screen.</summary>
    public RectangleF ClientBounds => _window.IsOpen ? _window.ClientBounds : default;

    /// <param name="input">The layer to show.</param>
    /// <param name="title">Window title.</param>
    /// <param name="color">Clear color.</param>
    /// <param name="clear">Clear with Color before drawing the layer.</param>
    /// <param name="space">The space the layer is drawn in, as in VL.Skia's Renderer.</param>
    /// <param name="showCursor">Show the mouse cursor over the window.</param>
    /// <param name="vSync">Present in sync with the display.</param>
    /// <param name="enableKeyboardShortcuts">F11 or Alt+Enter toggle full screen (Ctrl+Cmd+F always does).</param>
    /// <param name="enabled">Render. When off the window keeps its last image and still delivers input.</param>
    /// <param name="isOpen">False once the user closed the window.</param>
    /// <param name="renderTime">Time to draw the layer in µs.</param>
    public void Update(
        ILayer? input,
        [DefaultValue("Skia")] string title,
        Color4 color,
        [DefaultValue(true)] bool clear,
        CommonSpace space,
        [DefaultValue(true)] bool showCursor,
        [DefaultValue(true)] bool vSync,
        [DefaultValue(true)] bool enableKeyboardShortcuts,
        [DefaultValue(true)] bool enabled,
        out bool isOpen,
        out float renderTime)
    {
        renderTime = 0;
        isOpen = false;
        if (_disposed)
            return;

        _space.Update(input, out var spaced, space);
        _layer = input != null ? spaced : null;
        _enableKeyboardShortcuts = enableKeyboardShortcuts;

        var pool = objc_autoreleasePoolPush();
        try
        {
            MacApplication.Pump();
            _window.Update();
            _window.Title = title ?? "";
            _window.VSync = vSync;
            _window.ShowCursor = showCursor;
            UpdateKeepAlive();

            isOpen = _window.IsOpen;
            if (!enabled || !isOpen)
            {
                _stopwatch.Reset();
                return;
            }

            var surface = _window.BeginFrame(out var drawable);
            if (surface == null)
                return;
            _stopwatch.StartRender();
            var canvas = surface.Canvas;
            var saveCount = canvas.Save();
            try
            {
                canvas.ResetMatrix();
                if (clear)
                    canvas.Clear(ToSKColor(color));
                var callerInfo = _lastCallerInfo = _callerInfos.Get(surface, _window.SizeInPixels, _window.Scaling, _window.Gpu.GRContext);
                _layer?.Render(callerInfo);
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
            renderTime = _stopwatch.RenderTime;
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    // The export stays alive while the window is open; closing it lets the app end (as closing VL.Skia's Renderer
    // window ends a Windows export)
    void UpdateKeepAlive()
    {
        if (_window.IsOpen && _keepAlive == null)
            _keepAlive = _appHost.KeepAlive();
        else if (!_window.IsOpen && _keepAlive != null)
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
        if (_disposed)
            return;
        _disposed = true;
        _subscription.Dispose();
        _window.Dispose();
        _keepAlive?.Dispose();
        _keepAlive = null;
    }

    /// <summary>
    /// One CallerInfo per drawable surface: rebuilt only when the size or scale changes, so a frame does not allocate.
    /// </summary>
    sealed class CallerInfoCache
    {
        readonly SKSurface?[] _surfaces = new SKSurface?[4];
        readonly CallerInfo?[] _infos = new CallerInfo?[4];
        Int2 _size;
        float _scale;

        public CallerInfo Get(SKSurface surface, Int2 size, float scale, GRContext context)
        {
            if (size != _size || scale != _scale)
            {
                Array.Clear(_surfaces);
                Array.Clear(_infos);
                (_size, _scale) = (size, scale);
            }
            for (int i = 0; i < _surfaces.Length; i++)
            {
                if (ReferenceEquals(_surfaces[i], surface))
                    return _infos[i]!;
                if (_surfaces[i] == null)
                {
                    _surfaces[i] = surface;
                    return _infos[i] = CallerInfo.InRenderer(size.X, size.Y, surface, context, scale);
                }
            }
            Array.Clear(_surfaces);
            Array.Clear(_infos);
            _surfaces[0] = surface;
            return _infos[0] = CallerInfo.InRenderer(size.X, size.Y, surface, context, scale);
        }
    }
}
