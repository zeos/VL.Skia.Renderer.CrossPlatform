using System.ComponentModel;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Core.Commands;
using VL.Core.Import;
using VL.Lang.PublicAPI;
using VL.Lib.IO;
using Microsoft.Extensions.Logging;
using VL.Model;
using VL.Lib.Reactive;
using VL.Skia.Renderer.CrossPlatform.Logging;
using VL.Skia.Renderer.CrossPlatform.Windows;
using VL.Skia.Renderer.CrossPlatform.Mac;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// Renders a Layer into a native window with the GPU (Metal on macOS, OpenGL ES on Linux, OpenGL ES on ANGLE (Direct3D 11) on Windows). The cross-platform counterpart of VL.Skia's
/// Renderer: same Clear, Color and Space behaviour, mouse and keyboard notifications go into the layer, so cameras and
/// UI work as there. Works in exported console apps: the app stays alive while the window is open.
/// </summary>
[ProcessNode(Name = "Renderer (Cross-Platform)")]
[Single, Serial]
public sealed class RendererNode : IDisposable
{
    readonly AppHost _appHost;
    readonly ConsoleMirrorLogger _logger;
    readonly MacRenderer? _mac;
    readonly Linux.LinuxRenderer? _linux;
    readonly WindowsRenderer? _windows;
    readonly HeadlessWindow? _headless;
    IDisposable? _keepAlive;
    readonly BoundsSaver? _boundsSaver;
    readonly IDisposable? _alwaysOnTopSubscription;
    readonly BoundsNotifier _boundsNotifier = new();
    readonly IDisposable? _showsWindow;

    /// <param name="nodeContext"></param>
    /// <param name="bounds">Initial client bounds in DIP from the top left of the primary screen. Empty: 600x400, centered.</param>
    /// <param name="saveBounds">Editor: the window's bounds go into the Bounds pin of the document when the window was
    /// moved or resized (as VL.Skia's Renderer). Nothing in an export.</param>
    /// <param name="boundToDocument">Editor: closing the window closes the document of the patch. Nothing in an export.</param>
    /// <param name="dialogIfDocumentChanged">With Bound to Document: ask to save a changed document before closing it.</param>
    /// <param name="alwaysOnTop">The window stays above all other windows, as a channel (as VL.Skia's Renderer): the patch
    /// sets it, Ctrl+T (macOS: Cmd+T) toggles it and writes it back.</param>
    public RendererNode(NodeContext nodeContext, RectangleF bounds = default,
        [Pin(Name = "Save Bounds", Visibility = PinVisibility.Optional)][DefaultValue(true)] bool saveBounds = true,
        [Pin(Name = "Bound to Document", Visibility = PinVisibility.Optional)] bool boundToDocument = false,
        [Pin(Name = "Dialog If Document Changed", Visibility = PinVisibility.Optional)] bool dialogIfDocumentChanged = false,
        [Pin(Name = "Always On Top", Visibility = PinVisibility.Optional)] IChannel<bool>? alwaysOnTop = null)
    {
        _appHost = nodeContext.AppHost;
        _logger = ConsoleMirrorLogger.Create<RendererNode>(_appHost);
        // Each platform opens its own window: macOS (MacRenderer: AppKit, Metal), Linux (LinuxRenderer: SDL 3, EGL),
        // Windows (WindowsRenderer: Win32 and ANGLE on VL.Skia's render context, no WinForms), in the editor and in
        // exports. If the window cannot open the node says why and stays inert.
        // With VL_SKIA_HEADLESS naming a folder, no window: frames drawn off screen, some saved there (HeadlessWindow).
        if (HeadlessWindow.Folder is { } headless)
        {
            _headless = new HeadlessWindow(nodeContext, headless, bounds, _logger);
            return;
        }
        try
        {
            if (OperatingSystem.IsMacOS())
                _mac = new MacRenderer(_appHost, _logger, bounds); // no Metal device, no window server (SSH), not on the main thread
            else if (OperatingSystem.IsLinux())
                _linux = new Linux.LinuxRenderer(_appHost, _logger, bounds); // no display (X11, Wayland, DRM), no GL ES 3, no libSDL3
            else if (OperatingSystem.IsWindows())
                _windows = new WindowsRenderer(_appHost, _logger, bounds); // Windows 10 1703 or later, VL.Skia's render context (ANGLE)
            if (_mac != null || _linux != null || _windows != null)
                _keepAlive = _appHost.KeepAlive(); // a console export ends when nothing keeps it alive
            if (alwaysOnTop != null && Window is { } window)
            {
                window.AlwaysOnTop = alwaysOnTop.Value;
                _alwaysOnTopSubscription = alwaysOnTop.Subscribe(v =>
                {
                    if (Window is { } w)
                        w.AlwaysOnTop = v;
                });
                if (Shortcuts is { } s)
                    s.AlwaysOnTop = alwaysOnTop;
            }
            if (!_appHost.IsExported && IDevSession.Current is { } session && Window is { } w)
            {
                // The editor only, as VL.Skia's Renderer: bounds into the document, closing closes the document
                var stack = nodeContext.Path.Stack;
                // closing hides the window on macOS and Linux: Show Window in the node's menu brings it back
                _showsWindow = session.RegisterNode(new ShowsWindow(nodeContext, w));
                if (saveBounds)
                    _boundsSaver = new BoundsSaver(b => session.CurrentSolution.SetPinValue(stack, "Bounds", b).Confirm(SolutionUpdateKind.DontCompile));
                if (boundToDocument)
                    w.CloseRequested = () =>
                    {
                        var before = SessionNodes.CurrentSolution;
                        // the same solution back: nothing was closed (the dialog was cancelled), the window stays open
                        return SessionNodes.CloseDocumentOfNode(stack.LastOrDefault(), dialogIfDocumentChanged) == before;
                    };
            }
            if (Shortcuts is { } keys && PerfMeter is { } meter && Capture is { } capture)
            {
                keys.TogglePerfMeter = () => meter.Visible = !meter.Visible;
                // Ctrl+2: the next frame onto the clipboard, Shift+Ctrl+2 into the Pictures folder, on every system
                keys.Screenshot = capture.Request;
            }
            if (Shortcuts is { } shortcuts && !_appHost.IsExported)
            {
                // Ctrl+1 / the editor's "one up" key: the patch of this node, as VL.Skia's Renderer
                var node = nodeContext.Path;
                shortcuts.ShowPatch = () => SessionNodes.ShowPatchOfNode(node, false);
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, OperatingSystem.IsWindows() ? "Renderer (Cross-Platform) could not open its window on Windows: {Reason}"
                : OperatingSystem.IsLinux() ? "Renderer (Cross-Platform) could not open its window on Linux: {Reason}"
                : "Renderer (Cross-Platform) could not open its window: {Reason}", e.Message);
        }
    }

    /// <summary>Test hook: called with the frame's surface after the layer drew into it, before it is presented.</summary>
    internal Action<SKSurface>? AfterRender
    {
        get => _mac?.AfterRender ?? _linux?.AfterRender ?? _windows?.AfterRender;
        set
        {
            if (_mac != null)
                _mac.AfterRender = value;
            if (_linux != null)
                _linux.AfterRender = value;
            if (_windows != null)
                _windows.AfterRender = value;
        }
    }

    /// <summary>The native window (null when it could not open).</summary>
    public SkiaWindow? Window => (SkiaWindow?)_mac?.Window ?? (SkiaWindow?)_linux?.Window ?? _windows?.Window;

    /// <summary>The window's mouse (pixels of the client area).</summary>
    public Mouse Mouse => _mac?.Mouse ?? _windows?.Mouse ?? _linux?.Mouse ?? Mouse.Empty;

    /// <summary>The window's keyboard.</summary>
    public Keyboard Keyboard => _mac?.Keyboard ?? _windows?.Keyboard ?? _linux?.Keyboard ?? Keyboard.Empty;

    /// <summary>What the renderer runs on: OS, windowing, graphics backend and GPU, sizes, color format, VSync, display
    /// refresh rate, Skia version. A new object only when something changed; ToString gives a readable summary.</summary>
    public RendererInfo Info => _mac?.Info ?? _windows?.Info ?? _linux?.Info ?? RendererInfo.None;

    KeyboardShortcuts? Shortcuts => _mac?.Shortcuts ?? _linux?.Shortcuts ?? _windows?.Shortcuts;

    /// <summary>The F2 performance meter (null without a window).</summary>
    internal PerfMeterOverlay? PerfMeter => _mac?.PerfMeter ?? _linux?.PerfMeter ?? _windows?.PerfMeter;

    /// <summary>The Ctrl+2 / Shift+Ctrl+2 screenshot of the next frame (null without a window).</summary>
    internal FrameCapture? Capture => _mac?.Capture ?? _linux?.Capture ?? _windows?.Capture;

    /// <summary>A notification each time the window moves, is resized or changes its scale, and the latest one at once
    /// on subscribing (VL.Skia's Form Bounds Notifications, with our Window in place of the Form). Nothing is allocated in
    /// frames without a change.</summary>
    [Pin(Name = "Bounds Notifications", Visibility = PinVisibility.Optional)]
    public IObservable<WindowBoundsNotification> BoundsNotifications => _boundsNotifier.Notifications;

    /// <summary>The client area in the space the layer is drawn in, as VL.Skia's Renderer gives it: 2 high around the center in
    /// Normalized, from the top left in DIP Top Left. Empty before the first frame and once the window is closed. Where the
    /// window lies on the screen, in DIP, is Client Bounds of Window.</summary>
    public RectangleF ClientBounds { get; private set; }

    readonly SpaceBounds _spaceBounds = new();

    /// <param name="input">The layer to show.</param>
    /// <param name="title">Window title. Left at "Skia" (or empty): "Skia.CrossPlatform (OS / accelerator / windowing)".</param>
    /// <param name="color">Clear color.</param>
    /// <param name="clear">Clear with Color before drawing the layer.</param>
    /// <param name="space">The space the layer is drawn in, as in VL.Skia's Renderer.</param>
    /// <param name="showCursor">Show the mouse cursor over the window.</param>
    /// <param name="vSync">Present in sync with the display.</param>
    /// <param name="commands">Commands bound to keys, executed before the layer gets the key (as VL.Skia's Renderer).</param>
    /// <param name="enableKeyboardShortcuts">F11 or Alt+Enter toggle full screen (Ctrl+Cmd+F always does), Ctrl+T (macOS: Cmd+T)
    /// Always On Top, Ctrl+2 (macOS: Cmd+2) a screenshot onto the clipboard, with Shift into a file, F2 the performance
    /// meter, Ctrl+1 shows the patch (editor), and the editor's commands.</param>
    /// <param name="enabled">Render. When off the window keeps its last image and still delivers input.</param>
    /// <param name="backgroundFps">Frame rate of the whole app while it is in the background: the app inactive, or the
    /// window minimized or covered. -1: the same as in the foreground (MainLoop).</param>
    /// <param name="logToConsole">Log messages (Information and above) also go to the console (stdout), for exported apps.</param>
    /// <param name="isOpen">False once the user closed the window.</param>
    /// <param name="renderTime">Time to draw the layer, send it to the GPU and present the frame, in µs.</param>
    public void Update(
        ILayer? input,
        [DefaultValue("Skia")] string title,
        [DefaultValue(typeof(Color4), "R:0 G:0 B:0 A:1")] Color4 color,
        [DefaultValue(true)] bool clear,
        CommonSpace space,
        [DefaultValue(true)] bool showCursor,
        [DefaultValue(true)] bool vSync,
        [Pin(Visibility = PinVisibility.Optional)] ICommandList? commands,
        [DefaultValue(true)] bool enableKeyboardShortcuts,
        [DefaultValue(true)] bool enabled,
        [Pin(Name = "Background FPS", Visibility = PinVisibility.Optional)][DefaultValue(-1f)] float backgroundFps,
        [Pin(Name = "Log To Console", Visibility = PinVisibility.Optional)][DefaultValue(true)] bool logToConsole,
        out bool isOpen,
        out float renderTime)
    {
        renderTime = 0;
        isOpen = false;
        _logger.Enabled = logToConsole; // this renderer's messages only: another renderer's pin does not change them
        if (Shortcuts is { } shortcuts)
            shortcuts.Commands = commands;
        if (_headless != null)
        {
            _headless.Update(input, color, clear, space, enabled, out renderTime);
            ClientBounds = _spaceBounds.Of(_headless.Size, 1, space);
            isOpen = true;
            return;
        }
        if (_mac != null)
            _mac.Update(input, title, color, clear, space, showCursor, vSync, enableKeyboardShortcuts, enabled, backgroundFps, out isOpen, out renderTime);
        else if (_linux != null)
            _linux.Update(input, title, color, clear, space, showCursor, vSync, enableKeyboardShortcuts, enabled, backgroundFps, out isOpen, out renderTime);
        else if (_windows != null)
            _windows.Update(input, title, color, clear, space, showCursor, vSync, enableKeyboardShortcuts, enabled, backgroundFps, out isOpen, out renderTime);
        else
            return;
        ClientBounds = isOpen && Window is { } open ? _spaceBounds.Of(open.SizeInPixels, open.Scaling, space) : default;
        if (isOpen && Window is { } window)
        {
            _boundsNotifier.Update(window);
            _boundsSaver?.Update(window.ClientBounds, window.FullScreen, FrameLog.Now());
        }
        UpdateKeepAlive(isOpen);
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

    public void Dispose()
    {
        _showsWindow?.Dispose();
        _alwaysOnTopSubscription?.Dispose();
        _boundsNotifier.Dispose();
        _headless?.Dispose();
        _mac?.Dispose();
        _linux?.Dispose();
        _windows?.Dispose();
        _keepAlive?.Dispose();
        _keepAlive = null;
    }

    /// <summary>The command the editor offers in the node's menu, as a plugin offers Show UI: Show Window, while the window
    /// is closed (hidden), shows it again.</summary>
    sealed class ShowsWindow(NodeContext nodeContext, SkiaWindow window) : FactoryBasedVLNode(nodeContext), IHasCommands, ICommand
    {
        IEnumerable<(string Name, ICommand Command)> IHasCommands.Commands => [("Show Window", this)];
        public bool IsEnabled => !window.IsOpen;
        public void Execute() => window.Show();
    }
}
