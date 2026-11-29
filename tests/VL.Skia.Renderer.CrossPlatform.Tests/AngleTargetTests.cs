using System.Reactive;
using System.Reactive.Subjects;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Skia.Renderer.CrossPlatform.Windows;
using VL.Skia.Egl;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

/// <summary>The Windows GPU target of Renderer (OffScreen Cross-Platform), on a VL.Skia render context (ANGLE) of its own.</summary>
[Collection("Win32")] // GL on one thread at a time, as the windows
public class AngleTargetTests
{
    /// <summary>A VL.Skia render context as an app gets one, without the app (D3D11 device, EGL display and context).</summary>
    sealed class Gpu : IDisposable
    {
        readonly EglDevice _device;
        readonly EglDisplay _display;
        public readonly RenderContext Context;

        public Gpu()
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1))
                throw new PlatformNotSupportedException();
            _device = EglDevice.NewD3D11();
            _display = EglDisplay.FromDevice(_device);
            Context = RenderContext.New(EglContext.New(_display));
        }

        public void Dispose()
        {
            Context.Dispose();
            _display.Dispose();
            _device.Dispose();
        }
    }

    static SKColor Pixel(SKImage image, int x, int y)
    {
        using var copy = image.IsTextureBacked ? image.ToRasterImage(ensurePixelData: true) : null; // the target owns image
        using var bitmap = SKBitmap.FromImage(copy ?? image);
        return bitmap.GetPixel(x, y);
    }

    [Fact]
    public void DrawsIntoTheRingOfTexturesWithFeedback()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var target = new AngleTarget(() => gpu.Context, null);
        Assert.StartsWith("ANGLE", target.Description);
        using var current = target.MakeCurrent();
        Assert.Same(gpu.Context.SkiaContext, target.Context);

        var surface = target.Begin(new Int2(64, 32))!;
        surface.Canvas.Clear(SKColors.Red);
        var first = target.End()!;
        Assert.True(first.IsTextureBacked);
        Assert.Equal(64, first.Width);
        Assert.Equal(SKColors.Red, Pixel(first, 10, 10));

        var second = target.Begin(new Int2(64, 32))!;
        Assert.NotSame(surface, second);
        // Feedback: the image of the frame before drawn into this one, shifted
        second.Canvas.Clear(SKColors.Blue);
        second.Canvas.DrawImage(first, 32, 0);
        var image = target.End()!;
        Assert.Equal(SKColors.Blue, Pixel(image, 10, 10));
        Assert.Equal(SKColors.Red, Pixel(image, 40, 10));

        // Around the ring: the same surface and image (the same texture, no snapshot)
        Assert.Same(surface, target.Begin(new Int2(64, 32)));
        surface.Canvas.Clear(SKColors.Lime);
        Assert.Same(first, target.End());
        Assert.Equal(SKColors.Lime, Pixel(first, 10, 10));

        // A new size: the images of the old one stay valid for two frames (a patch may still draw them), then go
        target.Begin(new Int2(100, 50))!.Canvas.Clear(SKColors.White);
        Assert.Equal(100, target.End()!.Width);
        Assert.Equal(SKColors.Lime, Pixel(first, 10, 10));
        target.Begin(new Int2(100, 50));
        target.End();
        Assert.NotEqual(IntPtr.Zero, first.Handle);
        target.Begin(new Int2(100, 50));
        target.End();
        Assert.Equal(IntPtr.Zero, first.Handle);
    }

    [Fact]
    public void RasterImagesStayValidForTwoFrames()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var target = new AngleTarget(() => gpu.Context, null);
        using var current = target.MakeCurrent();
        SKImage Frame(SKColor color, Int2 size, bool sync)
        {
            target.Begin(size)!.Canvas.Clear(color);
            target.End();
            return (sync ? target.ReadSync() : target.ReadAsync())!;
        }
        var red = Frame(SKColors.Red, new Int2(16, 16), sync: true);
        var green = Frame(SKColors.Green, new Int2(16, 16), sync: true);
        Assert.Equal(SKColors.Red, Pixel(red, 1, 1)); // held for a frame (S+H, FrameDelay): still intact
        Assert.Equal(SKColors.Green, Pixel(green, 1, 1));
        Frame(SKColors.Blue, new Int2(16, 16), sync: true);
        Assert.Equal(SKColors.Green, Pixel(green, 1, 1));
        Assert.Equal(IntPtr.Zero, red.Handle); // two frames later it goes

        // Across a size change too
        var before = Frame(SKColors.Yellow, new Int2(16, 16), sync: true);
        Frame(SKColors.Blue, new Int2(32, 8), sync: true);
        Assert.Equal(SKColors.Yellow, Pixel(before, 1, 1));

        // Sync then async: never an older frame than the last sync one
        var last = Frame(SKColors.Cyan, new Int2(32, 8), sync: true);
        for (int i = 0; i < 3; i++)
        {
            var image = Frame(SKColors.Magenta, new Int2(32, 8), sync: false);
            Assert.Contains(Pixel(image, 1, 1), new[] { SKColors.Cyan, SKColors.Magenta });
        }
        GC.KeepAlive(last);
    }

    [Fact]
    public void ImagesDrawInAnotherSurfaceOfTheContext()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var target = new AngleTarget(() => gpu.Context, null);
        using var current = target.MakeCurrent();
        target.Begin(new Int2(32, 32))!.Canvas.Clear(SKColors.Orange);
        var image = target.End()!;
        // as a VL.Skia renderer window of the app would draw it: a GPU surface of the same GRContext
        using var other = SKSurface.Create(gpu.Context.SkiaContext, false, new SKImageInfo(16, 16, SKColorType.Bgra8888, SKAlphaType.Premul))!;
        other.Canvas.Clear(SKColors.Black);
        other.Canvas.DrawImage(image, SKRect.Create(0, 0, 16, 16));
        using var snapshot = other.Snapshot();
        Assert.Equal(SKColors.Orange, Pixel(snapshot, 8, 8));
    }

    [Fact]
    public void AFrameAllocatesNothing()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var target = new AngleTarget(() => gpu.Context, null);
        using var paint = new SKPaint { Color = SKColors.Orange };
        void Frame()
        {
            using var current = target.MakeCurrent();
            target.Begin(new Int2(256, 256))!.Canvas.DrawRect(0, 0, 100, 100, paint);
            target.End();
        }
        for (int i = 0; i < 4; i++)
            Frame();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            Frame();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public unsafe void ASizeTheGpuCannotMakeIsTriedOnceWithoutGlErrors()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var target = new AngleTarget(() => gpu.Context, null);
        using var current = target.MakeCurrent();
        int max;
        Gl.Gles.glGetIntegerv(Gl.Gles.MAX_TEXTURE_SIZE, &max);
        Assert.True(max >= 2048);
        foreach (var size in new[] { new Int2(0, 0), new Int2(0, 16), new Int2(max + 1, 16), new Int2(16, max + 1) })
        {
            Assert.Null(target.Begin(size));
            Assert.Equal(Gl.Gles.NO_ERROR, Gl.Gles.glGetError());
            for (int i = 0; i < 4; i++)
                Assert.Null(target.Begin(size)); // the ring of the size before goes (once)
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
                Assert.Null(target.Begin(size));
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Null(target.ReadAsync());
            target.Begin(new Int2(32, 32))!.Canvas.Clear(SKColors.Orange);
            Assert.Equal(SKColors.Orange, Pixel(target.End()!, 4, 4));
        }
    }

    [Fact]
    public void ReadsBackSyncAndAsync()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var target = new AngleTarget(() => gpu.Context, null);
        using (target.MakeCurrent())
        {
            var surface = target.Begin(new Int2(40, 20))!;
            surface.Canvas.Clear(SKColors.Lime);
            surface.Canvas.DrawRect(0, 0, 4, 2, new SKPaint { Color = SKColors.Red });
            target.End();
            var sync = target.ReadSync()!;
            Assert.False(sync.IsTextureBacked);
            Assert.Equal(SKColorType.Bgra8888, sync.ColorType);
            Assert.Equal(SKColors.Lime, Pixel(sync, 5, 5));
            Assert.Equal(SKColors.Red, Pixel(sync, 1, 1)); // top left is the top left
        }

        // Async: the copy of a frame shows up once the GPU finished it, without waiting
        using var asyncTarget = new AngleTarget(() => gpu.Context, null);
        SKImage? copy = null;
        var colors = new[] { SKColors.Red, SKColors.Green, SKColors.Blue };
        for (int frame = 0; frame < 200 && copy == null; frame++)
        {
            using (asyncTarget.MakeCurrent())
            {
                var surface = asyncTarget.Begin(new Int2(40, 20))!;
                surface.Canvas.Clear(colors[frame % 3]);
                surface.Canvas.DrawRect(0, 0, 4, 2, new SKPaint { Color = SKColors.White });
                asyncTarget.End();
                copy = asyncTarget.ReadAsync();
            }
            if (copy == null)
                Thread.Sleep(2);
        }
        Assert.NotNull(copy);
        Assert.False(copy!.IsTextureBacked);
        Assert.Contains(Pixel(copy, 5, 5), colors);
        Assert.Equal(SKColors.White, Pixel(copy, 1, 1));
    }

    [Fact]
    public void AsyncReadbackIsTheNewestFinishedFrameInOrder()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var target = new AngleTarget(() => gpu.Context, null);
        var last = -1;
        for (int frame = 0; frame < 60; frame++)
        {
            using (target.MakeCurrent())
            {
                target.Begin(new Int2(8, 8))!.Canvas.Clear(new SKColor((byte)frame, 0, 0));
                target.End();
                if (target.ReadAsync() is { } copy)
                {
                    var red = Pixel(copy, 4, 4).Red;
                    Assert.True(red >= last && red <= frame, $"frame {frame}: copy of {red} after {last}");
                    last = red;
                }
            }
            Thread.Sleep(1);
        }
        // The last frame's copy arrives, however busy the GPU is (no frame count the GPU must keep up with)
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (last < 59 && waited.Elapsed.TotalSeconds < 5)
        {
            using (target.MakeCurrent())
                if (target.ReadAsync() is { } copy)
                {
                    var red = Pixel(copy, 4, 4).Red;
                    Assert.True(red >= last && red <= 59, $"after the frames: copy of {red} after {last}");
                    last = red;
                }
            Thread.Sleep(1);
        }
        Assert.Equal(59, last);
    }

    [Fact]
    public void DeviceLostMakesANewRingOnTheNewContext()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        var lost = new Subject<Unit>();
        var context = gpu.Context;
        using var target = new AngleTarget(() => context, lost);
        using (target.MakeCurrent())
        {
            target.Begin(new Int2(16, 16))!.Canvas.Clear(SKColors.Red);
            target.End();
            target.ReadAsync();
        }
        lost.OnNext(default);
        Assert.Null(target.Image);

        // VL.Skia's provider hands out a new render context after a device loss
        using var gpu2 = new Gpu();
        context = gpu2.Context;
        using (target.MakeCurrent())
        {
            Assert.Same(gpu2.Context.SkiaContext, target.Context);
            target.Begin(new Int2(16, 16))!.Canvas.Clear(SKColors.Blue);
            Assert.Equal(SKColors.Blue, Pixel(target.End()!, 8, 8));
            Assert.Equal(SKColors.Blue, Pixel(target.ReadSync()!, 8, 8));
        }
    }

    [Fact]
    public void ANewContextWithoutDeviceLostAlsoMakesANewRing()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var gpu2 = new Gpu();
        var context = gpu.Context;
        using var target = new AngleTarget(() => context, null);
        using (target.MakeCurrent())
        {
            target.Begin(new Int2(16, 16))!.Canvas.Clear(SKColors.Red);
            target.End();
        }
        context = gpu2.Context;
        using (target.MakeCurrent())
        {
            target.Begin(new Int2(16, 16))!.Canvas.Clear(SKColors.Green);
            Assert.Equal(SKColors.Green, Pixel(target.End()!, 8, 8));
        }
    }
}
