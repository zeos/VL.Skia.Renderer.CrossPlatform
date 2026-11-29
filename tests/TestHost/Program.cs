using System.Diagnostics;
using Stride.Core.Mathematics;
using TestHost;
using VL.App.ConsoleHost;
using VL.Core;
using VL.Skia;
using VL.Skia.Renderer.CrossPlatform;
using VL.Skia.Renderer.CrossPlatform.Mac;

// Same as Program.Main of a vvvv console export, with a C# "patch" that uses Renderer (Cross-Platform).
// Options:
//   --maxfps N          MainLoop's Max FPS (0: as fast as possible); default 60
//   --seconds N         close the window after N seconds (the app should then end by itself)
//   --quit              (Windows, Linux) hold the app alive as a server would, then Quit at frame 60 (AppQuit): the app must end
//   --title TEXT        the Title pin ("Skia": the descriptive default title)
//   --screenshot PATH   capture the window to PATH after 2 seconds (macOS: screencapture -l; else the drawable read back)
//   --selftest          (macOS) post synthetic AppKit input events and check the notifications the layer gets
//   --lifecycle         (macOS) resize, full screen on/off, close button: the app must end by itself
//   --modal resize|move|simulated (macOS) a synthetic drag on the window's corner or title bar: do frames run during AppKit's loop?
//   --modal menu        (Windows) the window's system menu (DefWindowProc's modal menu loop): do frames run in it?
//   --offscreen [PNG]   Renderer (OffScreen Cross-Platform): Result in the window, readback checks, GPU time 1080p/4K
//                       (Windows, Linux: without a window, only the off-screen renderer)
//   --twowindows        (macOS) a second window: shared GRContext, input per window, pacing, handover
//   --deactivate N      (macOS) the app becomes inactive after N seconds; pacing must not change
//   --fullscreen        (macOS) full screen from frame 30 until 3 s before --seconds ends
//   --shortcuts         (macOS) Cmd+2 and F2 posted into the app's queue: a PNG of the window's size, the meter drawn
//   --empty             draw nothing and log the managed allocations per frame of the renderer itself
//   --space NAME        Normalized (default), DIP, DIPTopLeft, PixelTopLeft
//   --bounds X,Y,W,H    initial client bounds in DIP
//   --togglefullscreen N (Windows, Linux) full screen on and off every N seconds
//   --closeevent N      (Linux) after N seconds SDL gets a close request for the window, as from its close button
//   --slowexit N        (Windows, Linux) the patch takes N seconds to dispose, as an app with a slow shutdown
//   --keepalive N       (Windows, Linux) something holds the app alive (as VL.WebRenderer's server) until N seconds
//                       after the window closed
// An option this system's test patch does not have ends the host with exit code 2.
var options = Options.Parse(args);
Out.Log($"start: pid {Environment.ProcessId}, args [{string.Join(' ', args)}]");
if (options.NotOnThisSystem() is { } unsupported)
{
    Out.Log($"not on this system: {unsupported}");
    return 2;
}
if (!OperatingSystem.IsMacOS() && options.Offscreen != null)
    return HeadlessOffscreen.Run(options);
if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
    return WindowPatch.Run(options);
using (var host = new ConsoleAppHost(c => new Patch(c, options), s => { ((Patch)s).Update(); return s; })
{
    UseHighPrecisionTimer = true,
    IgnoreUnhandledExceptions = false,
})
{
    host.Run();
}
Out.Log($"host ended: exit code {Patch.ExitCode}");
return Patch.ExitCode;

sealed record Options(double MaxFps, double Seconds, string? Screenshot, bool SelfTest, bool Lifecycle, bool Empty, CommonSpace Space, RectangleF Bounds, string? Modal, string? Offscreen, double Deactivate, bool TwoWindows = false, string Title = "Renderer (Cross-Platform) test", bool Quit = false, double ToggleFullScreen = 0, double CloseEvent = 0, double SlowExit = 0, double KeepAlive = 0, bool Shortcuts = false, bool FullScreen = false)
{
    public static Options Parse(string[] args)
    {
        double maxFps = 60, seconds = 0, deactivate = 0; string? shot = null; bool self = false, life = false, empty = false, two = false; string? modal = null, offscreen = null; var title = "Renderer (Cross-Platform) test"; var quit = false; var shortcuts = false; var fullScreen = false; double toggle = 0, closeEvent = 0, slowExit = 0, keepAlive = 0;
        var space = CommonSpace.Normalized; var bounds = default(RectangleF);
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--maxfps": maxFps = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                case "--seconds": seconds = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                case "--screenshot": shot = args[++i]; break;
                case "--selftest": self = true; break;
                case "--empty": empty = true; break;
                case "--twowindows": two = true; break;
                case "--modal": modal = args[++i]; break;
                case "--deactivate": deactivate = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                case "--offscreen": offscreen = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : ""; break;
                case "--lifecycle": life = true; break;
                case "--quit": quit = true; break;
                case "--shortcuts": shortcuts = true; break;
                case "--fullscreen": fullScreen = true; break;
                case "--togglefullscreen": toggle = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                case "--closeevent": closeEvent = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                case "--slowexit": slowExit = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                case "--keepalive": keepAlive = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                case "--title": title = args[++i]; break; // "Skia" or "": the descriptive default title
                case "--space": space = Enum.Parse<CommonSpace>(args[++i]); break;
                case "--bounds":
                    var v = args[++i].Split(',').Select(s => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    bounds = new RectangleF(v[0], v[1], v[2], v[3]);
                    break;
            }
        }
        return new(maxFps, seconds, shot, self, life, empty, space, bounds, modal, offscreen, deactivate, two, title, quit, toggle, closeEvent, slowExit, keepAlive, shortcuts, fullScreen);
    }

    /// <summary>The options given that this system's test patch does not have (null: none), instead of ignoring them.</summary>
    public string? NotOnThisSystem()
    {
        var names = new List<string>();
        if (!OperatingSystem.IsMacOS())
        {
            if (SelfTest) names.Add("--selftest");
            if (Lifecycle) names.Add("--lifecycle");
            if (Modal is "resize" or "move" or "simulated") names.Add($"--modal {Modal}");
            if (Deactivate > 0) names.Add("--deactivate");
            if (TwoWindows) names.Add("--twowindows");
            if (Shortcuts) names.Add("--shortcuts");
            if (FullScreen) names.Add("--fullscreen");
        }
        else
        {
            if (Quit) names.Add("--quit");
            if (ToggleFullScreen > 0) names.Add("--togglefullscreen");
            if (SlowExit > 0) names.Add("--slowexit");
            if (KeepAlive > 0) names.Add("--keepalive");
        }
        if (CloseEvent > 0 && !OperatingSystem.IsLinux()) names.Add("--closeevent");
        if (Modal == "menu" && !OperatingSystem.IsWindows()) names.Add("--modal menu");
        if (Modal is not (null or "resize" or "move" or "simulated" or "menu")) names.Add($"--modal {Modal}");
        return names.Count > 0 ? string.Join(", ", names) : null;
    }
}

sealed class Patch : IDisposable
{
    public static int ExitCode;

    readonly Options _options;
    readonly RendererNode _renderer;
    readonly TestLayer _layer;
    readonly SelfTest? _selfTest;
    readonly ShortcutTest? _shortcuts;
    readonly LifecycleTest? _lifecycle;
    readonly ModalTest? _modal;
    readonly OffscreenTest? _offscreen;
    readonly TwoWindowTest? _twoWindows;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    Stopwatch _sinceCreate = new();
    double _lastFps;
    int _frames, _framesSinceFps;
    bool _shotTaken, _closed, _deactivated;
    long _allocInRenderer;

    public Patch(NodeContext context, Options options)
    {
        _options = options;
        // What MainLoop's Max FPS does: 0 means as fast as possible
        if (context.AppHost.Services.GetService(typeof(VL.Lib.Animation.IFrameClock)) is VL.Lib.Animation.FrameClock clock)
            clock.DesiredTimeDifference = options.MaxFps > 0 ? 1 / options.MaxFps : 0;
        // What the package's initializer does at the start of an export: VL's DIP factor from the main screen's scale
        DipScale.Apply(context.AppHost);
        _sinceCreate = Stopwatch.StartNew();
        _renderer = new RendererNode(context, options.Bounds);
        Out.Log($"renderer created in {_sinceCreate.Elapsed.TotalMilliseconds:F0} ms");
        var window = (MacWindow)_renderer.Window!;
        _layer = new TestLayer(window.DeviceName) { Empty = options.Empty };
        if (options.SelfTest)
            _selfTest = new SelfTest(window, _layer);
        if (options.Shortcuts)
            _shortcuts = new ShortcutTest(_renderer, window);
        if (options.Lifecycle)
            _lifecycle = new LifecycleTest(window);
        if (options.Offscreen != null)
            _offscreen = new OffscreenTest(context, options.Offscreen.Length > 0 ? options.Offscreen : null);
        if (options.Modal != null)
            _modal = new ModalTest(window, options.Modal);
        if (options.TwoWindows)
            _twoWindows = new TwoWindowTest(context, _renderer, _layer);
        Out.Log($"patch Create: window {window.WindowNumber}, GPU {window.DeviceName}, client bounds {window.ClientBounds}, " +
                    $"{window.SizeInPixels.X}x{window.SizeInPixels.Y} px, scaling {window.Scaling}, main thread {MacApplication.IsMainThread}");
    }

    public void Update()
    {
        try
        {
            UpdateCore();
        }
        catch (Exception e)
        {
            Out.Log($"patch Update: {e}");
            throw;
        }
    }

    void UpdateCore()
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        _offscreen?.Update(_frames);
        _renderer.Update(_offscreen?.Composite(_layer) ?? (ILayer)_layer, _options.Title, new Color4(0.08f, 0.09f, 0.12f, 1), true, _options.Space,
            true, true, null, true, true, -1f, true, out var isOpen, out var renderTime);
        _twoWindows?.Update(_frames, renderTime);
        if (_frames >= 120)
            _allocInRenderer += GC.GetAllocatedBytesForCurrentThread() - before;
        _frames++;
        _framesSinceFps++;
        if (_frames <= 5)
            Out.Log($"frame {_frames}: render {renderTime:F0} µs, {(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds:F0} ms since process start, {_sinceCreate.Elapsed.TotalMilliseconds:F0} ms since the renderer was created");
        var t = _clock.Elapsed.TotalSeconds;

        if (_frames == 600 && _options.Empty)
            Out.Log($"allocations in Renderer (Cross-Platform) Update: {_allocInRenderer / 480.0:F1} bytes per frame over 480 frames (empty layer)");

        if (t - _lastFps >= 1)
        {
            _layer.Fps = _framesSinceFps / (t - _lastFps);
            Out.Log($"{_layer.Fps:F0} fps, frame {_frames}, open {isOpen}, render {renderTime:F0} µs, " +
                        $"{_renderer.Window!.SizeInPixels.X}x{_renderer.Window!.SizeInPixels.Y} px, scaling {_renderer.Window!.Scaling}, bounds {_renderer.ClientBounds}");
            _lastFps = t;
            _framesSinceFps = 0;
        }

        if (_options.Screenshot != null && !_shotTaken && t > 2)
        {
            _shotTaken = true;
            var window = (MacWindow)_renderer.Window!;
            var path = _options.Screenshot;
            // What the window shows, from the compositor (needs Screen Recording permission)...
            Process.Start("/usr/sbin/screencapture", ["-x", "-o", "-l", window.WindowNumber.ToString(), path]);
            // ...and what the renderer drew, read back from the drawable (needs nothing)
            var drawn = Path.ChangeExtension(path, null) + "-drawable.png";
            _renderer.AfterRender = surface =>
            {
                _renderer.AfterRender = null;
                using var image = surface.Snapshot();
                using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(drawn, data.ToArray());
                Out.Log($"drawable read back: {drawn} ({image.Width}x{image.Height})");
            };
            Out.Log($"screenshot: {path}");
        }

        // --deactivate N: the app becomes inactive (the window stays visible): pacing must not change
        if (_options.Deactivate > 0 && !_deactivated && t > _options.Deactivate)
        {
            _deactivated = true;
            Out.Log("deactivating the app");
            VL.Skia.Renderer.CrossPlatform.Mac.ObjC.V(VL.Skia.Renderer.CrossPlatform.Mac.ObjC.P(VL.Skia.Renderer.CrossPlatform.Mac.ObjC.Class("NSApplication"),
                VL.Skia.Renderer.CrossPlatform.Mac.Sel.SharedApplication), VL.Skia.Renderer.CrossPlatform.Mac.ObjC.sel_registerName("deactivate"));
        }

        _selfTest?.Update(_frames);
        _shortcuts?.Update(_frames);
        _lifecycle?.Update(_frames);
        _modal?.Update(_frames);
        if (_twoWindows is { Done: true } && !_closed)
            _closed = true; // both windows closed by the test
        if ((_modal is { Done: true } || _offscreen is { Done: true } || _shortcuts is { Done: true }) && !_closed)
        {
            _closed = true;
            _renderer.Window!.Close();
        }

        // --fullscreen: full screen at frame 30 and back 3 s before --seconds ends (the frame log shows both)
        if (_options.FullScreen && _frames == 30)
        {
            Out.Log("full screen on");
            _renderer.Window!.FullScreen = true;
        }
        if (_options.FullScreen && _options.Seconds > 0 && t > _options.Seconds - 3 && _renderer.Window!.FullScreen)
        {
            Out.Log("full screen off");
            _renderer.Window!.FullScreen = false;
        }

        if (_options.Seconds > 0 && t > _options.Seconds && !_closed)
        {
            _closed = true;
            Out.Log("closing the window (--seconds)");
            _renderer.Window!.Close();
        }
        if (!isOpen && !_closed)
        {
            _closed = true;
            Out.Log($"window closed by the user after {_frames} frames");
        }
    }

    public void Dispose()
    {
        Out.Log("patch Dispose");
        if (_selfTest != null)
            ExitCode = _selfTest.Passed ? 0 : 1;
        if (_lifecycle != null && !_lifecycle.Passed)
            ExitCode = 1;
        if (_modal != null && !_modal.Passed)
            ExitCode = 1;
        if (_offscreen != null && !_offscreen.Passed)
            ExitCode = 1;
        if (_twoWindows != null && !_twoWindows.Passed)
            ExitCode = 1;
        _offscreen?.Dispose();
        _twoWindows?.Dispose();
        _renderer.Dispose();
    }
}

/// <summary>
/// The test patch on Linux (SDL 3 window) and Windows (Win32 window); the Mac's has AppKit specific tests. The test
/// layer, frame rate and Info in the log, --seconds, --screenshot (the drawable read back after 2 s), --empty
/// (allocations per frame of the renderer), --modal menu on Windows.
/// </summary>
sealed class WindowPatch : IDisposable
{
    readonly Options _options;
    readonly RendererNode _renderer;
    readonly TestLayer _layer;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _lastFps;
    int _frames, _framesSinceFps;
    long _alloc;
    bool _shot, _closed;

    WindowPatch(NodeContext context, Options options)
    {
        _options = options;
        if (context.AppHost.Services.GetService(typeof(VL.Lib.Animation.IFrameClock)) is VL.Lib.Animation.FrameClock clock)
            clock.DesiredTimeDifference = options.MaxFps > 0 ? 1 / options.MaxFps : 0;
        var created = Stopwatch.StartNew();
        _renderer = new RendererNode(context, options.Bounds);
        _layer = new TestLayer("") { Empty = options.Empty };
        if (options.Quit || options.KeepAlive > 0)
            _server = context.AppHost.KeepAlive(); // as a web server keeps an export alive
        Out.Log($"renderer created in {created.Elapsed.TotalMilliseconds:F0} ms, window {(_renderer.Window != null ? "open" : "none")}");
    }

    IDisposable? _server;

    public static int Run(Options options)
    {
        using var host = new ConsoleAppHost(c => new WindowPatch(c, options), s => { ((WindowPatch)s).Update(); return s; })
        {
            UseHighPrecisionTimer = true,
            IgnoreUnhandledExceptions = false,
        };
        host.Run();
        Out.Log($"host ended: exit code {Patch.ExitCode}");
        return Patch.ExitCode;
    }

    void Update()
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        _renderer.Update(_layer, _options.Title, new Color4(0.08f, 0.09f, 0.12f, 1), true, _options.Space,
            true, true, null, true, true, -1f, true, out var isOpen, out var renderTime);
        if (_options.Quit && _frames == 60)
        {
            _renderer.Window?.Close(); // the window closes as on Cmd+Q; the server keeps the app alive
            Out.Log("quit: " + (VL.Skia.Renderer.CrossPlatform.AppQuit.Request(VL.Core.AppHost.CurrentOrGlobal, m => Out.Log(m)) ? "requested" : "not requested"));
        }
        if (_frames >= 120)
            _alloc += GC.GetAllocatedBytesForCurrentThread() - before;
        _frames++;
        _framesSinceFps++;
        if (_frames == 1)
            Out.Log($"info: {_renderer.Info.ToString().Replace(Environment.NewLine, "; ")}");
        if (_frames == 600 && _options.Empty)
            Out.Log($"allocations in Renderer (Cross-Platform) Update: {_alloc / 480.0:F1} bytes per frame over 480 frames (empty layer)");
        var t = _clock.Elapsed.TotalSeconds;
        if (t - _lastFps >= 1)
        {
            _layer.Fps = _framesSinceFps / (t - _lastFps);
            Out.Log($"{_layer.Fps:F0} fps, frame {_frames}, open {isOpen}, render {renderTime:F0} µs, {_renderer.Info.SizeInPixels.X}x{_renderer.Info.SizeInPixels.Y} px, scale {_renderer.Info.Scaling}, bounds {_renderer.ClientBounds}");
            (_lastFps, _framesSinceFps) = (t, 0);
        }
        if (_options.Screenshot != null && !_shot && t > 2)
        {
            _shot = true;
            var path = _options.Screenshot;
            _renderer.AfterRender = surface =>
            {
                _renderer.AfterRender = null;
                using var image = surface.Snapshot();
                using var raster = image.ToRasterImage(ensurePixelData: true);
                using var data = raster.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(path, data.ToArray());
                Out.Log($"drawable read back: {path} ({image.Width}x{image.Height})");
            };
        }
        if (_options.Modal == "menu" && OperatingSystem.IsWindows())
            WindowsMenuTest();
        if (_options.ToggleFullScreen > 0 && _renderer.Window is { } w && ((int)(t / _options.ToggleFullScreen) % 2 == 1) != w.FullScreen)
        {
            w.FullScreen = !w.FullScreen;
            Out.Log($"full screen {(w.FullScreen ? "on" : "off")} at {t:F1} s");
        }
        if (_options.CloseEvent > 0 && !_closeSent && t > _options.CloseEvent
            && _renderer.Window is VL.Skia.Renderer.CrossPlatform.Linux.LinuxWindow lw)
        {
            _closeSent = true;
            PushCloseRequest(lw.Id);
            Out.Log("close request pushed");
        }
        if (_options.Seconds > 0 && t > _options.Seconds && !_closed)
        {
            _closed = true;
            _closedAt = t;
            Out.Log("closing the window (--seconds)");
            _renderer.Window?.Close();
        }
        if (!isOpen && !_closed)
        {
            _closed = true;
            _closedAt = t;
            Out.Log($"window closed after {_frames} frames");
        }
        if (_options.KeepAlive > 0 && _closed && _server != null && t - _closedAt > _options.KeepAlive)
        {
            Out.Log($"keep-alive released {_options.KeepAlive} s after the close");
            _server.Dispose();
            _server = null;
        }
    }

    double _closedAt;

    // --modal menu: opens the system menu at frame 60 (Alt+Space: DefWindowProc's menu loop), closes it after 60
    // frames run inside the loop; the frames must go on in it at the patch's rate
    long _menuOpenedAt = -1, _modalBefore;
    double _menuOpenedTime;
    void WindowsMenuTest()
    {
        if (_renderer.Window is not VL.Skia.Renderer.CrossPlatform.Windows.Win32Window window)
            return;
        if (_frames == 60)
        {
            _modalBefore = VL.Skia.Renderer.CrossPlatform.Windows.WindowsApplication.DrainsInModalLoop;
            Out.Log("opening the system menu");
            PostMessageW(window.Handle, 0x0112 /* WM_SYSCOMMAND */, 0xF100 /* SC_KEYMENU */, ' ');
            _menuOpenedAt = _frames;
            _menuOpenedTime = _clock.Elapsed.TotalSeconds;
        }
        else if (_menuOpenedAt > 0 && VL.Skia.Renderer.CrossPlatform.Windows.WindowsApplication.InModalLoop && _frames - _menuOpenedAt >= 60)
        {
            var inLoop = VL.Skia.Renderer.CrossPlatform.Windows.WindowsApplication.DrainsInModalLoop - _modalBefore;
            var seconds = _clock.Elapsed.TotalSeconds - _menuOpenedTime;
            Out.Log($"modal menu: {_frames - _menuOpenedAt} frames in {seconds:F2} s ({(_frames - _menuOpenedAt) / seconds:F0} fps), {inLoop} drains; closing the menu");
            EndMenu();
            _menuOpenedAt = -1;
            if (inLoop < 30)
                Patch.ExitCode = 1;
            _renderer.Window.Close();
        }
        else if (_menuOpenedAt > 0 && _frames - _menuOpenedAt > 300)
        {
            Out.Log("modal menu: no frames inside the menu loop");
            Patch.ExitCode = 1;
            _menuOpenedAt = -1;
            _renderer.Window.Close();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int PostMessageW(IntPtr hwnd, uint msg, nint w, nint l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int EndMenu();

    bool _closeSent;

    static unsafe void PushCloseRequest(uint windowId)
    {
        var e = new VL.Skia.Renderer.CrossPlatform.Linux.Sdl.Event { Type = VL.Skia.Renderer.CrossPlatform.Linux.Sdl.EVENT_WINDOW_CLOSE_REQUESTED };
        *(uint*)((byte*)&e + VL.Skia.Renderer.CrossPlatform.Linux.Sdl.WindowId) = windowId;
        VL.Skia.Renderer.CrossPlatform.Linux.Sdl.SDL_PushEvent(&e);
    }

    public void Dispose()
    {
        Out.Log("patch Dispose");
        if (_options.SlowExit > 0)
        {
            Out.Log($"slow exit: {_options.SlowExit} s");
            Thread.Sleep(TimeSpan.FromSeconds(_options.SlowExit));
        }
        _renderer.Dispose();
        Out.Log("patch disposed");
    }
}

/// <summary>
/// --offscreen on Windows and Linux: the off-screen test alone, without a window (none appears; on Linux it also runs
/// with SDL's offscreen driver), under the same console export host. Ends when the test is done.
/// </summary>
sealed class HeadlessOffscreen(NodeContext context, Options options)
{
    readonly OffscreenTest _test = new(context, options.Offscreen!.Length > 0 ? options.Offscreen : null);
    readonly IDisposable _keepAlive = context.AppHost.KeepAlive(); // no window keeps the console host running
    int _frame;

    public static int Run(Options options)
    {
        using var host = new ConsoleAppHost(c =>
        {
            if (c.AppHost.Services.GetService(typeof(VL.Lib.Animation.IFrameClock)) is VL.Lib.Animation.FrameClock clock)
                clock.DesiredTimeDifference = options.MaxFps > 0 ? 1 / options.MaxFps : 0;
            return new HeadlessOffscreen(c, options);
        }, s => { ((HeadlessOffscreen)s).Update(); return s; })
        {
            UseHighPrecisionTimer = true,
            IgnoreUnhandledExceptions = false,
        };
        try
        {
            host.Run();
        }
        catch (Exception e)
        {
            Out.Log($"host: {e}");
        }
        Out.Log("host ended before the test was done");
        return 1;
    }

    void Update()
    {
        try
        {
            _test.Update(_frame++);
        }
        catch (Exception e)
        {
            Out.Log($"patch Update: {e}");
            throw;
        }
        if (!_test.Done)
            return;
        var code = _test.Passed ? 0 : 1;
        _test.Dispose();
        Out.Log($"headless off-screen test ended: exit code {code}");
        Environment.Exit(code);
    }
}

static class Out
{
    static readonly StreamWriter s_out = new(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true };

    /// <summary>The process's stdout itself: VL's host replaces Console.Out with a writer that loses line breaks.</summary>
    public static void Log(string text)
    {
        lock (s_out)
            s_out.Write($"{DateTime.Now:HH:mm:ss.fff} {text}\n");
    }
}
