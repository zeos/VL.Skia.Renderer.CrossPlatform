using System.Diagnostics;
using SkiaSharp;
using Stride.Core.Mathematics;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// The F2 performance meter of the renderers, drawn over the layer in the window's top left corner: frames per second,
/// the frame time and a graph of the last frame times, as VL.Skia's PerfMeter. VL.Skia's Renderer draws its PerfMeter
/// on the patch side; these renderers are C#, so the meter is their own. Main thread; draws nothing and allocates
/// nothing while hidden. When shown, the text of each fps and ms value is made once, the first time that value appears
/// (a string and an SKTextBlob, kept for the next time); after that a frame allocates nothing.
/// </summary>
internal sealed class PerfMeterOverlay : IDisposable
{
    const int Samples = 120;
    const float MaxMs = 50;                       // the graph's top
    const float Width = 140, Height = 52, Pad = 6; // DIP

    readonly float[] _ms = new float[Samples];
    readonly string?[] _fpsText = new string?[1000];
    readonly string?[] _msText = new string?[1000];
    readonly SKTextBlob?[] _fpsBlob = new SKTextBlob?[1000]; // drawing a string allocates; a blob does not
    readonly SKTextBlob?[] _msBlob = new SKTextBlob?[1000];
    readonly SKPaint _back = new() { Color = new SKColor(0, 0, 0, 170), IsAntialias = false };
    readonly SKPaint _graph = new() { Color = new SKColor(120, 220, 120), StrokeWidth = 1, IsAntialias = false };
    readonly SKPaint _line = new() { Color = new SKColor(255, 255, 255, 70), StrokeWidth = 1 };
    readonly SKPaint _text = new() { Color = SKColors.White, IsAntialias = true };
    readonly SKFont _font = new(SKTypeface.Default, 12);
    int _next, _count, _fps;
    long _last, _secondStart;
    int _framesInSecond;
    float _shownMs;

    /// <summary>Whether the meter shows (F2 toggles it).</summary>
    public bool Visible { get; set; }

    /// <summary>Records this frame's time and, when visible, draws the meter (pixels, top left). Call once per frame
    /// after the layer drew.</summary>
    public void Draw(SKCanvas canvas, float scaling)
    {
        var now = Stopwatch.GetTimestamp();
        if (!Visible)
        {
            _last = 0; // the first frame after showing again is not a long one
            return;
        }
        if (_last != 0)
            Add((float)((now - _last) * 1000.0 / Stopwatch.Frequency), now);
        else
        {
            // shown (again): the fps count starts over, frames of an earlier showing do not count
            _secondStart = now;
            _framesInSecond = 0;
        }
        _last = now;

        var s = scaling > 0 ? scaling : 1;
        var save = canvas.Save();
        canvas.ResetMatrix();
        canvas.Scale(s);
        canvas.DrawRect(Pad, Pad, Width, Height, _back);
        var fps = Math.Clamp(_fps, 0, 999);
        var tenths = Math.Clamp((int)MathF.Round(_shownMs * 10), 0, 999);
        var fpsBlob = _fpsBlob[fps] ??= SKTextBlob.Create(FpsText(fps), _font);
        var msBlob = _msBlob[tenths] ??= SKTextBlob.Create(MsText(tenths / 10f), _font);
        if (fpsBlob != null)
            canvas.DrawText(fpsBlob, Pad + 6, Pad + 16, _text);
        if (msBlob != null)
            canvas.DrawText(msBlob, Pad + 70, Pad + 16, _text);
        // graph: newest on the right, 16.7 ms marked
        float gx = Pad + 6, gw = Width - 12, gy = Pad + Height - 6, gh = Height - 28;
        var y60 = gy - gh * (1000f / 60 / MaxMs);
        canvas.DrawLine(gx, y60, gx + gw, y60, _line);
        var step = gw / (Samples - 1);
        for (int i = 0; i < _count; i++)
        {
            var v = _ms[(_next - _count + i + Samples) % Samples];
            var h = gh * Math.Min(v, MaxMs) / MaxMs;
            var x = gx + (Samples - _count + i) * step;
            canvas.DrawLine(x, gy, x, gy - h, _graph);
        }
        canvas.RestoreToCount(save);
    }

    void Add(float ms, long now)
    {
        _ms[_next] = ms;
        _next = (_next + 1) % Samples;
        _count = Math.Min(_count + 1, Samples);
        _framesInSecond++;
        var elapsed = (now - _secondStart) / (double)Stopwatch.Frequency;
        if (elapsed >= 0.5)
        {
            _fps = (int)Math.Round(_framesInSecond / elapsed);
            _shownMs = (float)(elapsed * 1000 / _framesInSecond);
            _framesInSecond = 0;
            _secondStart = now;
        }
    }

    /// <summary>"60 fps", cached per value (0..999).</summary>
    internal string FpsText(int fps)
    {
        fps = Math.Clamp(fps, 0, 999);
        return _fpsText[fps] ??= $"{fps} fps";
    }

    /// <summary>"16.7 ms", cached per tenth of a millisecond (0..99.9).</summary>
    internal string MsText(float ms)
    {
        var tenths = Math.Clamp((int)MathF.Round(ms * 10), 0, 999);
        return _msText[tenths] ??= (tenths / 10f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms";
    }

    /// <summary>Frames recorded so far (for tests).</summary>
    internal int Count => _count;

    public void Dispose()
    {
        foreach (var b in _fpsBlob)
            b?.Dispose();
        foreach (var b in _msBlob)
            b?.Dispose();
        _back.Dispose();
        _graph.Dispose();
        _line.Dispose();
        _text.Dispose();
        _font.Dispose();
    }
}
