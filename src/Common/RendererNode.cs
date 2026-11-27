using System.ComponentModel;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Core.Import;
using VL.Lib.IO;
using Microsoft.Extensions.Logging;
using VL.Model;
using VL.Skia.CrossPlatform.Logging;
using VL.Skia.CrossPlatform.Windows;
using VL.Skia.CrossPlatform.Mac;

namespace VL.Skia.CrossPlatform;

/// <summary>
/// Renders a Layer into a native window with the GPU (Metal on macOS, OpenGL ES on Linux, OpenGL ES on ANGLE (Direct3D 11) on Windows). The cross-platform counterpart of VL.Skia's
/// Renderer: same Clear, Color and Space behaviour, mouse and keyboard notifications go into the layer, so cameras and
/// UI work as there. Works in exported console apps: the app stays alive while the window is open.
/// </summary>
[ProcessNode(Name = "Renderer (Cross-Platform)")]
public sealed class RendererNode : IDisposable
{
    readonly AppHost _appHost;
    readonly ILogger _logger;
    readonly MacRenderer? _mac;
    readonly Linux.LinuxRenderer? _linux;
    readonly WindowsRenderer? _windows;
    readonly VLSkiaRenderer? _vlSkia;
    readonly SetSpaceUpstream2 _spaceLayer = new(); // VL.Skia's renderer window gets the layer in its space
    IDisposable? _keepAlive;
    bool _windowsWasOpen;

    /// <param name="nodeContext"></param>
    /// <param name="bounds">Initial client bounds in DIP from the top left of the primary screen. Empty: 600x400, centered.</param>
    public RendererNode(NodeContext nodeContext, RectangleF bounds = default)
    {
        _appHost = nodeContext.AppHost;
        _logger = ConsoleMirrorLogger.Create<RendererNode>(_appHost);
        // Each platform opens its own window: macOS (MacRenderer: AppKit, Metal), Linux (LinuxRenderer: SDL 3, EGL),
        // Windows (WindowsRenderer: Win32 and ANGLE, no WinForms; or VLSkiaRenderer: VL.Skia's own renderer window, see
        // UseVLSkiaWindow). If the window cannot open the node says why and stays inert.
        try
        {
            if (OperatingSystem.IsMacOS())
                _mac = new MacRenderer(_appHost, _logger, bounds); // no Metal device, no window server (SSH), not on the main thread
            else if (OperatingSystem.IsLinux())
                _linux = new Linux.LinuxRenderer(_appHost, _logger, bounds); // no display (X11, Wayland, DRM), no GL ES 3, no libSDL3
            else if (OperatingSystem.IsWindows() && UseVLSkiaWindow())
            {
                _vlSkia = new VLSkiaRenderer(nodeContext, bounds);
                _logger.LogInformation("Renderer (Cross-Platform) on Windows: VL.Skia's renderer window{Pump}", _vlSkia.PumpsMessages ? " (pumps the window messages: console app)" : "");
            }
            else if (OperatingSystem.IsWindows())
                _windows = new WindowsRenderer(_appHost, _logger, bounds); // Windows 10 1703 or later, VL.Skia's render context (ANGLE)
            if (_mac != null || _linux != null || _windows != null || _vlSkia != null)
                _keepAlive = _appHost.KeepAlive(); // a console export ends when nothing keeps it alive
        }
        catch (Exception e)
        {
            _logger.LogError(e, OperatingSystem.IsWindows() ? "Renderer (Cross-Platform) could not open its window on Windows: {Reason}"
                : OperatingSystem.IsLinux() ? "Renderer (Cross-Platform) could not open its window on Linux: {Reason}"
                : "Renderer (Cross-Platform) could not open its window: {Reason}", e.Message);
        }
    }

    /// <summary>
    /// Windows: whether to show VL.Skia's renderer window (WinForms) instead of our own Win32 window.
    /// VL_SKIA_WINDOWS=vlskia or native decides; without it, VL.Skia's window where WinForms runs the message loop (the
    /// vvvv editor, a WinExe export) and ours in console exports, until it is decided whether the editor keeps VL.Skia's.
    /// </summary>
    internal static bool UseVLSkiaWindow() => Environment.GetEnvironmentVariable("VL_SKIA_WINDOWS")?.ToLowerInvariant() switch
    {
        "vlskia" => true,
        "native" => false,
        _ => !WindowsApplication.NeedsPump,
    };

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

    /// <summary>The native window (null with VL.Skia's renderer window on Windows).</summary>
    public SkiaWindow? Window => (SkiaWindow?)_mac?.Window ?? (SkiaWindow?)_linux?.Window ?? _windows?.Window;

    /// <summary>The window's mouse (pixels of the client area).</summary>
    public Mouse Mouse => _mac?.Mouse ?? _windows?.Mouse ?? _vlSkia?.Mouse ?? _linux?.Mouse ?? Mouse.Empty;

    /// <summary>The window's keyboard.</summary>
    public Keyboard Keyboard => _mac?.Keyboard ?? _windows?.Keyboard ?? _vlSkia?.Keyboard ?? _linux?.Keyboard ?? Keyboard.Empty;

    /// <summary>What the renderer runs on: OS, windowing, graphics backend and GPU, sizes, color format, VSync, display
    /// refresh rate, Skia version. A new object only when something changed; ToString gives a readable summary.</summary>
    public RendererInfo Info => _mac?.Info ?? _windows?.Info ?? _vlSkia?.Info ?? _linux?.Info ?? RendererInfo.None;

    /// <summary>The client area in DIP, from the top left of the primary screen.</summary>
    public RectangleF ClientBounds => _mac?.ClientBounds ?? _windows?.ClientBounds
        ?? (_vlSkia is { IsOpen: true } v ? v.ClientBounds : _linux?.ClientBounds ?? default);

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
        if (_mac != null)
            _mac.Update(input, title, color, clear, space, showCursor, vSync, enableKeyboardShortcuts, enabled, backgroundFps, out isOpen, out renderTime);
        else if (_linux != null)
            _linux.Update(input, title, color, clear, space, showCursor, vSync, enableKeyboardShortcuts, enabled, backgroundFps, out isOpen, out renderTime);
        else if (_windows != null)
            _windows.Update(input, title, color, clear, space, showCursor, vSync, enableKeyboardShortcuts, enabled, backgroundFps, out isOpen, out renderTime);
        else if (_vlSkia != null)
        {
            _spaceLayer.Update(input, out var spacedOnWindows, space);
            _vlSkia.Update(input != null ? spacedOnWindows : null, title, color, clear, showCursor, vSync, enableKeyboardShortcuts,
                enabled, out isOpen, out renderTime);
            if (isOpen != _windowsWasOpen)
            {
                _windowsWasOpen = isOpen;
                if (isOpen)
                    _logger.LogInformation("Window \"{Title}\" opened: {Info}", title, _vlSkia.Info.ToString().Replace(Environment.NewLine, "; "));
                else
                    _logger.LogInformation("Window \"{Title}\" closed", title);
            }
        }
        else
            return;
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
        _mac?.Dispose();
        _linux?.Dispose();
        _windows?.Dispose();
        _vlSkia?.Dispose(); // VL.Skia's own node ignores a second Dispose
        _keepAlive?.Dispose();
        _keepAlive = null;
    }
}
