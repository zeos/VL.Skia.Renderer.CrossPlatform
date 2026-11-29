using System.Diagnostics;
using Microsoft.Extensions.Logging;
using VL.Lib.Animation;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// The mainloop pacing of one renderer window, platform independent: Background FPS (<see cref="BackgroundPacer"/>)
/// and, with VSync while the mainloop's timer paces the frames, the timer catch-up (<see cref="TimerCatchUp"/>, through
/// the frame clock's DesiredTimeDifference) with an optional phase lock to the display's vsyncs (when the platform knows
/// when they happen: macOS). <see cref="Release"/> gives the patch its own rate back. Allocates nothing per frame.
/// Switches: VL_SKIA_CATCHUP=0 (no catch-up), VL_SKIA_PHASE=off or a phase in ms after the vsync.
/// </summary>
internal sealed class RendererPacing
{
    static readonly bool s_catchUp = Environment.GetEnvironmentVariable("VL_SKIA_CATCHUP") != "0";
    static readonly bool s_phaseLock = Environment.GetEnvironmentVariable("VL_SKIA_PHASE") != "off";
    // Where in the display period an Update starts (VL_SKIA_PHASE in ms overrides): half a period after a vsync had the
    // fewest frames shown twice on an M1 (a start right after the vsync collides with the compositor's own work)
    static readonly double s_phaseOffsetMs = double.TryParse(Environment.GetEnvironmentVariable("VL_SKIA_PHASE"),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ms) ? ms : double.NaN;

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
    /// display (Max FPS 0 or above the refresh rate): then a frame should never wait for the display.</summary>
    public bool TimerPaced { get; private set; }

    /// <summary>Whether the timer catch-up is on (VL_SKIA_CATCHUP is not 0).</summary>
    public static bool CatchUp => s_catchUp;

    /// <summary>Whether this frame runs at the Background FPS.</summary>
    public bool Paced { get; private set; }

    /// <summary>
    /// Once per Update of an open window, before drawing: may wait (Background FPS), sets the timer's next interval.
    /// <paramref name="updateStart"/> and <paramref name="lastVsync"/> (seconds, the same clock; 0: unknown) lock the
    /// phase; returns the phase error in seconds (NaN when not locked).
    /// </summary>
    public double Update(bool foreground, float backgroundFps, bool vSync, bool canDraw, float refreshRate,
        double updateStart = double.NaN, double lastVsync = 0)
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
        var phaseError = double.NaN;
        if (s_catchUp && _clock is FrameClock fc)
        {
            // Phase lock: the Update starts at a fixed point between two vsyncs (half a period after one by default)
            var hz = refreshRate;
            phaseError = s_phaseLock && lastVsync > 0 && hz > 0 && updateStart - lastVsync < 1
                && TimerCatchUp.IsMultipleOfPeriod(TimerCatchUp.Shared.IsAdjusting ? TimerCatchUp.Shared.Base : fc.DesiredTimeDifference, 1.0 / hz)
                ? TimerCatchUp.PhaseError(updateStart, lastVsync, 1.0 / hz, double.IsNaN(s_phaseOffsetMs) ? 0.5 / hz : s_phaseOffsetMs / 1000) : double.NaN;
            var interval = TimerCatchUp.Shared.Update(frame, frame, fc.DesiredTimeDifference, vSync && canDraw && !paced && TimerPaced, phaseError);
            if (!double.IsNaN(interval))
                fc.DesiredTimeDifference = interval;
        }
        return phaseError;
    }

    bool IsTimerPaced(float refreshRate)
        => refreshRate > 0 && _clock is FrameClock clock
        && (TimerCatchUp.Shared.IsAdjusting ? TimerCatchUp.Shared.Base : clock.DesiredTimeDifference) >= 0.9 / refreshRate;

    /// <summary>The window is closed or goes away: the patch's own rate again (nothing to do when it already has it).</summary>
    public void Release()
    {
        if (_clock is FrameClock clock && TimerCatchUp.Shared.Release(clock.DesiredTimeDifference) is var rate && !double.IsNaN(rate))
            clock.DesiredTimeDifference = rate;
    }
}
