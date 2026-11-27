using System.Diagnostics;
using System.Runtime.InteropServices;
using VL.App.ConsoleHost;
using VL.Core;

// Same as Program.Main of a vvvv console export (decompiled from HowTo_Skia3D.dll), with Probe in place of the patch
Probe.Log("startup (Program.Main)");
using var host = new ConsoleAppHost(c => new Probe(c), s => { ((Probe)s).Update(); return s; })
{
    UseHighPrecisionTimer = true,
    IgnoreUnhandledExceptions = false,
};
host.Run();

sealed class Probe
{
    readonly Stopwatch _clock = Stopwatch.StartNew();
    int _frame;
    double _nextLog;

    // What WebUIServer does: without it an exported console app ends after its first frame
    readonly IDisposable _keepAlive;

    public Probe(NodeContext context)
    {
        _keepAlive = context.AppHost.KeepAlive();
        Log("patch Create (first frame)");
    }

    public void Update()
    {
        _frame++;
        var t = _clock.Elapsed.TotalSeconds;
        if (_frame <= 3 || t >= _nextLog)
        {
            Log($"mainloop frame {_frame} at {t:F2} s");
            _nextLog = Math.Floor(t) + 1;
        }
        if (t > 5)
        {
            Log($"done: {_frame} frames in {t:F2} s ({_frame / t:F0} fps)");
            Environment.Exit(0);
        }
    }

    public static void Log(string where)
    {
        var line = $"[{where}] managed thread {Environment.CurrentManagedThreadId}, SynchronizationContext {SynchronizationContext.Current?.GetType().Name ?? "none"}";
        if (OperatingSystem.IsMacOS())
            line += Mac.Describe();
        else if (OperatingSystem.IsLinux())
            line += Linux.Describe();
        // The process's stdout itself: VL's host replaces Console.Out with a writer that loses line breaks
        lock (Stdout) { Stdout.Write(line + "\n"); Stdout.Flush(); }
    }

    static readonly StreamWriter Stdout = new(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false));
}

static class Linux
{
    [DllImport("libc", EntryPoint = "gettid")] static extern int gettid();

    // The main thread of a Linux process is the one whose thread id equals the process id
    public static string Describe()
    {
        var tid = gettid();
        return $", gettid {tid}, pid {Environment.ProcessId}, main thread {(tid == Environment.ProcessId ? "YES" : "NO")}";
    }
}

static class Mac
{
    const string LibSystem = "/usr/lib/libSystem.B.dylib";
    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const string LibObjc = "/usr/lib/libobjc.A.dylib";

    [DllImport(LibSystem)] static extern int pthread_main_np();
    [DllImport(CoreFoundation)] static extern IntPtr CFRunLoopGetMain();
    [DllImport(CoreFoundation)] static extern IntPtr CFRunLoopGetCurrent();
    [DllImport(CoreFoundation)] static extern IntPtr CFRunLoopCopyCurrentMode(IntPtr runLoop);
    [DllImport(CoreFoundation)] static extern void CFRelease(IntPtr cf);
    [DllImport(LibObjc)] static extern IntPtr objc_getClass(string name);
    [DllImport(LibObjc)] static extern IntPtr sel_registerName(string name);
    [DllImport(LibObjc, EntryPoint = "objc_msgSend")] static extern byte SendBool(IntPtr receiver, IntPtr selector);

    static Mac() => NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");

    public static string Describe()
    {
        var isMainThread = SendBool(objc_getClass("NSThread"), sel_registerName("isMainThread")) != 0;
        var mainLoop = CFRunLoopGetMain();
        var mode = CFRunLoopCopyCurrentMode(mainLoop);
        if (mode != IntPtr.Zero)
            CFRelease(mode);
        return $", pthread_main_np {pthread_main_np()}, NSThread isMainThread {(isMainThread ? "YES" : "NO")}, " +
               $"CFRunLoopGetCurrent == CFRunLoopGetMain {CFRunLoopGetCurrent() == mainLoop}, " +
               $"main run loop running now {(mode != IntPtr.Zero ? "yes" : "no")}";
    }
}
