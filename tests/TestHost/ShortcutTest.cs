using System.Runtime.InteropServices;
using VL.Skia.Renderer.CrossPlatform;
using VL.Skia.Renderer.CrossPlatform.Interop;
using VL.Skia.Renderer.CrossPlatform.Mac;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace TestHost;

/// <summary>
/// macOS: Cmd+2 (screenshot onto the clipboard), Shift+Cmd+2 (into a file) and F2 (performance meter) on Metal, end to
/// end without a person: posts synthetic key NSEvents into the app's own queue (as <see cref="SelfTest"/>; nothing goes
/// to other apps), then checks that the pasteboard holds a PNG of the window's size, that a new PNG of that size is in
/// Pictures (or the home folder) and that the meter is visible and drawn into the drawable.
/// </summary>
sealed unsafe class ShortcutTest(RendererNode renderer, MacWindow window)
{
    const string Lib = "/usr/lib/libobjc.A.dylib";

    [DllImport(Lib, EntryPoint = "objc_msgSend")]
    static extern IntPtr KeyEvent(IntPtr cls, IntPtr sel, ulong type, CGPoint location, ulong flags, double timestamp,
        long windowNumber, IntPtr context, IntPtr characters, IntPtr charactersIgnoringModifiers, byte isARepeat, ushort keyCode);

    [DllImport(Lib, EntryPoint = "objc_msgSend")] static extern void PostEvent(IntPtr app, IntPtr sel, IntPtr e, byte atStart);

    const ulong Shift = 1 << 17, Command = 1 << 20, Function = 1 << 23;
    readonly DateTime _start = DateTime.Now;
    readonly List<string> _failures = new();
    bool _meterDrawn, _meterChecked;
    int _cornerBefore = -1;
    public bool Done { get; private set; }

    public void Update(int frame)
    {
        if (frame == 30)
            CountCorner(before: true);
        if (frame == 40)
            Post();
        if (frame == 60)
            CountCorner(before: false);
        if (frame == 120)
            Check();
    }

    void Post()
    {
        var pool = objc_autoreleasePoolPush();
        var app = P(Class("NSApplication"), Sel.SharedApplication);
        var nsEvent = Class("NSEvent");
        var keySel = sel_registerName("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:");
        var post = sel_registerName("postEvent:atStart:");
        var win = window.WindowNumber;
        var at = new CGPoint(10, 10);
        void Key(ulong type, ushort code, string chars, ulong flags, string? plain = null)
            => PostEvent(app, post, KeyEvent(nsEvent, keySel, type, at, flags, 0, win, IntPtr.Zero, NSString(chars), NSString(plain ?? chars), 0, code), 0);
        Key(10, 0x13, "2", Command);          // Cmd+2 down, up: the clipboard
        Key(11, 0x13, "2", Command);
        Key(10, 0x13, "@", Command | Shift, "2"); // Shift+Cmd+2 down, up: a file
        Key(11, 0x13, "@", Command | Shift, "2");
        Key(10, 0x78, "", Function);    // F2 down, up
        Key(11, 0x78, "", Function);
        objc_autoreleasePoolPop(pool);
        Out.Log("shortcut test: Cmd+2, Shift+Cmd+2 and F2 posted into the app's queue");
    }

    // The meter is drawn top left: many more pixels there differ from the clear color with it than before F2
    void CountCorner(bool before)
    {
        renderer.AfterRender = surface =>
        {
            renderer.AfterRender = null;
            using var image = surface.Snapshot();
            using var raster = image.ToRasterImage();
            using var pixmap = raster.PeekPixels();
            var clear = pixmap.GetPixelColor(image.Width - 2, image.Height - 2);
            var different = 0;
            for (int y = 0; y < Math.Min(80, image.Height); y += 2)
                for (int x = 0; x < Math.Min(300, image.Width); x += 2)
                    if (pixmap.GetPixelColor(x, y) != clear)
                        different++;
            if (before)
                _cornerBefore = different;
            else
            {
                _meterDrawn = _cornerBefore >= 0 && different > _cornerBefore + 50;
                _meterChecked = true;
            }
            Out.Log($"shortcut test: {different} pixels differ from the clear color in the meter's corner ({(before ? "before" : "after")} F2)");
        };
    }

    void Check()
    {
        if (renderer.PerfMeter is not { Visible: true })
            _failures.Add("F2: the performance meter is not visible");
        if (!_meterChecked)
            _failures.Add("F2: no frame was read back");
        else if (!_meterDrawn)
            _failures.Add("F2: the meter is not in the drawable");
        renderer.Capture?.WaitForSave(TimeSpan.FromSeconds(2));
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        var folder = Directory.Exists(pictures) ? pictures : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var png = new DirectoryInfo(folder).GetFiles("*.png").Where(f => f.LastWriteTime >= _start)
            .OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
        CheckPasteboard(window.SizeInPixels.X, window.SizeInPixels.Y);
        if (png == null)
            _failures.Add($"Shift+Cmd+2: no new PNG in {folder}");
        else
        {
            using var bitmap = SkiaSharp.SKBitmap.Decode(png.FullName);
            var size = window.SizeInPixels;
            Out.Log($"shortcut test: {png.FullName} {bitmap?.Width}x{bitmap?.Height}");
            if (bitmap == null || bitmap.Width != size.X || bitmap.Height != size.Y)
                _failures.Add($"Shift+Cmd+2: {png.Name} is {bitmap?.Width}x{bitmap?.Height}, the drawable {size.X}x{size.Y}");
        }
        Out.Log(_failures.Count == 0 ? "shortcut test passed" : "shortcut test FAILED: " + string.Join("; ", _failures));
        if (_failures.Count > 0)
            Patch.ExitCode = 1;
        Done = true;
    }

    void CheckPasteboard(int width, int height)
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            var board = P(Class("NSPasteboard"), sel_registerName("generalPasteboard"));
            var data = P(board, sel_registerName("dataForType:"), NSString("public.png"));
            if (data == IntPtr.Zero)
            {
                _failures.Add("Cmd+2: no PNG on the pasteboard");
                return;
            }
            var bytes = new byte[(int)U(data, Sel.Length)];
            Marshal.Copy(P(data, sel_registerName("bytes")), bytes, 0, bytes.Length);
            using var bitmap = SkiaSharp.SKBitmap.Decode(bytes);
            Out.Log($"shortcut test: pasteboard PNG {bitmap?.Width}x{bitmap?.Height}");
            if (bitmap == null || bitmap.Width != width || bitmap.Height != height)
                _failures.Add($"Cmd+2: the pasteboard's PNG is {bitmap?.Width}x{bitmap?.Height}, the drawable {width}x{height}");
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }
}
