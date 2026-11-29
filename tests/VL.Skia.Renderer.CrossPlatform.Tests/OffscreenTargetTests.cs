using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Skia.Renderer.CrossPlatform.Mac;
using VL.Skia.Renderer.CrossPlatform.Offscreen;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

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
            Assert.Equal(SKColors.Blue, Pixel(image, 10, 10, target.Context));
            target.End();
            target.Begin(new Int2(100, 50));
            target.End();
            Assert.NotEqual(IntPtr.Zero, image.Handle);
            target.Begin(new Int2(100, 50));
            target.End();
            Assert.Equal(IntPtr.Zero, image.Handle);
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

    [Fact]
    public void MetalRasterImagesStayValidForTwoFrames()
    {
        if (!OperatingSystem.IsMacOS())
            return;
        using var target = new MetalTarget(s_app);
        SKImage Frame(SKColor color, Int2 size, bool sync)
        {
            target.Begin(size)!.Canvas.Clear(color);
            target.End();
            return (sync ? target.ReadSync() : target.ReadAsync())!;
        }
        var red = Frame(SKColors.Red, new Int2(16, 16), sync: true);
        var green = Frame(SKColors.Green, new Int2(16, 16), sync: true);
        Assert.Equal(SKColors.Red, Pixel(red, 1, 1, null)); // held for a frame (S+H, FrameDelay): still intact
        Assert.Equal(SKColors.Green, Pixel(green, 1, 1, null));
        Frame(SKColors.Blue, new Int2(16, 16), sync: true);
        Assert.Equal(SKColors.Green, Pixel(green, 1, 1, null));
        Assert.Equal(IntPtr.Zero, red.Handle); // two frames later it goes

        // Across a size change too
        var before = Frame(SKColors.Yellow, new Int2(16, 16), sync: true);
        Frame(SKColors.Blue, new Int2(32, 8), sync: true);
        Assert.Equal(SKColors.Yellow, Pixel(before, 1, 1, null));

        // Sync then async: never an older frame than the last sync one
        var last = Frame(SKColors.Cyan, new Int2(32, 8), sync: true);
        SKImage? copy = null;
        for (int i = 0; i < 200; i++)
        {
            copy = Frame(SKColors.Magenta, new Int2(32, 8), sync: false);
            Assert.Contains(Pixel(copy, 1, 1, null), new[] { SKColors.Cyan, SKColors.Magenta });
            if (Pixel(copy, 1, 1, null) == SKColors.Magenta)
                break;
            Thread.Sleep(2);
        }
        Assert.Equal(SKColors.Magenta, Pixel(copy!, 1, 1, null));
        GC.KeepAlive(last);

        // An async copy (memory of a Metal buffer) held across a size change stays intact
        Frame(SKColors.White, new Int2(20, 20), sync: false);
        Assert.Equal(SKColors.Magenta, Pixel(copy!, 1, 1, null));
    }

    [Fact]
    public void CreatingAMetalContextLeavesNothingInTheCallersAutoreleasePool()
    {
        if (!OperatingSystem.IsMacOS())
            return;
        MacApplication.LoadFrameworks();
        // A pool token is the address of its boundary in the pool page: the distance between two tokens is 8 bytes per
        // object autoreleased in between, plus the boundary. A new page between them breaks this (rare): a few tries
        long least = long.MaxValue;
        for (int i = 0; i < 3 && least != IntPtr.Size; i++)
        {
            var outer = ObjC.objc_autoreleasePoolPush();
            var t1 = ObjC.objc_autoreleasePoolPush();
            var target = new MetalTarget(new object()); // a context of its own, created here
            var t2 = ObjC.objc_autoreleasePoolPush();
            ObjC.objc_autoreleasePoolPop(outer);
            target.Dispose();
            var distance = (long)t2 - (long)t1;
            if (distance > 0)
                least = Math.Min(least, distance);
        }
        Assert.Equal(IntPtr.Size, least);
    }

    sealed class CountingTarget : OffscreenTarget
    {
        public int Creates, Releases;
        readonly SKSurface?[] _surfaces = new SKSurface?[RingSize];
        public override GRContext? Context => null;
        public override string Description => "counting";
        public override SKSurface? Surface(int index) => _surfaces[index];
        protected override SKImage? ImageOf(int index) => null;
        public override SKImage? End() => null;
        protected override bool Create(Int2 size)
        {
            Creates++;
            if (size.X <= 0 || size.Y <= 0)
                return false;
            for (int i = 0; i < RingSize; i++)
                _surfaces[i] = SKSurface.Create(new SKImageInfo(size.X, size.Y));
            return true;
        }
        protected override void Release()
        {
            Releases++;
            for (int i = 0; i < RingSize; i++)
            {
                _surfaces[i]?.Dispose();
                _surfaces[i] = null;
            }
        }
    }

    [Fact]
    public void ASizeThatCannotBeMadeIsNotRetriedEveryFrame()
    {
        using var target = new CountingTarget();
        for (int i = 0; i < 10; i++)
            Assert.Null(target.Begin(new Int2(0, 0)));
        Assert.Equal(1, target.Creates);
        Assert.Equal(-1, target.Current);
        Assert.NotNull(target.Begin(new Int2(8, 8))); // another size: tried again
        Assert.Equal(2, target.Creates);
        Assert.Null(target.Begin(new Int2(0, 8)));
        Assert.Null(target.Begin(new Int2(0, 8)));
        Assert.Equal(3, target.Creates);
        Assert.NotNull(target.Begin(new Int2(8, 8)));
        Assert.Equal(4, target.Creates);

        foreach (var t in Targets())
        {
            using var _ = t;
            Assert.Null(t.Begin(new Int2(0, 0)));
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
                Assert.Null(t.Begin(new Int2(0, 0)));
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.NotNull(t.Begin(new Int2(16, 16)));
            t.End();
        }
    }

    [Fact]
    public void AWindowSurfaceHasTheSizeOfItsDrawablesTexture()
    {
        if (!OperatingSystem.IsMacOS())
            return;
        using var gpu = MetalContext.Acquire(s_app);
        var pool = ObjC.objc_autoreleasePoolPush();
        var descriptor = ObjC.P(ObjC.Class("MTLTextureDescriptor"), Sel.Texture2DDescriptor, 80UL, 48UL, 20UL, (byte)0);
        ObjC.V(descriptor, Sel.SetUsage, 1UL | 4UL);
        ObjC.V(descriptor, Sel.SetStorageMode, 2UL);
        var texture = ObjC.P(gpu.Context.Device, Sel.NewTextureWithDescriptor, descriptor);
        ObjC.objc_autoreleasePoolPop(pool);
        var cache = new MacWindow.SurfaceCache();
        try
        {
            // The window says 64 x 64 (its size changed, this drawable is from before): the texture decides
            var surface = cache.Get(gpu.Context.GRContext, texture)!;
            Assert.Equal(new SKRectI(0, 0, 48, 20), surface.Canvas.DeviceClipBounds);
            Assert.Same(surface, cache.Get(gpu.Context.GRContext, texture));
        }
        finally
        {
            cache.Clear();
            ObjC.V(texture, Sel.Release);
        }
    }
}
