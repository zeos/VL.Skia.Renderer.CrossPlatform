using Stride.Core.Mathematics;
using VL.Skia.Renderer.CrossPlatform.Interop;
using VL.Skia.Renderer.CrossPlatform.Mac;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace TestHost;

/// <summary>
/// Window lifecycle without a person: move/resize through the bounds API, full screen on and off, the app hidden
/// (Cmd+H) and shown again (the window stays open), Quit (closes; opened again, the window stays open), then the
/// close button's action (performClose:). Logs what the
/// window reports at each step; the app must end by itself after.
/// </summary>
sealed class LifecycleTest(MacWindow window)
{
    readonly List<string> _failures = new();
    int _step;
    int _stepFrame;
    bool _done;
    public bool Passed => _done && _failures.Count == 0;

    public void Update(int frame)
    {
        void Next() { _step++; _stepFrame = frame; }
        var since = frame - _stepFrame;
        switch (_step)
        {
            case 0 when frame >= 30:
                window.SetClientBounds(new RectangleF(100, 120, 800, 500));
                Next();
                break;
            case 1 when since >= 10:
                Check("bounds after SetClientBounds", window.ClientBounds == new RectangleF(100, 120, 800, 500), window.ClientBounds.ToString());
                Check("pixel size 2x", window.SizeInPixels == new Int2((int)(800 * window.Scaling), (int)(500 * window.Scaling)), window.SizeInPixels.ToString());
                window.FullScreen = true;
                Next();
                break;
            case 2 when window.FullScreen && since >= 90: // the full screen animation takes about a second
                Out.Log($"lifecycle: full screen: bounds {window.ClientBounds}, {window.SizeInPixels} px");
                Check("full screen is larger", window.SizeInPixels.X > 1600, window.SizeInPixels.ToString());
                window.FullScreen = false;
                Next();
                break;
            case 2 when since >= 400:
                Check("full screen reached", false, "timeout");
                Next();
                break;
            case 3 when !window.FullScreen && since >= 90:
                Out.Log($"lifecycle: back from full screen: bounds {window.ClientBounds}, {window.SizeInPixels} px");
                Check("windowed bounds restored", window.ClientBounds == new RectangleF(100, 120, 800, 500), window.ClientBounds.ToString());
                // Cmd+H (a key event through the pump to the app menu): the app hides, its windows are not visible
                // (isVisible NO) but stay open
                PostCommandH();
                Next();
                break;
            case 3 when since >= 400:
                Check("left full screen", false, "timeout");
                Next();
                break;
            case 4 when since >= 30:
                Check("Cmd+H hid the app", B(MacApplication.App, sel_registerName("isHidden")) != 0, "");
                Check("a hidden app's window stays open", window.IsOpen, $"IsOpen {window.IsOpen}");
                Check("and does not draw", !window.CanDraw, $"CanDraw {window.CanDraw}");
                V(MacApplication.App, sel_registerName("unhide:"), IntPtr.Zero);
                Next();
                break;
            case 5 when Visible || since >= 120:
                // (visible, not CanDraw: another app's window may cover it)
                Check("shown again after unhide", window.IsOpen && Visible, $"IsOpen {window.IsOpen}, visible {Visible}");
                // Quit (what Cmd+Q's menu item calls): the window closes; opened again by the patch it stays open
                V(MacApplication.App, Sel.Terminate, IntPtr.Zero);
                window.Update();
                Check("closed by Quit", !window.IsOpen, $"IsOpen {window.IsOpen}");
                window.Show();
                Next();
                break;
            case 6 when since >= 30:
                Check("opened again after Quit, stays open", window.IsOpen, $"IsOpen {window.IsOpen}");
                // What the red close button does
                V(window.Handle, Sel.PerformClose, IntPtr.Zero);
                window.Update();
                Check("closed by the close button", !window.IsOpen, $"IsOpen {window.IsOpen}");
                _done = true;
                Out.Log(Passed ? "lifecycle: PASSED" : "lifecycle: FAILED: " + string.Join("; ", _failures));
                Next();
                break;
        }
    }

    [System.Runtime.InteropServices.DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern IntPtr KeyEvent(IntPtr cls, IntPtr sel, ulong type, CGPoint location, ulong flags, double timestamp,
        long windowNumber, IntPtr context, IntPtr characters, IntPtr charactersIgnoringModifiers, byte isARepeat, ushort keyCode);
    [System.Runtime.InteropServices.DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern void PostEvent(IntPtr app, IntPtr sel, IntPtr e, byte atStart);

    bool Visible => B(window.Handle, Sel.IsVisible) != 0;

    void PostCommandH()
    {
        var pool = objc_autoreleasePoolPush();
        var keySel = sel_registerName("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:");
        foreach (var type in new ulong[] { 10, 11 }) // key down, key up
            PostEvent(MacApplication.App, sel_registerName("postEvent:atStart:"), KeyEvent(Class("NSEvent"), keySel, type,
                new CGPoint(10, 10), 1 << 20, 0, window.WindowNumber, IntPtr.Zero, NSString("h"), NSString("h"), 0, 0x04), 0);
        objc_autoreleasePoolPop(pool);
    }

    void Check(string what, bool ok, string actual)
    {
        Out.Log($"lifecycle: {(ok ? "ok" : "FAIL")}: {what} ({actual})");
        if (!ok)
            _failures.Add($"{what} ({actual})");
    }
}
