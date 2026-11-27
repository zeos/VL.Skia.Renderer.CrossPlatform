using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Skia.CrossPlatform.Interop;
using VL.Skia.CrossPlatform.Mac;
using static VL.Skia.CrossPlatform.Interop.ObjC;

namespace VL.Skia.CrossPlatform.Offscreen;

/// <summary>
/// The GPU target on macOS: a ring of Metal textures on the app's shared GRContext, each wrapped once into a surface
/// (to draw into) and an image (to draw elsewhere). The image shares the texture: drawing it in Renderer
/// (Cross-Platform), which uses the same GRContext, copies nothing. A frame allocates nothing.
/// <para>
/// Readback to the CPU only on request: <see cref="ReadSync"/> waits for the GPU; <see cref="ReadAsync"/> copies the
/// texture into a shared Metal buffer behind the frame's work and hands out the newest copy the GPU has finished, one
/// or two frames late, without waiting.
/// </para>
/// </summary>
internal sealed class MetalTarget : OffscreenTarget
{
    const long BGRA8Unorm = 80;
    const ulong UsageShaderRead = 1, UsageRenderTarget = 4;
    const ulong StoragePrivate = 2;
    const ulong ResourceStorageModeShared = 0;
    const long StatusCompleted = 4, StatusError = 5;

    readonly MetalContext.Handle _gpu;
    readonly IntPtr[] _textures = new IntPtr[RingSize];
    readonly GRBackendTexture?[] _backendTextures = new GRBackendTexture?[RingSize];
    readonly SKSurface?[] _surfaces = new SKSurface?[RingSize];
    readonly SKImage?[] _images = new SKImage?[RingSize];
    readonly Readback _readback = new();

    public MetalTarget(object app)
    {
        _gpu = MetalContext.Acquire(app);
        Description = $"Metal on {_gpu.Context.DeviceName}";
    }

    MetalContext Gpu => _gpu.Context;
    public override GRContext? Context => Gpu.GRContext;
    public override string Description { get; }
    public override SKSurface? Surface(int index) => _surfaces[index];
    protected override SKImage? ImageOf(int index) => _images[index];

    protected override bool Create(Int2 size)
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            for (int i = 0; i < RingSize; i++)
            {
                var descriptor = P(Class("MTLTextureDescriptor"), Sel.Texture2DDescriptor, (ulong)BGRA8Unorm, (ulong)size.X, (ulong)size.Y, (byte)0);
                V(descriptor, Sel.SetUsage, UsageShaderRead | UsageRenderTarget);
                V(descriptor, Sel.SetStorageMode, StoragePrivate);
                var texture = P(Gpu.Device, Sel.NewTextureWithDescriptor, descriptor);
                if (texture == IntPtr.Zero)
                    return false;
                _textures[i] = texture;
                var backend = _backendTextures[i] = SkiaMetal.CreateBackendTexture(size.X, size.Y, texture);
                _surfaces[i] = SKSurface.Create(Gpu.GRContext, backend, GRSurfaceOrigin.TopLeft, 1, SKColorType.Bgra8888);
                _images[i] = SKImage.FromTexture(Gpu.GRContext, backend, GRSurfaceOrigin.TopLeft, SKColorType.Bgra8888, SKAlphaType.Premul);
                if (_surfaces[i] == null || _images[i] == null)
                    return false;
            }
            return true;
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    public override SKImage? End()
    {
        var surface = Surface(Current);
        if (surface == null)
            return null;
        surface.Flush();
        Gpu.GRContext.Submit();
        return Image;
    }

    /// <summary>The current frame as a raster image: waits until the GPU finished it.</summary>
    public override SKImage? ReadSync()
    {
        var surface = Surface(Current);
        return surface == null ? null : _readback.ReadSync(surface, Size);
    }

    /// <summary>Starts copying the current frame to the CPU; returns the newest copy finished so far (null before the first).</summary>
    public override SKImage? ReadAsync()
    {
        if (Current < 0)
            return _readback.Latest;
        var pool = objc_autoreleasePoolPush();
        try
        {
            return _readback.ReadAsync(Gpu, _textures[Current], Size);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    protected override void Release()
    {
        if (_textures[0] == IntPtr.Zero && _surfaces[0] == null)
            return;
        // Skia's work on the old textures must be done before they go
        Gpu.GRContext.Flush();
        Gpu.GRContext.Submit(synchronous: true);
        _readback.Clear();
        for (int i = 0; i < RingSize; i++)
        {
            _images[i]?.Dispose();
            _surfaces[i]?.Dispose();
            _backendTextures[i]?.Dispose();
            if (_textures[i] != IntPtr.Zero)
                V(_textures[i], Sel.Release);
            (_images[i], _surfaces[i], _backendTextures[i], _textures[i]) = (null, null, null, IntPtr.Zero);
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        _readback.Dispose();
        _gpu.Dispose();
    }

    /// <summary>
    /// CPU copies of frames. Raster images must not change once made (Skia caches GPU uploads by image id), so each
    /// readback makes a new SKImage over pixel memory of a ring of three: the image handed out last is never written to.
    /// </summary>
    sealed class Readback : IDisposable
    {
        const int Slots = 3;
        readonly IntPtr[] _buffers = new IntPtr[Slots];        // async: shared MTLBuffers
        readonly IntPtr[] _commands = new IntPtr[Slots];       // async: the copy's command buffer, retained, until done
        readonly long[] _order = new long[Slots];              // async: frame number of the copy in a slot
        readonly SKBitmap?[] _bitmaps = new SKBitmap?[Slots];  // sync: pixel memory
        Int2 _size;
        int _latestSlot = -1, _next;
        long _frame;

        public SKImage? Latest { get; private set; }

        public SKImage? ReadSync(SKSurface surface, Int2 size)
        {
            Ensure(size, sync: true);
            var slot = NextSlot();
            var bitmap = _bitmaps[slot]!;
            if (!surface.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0))
                return Latest;
            return Publish(slot, bitmap.GetPixels());
        }

        public SKImage? ReadAsync(MetalContext gpu, IntPtr texture, Int2 size)
        {
            Ensure(size, sync: false);
            for (int i = 0; i < Slots; i++)
                if (_buffers[i] == IntPtr.Zero)
                    _buffers[i] = P(gpu.Device, Sel.NewBufferWithLength, (ulong)(size.X * size.Y * 4), ResourceStorageModeShared);

            // The newest finished copy becomes the image
            var newest = -1;
            for (int i = 0; i < Slots; i++)
            {
                if (_commands[i] == IntPtr.Zero)
                    continue;
                var status = L(_commands[i], Sel.Status);
                if (status < StatusCompleted)
                    continue;
                V(_commands[i], Sel.Release);
                _commands[i] = IntPtr.Zero;
                if (status == StatusCompleted && (newest < 0 || _order[i] > _order[newest]))
                    newest = i;
            }
            if (newest >= 0 && (_latestSlot < 0 || _order[newest] > _order[_latestSlot] || Latest == null))
                Publish(newest, P(_buffers[newest], Sel.Contents));

            // A free slot for this frame's copy (not the one shown, not one the GPU still writes): none, skip this frame
            var slot = -1;
            for (int k = 0; k < Slots; k++)
            {
                var i = (_next + k) % Slots;
                if (i != _latestSlot && _commands[i] == IntPtr.Zero)
                {
                    slot = i;
                    break;
                }
            }
            if (slot < 0)
                return Latest;
            _next = (slot + 1) % Slots;
            var command = P(gpu.Queue, Sel.CommandBuffer);
            var blit = P(command, Sel.BlitCommandEncoder);
            CopyTextureToBuffer(blit, Sel.CopyFromTextureToBuffer, texture, 0, 0, new MTLOrigin(0, 0, 0),
                new MTLSize((ulong)size.X, (ulong)size.Y, 1), _buffers[slot], 0, (ulong)size.X * 4, (ulong)(size.X * size.Y * 4));
            V(blit, Sel.EndEncoding);
            V(command, Sel.Commit);
            _commands[slot] = P(command, Sel.Retain);
            _order[slot] = ++_frame;
            return Latest;
        }

        int NextSlot()
        {
            var slot = _next == _latestSlot ? (_next + 1) % Slots : _next;
            _next = (slot + 1) % Slots;
            return slot;
        }

        SKImage? Publish(int slot, IntPtr pixels)
        {
            var info = new SKImageInfo(_size.X, _size.Y, SKColorType.Bgra8888, SKAlphaType.Premul);
            Latest?.Dispose();
            Latest = SKImage.FromPixels(info, pixels, info.RowBytes);
            _latestSlot = slot;
            return Latest;
        }

        void Ensure(Int2 size, bool sync)
        {
            if (size != _size)
            {
                Clear();
                _size = size;
            }
            if (sync && _bitmaps[0] == null)
                for (int i = 0; i < Slots; i++)
                    _bitmaps[i] = new SKBitmap(new SKImageInfo(size.X, size.Y, SKColorType.Bgra8888, SKAlphaType.Premul));
        }

        public void Clear()
        {
            Latest?.Dispose();
            Latest = null;
            _latestSlot = -1;
            for (int i = 0; i < Slots; i++)
            {
                if (_commands[i] != IntPtr.Zero)
                {
                    V(_commands[i], Sel.WaitUntilCompleted); // the GPU may still write into the buffer
                    V(_commands[i], Sel.Release);
                }
                if (_buffers[i] != IntPtr.Zero)
                    V(_buffers[i], Sel.Release);
                _bitmaps[i]?.Dispose();
                (_commands[i], _buffers[i], _bitmaps[i]) = (IntPtr.Zero, IntPtr.Zero, null);
            }
            _size = default;
        }

        public void Dispose() => Clear();
    }
}
