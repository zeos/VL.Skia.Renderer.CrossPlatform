using System.Diagnostics;
using MetalWindow;
using SkiaSharp;
using static MetalWindow.ObjC;

// A native macOS window drawn by Skia through Metal, with its own event loop on the main thread, as a window node in a
// vvvv console export would do from its Update (the export's mainloop runs on the process main thread).

if (!OperatingSystem.IsMacOS() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.Arm64)
{
    // Elsewhere only a check that SkiaSharp's internal constructors the Metal wrapping needs exist
    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(SkiaMetal).TypeHandle);
    Log.Line("This spike runs on macOS on Apple Silicon only. SkiaSharp's GRContext and GRBackendRenderTarget wrappers: found.");
    return 1;
}

try
{
    return Run();
}
catch (Exception e)
{
    Log.Line("FAILED: " + e);
    return 1;
}

static int Run()
{
    Native.LoadFrameworks();
    Log.Line($"start: managed thread {Environment.CurrentManagedThreadId}, pthread_main_np {Native.pthread_main_np()}, " +
             $"NSThread isMainThread {B(Class("NSThread"), Sel("isMainThread")) != 0}, SkiaSharp {typeof(SKSurface).Assembly.GetName().Version}");

    var pool = objc_autoreleasePoolPush();

    // The application: a regular app with a Dock icon and focus, and a menu with Quit (Cmd+Q)
    var app = P(Class("NSApplication"), Sel("sharedApplication"));
    B(app, Sel("setActivationPolicy:"), 0);
    var menuBar = P(P(Class("NSMenu"), Sel("alloc")), Sel("init"));
    var appItem = P(P(Class("NSMenuItem"), Sel("alloc")), Sel("init"));
    V(menuBar, Sel("addItem:"), appItem);
    var appMenu = P(P(Class("NSMenu"), Sel("alloc")), Sel("init"));
    var quit = P(P(Class("NSMenuItem"), Sel("alloc")), Sel("initWithTitle:action:keyEquivalent:"), NSString("Quit Skia Metal spike"), Sel("terminate:"), NSString("q"));
    V(appMenu, Sel("addItem:"), quit);
    V(appItem, Sel("setSubmenu:"), appMenu);
    V(app, Sel("setMainMenu:"), menuBar);
    V(app, Sel("finishLaunching"));

    // The window: titled, closable, miniaturizable, resizable
    var window = InitWindow(P(Class("NSWindow"), Sel("alloc")), Sel("initWithContentRect:styleMask:backing:defer:"),
        new CGRect(0, 0, 1280, 720), 1 | 2 | 4 | 8, 2, 0);
    V(window, Sel("setTitle:"), NSString("Skia Metal spike"));
    V(window, Sel("setReleasedWhenClosed:"), (byte)0);
    V(window, Sel("setAcceptsMouseMovedEvents:"), (byte)1);
    V(window, Sel("center"));

    // Metal: the system default GPU, a command queue, and a CAMetalLayer that hosts the content view
    var device = Native.MTLCreateSystemDefaultDevice();
    if (device == IntPtr.Zero)
        throw new InvalidOperationException("MTLCreateSystemDefaultDevice returned null: no Metal GPU");
    var queue = P(device, Sel("newCommandQueue"));
    var gpuName = ObjC.ToString(P(device, Sel("name"))) ?? "?";
    var layer = P(Class("CAMetalLayer"), Sel("layer"));
    V(layer, Sel("setDevice:"), device);
    V(layer, Sel("setPixelFormat:"), 80L); // MTLPixelFormatBGRA8Unorm
    V(layer, Sel("setFramebufferOnly:"), (byte)0);
    V(layer, Sel("setDisplaySyncEnabled:"), (byte)1);
    var view = P(window, Sel("contentView"));
    V(view, Sel("setLayer:"), layer);
    V(view, Sel("setWantsLayer:"), (byte)1);

    V(window, Sel("makeKeyAndOrderFront:"), IntPtr.Zero);
    V(app, Sel("activateIgnoringOtherApps:"), (byte)1);

    using var context = SkiaMetal.CreateContext(device, queue);
    Log.Line($"Metal GPU: {gpuName}, GRContext backend {context.Backend}");

    var distantPast = P(Class("NSDate"), Sel("distantPast"));
    var runLoopMode = Native.FoundationConstant("NSDefaultRunLoopMode");
    objc_autoreleasePoolPop(pool);

    var scene = new Scene(gpuName);
    var clock = Stopwatch.StartNew();
    double lastFpsLog = 0;
    int frames = 0, framesSinceLog = 0;
    int width = 0, height = 0;
    double scale = 0;

    while (true)
    {
        pool = objc_autoreleasePoolPush();
        try
        {
            // Events: all that are waiting, without blocking, then the window's state
            IntPtr e;
            while ((e = NextEvent(app, Sel("nextEventMatchingMask:untilDate:inMode:dequeue:"), ulong.MaxValue, distantPast, runLoopMode, 1)) != IntPtr.Zero)
            {
                scene.OnEvent(e, window);
                V(app, Sel("sendEvent:"), e);
            }
            V(app, Sel("updateWindows"));
            if (B(window, Sel("isVisible")) == 0 && B(window, Sel("isMiniaturized")) == 0)
            {
                Log.Line($"window closed after {frames} frames");
                break;
            }

            var bounds = Rect(view, Sel("bounds"));
            var newScale = D(window, Sel("backingScaleFactor"));
            var w = Math.Max(1, (int)Math.Round(bounds.Size.Width * newScale));
            var h = Math.Max(1, (int)Math.Round(bounds.Size.Height * newScale));
            if (w != width || h != height || newScale != scale)
            {
                (width, height, scale) = (w, h, newScale);
                V(layer, Sel("setContentsScale:"), scale);
                V(layer, Sel("setDrawableSize:"), new CGSize(width, height));
                Log.Line($"size {bounds.Size.Width}x{bounds.Size.Height} points, scale {scale}, drawable {width}x{height} pixels");
            }

            // Mouse in pixels from the top left (AppKit's window coordinates start at the bottom left, in points)
            var mouse = Point(window, Sel("mouseLocationOutsideOfEventStream"));
            scene.Mouse = new SKPoint((float)(mouse.X * scale), (float)((bounds.Size.Height - mouse.Y) * scale));

            // One frame: the next drawable (waits for the display with displaySyncEnabled), Skia draws into its texture
            var drawable = P(layer, Sel("nextDrawable"));
            if (drawable == IntPtr.Zero)
                continue;
            var texture = P(drawable, Sel("texture"));
            using (var target = SkiaMetal.CreateRenderTarget(width, height, texture))
            using (var surface = SKSurface.Create(context, target, GRSurfaceOrigin.TopLeft, SKColorType.Bgra8888))
            {
                if (surface == null)
                    throw new InvalidOperationException("SKSurface.Create returned null for the drawable's texture");
                scene.Draw(surface.Canvas, width, height, scale, clock.Elapsed.TotalSeconds);
                surface.Canvas.Flush();
                context.Flush();
                context.Submit();
            }
            // Presents after Skia's work: the same queue runs command buffers in order
            var commandBuffer = P(queue, Sel("commandBuffer"));
            V(commandBuffer, Sel("presentDrawable:"), drawable);
            V(commandBuffer, Sel("commit"));

            frames++;
            framesSinceLog++;
            var t = clock.Elapsed.TotalSeconds;
            if (t - lastFpsLog >= 1)
            {
                scene.Fps = framesSinceLog / (t - lastFpsLog);
                Log.Line($"{scene.Fps:F0} fps, frame {frames}, main thread {Native.pthread_main_np() == 1}");
                lastFpsLog = t;
                framesSinceLog = 0;
            }
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }
    return 0;
}

/// <summary>Writes to the process's stdout directly, one line per call.</summary>
static class Log
{
    static readonly StreamWriter s_out = new(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true };

    public static void Line(string text)
    {
        lock (s_out)
            s_out.Write($"{DateTime.Now:HH:mm:ss.fff} {text}\n");
    }
}
