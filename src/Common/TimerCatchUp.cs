namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// Makes the mainloop's timer keep its rate on average. VL's timers schedule the next tick an Interval after the
/// moment the current one fired, so every late tick (a timer thread woken late, a long frame) shifts all later ticks
/// for good: at "60 fps" the loop runs at 59.8 on average and a 60 Hz display shows a frame twice every few seconds.
/// This keeps an ideal schedule (one Desired Time Difference apart) and sets the timer's interval for the next tick so
/// it lands back on that schedule: a late tick is followed by a shorter interval. More than one interval behind or ahead,
/// the schedule restarts from the current tick (a hitch is not caught up with a burst of frames).
/// The interval goes through the frame clock's DesiredTimeDifference, the value MainLoop's Max FPS sets: a value
/// somebody else wrote is taken as the new base rate. Platform independent; times in seconds.
/// </summary>
internal sealed class TimerCatchUp
{
    /// <summary>The instance of the process (one vvvv app per exported process). The first renderer of a frame drives it,
    /// with what the other renderers reported the frame before (so the order of the renderers does not matter).</summary>
    public static readonly TimerCatchUp Shared = new();

    const double PhaseGain = 0.1, MaxPhaseStep = 0.03;

    double _frame = double.NaN;
    double _target, _base, _written = double.NaN;
    bool _hasTarget;
    // What the renderers after the first one reported this frame (used by the first call of the next frame)
    bool _othersActive, _othersActiveBefore;
    double _othersPhase = double.NaN, _othersPhaseBefore = double.NaN;

    /// <summary>The rate the patch asked for (seconds per frame).</summary>
    public double Base => _base;

    /// <summary>
    /// How far a time is from the wanted phase after a vsync: <paramref name="time"/> - (a vsync + <paramref name="offset"/>),
    /// wrapped into [-period/2, period/2). <paramref name="vsync"/> is any earlier vsync.
    /// </summary>
    public static double PhaseError(double time, double vsync, double period, double offset)
    {
        var d = (time - vsync - offset) / period;
        d -= Math.Floor(d + 0.5);
        return d * period;
    }

    /// <summary>Whether frames of this length fit a whole number of display periods (60 or 30 fps on 60 Hz, not 50):
    /// only then does locking the phase to the vsyncs make sense.</summary>
    public static bool IsMultipleOfPeriod(double interval, double period)
    {
        var n = interval / period;
        return n > 0.5 && Math.Abs(n - Math.Round(n)) < 0.02;
    }

    /// <summary>Restores the patch's value when the clock (<paramref name="current"/>: its DesiredTimeDifference now)
    /// still holds one written here; NaN when nothing to do (also when the patch set a rate of its own meanwhile).</summary>
    public double Release(double current)
    {
        if (double.IsNaN(_written))
            return double.NaN;
        var ours = current.Equals(_written);
        _written = double.NaN;
        _hasTarget = false;
        return ours ? _base : double.NaN;
    }

    /// <summary>Whether the clock holds an interval written here, not the patch's own value.</summary>
    public bool IsAdjusting => !double.IsNaN(_written);

    /// <summary>
    /// Called by every renderer each frame; the first call of a frame (<paramref name="frame"/> changes each frame)
    /// returns the interval to set for the next tick, the others and frames where nothing should change return NaN.
    /// <paramref name="tickStart"/> is the frame's start (frame clock time), <paramref name="current"/> the clock's
    /// DesiredTimeDifference now. When <paramref name="active"/> is false the patch's own value is restored (once).
    /// </summary>
    public double Update(double frame, double tickStart, double current, bool active, double phaseError = double.NaN)
    {
        if (frame.Equals(_frame))
        {
            // Not the first renderer of this frame: its report counts from the next frame on
            _othersActive |= active;
            if (active && !double.IsNaN(phaseError) && double.IsNaN(_othersPhase))
                _othersPhase = phaseError;
            return double.NaN;
        }
        _frame = frame;
        (_othersActiveBefore, _othersPhaseBefore) = (_othersActive, _othersPhase);
        (_othersActive, _othersPhase) = (false, double.NaN);
        if (!(active && !double.IsNaN(phaseError)) && _othersActiveBefore)
            phaseError = _othersPhaseBefore; // the phase of a window that waits for the display
        active |= _othersActiveBefore;
        if (!current.Equals(_written))
        {
            // First frame, or the patch (MainLoop) set a rate: that is the base from now on
            if (!current.Equals(_base))
                _hasTarget = false;
            _base = current;
            _written = double.NaN;
        }
        if (!active || !(_base > 0))
        {
            _hasTarget = false;
            if (double.IsNaN(_written))
                return double.NaN;
            _written = double.NaN;
            return _base; // restore the patch's value
        }
        var late = tickStart - _target;
        if (!_hasTarget || late > _base || late < -_base)
        {
            _target = tickStart;
            late = 0;
            _hasTarget = true;
        }
        _target += _base;
        // Phase lock to the display: move the schedule a little towards the wanted phase each frame
        if (!double.IsNaN(phaseError))
            _target -= Math.Clamp(PhaseGain * phaseError, -MaxPhaseStep * _base, MaxPhaseStep * _base);
        var interval = Math.Clamp(_base - late, 0.25 * _base, 1.75 * _base);
        _written = interval;
        return interval;
    }
}
