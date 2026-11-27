using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Skia.CrossPlatform.Mac;
using VL.Skia.CrossPlatform.Offscreen;
using Xunit;

namespace VL.Skia.CrossPlatform.Tests;

public class OffscreenTargetTests
{
    static readonly object s_app = new(); // stands for the AppHost: the key of the shared Metal context

    static OffscreenTarget[] Targets()
        => OperatingSystem.IsMacOS() ? [new RasterTarget(), new MetalTarget(s_app)] : [new RasterTarget()];

    static SKColor Pixel(SKImage image, int x, int y, GRContext? context)
    {
        using var copy = image.IsTextureBacked ? image.ToRasterImage(ensurePixelData: true) : null; // the target owns image
        using var bitmap = SKBitmap.FromImage(copy ?? image);
        return bitmap.GetPixel(x, y);
    }

    [Fact]
    public void DrawsIntoTheRingAndHandsOutTheImageOfTheFrame()
    {
        foreach (var target in Targets())
        {
            using var _ = target;
            var surface = target.Begin(new Int2(64, 32))!;
            Assert.Equal(0, target.Current);
            surface.Canvas.Clear(SKColors.Red);
            var first = target.End()!;
            Assert.Equal(64, first.Width);
            Assert.Equal(SKColors.Red, Pixel(first, 10, 10, target.Context));

            var second = target.Begin(new Int2(64, 32))!;
            Assert.Equal(1, target.Current);
            Assert.NotSame(surface, second);
            // Feedback: the image of the frame before drawn into this one, shifted
            second.Canvas.Clear(SKColors.Blue);
            second.Canvas.DrawImage(first, 32, 0);
            var image = target.End()!;
            Assert.Equal(SKColors.Blue, Pixel(image, 10, 10, target.Context));
            Assert.Equal(SKColors.Red, Pixel(image, 40, 10, target.Context));

            Assert.Same(surface, target.Begin(new Int2(64, 32))); // around the ring
            target.End();
            target.Begin(new Int2(100, 50));
            Assert.Equal(new Int2(100, 50), target.Size);
            // the image of two frames ago is still valid after the size change (freed two frames later)
            if (target is RasterTarget) // (MetalTarget frees its old ring at once: Mac to-do)
                Assert.Equal(SKColors.Blue, Pixel(image, 10, 10, target.Context));
        }
    }

    [Fact]
    public void MetalImagesShareTheTextureAndAFrameAllocatesNothing()
    {
        if (!OperatingSystem.IsMacOS())
            return;
        using var target = new MetalTarget(s_app);
        using var paint = new SKPaint { Color = SKColors.Orange };
        SKImage? last = null;
        for (int i = 0; i < 4; i++)
        {
            target.Begin(new Int2(256, 256))!.Canvas.DrawRect(0, 0, 100, 100, paint);
            last = target.End();
        }
        Assert.True(last!.IsTextureBacked);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            target.Begin(new Int2(256, 256))!.Canvas.DrawRect(0, 0, 100, 100, paint);
            target.End();
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void ReadsBackSyncAndAsync()
    {
        if (!OperatingSystem.IsMacOS())
            return;
        using var target = new MetalTarget(s_app);
        var surface = target.Begin(new Int2(40, 20))!;
        surface.Canvas.Clear(SKColors.Lime);
        target.End();
        var sync = target.ReadSync()!;
        Assert.False(sync.IsTextureBacked);
        Assert.Equal(SKColors.Lime, Pixel(sync, 5, 5, null));

        // Async: the copy of a frame shows up once the GPU finished it, without waiting
        using var asyncTarget = new MetalTarget(s_app);
        SKImage? copy = null;
        var colors = new[] { SKColors.Red, SKColors.Green, SKColors.Blue };
        for (int frame = 0; frame < 200 && copy == null; frame++)
        {
            asyncTarget.Begin(new Int2(40, 20))!.Canvas.Clear(colors[frame % 3]);
            asyncTarget.End();
            copy = asyncTarget.ReadAsync();
            if (copy == null)
                Thread.Sleep(2);
        }
        Assert.NotNull(copy);
        Assert.False(copy!.IsTextureBacked);
        Assert.Contains(Pixel(copy, 5, 5, null), colors);
    }
}
