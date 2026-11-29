using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using VL.Skia.Renderer.CrossPlatform.Mac;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// Per-frame timing of one window, for finding frame drops: set the environment variable VL_SKIA_FRAME_LOG to a file
/// path and each window writes a CSV there when it closes (path-N.csv for the N-th window). Records the mainloop interval,
/// the time in Update, in nextDrawable, drawing and presenting, GC counts, and when the display actually showed the
/// frame (macOS: CAMetalDrawable.presentedTime, read a few frames later; Linux has no such time, "drawable" is making the
/// GL context current and "present" is SDL_GL_SwapWindow, where VSync waits). Preallocated: no allocations per frame.
/// </summary>
internal sealed class FrameLog
{
    [DllImport("/System/Library/Frameworks/QuartzCore.framework/QuartzCore")] public static extern double CACurrentMediaTime();

    static readonly double s_tickSeconds = 1.0 / Stopwatch.Frequency;

    /// <summary>Seconds of a monotonic clock: CACurrentMediaTime on macOS (the clock of the display's times), else
    /// <see cref="Stopwatch"/>.</summary>
    public static double Now() => OperatingSystem.IsMacOS() ? CACurrentMediaTime() : Stopwatch.GetTimestamp() * s_tickSeconds;

    public struct Record
    {
        public double Start;          // Update start, s (Now)
        public float Drawable;        // ms waiting in nextDrawable
        public float Render;          // ms drawing the layer and flushing Skia
        public float Present;         // ms for present + commit
        public float Update;          // ms in the renderer's Update
        public double Presented;      // s when the display showed the frame, 0: not (yet) shown, -1: no drawable
        public int Gc0, Gc1, Gc2;
        public float Phase;           // ms from the wanted phase after a vsync (NaN unknown)
        public float Layer;           // ms in the layer's Render (CPU: recording Skia's draw calls)
        public float Flush;           // ms in Skia's flush + submit (where Metal pipelines get built)
        public short Width, Height;   // drawable size in pixels
        public bool LiveResize;       // during AppKit's live resize
        public byte Paced;            // 0 may wait for a drawable, 1 timer-paced (never waits), 2 skipped: frames still pending
        public float Pump;            // ms in the event pump
        public float Pacing;          // ms in the pacing step (Background FPS wait, timer catch-up, phase lock)
    }

    static readonly string? s_path = Environment.GetEnvironmentVariable("VL_SKIA_FRAME_LOG");
    // Write after this many seconds already (an export killed from outside does not dispose its window)
    static readonly double s_seconds = double.TryParse(Environment.GetEnvironmentVariable("VL_SKIA_FRAME_LOG_SECONDS"),
        NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 0;
    static int s_windows;

    const int Capacity = 60 * 60 * 10; // ten minutes at 60 fps
    const int PresentedDelay = 6;      // frames until presentedTime is read
    readonly Record[] _records = new Record[Capacity];
    readonly IntPtr[] _drawables = new IntPtr[Capacity]; // retained until presentedTime is read
    readonly string _file;
    readonly EventHandler _onExit;
    int _count;
    double _drawableStart, _phaseStart, _flushStart, _stepStart;
    int _written; // 1 once the CSV is written (main thread, or the exit handler's thread)
    double _refreshRate;

    public void SetRefreshRate(double hz) => _refreshRate = hz;

    public static FrameLog? CreateIfEnabled()
    {
        if (string.IsNullOrEmpty(s_path))
            return null;
        var n = Interlocked.Increment(ref s_windows);
        var file = n == 1 ? s_path : Path.ChangeExtension(s_path, null) + $"-{n}" + Path.GetExtension(s_path);
        return new FrameLog(file);
    }

    internal FrameLog(string file)
    {
        _file = file;
        // An export stopped with SIGTERM or Ctrl+C does not dispose its window. Removed once written: the process does
        // not keep every closed window's log alive.
        _onExit = (_, _) => WriteFile(Volatile.Read(ref _count));
        AppDomain.CurrentDomain.ProcessExit += _onExit;
    }

    ref Record Current => ref _records[_count];

    public void BeginUpdate()
    {
        if (_count >= Capacity)
            return;
        Current = default;
        Current.Start = Now();
        Current.Presented = -1;
        Current.Gc0 = GC.CollectionCount(0);
        Current.Gc1 = GC.CollectionCount(1);
        Current.Gc2 = GC.CollectionCount(2);
        ReadPresentedTimes();
    }

    /// <summary>Before the event pump or the pacing step.</summary>
    public void BeginStep()
    {
        if (_count < Capacity)
            _stepStart = Now();
    }

    /// <summary>The event pump finished (after <see cref="BeginStep"/>).</summary>
    public void EndPump()
    {
        if (_count < Capacity)
            Current.Pump = Ms(Now() - _stepStart);
    }

    /// <summary>The pacing step finished (after <see cref="BeginStep"/>).</summary>
    public void EndPacing()
    {
        if (_count < Capacity)
            Current.Pacing = Ms(Now() - _stepStart);
    }

    public void BeginDrawable(bool paced)
    {
        if (_count >= Capacity)
            return;
        Current.Paced = paced ? (byte)1 : (byte)0;
        _drawableStart = Now();
    }

    public void EndDrawable(IntPtr drawable)
    {
        if (_count >= Capacity)
            return;
        var now = Now();
        Current.Drawable = Ms(now - _drawableStart);
        _phaseStart = now;
        if (drawable != IntPtr.Zero)
        {
            V(drawable, Sel.Retain);
            _drawables[_count] = drawable;
            Current.Presented = 0;
        }
    }

    /// <summary>Drawable size and live resize of this frame.</summary>
    public void SetSize(int width, int height, bool liveResize)
    {
        if (_count >= Capacity)
            return;
        Current.Width = (short)Math.Min(width, short.MaxValue);
        Current.Height = (short)Math.Min(height, short.MaxValue);
        Current.LiveResize = liveResize;
    }

    /// <summary>The layer finished recording its draw calls.</summary>
    public void EndLayer()
    {
        if (_count >= Capacity)
            return;
        var now = Now();
        Current.Layer = Ms(now - _phaseStart);
        _flushStart = now;
    }

    /// <summary>Skia's flush and submit finished.</summary>
    public void EndFlush()
    {
        if (_count < Capacity && _flushStart > 0)
            Current.Flush = Ms(Now() - _flushStart);
        _flushStart = 0;
    }

    public void SetPhase(double seconds)
    {
        if (_count < Capacity)
            Current.Phase = (float)(seconds * 1000);
    }

    /// <summary>The frame was skipped: frames are still waiting for the display.</summary>
    public void Skip()
    {
        if (_count >= Capacity)
            return;
        Current.Paced = 2;
        Current.Presented = -1;
    }

    public void BeginPresent()
    {
        if (_count >= Capacity)
            return;
        var now = Now();
        Current.Render = Ms(now - _phaseStart);
        _phaseStart = now;
    }

    public void EndPresent()
    {
        if (_count >= Capacity)
            return;
        Current.Present = Ms(Now() - _phaseStart);
    }

    public void EndUpdate()
    {
        if (_count >= Capacity)
            return;
        Current.Update = Ms(Now() - Current.Start);
        _count++;
        if (s_seconds > 0 && _written == 0 && _records[_count - 1].Start - _records[0].Start >= s_seconds)
            Write(0);
    }

    void ReadPresentedTimes()
    {
        var i = _count - PresentedDelay;
        if (i >= 0)
            ReadPresented(i);
    }

    void ReadPresented(int i)
    {
        var d = _drawables[i];
        if (d == IntPtr.Zero)
            return;
        _records[i].Presented = D(d, Sel.PresentedTime);
        V(d, Sel.Release);
        _drawables[i] = IntPtr.Zero;
    }

    static float Ms(double seconds) => (float)(seconds * 1000);

    /// <summary>Writes the CSV (once) and releases the drawables still held. Main thread.</summary>
    public void Write(double refreshRate)
    {
        if (Volatile.Read(ref _written) != 0)
            return;
        AppDomain.CurrentDomain.ProcessExit -= _onExit;
        if (refreshRate > 0)
            _refreshRate = refreshRate;
        for (int i = Math.Max(0, _count - PresentedDelay); i < _count; i++)
            ReadPresented(i);
        WriteFile(_count);
    }

    /// <summary>Writes the first <paramref name="count"/> records; also from the exit handler's thread, so no ObjC
    /// calls here (the drawables still held go with the process then).</summary>
    void WriteFile(int count)
    {
        if (Interlocked.Exchange(ref _written, 1) != 0)
            return;
        var refreshRate = _refreshRate;
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine($"# refresh {refreshRate.ToString(c)} Hz; times in ms; start and presented relative to the first frame");
        sb.AppendLine("frame,start,interval,update,drawable,render,present,paced,presented,presentedInterval,latency,gc0,gc1,gc2,phase,layer,flush,width,height,liveResize,pump,pacing");
        double t0 = count > 0 ? _records[0].Start : 0, lastPresented = 0;
        for (int i = 0; i < count; i++)
        {
            ref var r = ref _records[i];
            var interval = i > 0 ? (r.Start - _records[i - 1].Start) * 1000 : 0;
            string presented = "", presentedInterval = "", latency = "";
            if (r.Presented > 0)
            {
                presented = ((r.Presented - t0) * 1000).ToString("F3", c);
                if (lastPresented > 0)
                    presentedInterval = ((r.Presented - lastPresented) * 1000).ToString("F3", c);
                latency = ((r.Presented - r.Start) * 1000).ToString("F3", c);
                lastPresented = r.Presented;
            }
            else if (r.Presented == 0)
                presented = "dropped";
            sb.Append(i).Append(',').Append(((r.Start - t0) * 1000).ToString("F3", c)).Append(',').Append(interval.ToString("F3", c))
              .Append(',').Append(r.Update.ToString("F3", c)).Append(',').Append(r.Drawable.ToString("F3", c))
              .Append(',').Append(r.Render.ToString("F3", c)).Append(',').Append(r.Present.ToString("F3", c))
              .Append(',').Append(r.Paced)
              .Append(',').Append(presented).Append(',').Append(presentedInterval).Append(',').Append(latency)
              .Append(',').Append(r.Gc0).Append(',').Append(r.Gc1).Append(',').Append(r.Gc2).Append(',').Append(r.Phase.ToString("F3", c))
              .Append(',').Append(r.Layer.ToString("F3", c)).Append(',').Append(r.Flush.ToString("F3", c))
              .Append(',').Append(r.Width).Append(',').Append(r.Height).Append(',').Append(r.LiveResize ? 1 : 0)
              .Append(',').Append(r.Pump.ToString("F3", c)).Append(',').Append(r.Pacing.ToString("F3", c)).Append('\n');
        }
        try
        {
            File.WriteAllText(_file, sb.ToString());
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"VL_SKIA_FRAME_LOG: could not write {_file}: {e.Message}");
        }
    }
}
