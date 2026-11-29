using SkiaSharp;
using Stride.Core.Mathematics;

namespace VL.Skia.Renderer.CrossPlatform.Offscreen;

/// <summary>
/// The CPU fallback (no GPU context, or VL_SKIA_OFFSCREEN_CPU=1): raster surfaces. A raster image must not change after
/// it was made (Skia caches its GPU upload by its id), so each frame snapshots the surface: one SKImage per frame here;
/// an image goes two frames after it was made.
/// </summary>
internal sealed class RasterTarget : OffscreenTarget
{
    readonly SKSurface?[] _surfaces = new SKSurface?[RingSize];
    SKImage? _image, _previous;

    public override GRContext? Context => null;
    public override string Description => "CPU (raster)";

    public override SKSurface? Surface(int index) => _surfaces[index];
    protected override SKImage? ImageOf(int index) => _image;

    protected override bool Create(Int2 size)
    {
        var info = new SKImageInfo(size.X, size.Y, SKColorType.Bgra8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        for (int i = 0; i < RingSize; i++)
        {
            _surfaces[i] = SKSurface.Create(info);
            if (_surfaces[i] == null)
                return false;
        }
        return true;
    }

    public override SKImage? End()
    {
        var surface = Surface(Current);
        if (surface == null)
            return null;
        _previous?.Dispose();
        _previous = _image;
        _image = surface.Snapshot();
        return _image;
    }

    protected override void Retire()
    {
        var (surfaces, image, previous) = ((SKSurface?[])_surfaces.Clone(), _image, _previous);
        Array.Clear(_surfaces);
        (_image, _previous) = (null, null);
        FreeLater(_ =>
        {
            image?.Dispose();
            previous?.Dispose();
            foreach (var s in surfaces)
                s?.Dispose();
        });
    }

    protected override void Release()
    {
        _image?.Dispose();
        _previous?.Dispose();
        (_image, _previous) = (null, null);
        for (int i = 0; i < RingSize; i++)
        {
            _surfaces[i]?.Dispose();
            _surfaces[i] = null;
        }
    }
}
