using Stride.Core.Mathematics;
using VL.Skia.CrossPlatform.Interop;
using VL.Skia.CrossPlatform.Mac;
using static VL.Skia.CrossPlatform.Interop.ObjC;

namespace TestHost;

/// <summary>
/// Window lifecycle without a person: move/resize through the bounds API, full screen on and off, then the close
/// button's action (performClose:). Logs what the window reports at each step; the app must end by itself after.
/// </summary>
sealed class LifecycleTest(MacWindow window)
{
    readonly List<string> _failures = new();
    int _step;
    int _stepFrame;
    public bool Passed => _failures.Count == 0;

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
                // What the red close button does
                V(window.Handle, Sel.PerformClose, IntPtr.Zero);
                window.Update();
                Check("closed by the close button", !window.IsOpen, $"IsOpen {window.IsOpen}");
                Out.Log(Passed ? "lifecycle: PASSED" : "lifecycle: FAILED: " + string.Join("; ", _failures));
                Next();
                break;
            case 3 when since >= 400:
                Check("left full screen", false, "timeout");
                Next();
                break;
        }
    }

    void Check(string what, bool ok, string actual)
    {
        Out.Log($"lifecycle: {(ok ? "ok" : "FAIL")}: {what} ({actual})");
        if (!ok)
            _failures.Add($"{what} ({actual})");
    }
}
