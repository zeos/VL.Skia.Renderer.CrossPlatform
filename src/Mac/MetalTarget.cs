using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Skia.Renderer.CrossPlatform.Interop;
using VL.Skia.Renderer.CrossPlatform.Offscreen;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace VL.Skia.Renderer.CrossPlatform.Mac;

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
    const int MaxTextureSize = 16384; // MTLGPUFamilyApple3 and later, Mac2

    readonly MetalContext.Handle _gpu;
    readonly IntPtr[] _textures = new IntPtr[RingSize];
    readonly GRBackendTexture?[] _backendTextures = new GRBackendTexture?[RingSize];
    readonly SKSurface?[] _surfaces = new SKSurface?[RingSize];
    readonly SKImage?[] _images = new SKImage?[RingSize];
    readonly Readback _readback;
    readonly MetalRead[] _reads = [new(), new(), new()];

    public MetalTarget(object app)
    {
        _readback = new Readback(FreeLater);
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
        // Metal asserts (validation layer) or returns nil for these: no texture
        if (size.X <= 0 || size.Y <= 0 || size.X > MaxTextureSize || size.Y > MaxTextureSize)
            return false;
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
                _surfaces[i] = SKSurface.Create(Gpu.GRContext, backend, GRSurfaceOrigin.TopLeft, 1, SKColorType.Bgra8888, ColorSpace);
                _images[i] = SKImage.FromTexture(Gpu.GRContext, backend, GRSurfaceOrigin.TopLeft, SKColorType.Bgra8888, SKAlphaType.Premul, ColorSpace);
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

    public override int MaxReads => _reads.Length;

    /// <summary>
    /// Readback into the caller's memory off the main thread: a blit copies the frame into a shared Metal buffer of the
    /// slot behind the frame's work; the readback thread waits for that command buffer and copies the rows (red and blue
    /// swapped for RGBA). The main thread only encodes and commits. A read allocates nothing (a slot's buffer grows
    /// with the size).
    /// </summary>
    public override bool BeginRead(IntPtr destination, int rowBytes, SKColorType colorType, out long token)
    {
        token = 0;
        if (!CanRead(destination, rowBytes, colorType))
            return false;
        var read = WorkerReadSlot.FindIdle(_reads);
        if (read == null)
            return false;
        var bytes = (ulong)Size.X * (ulong)Size.Y * 4;
        var pool = objc_autoreleasePoolPush();
        try
        {
            if (read.Capacity < bytes)
            {
                if (read.Buffer != IntPtr.Zero)
                    V(read.Buffer, Sel.Release);
                read.Buffer = P(Gpu.Device, Sel.NewBufferWithLength, bytes, ResourceStorageModeShared);
                read.Capacity = read.Buffer != IntPtr.Zero ? bytes : 0;
                if (read.Buffer == IntPtr.Zero)
                    return false;
            }
            var command = P(Gpu.Queue, Sel.CommandBuffer);
            var blit = P(command, Sel.BlitCommandEncoder);
            CopyTextureToBuffer(blit, Sel.CopyFromTextureToBuffer, _textures[Current], 0, 0, new MTLOrigin(0, 0, 0),
                new MTLSize((ulong)Size.X, (ulong)Size.Y, 1), read.Buffer, 0, (ulong)Size.X * 4, bytes);
            V(blit, Sel.EndEncoding);
            V(command, Sel.Commit);
            read.Command = P(command, Sel.Retain); // released by the readback thread
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
        (read.Destination, read.RowBytes, read.ColorType, read.Width, read.Height) = (destination, rowBytes, colorType, Size.X, Size.Y);
        read.Cancelled = false;
        read.Token = token = ReadTokens.Next();
        read.SetState(WorkerReadSlot.Queued);
        ReadWorker.Enqueue(read);
        return true;
    }

    public override OffscreenReadStatus PollRead(long token) => WorkerReadSlot.Poll(_reads, token);

    sealed class MetalRead : WorkerReadSlot
    {
        public IntPtr Buffer, Command; // Buffer: main thread (made, grown, freed when idle); Command: handed over
        public ulong Capacity;

        public override unsafe bool Complete()
        {
            var pool = objc_autoreleasePoolPush();
            try
            {
                var command = Command;
                Command = IntPtr.Zero;
                V(command, Sel.WaitUntilCompleted);
                var status = L(command, Sel.Status);
                V(command, Sel.Release);
                if (status != StatusCompleted)
                    return false;
                // Not into the caller's memory once the surface was disposed (DisposeReads waits only so long)
                return WriteDestination((IntPtr)P(Buffer, Sel.Contents), static (slot, contents) =>
                    PixelCopy.CopyRows((byte*)contents, (nint)slot.Width * 4, (byte*)slot.Destination, slot.RowBytes, slot.Width, slot.Height,
                        swapRedBlue: slot.ColorType != SKColorType.Bgra8888));
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }
    }

    /// <summary>Waits briefly for reads in flight and frees the slots' buffers.</summary>
    void DisposeReads()
    {
        var deadline = Environment.TickCount64 + 500;
        foreach (var read in _reads)
            while (read.State == WorkerReadSlot.Queued && Environment.TickCount64 < deadline)
                Thread.Sleep(1);
        foreach (var read in _reads)
        {
            read.Abandon(); // a read still in flight no longer writes into the caller's memory
            if (read.State == WorkerReadSlot.Queued)
                continue; // still in use: leaked rather than freed under the GPU
            if (read.Buffer != IntPtr.Zero)
                V(read.Buffer, Sel.Release);
            (read.Buffer, read.Capacity) = (IntPtr.Zero, 0);
        }
    }

    /// <summary>The ring of the old size: its images may still be drawn for a frame, so it goes two frames later.</summary>
    protected override void Retire()
    {
        if (_textures[0] == IntPtr.Zero && _surfaces[0] == null)
            return;
        var textures = (IntPtr[])_textures.Clone();
        var skia = new IDisposable?[RingSize * 3];
        for (int i = 0; i < RingSize; i++)
            (skia[i * 3], skia[i * 3 + 1], skia[i * 3 + 2]) = (_images[i], _surfaces[i], _backendTextures[i]);
        Array.Clear(_images);
        Array.Clear(_surfaces);
        Array.Clear(_backendTextures);
        Array.Clear(_textures);
        var gr = Gpu.GRContext;
        FreeLater(_ =>
        {
            // Skia's work on the old textures (submitted two frames ago) must be done before they go
            gr.Flush();
            gr.Submit(synchronous: true);
            foreach (var d in skia)
                d?.Dispose();
            foreach (var t in textures)
                if (t != IntPtr.Zero)
                    V(t, Sel.Release);
        });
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
        DisposeReads();
        _readback.Dispose();
        _gpu.Dispose();
    }

    /// <summary>
    /// CPU copies of frames. Raster images must not change once made (Skia caches GPU uploads by image id), so each
    /// readback makes a new SKImage over pixel memory of a ring of four: the last two images handed out stay valid and
    /// their memory is never written to (a patch may hold an image for a frame), also across a size change.
    /// </summary>
    sealed class Readback(Action<Action<bool>> freeLater) : IDisposable
    {
        const int Slots = 4;
        readonly IntPtr[] _buffers = new IntPtr[Slots];        // async: shared MTLBuffers
        readonly IntPtr[] _commands = new IntPtr[Slots];       // async: the copy's command buffer, retained, until done
        readonly long[] _order = new long[Slots];              // frame number of the copy in a slot
        readonly SKBitmap?[] _bitmaps = new SKBitmap?[Slots];  // sync: pixel memory
        Int2 _size;
        int _latestSlot = -1, _previousSlot = -1, _next;
        long _frame;
        SKImage? _previous;

        public SKImage? Latest { get; private set; }

        public SKImage? ReadSync(SKSurface surface, Int2 size)
        {
            Ensure(size, sync: true);
            var slot = NextSlot();
            var bitmap = _bitmaps[slot]!;
            if (!surface.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0))
                return Latest;
            _order[slot] = ++_frame; // newer than any async copy still in flight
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

            // A free slot for this frame's copy (not one handed out, not one the GPU still writes): none, skip this frame
            var slot = -1;
            for (int k = 0; k < Slots; k++)
            {
                var i = (_next + k) % Slots;
                if (i != _latestSlot && i != _previousSlot && _commands[i] == IntPtr.Zero)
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

        // A slot for a sync copy: not one of the two images handed out (an async copy in flight there is dropped)
        int NextSlot()
        {
            var slot = _next;
            while (slot == _latestSlot || slot == _previousSlot)
                slot = (slot + 1) % Slots;
            if (_commands[slot] != IntPtr.Zero)
            {
                V(_commands[slot], Sel.Release);
                _commands[slot] = IntPtr.Zero;
            }
            _next = (slot + 1) % Slots;
            return slot;
        }

        SKImage? Publish(int slot, IntPtr pixels)
        {
            var info = new SKImageInfo(_size.X, _size.Y, SKColorType.Bgra8888, SKAlphaType.Premul);
            _previous?.Dispose();
            (_previous, _previousSlot) = (Latest, _latestSlot);
            Latest = SKImage.FromPixels(info, pixels, info.RowBytes);
            _latestSlot = slot;
            return Latest;
        }

        void Ensure(Int2 size, bool sync)
        {
            if (size != _size)
            {
                // The images handed out and their memory (bitmaps, Metal buffers) stay valid two more frames
                if (Latest != null || _previous != null)
                {
                    var (latest, previous, bitmaps, buffers, commands) = (Latest, _previous, (SKBitmap?[])_bitmaps.Clone(),
                        (IntPtr[])_buffers.Clone(), (IntPtr[])_commands.Clone());
                    (Latest, _previous) = (null, null);
                    Array.Clear(_bitmaps);
                    Array.Clear(_buffers);
                    Array.Clear(_commands);
                    freeLater(_ =>
                    {
                        latest?.Dispose();
                        previous?.Dispose();
                        Free(bitmaps, buffers, commands);
                    });
                }
                Clear();
                _size = size;
            }
            if (sync && _bitmaps[0] == null)
                for (int i = 0; i < Slots; i++)
                    _bitmaps[i] = new SKBitmap(new SKImageInfo(size.X, size.Y, SKColorType.Bgra8888, SKAlphaType.Premul));
        }

        static void Free(SKBitmap?[] bitmaps, IntPtr[] buffers, IntPtr[] commands)
        {
            for (int i = 0; i < Slots; i++)
            {
                if (commands[i] != IntPtr.Zero)
                {
                    V(commands[i], Sel.WaitUntilCompleted); // the GPU may still write into the buffer
                    V(commands[i], Sel.Release);
                }
                if (buffers[i] != IntPtr.Zero)
                    V(buffers[i], Sel.Release);
                bitmaps[i]?.Dispose();
                (commands[i], buffers[i], bitmaps[i]) = (IntPtr.Zero, IntPtr.Zero, null);
            }
        }

        public void Clear()
        {
            Latest?.Dispose();
            _previous?.Dispose();
            (Latest, _previous) = (null, null);
            (_latestSlot, _previousSlot) = (-1, -1);
            Free(_bitmaps, _buffers, _commands);
            _size = default;
        }

        public void Dispose() => Clear();
    }
}
