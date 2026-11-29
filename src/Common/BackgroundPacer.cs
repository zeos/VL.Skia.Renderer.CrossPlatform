using System.Diagnostics;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// Background FPS of all renderers of an app, as vvvv beta's MainLoop had it: while no renderer is in the foreground
/// (app inactive, or the window minimized or covered) the mainloop is held back to the Background FPS. Every renderer
/// reports once per frame; the first report of a new frame decides from the reports of the frame before, so a frame
/// waits at most once however many renderers there are. A renderer in the foreground, or one with Background FPS
/// -1 (or 0), means no waiting; among the others the highest rate wins, so nobody waits longer than asked.
/// Platform independent; the times are <see cref="Stopwatch"/> timestamps.
/// </summary>
internal sealed class BackgroundPacer
{
    /// <summary>The pacer of the process (one vvvv app per exported process).</summary>
    public static readonly BackgroundPacer Shared = new(Stopwatch.Frequency);

    readonly long _frequency;
    double _frame = double.NaN;
    long _frameStart;
    bool _hasFrameStart, _anyReport, _anyForeground;
    float _fps;

    public BackgroundPacer(long frequency) => _frequency = frequency;

    /// <summary>
    /// A renderer's report for the frame <paramref name="frame"/> (a value that changes each frame, e.g. the frame
    /// clock's time). Returns the timestamp to wait for before this frame goes on, or 0 for no waiting.
    /// </summary>
    public long Report(double frame, long now, bool foreground, float backgroundFps)
    {
        long until = 0;
        if (!frame.Equals(_frame))
        {
            if (_hasFrameStart && _anyReport && !_anyForeground && _fps > 0)
            {
                var target = _frameStart + IntervalTicks(_fps);
                if (target > now)
                    until = target;
            }
            _frame = frame;
            _frameStart = until != 0 ? until : now;
            _hasFrameStart = true;
            (_anyReport, _anyForeground, _fps) = (false, false, 0);
        }
        _anyReport = true;
        if (foreground || !(backgroundFps > 0))
            _anyForeground = true;
        else if (backgroundFps > _fps)
            _fps = backgroundFps;
        return until;
    }

    /// <summary>Ticks between two frames at the given rate.</summary>
    public long IntervalTicks(float fps) => (long)Math.Round(_frequency / (double)fps);

    /// <summary>Waits for the timestamp: sleeps while more than 2 ms are left, then spins. Allocates nothing.</summary>
    public static void WaitUntil(long timestamp)
    {
        if (timestamp == 0)
            return;
        while (true)
        {
            var left = timestamp - Stopwatch.GetTimestamp();
            if (left <= 0)
                return;
            var ms = left * 1000.0 / Stopwatch.Frequency;
            if (ms > 2)
                Thread.Sleep((int)(ms - 1.5));
            else
                Thread.SpinWait(64);
        }
    }
}
