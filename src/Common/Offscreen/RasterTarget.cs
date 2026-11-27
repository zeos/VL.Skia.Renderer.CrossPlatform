using SkiaSharp;
using Stride.Core.Mathematics;

namespace VL.Skia.CrossPlatform.Offscreen;

/// <summary>
/// The CPU fallback: raster surfaces (no Metal device, Linux, and Windows until the node wraps VL.Skia's own
/// Renderer (OffScreen) there). A raster image must not change after it was made (Skia caches its GPU upload by its id),
/// so each frame snapshots the surface: one SKImage per frame here, the previous one is disposed.
/// </summary>
internal sealed class RasterTarget : OffscreenTarget
{
    readonly SKSurface?[] _surfaces = new SKSurface?[RingSize];
    SKImage? _image;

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
        _image?.Dispose();
        _image = surface.Snapshot();
        return _image;
    }

    protected override void Release()
    {
        _image?.Dispose();
        _image = null;
        for (int i = 0; i < RingSize; i++)
        {
            _surfaces[i]?.Dispose();
            _surfaces[i] = null;
        }
    }
}
