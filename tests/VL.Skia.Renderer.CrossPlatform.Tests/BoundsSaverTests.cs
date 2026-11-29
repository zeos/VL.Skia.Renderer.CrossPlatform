using Stride.Core.Mathematics;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class BoundsSaverTests
{
    [Fact]
    public void SavesOnceTheBoundsStayedASecondAfterAMoveOrResize()
    {
        var saved = new List<RectangleF>();
        var saver = new BoundsSaver(saved.Add);
        var open = new RectangleF(100, 100, 600, 400);
        double t = 0;
        void Frames(RectangleF b, double seconds, bool fullScreen = false)
        {
            for (var end = t + seconds; t < end; t += 1 / 60.0)
                saver.Update(b, fullScreen, t);
        }
        Frames(open, 3);
        Assert.Empty(saved); // where it opened: nothing to save

        // Dragged over several frames, then left alone
        for (int i = 1; i <= 30; i++)
            Frames(new RectangleF(100 + i, 100, 600, 400), 1 / 60.0);
        Frames(new RectangleF(130, 100, 600, 400), 0.9);
        Assert.Empty(saved); // not yet a second
        Frames(new RectangleF(130, 100, 600, 400), 2);
        Assert.Equal([new RectangleF(130, 100, 600, 400)], saved);

        // Full screen and back: the full screen bounds are not saved; back where it was, nothing new either
        Frames(new RectangleF(0, 0, 1920, 1080), 2, fullScreen: true);
        Frames(new RectangleF(130, 100, 600, 400), 2);
        Assert.Single(saved);

        // Resized: saved again
        Frames(new RectangleF(130, 100, 800, 500), 2);
        Assert.Equal(new RectangleF(130, 100, 800, 500), saved[^1]);
        Assert.Equal(2, saved.Count);

        var before = GC.GetAllocatedBytesForCurrentThread();
        Frames(new RectangleF(130, 100, 800, 500), 5);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
