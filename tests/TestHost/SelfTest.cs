using System.Runtime.InteropServices;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Skia.Renderer.CrossPlatform.Interop;
using VL.Skia.Renderer.CrossPlatform.Mac;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace TestHost;

/// <summary>
/// End-to-end input check without a person: posts synthetic NSEvents into the app's queue (no accessibility
/// permission needed), so they take the real path (pump, window, translator, Mouse/Keyboard, space layer, layer
/// Notify), then checks what the layer received.
/// </summary>
sealed unsafe class SelfTest(MacWindow window, TestLayer layer)
{
    const string Lib = "/usr/lib/libobjc.A.dylib";
    const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    // +[NSEvent mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:pressure:]
    [DllImport(Lib, EntryPoint = "objc_msgSend")]
    static extern IntPtr MouseEvent(IntPtr cls, IntPtr sel, ulong type, CGPoint location, ulong flags, double timestamp,
        long windowNumber, IntPtr context, long eventNumber, long clickCount, float pressure);

    // +[NSEvent keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:]
    [DllImport(Lib, EntryPoint = "objc_msgSend")]
    static extern IntPtr KeyEvent(IntPtr cls, IntPtr sel, ulong type, CGPoint location, ulong flags, double timestamp,
        long windowNumber, IntPtr context, IntPtr characters, IntPtr charactersIgnoringModifiers, byte isARepeat, ushort keyCode);

    [DllImport(Lib, EntryPoint = "objc_msgSend")] static extern void PostEvent(IntPtr app, IntPtr sel, IntPtr e, byte atStart);

    [DllImport(CG)] static extern IntPtr CGEventCreateScrollWheelEvent2(IntPtr source, uint units, uint wheelCount, int wheel1, int wheel2, int wheel3);
    [DllImport(CG)] static extern void CGEventSetIntegerValueField(IntPtr e, uint field, long value);
    [DllImport(CG)] static extern void CGEventSetLocation(IntPtr e, CGPoint location);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] static extern void CFRelease(IntPtr cf);

    readonly List<string> _failures = new();
    public bool Passed { get; private set; }
    int _startIndex;

    public void Update(int frame)
    {
        if (frame == 40)
            Post();
        if (frame == 70)
            Check();
    }

    void Post()
    {
        _startIndex = layer.Received.Count;
        var pool = objc_autoreleasePoolPush();
        var app = P(Class("NSApplication"), Sel.SharedApplication);
        var nsEvent = Class("NSEvent");
        var mouseSel = sel_registerName("mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:pressure:");
        var keySel = sel_registerName("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:");
        var post = sel_registerName("postEvent:atStart:");
        var win = window.WindowNumber;
        var size = window.ClientBounds;
        var center = new CGPoint(size.Width / 2, size.Height / 2); // window coordinates, points, bottom up

        void Mouse(ulong type, double x, double y, ulong flags = 0)
            => PostEvent(app, post, MouseEvent(nsEvent, mouseSel, type, new CGPoint(x, y), flags, 0, win, IntPtr.Zero, 0, 1, type is 1 or 3 ? 1f : 0f), 0);
        void Key(ulong type, ushort code, string chars, ulong flags = 0)
            => PostEvent(app, post, KeyEvent(nsEvent, keySel, type, center, flags, 0, win, IntPtr.Zero, NSString(chars), NSString(chars.ToLowerInvariant()), 0, code), 0);

        Mouse(1, 2, 2);                                // left down in the corner, inside the content: AppKit's, to resize
        Mouse(2, 2, 2);
        Mouse(5, center.X, center.Y);                  // move to the center
        Mouse(1, center.X, center.Y);                  // left down
        Mouse(6, center.X + 40, center.Y + 20);        // drag right and up (AppKit y up)
        Mouse(2, center.X + 40, center.Y + 20);        // left up
        Mouse(3, center.X - 30, center.Y);             // right down
        Mouse(4, center.X - 30, center.Y);             // right up
        Key(12, 0x38, "", 1 << 17 | 0x02);             // left shift down (flagsChanged)
        Key(10, 0x00, "A", 1 << 17 | 0x02);            // 'A' with shift
        Key(11, 0x00, "A", 1 << 17 | 0x02);
        Key(12, 0x38, "", 0);                          // shift up
        Key(10, 0x7B, "");         // left arrow: no text
        Key(10, 0x33, "\u007F");                       // backspace: KeyPress '\b'
        Key(10, 0x08, "c", 1 << 20);                   // Cmd+C: KeyDown C with Control, no text

        // A precise scroll (trackpad-like), 30 pixels up, aimed at the window
        var scroll = CGEventCreateScrollWheelEvent2(IntPtr.Zero, 0 /* pixel */, 1, 30, 0, 0);
        var frame = window.ClientBounds; // top-left based, global CG coordinates are top-left too
        CGEventSetLocation(scroll, new CGPoint(frame.X + frame.Width / 2, frame.Y + frame.Height / 2));
        CGEventSetIntegerValueField(scroll, 91, win); // kCGMouseEventWindowUnderMousePointer
        CGEventSetIntegerValueField(scroll, 92, win); // ...ThatCanHandleThisEvent
        var scrollEvent = P(nsEvent, sel_registerName("eventWithCGEvent:"), scroll);
        PostEvent(app, post, scrollEvent, 0);
        CFRelease(scroll);

        objc_autoreleasePoolPop(pool);
        Out.Log($"selftest: posted synthetic events to window {win} at center {center.X},{center.Y} pt");
    }

    void Check()
    {
        var got = layer.Received.Skip(_startIndex).ToList();
        var s = window.Scaling;
        var px = window.SizeInPixels;
        var cx = px.X / 2f; var cy = px.Y / 2f;

        if (got.OfType<MouseDownNotification>().Any(n => n.Position.X < 10 * s))
            _failures.Add("a press in the corner that resizes the window reached the layer");
        T<MouseDownNotification>(got, n => n.Buttons == MouseButtons.Left && Near(n.Position.X, cx) && Near(n.Position.Y, cy), $"left down at the center ({cx},{cy}) px");
        T<MouseMoveNotification>(got, n => Near(n.Position.X, cx + 40 * s) && Near(n.Position.Y, cy - 20 * s), "drag move in pixels, y down");
        T<MouseUpNotification>(got, n => n.Buttons == MouseButtons.Left, "left up");
        T<MouseClickNotification>(got, n => n.Buttons == MouseButtons.Right && n.ClickCount == 1, "right click (VL's Mouse injects clicks)");
        T<KeyDownNotification>(got, n => n.KeyCode == Keys.ShiftKey && n.ModifierKeys == Keys.Shift, "shift down as ShiftKey with Shift");
        T<KeyDownNotification>(got, n => n.KeyCode == Keys.A && n.ModifierKeys == Keys.Shift, "A down with Shift");
        T<KeyPressNotification>(got, n => n.KeyChar == 'A', "KeyPress 'A'");
        T<KeyUpNotification>(got, n => n.KeyCode == Keys.ShiftKey, "shift up");
        T<KeyDownNotification>(got, n => n.KeyCode == Keys.Left, "left arrow");
        T<KeyPressNotification>(got, n => n.KeyChar == '\b', "backspace types '\\b'");
        T<KeyDownNotification>(got, n => n.KeyCode == Keys.C && n.ModifierKeys == Keys.Control, "Cmd+C as Control+C");
        if (got.OfType<KeyPressNotification>().Any(n => n.KeyChar == 'c'))
            _failures.Add("Cmd+C typed text 'c'");
        if (got.OfType<KeyPressNotification>().Any(n => n.KeyChar >= ''))
            _failures.Add("arrow key typed a private-use character");
        T<MouseWheelNotification>(got, n => n.WheelDelta == 360, "precise scroll of 30 px = 360 wheel units");
        if (window.Keyboard.Modifiers != Keys.None)
            _failures.Add($"Keyboard.Modifiers after release: {window.Keyboard.Modifiers}");
        CheckNothingAutoreleased();

        Passed = _failures.Count == 0;
        Out.Log($"selftest: {got.Count} notifications: " + string.Join(" | ", got.Where(n => n is not MouseMoveNotification).Select(TestLayer.Describe)));
        Out.Log(Passed ? "selftest: PASSED" : "selftest: FAILED: " + string.Join("; ", _failures));
    }

    // What the patch may read or call each frame outside the renderer's autorelease pool must leave nothing in the
    // caller's pool (on the main thread it is never drained: a leak per frame). A pool token is the address of its
    // boundary in the pool page, so two tokens are 8 bytes apart when nothing was autoreleased between them.
    void CheckNothingAutoreleased()
    {
        var bounds = window.ClientBounds;
        void Measure(string what, Action action)
        {
            long least = long.MaxValue;
            for (int i = 0; i < 3; i++)
            {
                var t1 = objc_autoreleasePoolPush();
                action();
                var t2 = objc_autoreleasePoolPush();
                objc_autoreleasePoolPop(t1);
                if ((long)t2 > (long)t1)
                    least = Math.Min(least, (long)t2 - (long)t1);
            }
            Out.Log($"selftest: {what}: {(least - IntPtr.Size) / IntPtr.Size} objects autoreleased");
            if (least != IntPtr.Size)
                _failures.Add($"{what} autoreleases ({(least - IntPtr.Size) / IntPtr.Size} objects)");
        }
        Measure("ClientBounds", () => _ = window.ClientBounds);
        Measure("SetClientBounds", () => window.SetClientBounds(bounds));
        Measure("RefreshRate", () => _ = window.RefreshRate);
        Measure("CanDraw, FullScreen, IsOpen", () => _ = window.CanDraw && window.FullScreen && window.IsOpen);
    }

    void T<TN>(List<INotification> got, Func<TN, bool> match, string what) where TN : INotification
    {
        if (!got.OfType<TN>().Any(match))
            _failures.Add(what);
    }

    static bool Near(float a, float b) => Math.Abs(a - b) <= 1.5f;
}
