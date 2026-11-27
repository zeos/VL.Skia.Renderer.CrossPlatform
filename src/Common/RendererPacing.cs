using System.Diagnostics;
using Microsoft.Extensions.Logging;
using VL.Lib.Animation;

namespace VL.Skia.CrossPlatform;

/// <summary>
/// The mainloop pacing of one renderer window, platform independent: Background FPS (<see cref="BackgroundPacer"/>)
/// and, with VSync while the mainloop's timer paces the frames, the timer catch-up (<see cref="TimerCatchUp"/>, through
/// the frame clock's DesiredTimeDifference; the patch's value comes back when the window closes or goes away).
/// Linux uses it; the macOS renderer has the same logic inline (with its phase lock) until the src/ restructure.
/// Allocates nothing per frame.
/// </summary>
internal sealed class RendererPacing
{
    static readonly bool s_catchUp = Environment.GetEnvironmentVariable("VL_SKIA_CATCHUP") != "0";

    readonly IFrameClock? _clock;
    readonly ILogger _logger;
    double _frameFallback;
    bool _wasPaced;

    public RendererPacing(IFrameClock? clock, ILogger logger)
    {
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Whether the mainloop's timer paces the frames (Max FPS at most about the display's rate), not the
    /// display (Max FPS 0 or above the refresh rate).</summary>
    public bool TimerPaced { get; private set; }

    /// <summary>Whether this frame runs at the Background FPS.</summary>
    public bool Paced { get; private set; }

    /// <summary>Once per Update of an open window, before drawing: may wait (Background FPS), sets the timer's next interval.</summary>
    public void Update(bool foreground, float backgroundFps, bool vSync, bool canDraw, float refreshRate, double phaseError = double.NaN)
    {
        var paced = !foreground && backgroundFps > 0;
        Paced = paced;
        if (paced != _wasPaced)
        {
            _wasPaced = paced;
            if (_logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug(paced ? "In the background: Background FPS {Fps}" : "In the foreground again (Background FPS {Fps})", backgroundFps);
        }
        var frame = _clock != null ? _clock.Time.Seconds : ++_frameFallback;
        BackgroundPacer.WaitUntil(BackgroundPacer.Shared.Report(frame, Stopwatch.GetTimestamp(), foreground, backgroundFps));
        TimerPaced = IsTimerPaced(refreshRate);
        if (s_catchUp && _clock is FrameClock fc)
        {
            var interval = TimerCatchUp.Shared.Update(frame, frame, fc.DesiredTimeDifference, vSync && canDraw && !paced && TimerPaced, phaseError);
            if (!double.IsNaN(interval))
                fc.DesiredTimeDifference = interval;
        }
    }

    bool IsTimerPaced(float refreshRate)
        => refreshRate > 0 && _clock is FrameClock clock
        && (TimerCatchUp.Shared.IsAdjusting ? TimerCatchUp.Shared.Base : clock.DesiredTimeDifference) >= 0.9 / refreshRate;

    /// <summary>The window closed or goes away: the patch's own rate again.</summary>
    public void Release()
    {
        if (_clock is FrameClock clock && TimerCatchUp.Shared.Release() is var rate && !double.IsNaN(rate))
            clock.DesiredTimeDifference = rate;
    }
}
