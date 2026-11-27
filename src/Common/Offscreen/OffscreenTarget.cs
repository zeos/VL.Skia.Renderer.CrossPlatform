using SkiaSharp;
using Stride.Core.Mathematics;

namespace VL.Skia.CrossPlatform.Offscreen;

/// <summary>
/// Where Renderer (OffScreen Cross-Platform) draws: a small ring of surfaces of one size, each with the image that
/// shows it. A frame draws into the next surface of the ring, so the image of the frame before stays intact (a layer
/// may draw it: feedback) while this one is drawn. Surfaces and images are made once per size: a frame allocates nothing.
/// <para>
/// Every image handed out (Result, Raster Image) stays valid for <see cref="RingSize"/> frames, also across a size
/// change: what goes is freed <see cref="RingSize"/> frames later (<see cref="FreeLater"/>), so a patch that holds an
/// image for a frame (S+H, FrameDelay, feedback) never sees a disposed one.
/// </para>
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

    readonly List<(long Due, Action<bool> Free)> _graveyard = new();
    long _frame;
    bool _failed; // the last Create (for Size) failed: not tried again until the size changes or Invalidate

    /// <summary>Moves to the next surface of the ring (a new ring when the size changed) and returns it.</summary>
    public SKSurface? Begin(Int2 size)
    {
        _frame++;
        FreeDue(all: false, alive: true);
        if (_failed && size == Size)
            return null; // e.g. 0 x 0, or too large for the GPU: once per size, not every frame
        if (size != Size || Current < 0)
        {
            if (Current >= 0)
                Retire(); // images of the old size may still be in use for a frame
            else
                Release();
            Size = size;
            _failed = false;
            if (!Create(size))
            {
                Current = -1;
                _failed = true;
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
    protected void Invalidate() => (Current, _failed) = (-1, false);

    /// <summary>Frees <paramref name="free"/> <see cref="RingSize"/> frames from now (its argument: whether the GPU
    /// context is alive, so GPU objects may be deleted). Allocates: only for size changes, not per frame.</summary>
    protected void FreeLater(Action<bool> free) => _graveyard.Add((_frame + RingSize, free));

    /// <summary>Frees what is due (or everything); <paramref name="alive"/>: the GPU context is current and alive.</summary>
    protected void FreeDue(bool all, bool alive)
    {
        if (_graveyard.Count == 0)
            return;
        for (int i = _graveyard.Count - 1; i >= 0; i--)
        {
            if (!all && _graveyard[i].Due > _frame)
                continue;
            var free = _graveyard[i].Free;
            _graveyard.RemoveAt(i);
            free(alive);
        }
    }

    /// <summary>The ring of the old size goes, but its images may still be in use: by default at once
    /// (<see cref="Release"/>); targets that can keep them free them through <see cref="FreeLater"/>.</summary>
    protected virtual void Retire() => Release();

    public abstract SKSurface? Surface(int index);
    protected abstract SKImage? ImageOf(int index);
    protected abstract bool Create(Int2 size);
    protected abstract void Release();

    public virtual void Dispose()
    {
        Release();
        FreeDue(all: true, alive: true);
        Current = -1;
    }
}
