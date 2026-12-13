using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Threading;
using VL.Skia.Renderer.CrossPlatform.Interop;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace VL.Skia.Renderer.CrossPlatform.Mac;

/// <summary>
/// Keeps VL's mainloop running while AppKit runs one of its own loops (live resize, moving a window by its title bar,
/// menu tracking): those run inside -[NSApplication sendEvent:] until the mouse is released.
/// <para>
/// A frame of a vvvv console export is a message on the main thread's <see cref="SingleThreadedSynchronizationContext"/>
/// (VL's mainloop timer sends one per tick from its own thread). <see cref="MacApplication.Pump"/> runs inside such a
/// frame, so it must not enter AppKit's loop there: a mouse-down (the only event that starts one) is handed to the
/// window at once (VL's notification) but given to AppKit only after the frame, through <see cref="Defer"/>. If AppKit
/// then loops, a run loop timer in the common modes (they include the event tracking mode) runs the messages waiting in
/// the synchronization context, frames included, each a complete frame and none nested in another. The pump does
/// nothing during the loop: AppKit takes the events itself.
/// </para>
/// </summary>
internal static unsafe class ModalLoop
{
    const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [DllImport(CF)] static extern double CFAbsoluteTimeGetCurrent();
    [DllImport(CF)] static extern IntPtr CFRunLoopGetMain();
    [DllImport(CF)] static extern IntPtr CFRunLoopTimerCreate(IntPtr allocator, double fireDate, double interval, ulong flags, long order,
        delegate* unmanaged<IntPtr, IntPtr, void> callout, IntPtr context);
    [DllImport(CF)] static extern void CFRunLoopAddTimer(IntPtr runLoop, IntPtr timer, IntPtr mode);
    [DllImport(CF)] static extern void CFRunLoopRemoveTimer(IntPtr runLoop, IntPtr timer, IntPtr mode);
    [DllImport(CF)] static extern void CFRunLoopTimerSetNextFireDate(IntPtr timer, double fireDate);

    // How often the timer looks for waiting frames during AppKit's loop (s): VL's timer sends a frame at its own time
    const double PollInterval = 0.001;

    public static readonly bool Enabled = Environment.GetEnvironmentVariable("VL_SKIA_MODAL_FRAMES") != "0";

    static readonly SendOrPostCallback s_sendDeferred = _ => SendDeferred();
    static readonly SendOrPostCallback s_stop = f => ((SingleThreadedSynchronizationContext.Frame)f!).Continue = false;
    static readonly SingleThreadedSynchronizationContext.Frame s_drainFrame = new();
    static SingleThreadedSynchronizationContext? s_context;
    static IntPtr s_event, s_timer, s_commonModes;
    static bool s_draining, s_looped;

    /// <summary>Inside AppKit's own loop (started by a deferred event): <see cref="MacApplication.Pump"/> does nothing.</summary>
    public static bool Active { get; private set; }

    /// <summary>An event waits to be given to AppKit after this frame: <see cref="MacApplication.Pump"/> takes no more
    /// events until then (another window's pump would hand AppKit the events behind it first, e.g. the mouse-up).</summary>
    public static bool Pending => s_event != IntPtr.Zero;

    /// <summary>When a frame last ran inside AppKit's loop (CACurrentMediaTime), 0 never.</summary>
    public static double LastFrameInLoop { get; private set; }

    /// <summary>Test hook: replaces -[NSApplication sendEvent:] for deferred events (synthetic events do not start
    /// AppKit's resize or move, which the window server drives from real mouse input).</summary>
#pragma warning disable CS0649 // set by TestHost, which sees internals of the 2.88 build only
    internal static Action<IntPtr>? SendEventForTest;
#pragma warning restore CS0649

    /// <summary>Whether <paramref name="type"/> (NSEventType) may start an AppKit loop and should be deferred now.</summary>
    public static bool ShouldDefer(ulong type)
        => Enabled && !Active && type is 1 or 3 or 25 // left, right, other mouse down
        && SynchronizationContext.Current is SingleThreadedSynchronizationContext;

    /// <summary>Gives <paramref name="e"/> to AppKit after the current frame. The pump stops for this frame: the events
    /// after it stay queued, in order, for the next one.</summary>
    public static void Defer(IntPtr e)
    {
        s_context = (SingleThreadedSynchronizationContext)SynchronizationContext.Current!;
        if (s_event != IntPtr.Zero)
            V(s_event, Sel.Release); // not expected: one deferred event at a time
        s_event = P(e, Sel.Retain);
        s_context.Post(s_sendDeferred, null);
    }

    static void SendDeferred()
    {
        var e = s_event;
        s_event = IntPtr.Zero;
        if (e == IntPtr.Zero)
            return;
        var pool = objc_autoreleasePoolPush();
        try
        {
            EnsureTimer();
            CFRunLoopTimerSetNextFireDate(s_timer, CFAbsoluteTimeGetCurrent() + PollInterval);
            CFRunLoopAddTimer(CFRunLoopGetMain(), s_timer, s_commonModes);
            Active = true;
            s_looped = false;
            if (SendEventForTest != null)
                SendEventForTest(e);
            else
                MacApplication.Send(e); // returns when AppKit's loop, if any, ends
        }
        finally
        {
            Active = false;
            CFRunLoopRemoveTimer(CFRunLoopGetMain(), s_timer, s_commonModes);
            if (s_looped)
                MacApplication.ReleaseStuckButtons(); // AppKit's loop took the mouse-up
            V(e, Sel.Release);
            objc_autoreleasePoolPop(pool);
        }
    }

    static void EnsureTimer()
    {
        if (s_timer != IntPtr.Zero)
            return;
        s_commonModes = Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(CF), "kCFRunLoopCommonModes"));
        s_timer = CFRunLoopTimerCreate(IntPtr.Zero, CFAbsoluteTimeGetCurrent() + PollInterval, PollInterval, 0, 0, &OnTimer, IntPtr.Zero);
    }

    // Runs what waits in the synchronization context (a frame VL's timer sent, posted continuations) and returns: the
    // stop message goes in behind them
    [UnmanagedCallersOnly]
    static void OnTimer(IntPtr timer, IntPtr info)
    {
        var context = s_context;
        if (!Active || s_draining || context == null)
            return;
        s_looped = true; // sendEvent: did not return at once: AppKit runs a loop
        s_draining = true;
        var before = MacApplication.FramesPumped;
        try
        {
            if (!s_drainFrame.Continue)
                s_drainFrame.Continue = true;
            context.Post(s_stop, s_drainFrame);
            context.PushFrame(s_drainFrame);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[VL.Skia.Renderer.CrossPlatform] frame during AppKit's loop: {e}");
        }
        finally
        {
            s_draining = false;
        }
        if (MacApplication.FramesPumped != before)
            LastFrameInLoop = FrameLog.CACurrentMediaTime();
    }
}
