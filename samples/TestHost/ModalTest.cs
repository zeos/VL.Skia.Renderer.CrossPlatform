using System.Diagnostics;
using System.Runtime.InteropServices;
using VL.Skia.Renderer.CrossPlatform;
using VL.Skia.Renderer.CrossPlatform.Mac;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace TestHost;

/// <summary>
/// AppKit's own loops without a person: a thread posts a synthetic mouse-down on the window's bottom right corner
/// (live resize) or on its title bar (move), then drags for two seconds and releases. Counts the frames (patch
/// updates) that ran during the drag and the sizes the window had. A watchdog ends the process if the drag never ends.
/// </summary>
sealed unsafe class ModalTest(MacWindow window, string kind)
{
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern IntPtr MouseEvent(IntPtr cls, IntPtr sel, ulong type, CGPoint location, ulong flags, double timestamp,
        long windowNumber, IntPtr context, long eventNumber, long clickCount, float pressure);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")] static extern void PostEvent(IntPtr app, IntPtr sel, IntPtr e, byte atStart);

    const double DragSeconds = 2;
    volatile bool _dragging, _done;
    int _framesDuringDrag, _sizesSeen;
    long _lastSize;
    readonly Stopwatch _drag = new();
    double _maxGapMs, _lastFrameMs;
    public bool Passed { get; private set; }
    public bool Done => _done;

    public void Update(int frame)
    {
        if (frame == 60)
            Start();
        if (_dragging)
        {
            _framesDuringDrag++;
            var now = _drag.Elapsed.TotalMilliseconds;
            _maxGapMs = Math.Max(_maxGapMs, now - _lastFrameMs);
            _lastFrameMs = now;
            var size = ((long)window.SizeInPixels.X << 32) | (uint)window.SizeInPixels.Y;
            if (size != _lastSize)
            {
                _lastSize = size;
                _sizesSeen++;
            }
        }
    }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")] static extern IntPtr DateSinceNow(IntPtr cls, IntPtr sel, double seconds);

    // What AppKit's live resize does: waits for drags in the event tracking mode until the mouse is released, resizing
    // the window at each, all inside sendEvent: of the mouse-down
    void TrackingLoop(Stride.Core.Mathematics.RectangleF start)
    {
        var app = P(Class("NSApplication"), Sel.SharedApplication);
        var mode = Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit"), "NSEventTrackingRunLoopMode"));
        var dateSel = sel_registerName("dateWithTimeIntervalSinceNow:");
        const ulong mask = 1 << 6 | 1 << 2; // dragged, up
        var steps = 0;
        while (true)
        {
            var pool = objc_autoreleasePoolPush();
            var e = NextEvent(app, Sel.NextEventMatchingMask, mask, DateSinceNow(Class("NSDate"), dateSel, 5), mode, 1);
            var type = e == IntPtr.Zero ? 0 : U(e, Sel.Type);
            objc_autoreleasePoolPop(pool);
            if (type != 6)
                break;
            steps++;
            window.SetClientBounds(new Stride.Core.Mathematics.RectangleF(start.X, start.Y, start.Width + steps, start.Height + steps / 2));
        }
    }

    void Start()
    {
        var bounds = window.ClientBounds; // DIP, top left
        var winNumber = window.WindowNumber;
        var start = window.ClientBounds;
        Out.Log($"modal test ({kind}): drag for {DragSeconds} s from bounds {start}");
        _lastSize = ((long)window.SizeInPixels.X << 32) | (uint)window.SizeInPixels.Y;
        // Window coordinates (points, bottom up, origin at the window's bottom left; the title bar is above the content)
        var (x0, y0) = kind switch
        {
            "resize" => (bounds.Width + 2.0, -2.0),
            "move" => (bounds.Width / 2.0, bounds.Height + 14.0),
            _ => (bounds.Width / 2.0, bounds.Height / 2.0),
        };
        if (kind == "simulated")
            ModalLoop.SendEventForTest = _ => TrackingLoop(start);
        var thread = new Thread(() =>
        {
            var pool = objc_autoreleasePoolPush();
            var app = P(Class("NSApplication"), Sel.SharedApplication);
            var nsEvent = Class("NSEvent");
            var mouseSel = sel_registerName("mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:pressure:");
            var post = sel_registerName("postEvent:atStart:");
            void Mouse(ulong type, double x, double y)
                => PostEvent(app, post, MouseEvent(nsEvent, mouseSel, type, new CGPoint(x, y), 0, FrameLog.CACurrentMediaTime(), winNumber, IntPtr.Zero, 0, 1, type == 1 ? 1f : 0f), 0);
            Mouse(1, x0, y0);
            _drag.Restart();
            _dragging = true;
            var steps = (int)(DragSeconds * 60);
            for (int i = 1; i <= steps; i++)
            {
                Thread.Sleep(16);
                // grow right/down (resize) or move right/down; window coordinates of the original window
                Mouse(6, x0 + i, y0 - i * 0.5);
            }
            Mouse(2, x0 + steps, y0 - steps * 0.5);
            Thread.Sleep(100);
            _dragging = false;
            objc_autoreleasePoolPop(pool);
            Thread.Sleep(300);
            var end = window.ClientBounds;
            var fps = _framesDuringDrag / _drag.Elapsed.TotalSeconds;
            var held = window.PressedButtons;
            Passed = _framesDuringDrag >= DragSeconds * 60 * 0.8 && end != start && held == VL.Lib.IO.MouseButtons.None;
            Out.Log($"modal test ({kind}): {_framesDuringDrag} frames during the {_drag.Elapsed.TotalSeconds:F1} s drag ({fps:F0} fps), " +
                $"longest gap {_maxGapMs:F0} ms, {_sizesSeen} sizes seen, bounds now {end}, buttons VL still holds: {held}: {(Passed ? "PASSED" : "FAILED")}");
            _done = true;
        }) { IsBackground = true, Name = "ModalTest" };
        thread.Start();
        // Watchdog: never leave a frozen window behind
        new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(DragSeconds + 10));
            if (!_done)
            {
                Out.Log($"modal test ({kind}): the drag did not end: exiting");
                Environment.Exit(2);
            }
        }) { IsBackground = true }.Start();
    }
}
