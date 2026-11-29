using System.Diagnostics;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Skia;
using VL.Skia.Renderer.CrossPlatform;

namespace TestHost;

/// <summary>
/// Renderer (OffScreen Cross-Platform) in the test host: an animated scene (gradient, 400 moving circles, text, a
/// marker square at a known pixel position) drawn off-screen each frame; the window shows Result (the GPU image, no
/// copy) and the async readback as a thumbnail. Checks the marker's pixels in the async and sync readbacks, saves a
/// readback as PNG, and measures the GPU time per frame at 1920x1080 and 3840x2160.
/// </summary>
sealed class OffscreenTest : IDisposable
{
    static readonly SKColor Marker = new(0xFF, 0x80, 0x30);
    readonly OffscreenRendererNode _node;
    readonly Scene _scene = new();
    readonly string? _png;
    readonly List<string> _failures = new();
    Int2 _size = new(1920, 1080);
    OffScreenReadback _readback = OffScreenReadback.Async;
    SKImage? _result, _raster;
    double _gpuSum, _cpuSum;
    int _timed;
    long _allocated;
    int _allocFrames;

    public OffscreenTest(NodeContext context, string? png)
    {
        _node = new OffscreenRendererNode(context);
        _png = png;
        Out.Log($"offscreen: {_node.Backend}");
    }

    public bool Done { get; private set; }
    public bool Passed => Done && _failures.Count == 0;

    /// <summary>What the window draws: the scene of the window, Result over most of it, the readback as a thumbnail.</summary>
    public ILayer Composite(ILayer windowLayer) => _composite ??= new CompositeLayer(this, windowLayer);
    ILayer? _composite;

    public void Update(int frame)
    {
        var before = GC.GetAllocatedBytesForCurrentThread() - _scene.Allocated;
        _result = _node.Update(_scene, _size.X, _size.Y, new Color4(0, 0, 0, 1), true, CommonSpace.PixelTopLeft, null, null, true,
            _readback, default, default, out _raster, out var renderTime);
        if (frame is (>= 40 and < 100) or (>= 110 and < 150))
        {
            _allocated += GC.GetAllocatedBytesForCurrentThread() - _scene.Allocated - before;
            _allocFrames++;
        }
        if (frame == 150)
        {
            Out.Log($"offscreen: {_allocated / (double)_allocFrames:F1} bytes allocated per frame by the renderer (1920x1080, readback off)");
            Check("no allocations per frame (readback off)", _allocated == 0, $"{_allocated} bytes in {_allocFrames} frames");
        }
        switch (frame)
        {
            case 100:
                Out.Log($"offscreen: {_allocated / (double)_allocFrames:F1} bytes allocated per frame by the renderer (1920x1080, async readback)");
                (_allocated, _allocFrames) = (0, 0);
                Check("Result is on the GPU", _result?.IsTextureBacked == true, $"{_result?.IsTextureBacked}");
                CheckMarker("async readback");
                if (_png != null && _raster != null)
                {
                    using var data = _raster.Encode(SKEncodedImageFormat.Png, 100);
                    File.WriteAllBytes(_png, data.ToArray());
                    Out.Log($"offscreen: readback saved to {_png} ({_raster.Width}x{_raster.Height})");
                }
                _readback = OffScreenReadback.Sync;
                break;
            case 101:
                CheckMarker("sync readback");
                _readback = OffScreenReadback.Off;
                Check("no raster image when readback is off", true, "");
                break;
            case 102:
                Check("no raster image when readback is off", _raster == null, $"{_raster}");
                break;
            case >= 110 and < 230:
                Time(frame, 110, renderTime);
                break;
            case 230:
                Report();
                _size = new Int2(3840, 2160);
                break;
            case >= 240 and < 360:
                Time(frame, 240, renderTime);
                break;
            case 360:
                Report();
                _size = new Int2(1920, 1080);
                Out.Log(Passed || _failures.Count == 0 ? "offscreen: PASSED" : "offscreen: FAILED: " + string.Join("; ", _failures));
                Done = true;
                break;
        }
    }

    // GPU time of a frame: the frame's work is submitted (not waited for) in Update; waiting for it here measures what
    // the GPU still had to do. Every 10th frame instead renders 10 frames back to back and waits once: GPU-bound
    // throughput per frame.
    void Time(int frame, int first, float renderTime)
    {
        var context = _node.Context;
        if (context == null)
            return;
        var watch = Stopwatch.StartNew();
        context.Submit(synchronous: true);
        _gpuSum += watch.Elapsed.TotalMilliseconds;
        _cpuSum += renderTime / 1000.0;
        _timed++;
        if ((frame - first) % 40 == 39)
        {
            watch.Restart();
            for (int i = 0; i < 10; i++)
                _node.Update(_scene, _size.X, _size.Y, new Color4(0, 0, 0, 1), true, CommonSpace.PixelTopLeft, null, null, true,
                    OffScreenReadback.Off, default, default, out _, out _);
            context.Submit(synchronous: true);
            _throughput.Add(watch.Elapsed.TotalMilliseconds / 10);
        }
    }

    readonly List<double> _throughput = new();

    void Report()
    {
        Out.Log($"offscreen: {_size.X}x{_size.Y}: CPU (drawing calls) {_cpuSum / _timed:F2} ms, GPU wait after submit {_gpuSum / _timed:F2} ms per frame; " +
            $"10 frames back to back: {string.Join(", ", _throughput.Select(t => t.ToString("F2")))} ms per frame");
        _gpuSum = _cpuSum = 0;
        _timed = 0;
        _throughput.Clear();
    }

    void CheckMarker(string what)
    {
        if (_raster == null)
        {
            Check(what, false, "no image");
            return;
        }
        using var bitmap = SKBitmap.FromImage(_raster);
        var inside = bitmap.GetPixel(30, 30);
        var outside = bitmap.GetPixel(_size.X - 5, 5);
        Check($"{what}: {_raster.Width}x{_raster.Height}, marker pixel", inside == Marker && _raster.Width == _size.X, $"{inside} {_raster.Width}x{_raster.Height}");
        Check($"{what}: not the marker elsewhere", outside != Marker, $"{outside}");
    }

    void Check(string what, bool ok, string actual)
    {
        Out.Log($"offscreen: {(ok ? "ok" : "FAIL")}: {what} ({actual})");
        if (!ok)
            _failures.Add($"{what} ({actual})");
    }

    public void Dispose() => _node.Dispose();

    /// <summary>The off-screen scene, in pixels.</summary>
    sealed class Scene : ILayer
    {
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly SKPaint _fill = new() { IsAntialias = true };
        readonly SKPaint _marker = new() { Color = Marker };
        readonly SKPaint _text = new() { Color = SKColors.White, IsAntialias = true };
        readonly SKFont _font = new(SKTypeface.Default, 48);
        SKShader? _gradient;
        float _gradientHeight, _titleHeight;
        string? _title;

        public RectangleF? Bounds => null;

        public long Allocated; // by the scene itself (SKTextBlob per DrawText in SkiaSharp 2.88): not the renderer's

        public void Render(CallerInfo caller)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Draw(caller);
            Allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        void Draw(CallerInfo caller)
        {
            var canvas = caller.Canvas;
            canvas.Save();
            canvas.ResetMatrix(); // in pixels (VL's pixel spaces have 100 px per unit)
            var w = (float)canvas.DeviceClipBounds.Width;
            var h = (float)canvas.DeviceClipBounds.Height;
            var t = (float)_clock.Elapsed.TotalSeconds;
            if (_gradient == null || _gradientHeight != h)
            {
                _gradient?.Dispose();
                _gradient = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h),
                    [new SKColor(20, 30, 60), new SKColor(60, 20, 50)], SKShaderTileMode.Clamp);
                _gradientHeight = h;
            }
            _fill.Shader = _gradient;
            canvas.DrawRect(0, 0, w, h, _fill);
            _fill.Shader = null;
            for (int i = 0; i < 400; i++)
            {
                var a = i * 0.37f + t * (0.2f + i % 7 * 0.05f);
                var x = w * (0.5f + 0.45f * MathF.Sin(a * 1.3f));
                var y = h * (0.5f + 0.45f * MathF.Cos(a));
                _fill.Color = new SKColor((byte)(i * 37), (byte)(255 - i % 200), (byte)(i * 11), 160);
                canvas.DrawCircle(x, y, h * 0.03f, _fill);
            }
            if (_title == null || _titleHeight != h)
                (_title, _titleHeight) = ($"Renderer (OffScreen Cross-Platform) {w}x{h}", h);
            canvas.DrawText(_title, 80, h - 60, _font, _text);
            canvas.DrawRect(10, 10, 50, 50, _marker); // pixel check: (30, 30)
            canvas.Restore();
        }

        public bool Notify(INotification notification, CallerInfo caller) => false;
    }

    sealed class CompositeLayer(OffscreenTest test, ILayer window) : ILayer
    {
        readonly SKPaint _paint = new() { FilterQuality = SKFilterQuality.Low };
        public RectangleF? Bounds => null;

        public void Render(CallerInfo caller)
        {
            window.Render(caller);
            var canvas = caller.Canvas;
            canvas.Save();
            canvas.ResetMatrix();
            var vw = caller.ViewportBounds.Width;
            var vh = caller.ViewportBounds.Height;
            if (test._result is { } image)
            {
                var dw = vw * 0.6f;
                var dh = dw * image.Height / image.Width;
                canvas.DrawImage(image, SKRect.Create(vw - dw - 10, vh - dh - 10, dw, dh), _paint);
            }
            if (test._raster is { } raster)
                canvas.DrawImage(raster, SKRect.Create(10, vh - 100, 160, 90), _paint);
            canvas.Restore();
        }

        public bool Notify(INotification notification, CallerInfo caller) => window.Notify(notification, caller);
    }
}
