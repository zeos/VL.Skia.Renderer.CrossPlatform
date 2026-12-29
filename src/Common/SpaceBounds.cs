using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Skia;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>The client area in the space a layer is drawn in, as the Client Bounds of VL.Skia's Renderer: worked out again only
/// when the size, the scale or the space changes.</summary>
internal sealed class SpaceBounds
{
    readonly SetSpaceUpstream2 _spaceLayer = new();
    (Int2 Size, float Scale, CommonSpace Space) _of;
    RectangleF _bounds;

    public RectangleF Of(Int2 size, float scale, CommonSpace space)
    {
        if (_of == (size, scale, space))
            return _bounds;
        _of = (size, scale, space);
        var pixels = new SKRect(0, 0, size.X, size.Y);
        _spaceLayer.UpdateTransformation(pixels, space, scale);
        if (size.X <= 0 || size.Y <= 0 || !_spaceLayer.Transformation.TryInvert(out var toSpace))
            return _bounds = default;
        var r = toSpace.MapRect(pixels);
        return _bounds = new RectangleF(r.Left, r.Top, r.Width, r.Height);
    }
}
