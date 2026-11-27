using SkiaSharp;
using Stride.Core.Mathematics;

namespace VL.Skia.CrossPlatform.Offscreen;

/// <summary>
/// Where Renderer (OffScreen Cross-Platform) draws: a small ring of surfaces of one size, each with the image that
/// shows it. A frame draws into the next surface of the ring, so the image of the frame before stays intact (a layer
/// may draw it: feedback) while this one is drawn. Surfaces and images are made once per size: a frame allocates nothing.
/// </summary>
internal abstract class OffscreenTarget : IDisposable
{
    /// <summary>Surfaces in the ring: the image of a frame stays as it is until two frames later.</summary>
    public const int RingSize = 2;

    /// <summary>The GPU context the surfaces and images belong to, null for the CPU.</summary>
    public abstract GRContext? Context { get; }

    /// <summary>"Metal on Apple M1", "CPU (raster)": for logs and Info.</summary>
    public abstract string Description { get; }

    public Int2 Size { get; private set; }

    /// <summary>Index of the surface of the current frame in the ring, -1 before the first.</summary>
    public int Current { get; private set; } = -1;

    /// <summary>Sizes change the generation: CallerInfos cached for the old surfaces are stale.</summary>
    public int Generation { get; private set; }

    /// <summary>Moves to the next surface of the ring (a new ring when the size changed) and returns it.</summary>
    public SKSurface? Begin(Int2 size)
    {
        if (size != Size || Current < 0)
        {
            Release();
            Size = size;
            Generation++;
            if (!Create(size))
            {
                Current = -1;
                return null;
            }
            Current = 0;
        }
        else
            Current = (Current + 1) % RingSize;
        return Surface(Current);
    }

    /// <summary>Sends the frame's drawing to the GPU and returns the image of it.</summary>
    public abstract SKImage? End();

    /// <summary>The image of the current frame, null before the first.</summary>
    public SKImage? Image => Current >= 0 ? ImageOf(Current) : null;

    /// <summary>The current frame as a raster image, waiting for the GPU. The CPU targets: the image itself.</summary>
    public virtual SKImage? ReadSync() => Image;

    /// <summary>Starts copying the current frame to the CPU; returns the newest copy finished so far, without waiting.
    /// The CPU targets: the image itself.</summary>
    public virtual SKImage? ReadAsync() => Image;

    /// <summary>The GPU resources are gone (device lost): the next <see cref="Begin"/> makes a new ring.</summary>
    protected void Invalidate() => Current = -1;

    public abstract SKSurface? Surface(int index);
    protected abstract SKImage? ImageOf(int index);
    protected abstract bool Create(Int2 size);
    protected abstract void Release();

    public virtual void Dispose()
    {
        Release();
        Current = -1;
    }
}
