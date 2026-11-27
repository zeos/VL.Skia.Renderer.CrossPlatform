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

    /// <param name="nodeContext"></param>
    /// <param name="bounds">Initial client bounds in DIP from the top left of the primary screen. Empty: 600x400, centered.</param>
    public RendererNode(NodeContext nodeContext, RectangleF bounds = default)
    {
        _nodeContext = nodeContext;
        _appHost = nodeContext.AppHost;
        if (!OperatingSystem.IsMacOS())
        {
            // Windows and Linux come later (on Windows VL.Skia's Renderer does the job): stay inert so patches using
            // this node still open in the editor there
            _subscription = System.Reactive.Disposables.Disposable.Empty;
            _disposed = true;
            return;
        }
        _native = new MacWindow(_appHost, bounds, "Skia");
        _subscription = _window.Notifications.Subscribe(OnNotification);
        _window.LiveResize = OnLiveResize;
        _keepAlive = _appHost.KeepAlive();
    }

    /// <summary>Test hook: called with the frame's surface after the layer drew into it, before it is presented.</summary>
    internal Action<SKSurface>? AfterRender { get; set; }

    /// <summary>The native window (null where the node does not run yet: Windows, Linux).</summary>
    public SkiaWindow? Window => _native;

    /// <summary>The window's mouse (pixels of the client area).</summary>
    public Mouse Mouse => _native?.Mouse ?? Mouse.Empty;

    /// <summary>The window's keyboard.</summary>
    public Keyboard Keyboard => _native?.Keyboard ?? Keyboard.Empty;

    /// <summary>The client area in DIP, from the top left of the primary screen.</summary>
    public RectangleF ClientBounds => _native is { IsOpen: true } w ? w.ClientBounds : default;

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
        _enabled = enabled;

        _spaceLayer.Update(input, out var spaced, space);
        _layer = input != null ? spaced : null;
        (_input, _color, _clear, _spaceKind) = (input, color, clear, space);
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
            if (RenderFrame())
                renderTime = _stopwatch.RenderTime;
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>Draws the current layer into the next drawable and presents it. Inside an autorelease pool.</summary>
    bool RenderFrame()
    {
        var surface = _window.BeginFrame(out var drawable);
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
