using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class TimerCatchUpTests
{
    const double P = 1.0 / 60;

    // The timer as VL's PreciseMainLoopTimer does it: the next tick an Interval after the current one fired, plus a delay
    static double[] Run(TimerCatchUp c, int frames, Func<int, double> delay, bool active = true, double phaseOffset = double.NaN, double vsyncPeriod = P)
    {
        var starts = new double[frames];
        double t = 0, interval = P, current = P;
        for (int i = 0; i < frames; i++)
        {
            starts[i] = t;
            var phase = double.IsNaN(phaseOffset) ? double.NaN : TimerCatchUp.PhaseError(t, 0, vsyncPeriod, phaseOffset);
            var r = c.Update(i, t, current, active, phase);
            if (!double.IsNaN(r))
                current = interval = r;
            t += interval + delay(i);
        }
        return starts;
    }

    [Fact]
    public void ReleaseRestoresThePatchRateOnlyWhileTheClockHoldsOurs()
    {
        var c = new TimerCatchUp();
        var ours = c.Update(0, 0, P, active: true);
        Assert.False(double.IsNaN(ours));
        Assert.Equal(P, c.Release(ours)); // the clock still holds what we wrote: the patch's rate comes back

        ours = c.Update(1, P, P, active: true);
        Assert.True(double.IsNaN(c.Release(1.0 / 30))); // the patch set 30 fps meanwhile (live reload): keep it
    }

    [Fact]
    public void AnotherRendererThatWaitsForTheDisplayKeepsTheCatchUpOn()
    {
        var c = new TimerCatchUp();
        // Frame 0: the first renderer has VSync off, the second one waits for the display
        Assert.True(double.IsNaN(c.Update(0, 0, P, active: false)));
        Assert.True(double.IsNaN(c.Update(0, 0, P, active: true)));
        // Frame 1: the first one still has VSync off, but the catch-up runs for the second
        Assert.False(double.IsNaN(c.Update(1, P, P, active: false)));
    }

    [Fact]
    public void OnTimeTicksKeepTheInterval()
    {
        var s = Run(new TimerCatchUp(), 100, _ => 0);
        for (int i = 1; i < s.Length; i++)
            Assert.Equal(P, s[i] - s[i - 1], 9);
    }

    [Fact]
    public void ALateTickIsCaughtUpByTheNextOne()
    {
        var s = Run(new TimerCatchUp(), 100, i => i == 10 ? 0.004 : 0);
        Assert.Equal(P + 0.004, s[11] - s[10], 9);
        Assert.Equal(P - 0.004, s[12] - s[11], 9); // back on schedule
        Assert.Equal(100 * P, s[99] + P, 6);
    }

    [Fact]
    public void SmallDelaysEveryTickDoNotAddUp()
    {
        // what made the loop run at 59.8 fps: each tick a little late
        var s = Run(new TimerCatchUp(), 600, i => i % 3 == 0 ? 0.0005 : 0.0001);
        Assert.Equal(599 * P, s[599], 2);
        Assert.InRange(s[599] - 599 * P, -0.0001, 0.0006);
        var uncorrected = Run(new TimerCatchUp(), 600, i => i % 3 == 0 ? 0.0005 : 0.0001, active: false);
        Assert.True(uncorrected[599] - 599 * P > 0.1);
    }

    [Fact]
    public void MoreThanAFrameLateRestartsTheSchedule()
    {
        var s = Run(new TimerCatchUp(), 50, i => i == 10 ? 0.050 : 0);
        Assert.Equal(P, s[12] - s[11], 9); // no burst of short intervals after a hitch
    }

    [Fact]
    public void APatchRateIsTakenAsTheNewBase()
    {
        var c = new TimerCatchUp();
        Assert.Equal(P, c.Update(0, 0, P, true), 9);
        // MainLoop set 30 fps
        var r = c.Update(1, P, 1.0 / 30, true);
        Assert.Equal(1.0 / 30, c.Base, 9);
        Assert.Equal(1.0 / 30, r, 9);
    }

    [Fact]
    public void InactiveRestoresThePatchValueOnce()
    {
        var c = new TimerCatchUp();
        var written = c.Update(0, 0, P, true);
        written = c.Update(1, P + 0.002, written, true);
        Assert.NotEqual(P, written);
        Assert.Equal(P, c.Update(2, 2 * P, written, false), 9);
        Assert.True(double.IsNaN(c.Update(3, 3 * P, P, false)));
        Assert.False(c.IsAdjusting);
    }

    [Fact]
    public void OneDecisionPerFrame()
    {
        var c = new TimerCatchUp();
        Assert.False(double.IsNaN(c.Update(5, 0, P, true)));
        Assert.True(double.IsNaN(c.Update(5, 0, P, true))); // a second renderer in the same frame
    }

    [Fact]
    public void PhaseLockMovesTicksToTheWantedPhase()
    {
        // ticks start 7 ms after a vsync; wanted: 2 ms after
        var c = new TimerCatchUp();
        var start = 0.007;
        // shift the timeline: the vsyncs are at -0.007 + k P relative to the first tick
        var s2 = RunWithVsyncOffset(new TimerCatchUp(), 400, -start, 0.002);
        var phase = TimerCatchUp.PhaseError(s2[399], -start, P, 0.002);
        Assert.InRange(phase, -0.0001, 0.0001);
        Assert.InRange(s2[399] - s2[398], P - 0.0001, P + 0.0001);
    }

    static double[] RunWithVsyncOffset(TimerCatchUp c, int frames, double vsync, double offset)
    {
        var starts = new double[frames];
        double t = 0, interval = P, current = P;
        for (int i = 0; i < frames; i++)
        {
            starts[i] = t;
            var r = c.Update(i, t, current, true, TimerCatchUp.PhaseError(t, vsync, P, offset));
            if (!double.IsNaN(r))
                current = interval = r;
            t += interval;
        }
        return starts;
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.002, 0.0)]
    [InlineData(0.003, 0.001)]
    [InlineData(0.001, -0.001)]
    [InlineData(0.002 + P, 0.0)]
    [InlineData(0.002 + 0.4 * P, 0.4 * P)]
    [InlineData(0.002 + 0.6 * P, -0.4 * P)]
    public void PhaseErrorWraps(double time, double expected)
    {
        if (time == 0) // 2 ms before the wanted phase
            expected = -0.002;
        Assert.Equal(expected, TimerCatchUp.PhaseError(time, 0, P, 0.002), 9);
    }
}

public class TimerCatchUpPeriodTests
{
    [Theory]
    [InlineData(60, 60, true)]
    [InlineData(30, 60, true)]
    [InlineData(20, 60, true)]
    [InlineData(50, 60, false)]
    [InlineData(120, 60, false)]
    [InlineData(60, 120, true)]
    [InlineData(59.94, 60, true)]
    public void MultipleOfPeriod(double fps, double hz, bool expected)
        => Assert.Equal(expected, TimerCatchUp.IsMultipleOfPeriod(1 / fps, 1 / hz));
}
