using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// CallerInfos per surface (the renderer's own, and the one in the chosen space): the drawables of a window, the ring
/// of an off-screen renderer. Rebuilt only when the size, scale or space change, so a frame does not allocate.
/// </summary>
internal sealed class CallerInfoCache
{
    public struct Entry
    {
        public SKSurface? Surface;
        public CallerInfo Base, Spaced;
    }

    readonly Entry[] _entries = new Entry[4];
    Int2 _size;
    float _scale;
    CommonSpace _spaceKind;

    public ref readonly Entry Get(SKSurface surface, Int2 size, float scale, CommonSpace space, GRContext context, SetSpaceUpstream2 spaceLayer)
    {
        if (size != _size || scale != _scale || space != _spaceKind)
        {
            Array.Clear(_entries);
            (_size, _scale, _spaceKind) = (size, scale, space);
        }
        var free = -1;
        for (int i = 0; i < _entries.Length; i++)
        {
            if (ReferenceEquals(_entries[i].Surface, surface))
                return ref _entries[i];
            if (free < 0 && _entries[i].Surface == null)
                free = i;
        }
        if (free < 0)
        {
            Array.Clear(_entries);
            free = 0;
        }
        ref var e = ref _entries[free];
        e.Surface = surface;
        e.Base = CallerInfo.InRenderer(size.X, size.Y, surface, context, scale);
        spaceLayer.UpdateTransformation(e.Base.ViewportBounds, space, scale);
        e.Spaced = e.Base.WithTransformation(spaceLayer.Transformation);
        return ref e;
    }
}
