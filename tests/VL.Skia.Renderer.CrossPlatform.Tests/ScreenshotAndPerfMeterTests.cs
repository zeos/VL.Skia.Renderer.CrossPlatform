using System.Reactive.Linq;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

/// <summary>Ctrl+2 (screenshot onto the clipboard), Shift+Ctrl+2 (into a file) and F2 (performance meter), as VL.Skia's Renderer.</summary>
public class ScreenshotAndPerfMeterTests
{
    sealed class FakeWindow : SkiaWindow
    {
        public override string Title { get; set; } = "";
        public override RectangleF ClientBounds => default;
        public override void SetClientBounds(RectangleF bounds) { }
        public override Int2 SizeInPixels => default;
        public override float Scaling => 1;
        public override bool IsOpen => true;
        public override bool IsFocused => true;
        public override bool FullScreen { get; set; }
        public override bool AlwaysOnTop { get; set; }
        public override Mouse Mouse => null!;
        public override Keyboard Keyboard => null!;
        public override IObservable<INotification> Notifications => Observable.Empty<INotification>();
        public override void Show() { }
        public override void Close() { }
        public override void Dispose() { }
    }

    [Fact]
    public void Ctrl2AndF2RunTheirActionsOnlyWithShortcutsOn()
    {
        var window = new FakeWindow();
        int toggles = 0;
        var shots = new List<bool>();
        var keys = new KeyboardShortcuts { EditorCommands = () => null, Screenshot = shots.Add, TogglePerfMeter = () => toggles++ };
        var ctrl2 = new KeyDownNotification(Keys.D2, Keys.Control, window);
        Assert.True(keys.Handle(window, ctrl2, true));
        Assert.True(ctrl2.Handled);
        Assert.True(keys.Handle(window, new KeyUpNotification(Keys.D2, Keys.Control, window), true)); // its key up too
        Assert.True(keys.Handle(window, new KeyDownNotification(Keys.D2, Keys.Control | Keys.Shift, window), true));
        Assert.True(keys.Handle(window, new KeyDownNotification(Keys.F2, Keys.None, window), true));
        Assert.Equal([false, true], shots); // Ctrl+2 the clipboard, Shift+Ctrl+2 a file
        Assert.Equal(1, toggles);
        Assert.False(keys.Handle(window, new KeyDownNotification(Keys.D2, Keys.Control, window), false)); // shortcuts off: the layer gets them
        Assert.False(keys.Handle(window, new KeyDownNotification(Keys.F2, Keys.None, window), false));
        Assert.False(keys.Handle(window, new KeyDownNotification(Keys.D2, Keys.None, window), true)); // a plain 2 is typing
        Assert.False(keys.Handle(window, new KeyDownNotification(Keys.F2, Keys.Control, window), true)); // Ctrl+F2 is no shortcut
        Assert.Equal(2, shots.Count);
        Assert.Equal(1, toggles);
    }

    [Fact]
    public void WithoutActionsTheKeysGoToTheLayer()
    {
        var window = new FakeWindow();
        var keys = new KeyboardShortcuts { EditorCommands = () => null };
        Assert.False(keys.Handle(window, new KeyDownNotification(Keys.D2, Keys.Control, window), true));
        Assert.False(keys.Handle(window, new KeyDownNotification(Keys.F2, Keys.None, window), true));
    }

    [Fact]
    public async Task Ctrl2CopiesTheNextFrameToTheClipboardOnTheNextTick()
    {
        using var surface = SKSurface.Create(new SKImageInfo(64, 48));
        surface.Canvas.Clear(SKColors.Red);
        byte[]? copied = null;
        var capture = new FrameCapture { Clipboard = png => { copied = png; return null; } };
        var logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        capture.Request(toFile: false);
        capture.AfterRender(surface, "test", logger);
        await capture.LastSave;
        Assert.Null(copied);  // encoded on the thread pool, put on the clipboard on the main thread:
        capture.Tick(logger); // the next frame's tick
        Assert.NotNull(copied);
        using var image = SKImage.FromEncodedData(copied);
        Assert.Equal(64, image.Width);
        Assert.Equal(48, image.Height);
        copied = null;
        capture.Tick(logger);
        Assert.Null(copied); // once
    }

    [Fact]
    public void TheWindowsClipboardGetsABottomUpDib()
    {
        using var surface = SKSurface.Create(new SKImageInfo(3, 2));
        surface.Canvas.Clear(SKColors.Blue);
        using (var red = new SKPaint { Color = SKColors.Red })
            surface.Canvas.DrawRect(0, 0, 3, 1, red); // top row red
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        var dib = Windows.WindowsClipboard.Dib(data.ToArray())!;
        Assert.Equal(40 + 3 * 2 * 4, dib.Length);
        Assert.Equal(40, BitConverter.ToInt32(dib, 0));
        Assert.Equal(3, BitConverter.ToInt32(dib, 4));
        Assert.Equal(2, BitConverter.ToInt32(dib, 8));
        Assert.Equal(32, BitConverter.ToInt16(dib, 14));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, dib[40..44]);             // first row in memory: the bottom, blue (BGRA)
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, dib[(40 + 12)..(40 + 16)]); // then the top, red
    }

    [Fact]
    public void ScreenshotFileNamesAreSafeOnEverySystem()
    {
        var t = new DateTime(2026, 11, 29, 17, 30, 12);
        Assert.Equal("Skia.CrossPlatform (Linux _ OpenGL ES _ Wayland) 2026-11-29 17-30-12.png",
            FrameCapture.FileName("Skia.CrossPlatform (Linux / OpenGL ES / Wayland)", t));
        Assert.Equal("a_b_c_d_e_f_g_h_i 2026-11-29 17-30-12.png", FrameCapture.FileName("a\\b:c*d?e\"f<g>h|i", t));
        Assert.Equal("Skia 2026-11-29 17-30-12.png", FrameCapture.FileName("  ", t));
        Assert.True(FrameCapture.FileName(new string('x', 300), t).Length < 130);
        Assert.False(string.IsNullOrEmpty(FrameCapture.Folder()));
    }

    [Fact]
    public async Task TheNextFrameIsSavedAsPngOnlyWhenRequested()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vlskia-capture-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var surface = SKSurface.Create(new SKImageInfo(64, 48));
            surface.Canvas.Clear(SKColors.Red);
            var capture = new FrameCapture { FolderOverride = folder };
            var logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
            capture.AfterRender(surface, "test", logger);
            Assert.False(Directory.Exists(folder)); // nothing asked for
            capture.Request(toFile: true);
            Assert.True(capture.Requested);
            capture.AfterRender(surface, "test", logger);
            Assert.False(capture.Requested);
            await capture.LastSave;
            var file = Assert.Single(Directory.GetFiles(folder, "test *.png"));
            using var image = SKImage.FromEncodedData(file);
            Assert.Equal(64, image.Width);
            Assert.Equal(48, image.Height);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    sealed class NeverOnTopWindow : SkiaWindow // as on Wayland: no always on top
    {
        public override string Title { get; set; } = "";
        public override RectangleF ClientBounds => default;
        public override void SetClientBounds(RectangleF bounds) { }
        public override Int2 SizeInPixels => default;
        public override float Scaling => 1;
        public override bool IsOpen => true;
        public override bool IsFocused => true;
        public override bool FullScreen { get; set; }
        public override bool AlwaysOnTop { get => false; set { } }
        public override Mouse Mouse => null!;
        public override Keyboard Keyboard => null!;
        public override IObservable<INotification> Notifications => Observable.Empty<INotification>();
        public override void Show() { }
        public override void Close() { }
        public override void Dispose() { }
    }

    [Fact]
    public void CtrlTWritesWhatTheWindowReallyIsIntoTheChannel()
    {
        var window = new NeverOnTopWindow();
        var channel = VL.Lib.Reactive.Channel.Create(false);
        var keys = new KeyboardShortcuts { EditorCommands = () => null, AlwaysOnTop = channel };
        Assert.True(keys.Handle(window, new KeyDownNotification(Keys.T, Keys.Control, window), true));
        Assert.False(channel.Value); // not true: the window cannot be on top
    }

    [Fact]
    public void ALinearColorSpaceFrameIsSavedAsSrgb()
    {
        using var linear = SKColorSpace.CreateSrgbLinear();
        using var surface = SKSurface.Create(new SKImageInfo(4, 4, SKColorType.Rgba8888, SKAlphaType.Premul, linear));
        surface.Canvas.Clear(new SKColor(128, 128, 128)); // sRGB mid gray, stored as linear ~55
        using var image = surface.Snapshot();
        using var srgb = FrameCapture.ToSrgb(image);
        Assert.NotNull(srgb);
        Assert.True(srgb!.ColorSpace == null || srgb.ColorSpace.IsSrgb);
        using var bitmap = SKBitmap.FromImage(srgb);
        Assert.InRange(bitmap.GetPixel(1, 1).Red, 126, 130); // back to the gray the layer drew
        using var plain = SKSurface.Create(new SKImageInfo(4, 4));
        using var plainImage = plain.Snapshot();
        Assert.Null(FrameCapture.ToSrgb(plainImage));       // sRGB already: nothing to do
    }

    [Fact]
    public void ARequestNoFrameTakesIsDropped()
    {
        var capture = new FrameCapture { RequestTimeout = TimeSpan.FromMilliseconds(20) };
        var logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        capture.Request(toFile: false);
        capture.Tick(logger);
        Assert.True(capture.Requested);  // still waiting for a frame
        Thread.Sleep(50);
        capture.Tick(logger);
        Assert.False(capture.Requested); // no frame came (window closed, minimized): dropped, not saved much later
    }

    [Fact]
    public void TwoScreenshotsInOneSecondGetTwoFiles()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vlskia-names-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            using (FrameCapture.CreateNew(folder, "a.png", out var first))
                Assert.EndsWith("a.png", first);
            using (FrameCapture.CreateNew(folder, "a.png", out var second))
                Assert.EndsWith("a (2).png", second);
            using (FrameCapture.CreateNew(folder, "a.png", out var third))
                Assert.EndsWith("a (3).png", third);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void ThePerfMeterDrawsOnlyWhenVisibleAndAllocatesNothingPerFrame()
    {
        using var surface = SKSurface.Create(new SKImageInfo(320, 200));
        using var meter = new PerfMeterOverlay();
        meter.Draw(surface.Canvas, 2);
        meter.Draw(surface.Canvas, 2);
        Assert.Equal(0, meter.Count); // hidden: nothing recorded
        meter.Visible = true;
        for (int i = 0; i < 200; i++)
            meter.Draw(surface.Canvas, 2);
        Assert.Equal(120, meter.Count);
        Assert.Same(meter.FpsText(60), meter.FpsText(60));
        Assert.Equal("60 fps", meter.FpsText(60));
        Assert.Equal("16.7 ms", meter.MsText(16.66f));
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
            meter.Draw(surface.Canvas, 2);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void AFrameWithoutAScreenshotRequestAllocatesNothing()
    {
        using var surface = SKSurface.Create(new SKImageInfo(320, 200));
        var capture = new FrameCapture();
        var logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        capture.AfterRender(surface, "t", logger); // JIT
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            capture.Tick(logger);
            capture.AfterRender(surface, "t", logger);
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
