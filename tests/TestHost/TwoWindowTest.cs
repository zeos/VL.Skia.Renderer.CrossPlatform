using System.Runtime.InteropServices;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Skia;
using VL.Skia.Renderer.CrossPlatform;
using VL.Skia.Renderer.CrossPlatform.Interop;
using VL.Skia.Renderer.CrossPlatform.Mac;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace TestHost;

/// <summary>
/// --twowindows (macOS): a second Renderer (Cross-Platform) next to the test host's window. Checks: both windows share
/// one Metal GRContext; a mouse click posted to the second window reaches only its layer; an off-screen image (same
/// context) drawn in the second window shows up in its drawable; both windows run at the display's rate while both are
/// open (pacing driven by one window, no halving); after the first window closes, the second keeps the rate and the
/// timer catch-up stays on (the pacing hands over). Ends by closing both windows; the app must end by itself.
/// The Linux counterpart is LinuxWindowTests.SeveralWindowsShareTheContextAndGetTheirOwnInput.
/// </summary>
sealed class TwoWindowTest : IDisposable
{
    static readonly SKColor Probe = new(0x20, 0xA0, 0x60);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern IntPtr MouseEvent(IntPtr cls, IntPtr sel, ulong type, CGPoint location, ulong flags, double timestamp,
        long windowNumber, IntPtr context, long eventNumber, long clickCount, float pressure);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")] static extern void PostEvent(IntPtr app, IntPtr sel, IntPtr e, byte atStart);

    readonly RendererNode _first;
    readonly TestLayer _firstLayer;
    readonly RendererNode _second;
    readonly TestLayer _secondLayer;
    readonly OffscreenRendererNode _offscreen;
    readonly ImageLayer _imageLayer = new();
    readonly List<string> _failures = new();
    int _step, _stepFrame, _firstFrames, _secondFrames, _firstStart, _secondStart;
    SKColor? _readBack;
    bool? _upStillQueued;

    public TwoWindowTest(NodeContext context, RendererNode first, TestLayer firstLayer)
    {
        (_first, _firstLayer) = (first, firstLayer);
        _second = new RendererNode(context, new RectangleF(760, 120, 400, 300));
        _secondLayer = new TestLayer(((MacWindow)_second.Window!).DeviceName);
        _offscreen = new OffscreenRendererNode(context);
    }

    public bool Done { get; private set; }
    public bool Passed => Done && _failures.Count == 0;

    MacWindow First => (MacWindow)_first.Window!;
    MacWindow Second => (MacWindow)_second.Window!;

    /// <summary>Called each frame after the first window rendered (renderTime &gt; 0: it drew).</summary>
    public void Update(int frame, float firstRenderTime)
    {
        // The second window shows its test layer with the off-screen image in the corner
        var image = _offscreen.Update(new ClearOnly(Probe), 64, 64, new Color4(0, 0, 0, 1), true, CommonSpace.PixelTopLeft,
            null, null, true, OffScreenReadback.Off, default, default, out _, out _);
        _imageLayer.Image = image;
        _imageLayer.Input = _secondLayer;
        _second.Update(_imageLayer, "Second window", new Color4(0.1f, 0.05f, 0.05f, 1), true, CommonSpace.Normalized,
            true, true, null, true, true, -1f, true, out var secondOpen, out var secondRenderTime);
        if (firstRenderTime > 0)
            _firstFrames++;
        if (secondRenderTime > 0)
            _secondFrames++;

        void Next() { _step++; _stepFrame = frame; }
        var since = frame - _stepFrame;
        switch (_step)
        {
            case 0 when frame >= 40:
                Check("one GRContext for both windows", ReferenceEquals(First.Gpu.GRContext, Second.Gpu.GRContext), "");
                Check("the off-screen image is on that context", image?.IsTextureBacked == true && ReferenceEquals(_offscreen.Context, First.Gpu.GRContext), $"{image?.IsTextureBacked}");
                // Both windows pump each frame: after the first pump defers the mouse-down (AppKit gets it after the frame),
                // the second must not hand the mouse-up behind it to AppKit first (AppKit would then track a drag that
                // never ends: a click on the title bar of the other window moved it with the mouse)
                ModalLoop.SendEventForTest = e =>
                {
                    ModalLoop.SendEventForTest = null;
                    _upStillQueued = NextEvent(MacApplication.App, Sel.NextEventMatchingMask, 1 << 2 /* left up */,
                        P(Class("NSDate"), Sel.DistantPast), NSString("kCFRunLoopDefaultMode"), 0) != IntPtr.Zero;
                    V(MacApplication.App, Sel.SendEvent, e);
                };
                PostClick(Second);
                (_firstStart, _secondStart) = (_firstLayer.Received.Count, _secondLayer.Received.Count);
                _second.AfterRender = surface =>
                {
                    _second.AfterRender = null;
                    var pixel = new byte[4];
                    unsafe
                    {
                        fixed (byte* p = pixel)
                            if (surface.ReadPixels(new SKImageInfo(1, 1, SKColorType.Bgra8888, SKAlphaType.Premul), (IntPtr)p, 4, 32, 32))
                                _readBack = new SKColor(pixel[2], pixel[1], pixel[0], pixel[3]);
                    }
                };
                Next();
                break;
            case 1 when since >= 20:
                var secondGot = _secondLayer.Received.Skip(_secondStart).OfType<MouseDownNotification>().Any();
                var firstGot = _firstLayer.Received.Skip(_firstStart).OfType<MouseDownNotification>().Any();
                Check("a click on the second window reaches its layer", secondGot, $"{_secondLayer.Received.Count - _secondStart} notifications");
                Check("and not the first window's", !firstGot, "");
                Check("the mouse-up reaches AppKit after the deferred mouse-down", _upStillQueued == true, $"{_upStillQueued}");
                Check("the off-screen image drawn in the second window", _readBack == Probe, $"{_readBack}");
                (_firstFrames, _secondFrames) = (0, 0);
                Next();
                break;
            case 2 when since >= 180: // 3 s at 60 Hz
                var hz = First.RefreshRate;
                Out.Log($"two windows: {_firstFrames} and {_secondFrames} frames drawn in {since} frames of the mainloop (display {hz} Hz)");
                Check("both windows draw every frame", _firstFrames >= since * 0.95 && _secondFrames >= since * 0.95, $"{_firstFrames}, {_secondFrames} of {since}");
                First.Close();
                (_firstFrames, _secondFrames) = (0, 0);
                Next();
                break;
            case 3 when since >= 180:
                Check("the second window keeps drawing after the first closed", _secondFrames >= since * 0.95, $"{_secondFrames} of {since}");
                Check("the timer catch-up stays on (the second window paces now)", TimerCatchUp.Shared.IsAdjusting, "");
                Out.Log(_failures.Count == 0 ? "two windows: PASSED" : "two windows: FAILED: " + string.Join("; ", _failures));
                Second.Close();
                Done = true;
                Next();
                break;
        }
        _ = secondOpen;
    }

    static void PostClick(MacWindow window)
    {
        var pool = objc_autoreleasePoolPush();
        var app = P(Class("NSApplication"), Sel.SharedApplication);
        var nsEvent = Class("NSEvent");
        var mouseSel = sel_registerName("mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:pressure:");
        var post = sel_registerName("postEvent:atStart:");
        var b = window.ClientBounds;
        var center = new CGPoint(b.Width / 2, b.Height / 2);
        PostEvent(app, post, MouseEvent(nsEvent, mouseSel, 1, center, 0, 0, window.WindowNumber, IntPtr.Zero, 0, 1, 1f), 0);
        PostEvent(app, post, MouseEvent(nsEvent, mouseSel, 2, center, 0, 0, window.WindowNumber, IntPtr.Zero, 0, 1, 0f), 0);
        objc_autoreleasePoolPop(pool);
    }

    void Check(string what, bool ok, string actual)
    {
        Out.Log($"two windows: {(ok ? "ok" : "FAIL")}: {what} ({actual})");
        if (!ok)
            _failures.Add($"{what} ({actual})");
    }

    public void Dispose()
    {
        _offscreen.Dispose();
        _second.Dispose();
    }

    sealed class ClearOnly(SKColor color) : ILayer
    {
        public RectangleF? Bounds => null;
        public void Render(CallerInfo caller) => caller.Canvas.Clear(color);
        public bool Notify(INotification notification, CallerInfo caller) => false;
    }

    /// <summary>The input layer, then the image at the top left (pixels 0..64).</summary>
    sealed class ImageLayer : ILayer
    {
        public ILayer? Input;
        public SKImage? Image;
        public RectangleF? Bounds => null;

        public void Render(CallerInfo caller)
        {
            Input?.Render(caller);
            if (Image is not { } image)
                return;
            var canvas = caller.Canvas;
            canvas.Save();
            canvas.ResetMatrix();
            canvas.DrawImage(image, 0, 0);
            canvas.Restore();
        }

        public bool Notify(INotification notification, CallerInfo caller) => Input?.Notify(notification, caller) ?? false;
    }
}
