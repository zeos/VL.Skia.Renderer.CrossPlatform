using System.Diagnostics;
using Stride.Core.Mathematics;
using TestHost;
using VL.App.ConsoleHost;
using VL.Core;
using VL.Skia;
using VL.Skia.CrossPlatform;
using VL.Skia.CrossPlatform.Mac;

// Same as Program.Main of a vvvv console export, with a C# "patch" that uses Renderer (Cross-Platform).
// Options:
//   --seconds N         close the window after N seconds (the app should then end by itself)
//   --screenshot PATH   capture the window to PATH after 2 seconds (screencapture -l)
//   --selftest          post synthetic AppKit input events and check the notifications the layer gets
//   --lifecycle         resize, full screen on/off, close button: the app must end by itself
//   --empty             draw nothing and log the managed allocations per frame of the renderer itself
//   --space NAME        Normalized (default), DIP, DIPTopLeft, PixelTopLeft
//   --bounds X,Y,W,H    initial client bounds in DIP
var options = Options.Parse(args);
Out.Log($"start: pid {Environment.ProcessId}, args [{string.Join(' ', args)}]");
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

sealed record Options(double Seconds, string? Screenshot, bool SelfTest, bool Lifecycle, bool Empty, CommonSpace Space, RectangleF Bounds)
{
    public static Options Parse(string[] args)
    {
        double seconds = 0; string? shot = null; bool self = false, life = false, empty = false;
        var space = CommonSpace.Normalized; var bounds = default(RectangleF);
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--seconds": seconds = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                case "--screenshot": shot = args[++i]; break;
                case "--selftest": self = true; break;
                case "--empty": empty = true; break;
                case "--lifecycle": life = true; break;
                case "--space": space = Enum.Parse<CommonSpace>(args[++i]); break;
                case "--bounds":
                    var v = args[++i].Split(',').Select(s => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    bounds = new RectangleF(v[0], v[1], v[2], v[3]);
                    break;
            }
        }
        return new(seconds, shot, self, life, empty, space, bounds);
    }
}

sealed class Patch : IDisposable
{
    public static int ExitCode;

    readonly Options _options;
    readonly RendererNode _renderer;
    readonly TestLayer _layer;
    readonly SelfTest? _selfTest;
    readonly LifecycleTest? _lifecycle;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _lastFps;
    int _frames, _framesSinceFps;
    bool _shotTaken, _closed;
    long _allocInRenderer;

    public Patch(NodeContext context, Options options)
    {
        _options = options;
        _renderer = new RendererNode(context, options.Bounds);
        var window = (MacWindow)_renderer.Window!;
        _layer = new TestLayer(window.DeviceName) { Empty = options.Empty };
        if (options.SelfTest)
            _selfTest = new SelfTest(window, _layer);
        if (options.Lifecycle)
            _lifecycle = new LifecycleTest(window);
        Out.Log($"patch Create: window {window.WindowNumber}, GPU {window.DeviceName}, client bounds {window.ClientBounds}, " +
                    $"{window.SizeInPixels.X}x{window.SizeInPixels.Y} px, scaling {window.Scaling}, main thread {MacApplication.IsMainThread}");
    }

    public void Update()
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        _renderer.Update(_layer, "Renderer (Cross-Platform) test", new Color4(0.08f, 0.09f, 0.12f, 1), true, _options.Space,
            true, true, true, true, out var isOpen, out var renderTime);
        if (_frames >= 120)
            _allocInRenderer += GC.GetAllocatedBytesForCurrentThread() - before;
        _frames++;
        _framesSinceFps++;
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

        _selfTest?.Update(_frames);
        _lifecycle?.Update(_frames);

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
        _renderer.Dispose();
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
