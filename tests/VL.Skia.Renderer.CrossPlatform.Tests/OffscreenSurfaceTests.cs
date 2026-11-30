using System.Diagnostics;
using System.Runtime.InteropServices;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

/// <summary>The public off-screen API: drawing, readback into the caller's memory, allocations and main-loop cost.</summary>
[Collection("Win32")] // GL on one thread at a time, as the windows
public sealed unsafe class OffscreenSurfaceTests(ITestOutputHelper output)
{
    /// <summary>The GPU surface of this system, made without an app; null where there is no GPU to test with.</summary>
    static OffscreenSurface? Gpu()
    {
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("VL_SKIA_TEST_GL") != "1")
            return null; // needs a GL driver (WSL: GALLIUM_DRIVER=d3d12 VL_SKIA_TEST_GL=1)
        var surface = OffscreenSurface.CreateWithoutApp();
        if (!surface.IsGpu)
        {
            surface.Dispose();
            return null;
        }
        return surface;
    }

    static OffscreenReadStatus Wait(OffscreenSurface s, long token, int milliseconds = 5000)
    {
        var deadline = Environment.TickCount64 + milliseconds;
        while (true)
        {
            OffscreenReadStatus status;
            using (s.MakeCurrent())
                status = s.TryCompleteRead(token);
            if (status != OffscreenReadStatus.Pending || Environment.TickCount64 > deadline)
                return status;
            Thread.Sleep(1);
        }
    }

    static void Draw(OffscreenSurface s, int width, int height, SKColor left, SKColor right)
    {
        var canvas = s.Begin(width, height)!.Canvas;
        canvas.Clear(left);
        using var paint = new SKPaint { Color = right };
        canvas.DrawRect(width / 2, 0, width - width / 2, height, paint);
        s.End();
    }

    [Theory]
    [InlineData(SKColorType.Rgba8888)]
    [InlineData(SKColorType.Bgra8888)]
    public void ReadsTheFrameIntoTheCallersMemory(SKColorType colorType)
    {
        foreach (var s in new[] { Gpu(), OffscreenSurface.CreateRaster() })
        {
            if (s == null)
                continue;
            using var _ = s;
            const int w = 70, h = 30, rowBytes = w * 4 + 24; // a pitch wider than the row
            var memory = new byte[rowBytes * h];
            fixed (byte* p = memory)
            {
                long token;
                using (s.MakeCurrent())
                {
                    Draw(s, w, h, new SKColor(255, 0, 0), new SKColor(0, 0, 255));
                    Assert.Equal(SKColorSpace.CreateSrgb().Handle, s.ColorSpace.Handle);
                    Assert.True(s.BeginRead((IntPtr)p, rowBytes, colorType, out token), s.Backend);
                }
                Assert.NotEqual(0, token);
                Assert.Equal(OffscreenReadStatus.Done, Wait(s, token));
                Assert.Equal(OffscreenReadStatus.Failed, Wait(s, token)); // used up
            }
            // Top row, left half red, right half blue; last row the same
            foreach (var y in new[] { 0, h - 1 })
            {
                var red = Pixel(memory, rowBytes, 5, y, colorType);
                var blue = Pixel(memory, rowBytes, w - 5, y, colorType);
                Assert.Equal(new SKColor(255, 0, 0), red);
                Assert.Equal(new SKColor(0, 0, 255), blue);
            }
            output.WriteLine($"{s.Backend}: {colorType} ok");
        }
    }

    static SKColor Pixel(byte[] memory, int rowBytes, int x, int y, SKColorType colorType)
    {
        var i = y * rowBytes + x * 4;
        return colorType == SKColorType.Rgba8888
            ? new SKColor(memory[i], memory[i + 1], memory[i + 2], memory[i + 3])
            : new SKColor(memory[i + 2], memory[i + 1], memory[i], memory[i + 3]);
    }

    [Fact]
    public void ReadsAreRefusedWhenAllSlotsAreBusyOrTheRequestIsWrong()
    {
        using var s = Gpu() ?? OffscreenSurface.CreateRaster();
        const int w = 32, h = 16;
        var memory = new byte[w * 4 * h * 8];
        var handle = GCHandle.Alloc(memory, GCHandleType.Pinned);
        try
        {
            var p = handle.AddrOfPinnedObject();
            using (s.MakeCurrent())
            {
                Assert.False(s.BeginRead(p, w * 4, SKColorType.Rgba8888, out _)); // no frame yet
                Draw(s, w, h, SKColors.Red, SKColors.Blue);
                Assert.False(s.BeginRead(p, w * 4 - 1, SKColorType.Rgba8888, out _)); // rows too short
                Assert.False(s.BeginRead(p, w * 4, SKColorType.Rgb565, out _));
                Assert.False(s.BeginRead(IntPtr.Zero, w * 4, SKColorType.Rgba8888, out _));
            }
            if (s.IsGpu)
            {
                // All slots busy until asked for: the next one is refused
                var tokens = new List<long>();
                using (s.MakeCurrent())
                    for (int i = 0; i < s.MaxPendingReads; i++)
                    {
                        Assert.True(s.BeginRead(p + i * w * 4 * h, w * 4, SKColorType.Rgba8888, out var t));
                        tokens.Add(t);
                    }
                using (s.MakeCurrent())
                    Assert.False(s.BeginRead(p, w * 4, SKColorType.Rgba8888, out _));
                foreach (var t in tokens)
                    Assert.Equal(OffscreenReadStatus.Done, Wait(s, t));
                using (s.MakeCurrent())
                    Assert.True(s.BeginRead(p, w * 4, SKColorType.Rgba8888, out var again));
            }
            Assert.Equal(OffscreenReadStatus.Failed, s.TryCompleteRead(12345678)); // unknown token
        }
        finally
        {
            // a read still in flight: give it time before the memory goes
            Thread.Sleep(100);
            handle.Free();
        }
    }

    [Fact]
    public void ASizeChangeAndFramesWithReadsInFlight()
    {
        using var s = Gpu();
        if (s == null)
            return;
        var memory = new byte[100 * 4 * 50 + 200 * 4 * 100];
        fixed (byte* p = memory)
        {
            long first, second;
            using (s.MakeCurrent())
            {
                Draw(s, 100, 50, SKColors.Lime, SKColors.Lime);
                Assert.True(s.BeginRead((IntPtr)p, 100 * 4, SKColorType.Bgra8888, out first));
                Draw(s, 200, 100, SKColors.Yellow, SKColors.Yellow); // a new ring while the first read is in flight
                Assert.True(s.BeginRead((IntPtr)p + 100 * 4 * 50, 200 * 4, SKColorType.Bgra8888, out second));
            }
            Assert.Equal(OffscreenReadStatus.Done, Wait(s, first));
            Assert.Equal(OffscreenReadStatus.Done, Wait(s, second));
            Assert.Equal(SKColors.Lime, Pixel(memory, 100 * 4, 99, 49, SKColorType.Bgra8888));
            Assert.Equal(SKColors.Yellow, Pixel(memory.AsSpan(100 * 4 * 50).ToArray(), 200 * 4, 199, 99, SKColorType.Bgra8888));
        }
    }

    [Fact]
    public void ADisposedSurfaceFailsItsReads()
    {
        var s = Gpu();
        if (s == null)
            return;
        var memory = new byte[64 * 4 * 64];
        var handle = GCHandle.Alloc(memory, GCHandleType.Pinned);
        long token;
        using (s.MakeCurrent())
        {
            Draw(s, 64, 64, SKColors.Red, SKColors.Red);
            Assert.True(s.BeginRead(handle.AddrOfPinnedObject(), 64 * 4, SKColorType.Rgba8888, out token));
        }
        s.Dispose(); // waits for reads in flight before freeing what they use
        Assert.Equal(OffscreenReadStatus.Failed, s.TryCompleteRead(token));
        handle.Free();
    }

    /// <summary>
    /// 1080p frames with a readback each, as VL.WebRenderer records a layer: draw, End, BeginRead, and the read of the
    /// frame before completed. Main thread: no allocation, and its time per frame with and without readback.
    /// </summary>
    [Fact]
    [Trait("Category", "Performance")] // a time budget: CI (no GPU, WARP) leaves it out
    public void A1080pReadbackPerFrameAllocatesNothingAndCostsTheMainThreadLittle()
    {
        using var s = Gpu();
        if (s == null)
            return;
        const int w = 1920, h = 1080, frames = 120;
        var buffers = new[] { new byte[w * 4 * h], new byte[w * 4 * h], new byte[w * 4 * h] };
        var handles = buffers.Select(b => GCHandle.Alloc(b, GCHandleType.Pinned)).ToArray();
        var tokens = new long[3];
        using var paint = new SKPaint { Color = SKColors.Orange, IsAntialias = true };
        try
        {
            double Run(bool read, out long allocated, out int done)
            {
                done = 0;
                Array.Clear(tokens);
                var mainTicks = 0L;
                var before = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 0; f < frames; f++)
                {
                    var slot = f % 3;
                    var start = Stopwatch.GetTimestamp();
                    using (s.MakeCurrent())
                    {
                        // The read of three frames ago is done by now (or the frame skips its read, as a recorder would)
                        if (tokens[slot] != 0)
                        {
                            var status = s.TryCompleteRead(tokens[slot]);
                            if (status == OffscreenReadStatus.Done)
                                done++;
                            if (status != OffscreenReadStatus.Pending)
                                tokens[slot] = 0;
                        }
                        var canvas = s.Begin(w, h)!.Canvas;
                        canvas.Clear(SKColors.DarkBlue);
                        canvas.DrawCircle(100 + f * 10, 500, 200, paint);
                        s.End();
                        if (read && tokens[slot] == 0 && s.BeginRead(handles[slot].AddrOfPinnedObject(), w * 4, SKColorType.Rgba8888, out var t))
                            tokens[slot] = t;
                        s.Context!.Flush();
                    }
                    mainTicks += Stopwatch.GetTimestamp() - start;
                    Thread.Sleep(5); // the rest of a 60 fps frame: the GPU and the readback thread work meanwhile
                }
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                foreach (var t in tokens)
                    if (t != 0)
                        Wait(s, t);
                return mainTicks * 1000.0 / Stopwatch.Frequency / frames;
            }

            Run(read: true, out _, out _); // warm up: rings, transfer textures, the readback thread
            var without = Run(read: false, out var allocatedWithout, out _);
            var workerReadsBefore = Offscreen.ReadWorker.Reads;
            var workerTicksBefore = Offscreen.ReadWorker.Ticks;
            var with = Run(read: true, out var allocated, out var done);
            var workerReads = Offscreen.ReadWorker.Reads - workerReadsBefore;
            var workerMs = workerReads > 0 ? (Offscreen.ReadWorker.Ticks - workerTicksBefore) * 1000.0 / Stopwatch.Frequency / workerReads : 0;
            output.WriteLine($"{s.Backend}, 1080p, {frames} frames: main thread {without:F3} ms/frame without readback, {with:F3} ms with " +
                $"(+{with - without:F3} ms), {done} reads done, readback thread {workerMs:F2} ms per read ({workerReads} reads), " +
                $"allocated on the main thread: {allocated} B (without readback {allocatedWithout} B)");
            Assert.Equal(0, allocated);
            Assert.True(done >= frames / 2, $"only {done} of {frames} reads finished");
            if (OperatingSystem.IsWindows())
                Assert.True(with - without < 1.0, $"readback costs the main thread {with - without:F3} ms at 1080p");
        }
        finally
        {
            foreach (var hnd in handles)
                hnd.Free();
        }
    }
}
