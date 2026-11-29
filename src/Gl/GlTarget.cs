using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Skia.Renderer.CrossPlatform.Offscreen;
using static VL.Skia.Renderer.CrossPlatform.Gl.Gles;

namespace VL.Skia.Renderer.CrossPlatform.Gl;

/// <summary>
/// The GPU target on a GL context (Windows: ANGLE, VL.Skia's render context; Linux: the app's EGL/GLES context): a ring
/// of GL textures, each wrapped once into a surface (to draw into) and an image (to draw elsewhere). The image shares
/// the texture: drawing it in a renderer of the same context copies nothing. A frame allocates nothing.
/// <para>
/// Readback to the CPU only on request: <see cref="ReadSync"/> waits for the GPU; <see cref="ReadAsync"/> reads the
/// texture into a pixel buffer behind the frame's work and hands out the newest copy the GPU has finished, one or two
/// frames late, without waiting.
/// </para>
/// <para>The context must be current for every call that touches the GPU (the subclass says how); main thread only.</para>
/// </summary>
internal abstract unsafe class GlTarget : OffscreenTarget
{
    readonly uint _internalFormat, _readFormat;
    readonly SKColorType _colorType;
    readonly uint[] _textures = new uint[RingSize];
    readonly uint[] _framebuffers = new uint[RingSize];    // the textures as read framebuffers (async readback)
    readonly GRBackendTexture?[] _backendTextures = new GRBackendTexture?[RingSize];
    readonly SKSurface?[] _surfaces = new SKSurface?[RingSize];
    readonly SKImage?[] _images = new SKImage?[RingSize];
    readonly Readback _readback;
    readonly GlRead[] _reads = [new(), new(), new()];
    int _maxSize; // GL_MAX_TEXTURE_SIZE of the context, asked on the first Create

    /// <param name="internalFormat">GL format of the textures (BGRA8_EXT on ANGLE, RGBA8 elsewhere).</param>
    /// <param name="readFormat">GL format of the async readback (BGRA_EXT on ANGLE, RGBA elsewhere).</param>
    /// <param name="colorType">Skia's color type for both.</param>
    protected GlTarget(uint internalFormat, uint readFormat, SKColorType colorType)
    {
        Gles.Init();
        (_internalFormat, _readFormat, _colorType) = (internalFormat, readFormat, colorType);
        _readback = new Readback(colorType, FreeLater);
    }

    public override SKSurface? Surface(int index) => _surfaces[index];
    protected override SKImage? ImageOf(int index) => _images[index];

    protected override bool Create(Int2 size)
    {
        var gr = Context!;
        while (glGetError() != NO_ERROR) { } // errors left by others must not fail this
        if (_maxSize == 0)
        {
            int max;
            glGetIntegerv(MAX_TEXTURE_SIZE, &max);
            _maxSize = max > 0 ? max : 16384;
        }
        // GL would only set an error (and ANGLE log it): no texture, no GL call (Begin tries a size once)
        if (size.X <= 0 || size.Y <= 0 || size.X > _maxSize || size.Y > _maxSize)
            return false;
        for (int i = 0; i < RingSize; i++)
        {
            uint texture, framebuffer;
            glGenTextures(1, &texture);
            _textures[i] = texture;
            glBindTexture(TEXTURE_2D, texture);
            glTexStorage2D(TEXTURE_2D, 1, _internalFormat, size.X, size.Y);
            glBindTexture(TEXTURE_2D, 0);
            glGenFramebuffers(1, &framebuffer);
            _framebuffers[i] = framebuffer;
            glBindFramebuffer(FRAMEBUFFER, framebuffer);
            glFramebufferTexture2D(FRAMEBUFFER, COLOR_ATTACHMENT0, TEXTURE_2D, texture, 0);
            var complete = glCheckFramebufferStatus(FRAMEBUFFER) == FRAMEBUFFER_COMPLETE;
            glBindFramebuffer(FRAMEBUFFER, 0);
            if (glGetError() != NO_ERROR || !complete)
            {
                gr.ResetContext();
                return false;
            }
        }
        gr.ResetContext(); // Skia's idea of the bound texture and framebuffer is stale now
        for (int i = 0; i < RingSize; i++)
        {
            var backend = _backendTextures[i] = new GRBackendTexture(size.X, size.Y, false, new GRGlTextureInfo(TEXTURE_2D, _textures[i], _internalFormat));
            _surfaces[i] = SKSurface.Create(gr, backend, GRSurfaceOrigin.TopLeft, 1, _colorType, ColorSpace);
            _images[i] = SKImage.FromTexture(gr, backend, GRSurfaceOrigin.TopLeft, _colorType, SKAlphaType.Premul, ColorSpace);
            if (_surfaces[i] == null || _images[i] == null)
                return false;
        }
        return true;
    }

    public override SKImage? End()
    {
        var surface = Surface(Current);
        if (surface == null)
            return null;
        surface.Flush();
        Context!.Submit();
        return Image;
    }

    public override SKImage? ReadSync()
    {
        var surface = Surface(Current);
        return surface == null ? _readback.Latest : _readback.ReadSync(surface, Size);
    }

    public override SKImage? ReadAsync()
    {
        if (Current < 0 || Context is not { } gr)
            return _readback.Latest;
        return _readback.ReadAsync(gr, _framebuffers[Current], Size, _readFormat);
    }

    /// <summary>The framebuffer of the current frame's texture (for a copy from it), 0 before the first.</summary>
    protected uint CurrentFramebuffer => Current >= 0 ? _framebuffers[Current] : 0;

    /// <summary>GL's format of the textures (BGRA on ANGLE, RGBA elsewhere) as Skia's color type.</summary>
    protected SKColorType TextureColorType => _colorType;

    public override int MaxReads => _reads.Length;

    /// <summary>
    /// GL readback into the caller's memory: glReadPixels into a pixel pack buffer of the slot with a fence behind it,
    /// no waiting; <see cref="PollRead"/> maps the buffer once the fence signalled and copies the rows (red and blue
    /// swapped when the caller wants the other order). Context current, main thread. A read allocates nothing (a
    /// slot's buffer grows with the size).
    /// </summary>
    public override bool BeginRead(IntPtr destination, int rowBytes, SKColorType colorType, out long token)
    {
        token = 0;
        if (!CanRead(destination, rowBytes, colorType) || Context is not { } gr)
            return false;
        GlRead? read = null;
        foreach (var r in _reads)
            if (r.Token == 0)
            {
                read = r;
                break;
            }
        if (read == null)
            return false;
        var bytes = (nint)Size.X * Size.Y * 4;
        if (read.Buffer == 0)
        {
            uint buffer;
            glGenBuffers(1, &buffer);
            read.Buffer = buffer;
            read.Capacity = 0;
        }
        glBindBuffer(PIXEL_PACK_BUFFER, read.Buffer);
        if (read.Capacity < bytes)
        {
            glBufferData(PIXEL_PACK_BUFFER, bytes, null, STREAM_READ);
            read.Capacity = bytes;
        }
        glBindFramebuffer(FRAMEBUFFER, _framebuffers[Current]);
        glPixelStorei(PACK_ROW_LENGTH, 0);
        glPixelStorei(PACK_ALIGNMENT, 4);
        glReadPixels(0, 0, Size.X, Size.Y, _readFormat, UNSIGNED_BYTE, null); // into the buffer: no waiting
        read.Fence = glFenceSync(SYNC_GPU_COMMANDS_COMPLETE, 0);
        glBindFramebuffer(FRAMEBUFFER, 0);
        glBindBuffer(PIXEL_PACK_BUFFER, 0);
        glFlush(); // the fence must reach the GPU, or it never signals
        gr.ResetContext();
        (read.Destination, read.RowBytes, read.ColorType, read.Width, read.Height) = (destination, rowBytes, colorType, Size.X, Size.Y);
        read.Token = token = ReadTokens.Next();
        return true;
    }

    public override OffscreenReadStatus PollRead(long token)
    {
        if (token == 0)
            return OffscreenReadStatus.Failed;
        foreach (var read in _reads)
        {
            if (read.Token != token)
                continue;
            if (read.Fence == IntPtr.Zero)
            {
                read.Reset();
                return OffscreenReadStatus.Failed; // cancelled: the context went
            }
            var status = glClientWaitSync(read.Fence, 0, 0);
            if (status != ALREADY_SIGNALED && status != CONDITION_SATISFIED && status != WAIT_FAILED)
                return OffscreenReadStatus.Pending;
            glDeleteSync(read.Fence);
            read.Fence = IntPtr.Zero;
            var ok = false;
            if (status != WAIT_FAILED)
            {
                var bytes = (nint)read.Width * read.Height * 4;
                glBindBuffer(PIXEL_PACK_BUFFER, read.Buffer);
                var mapped = glMapBufferRange(PIXEL_PACK_BUFFER, 0, bytes, MAP_READ_BIT);
                if (mapped != null)
                {
                    PixelCopy.CopyRows((byte*)mapped, read.Width * 4, (byte*)read.Destination, read.RowBytes, read.Width, read.Height,
                        swapRedBlue: read.ColorType != _colorType);
                    glUnmapBuffer(PIXEL_PACK_BUFFER);
                    ok = true;
                }
                glBindBuffer(PIXEL_PACK_BUFFER, 0);
                Context?.ResetContext();
            }
            read.Reset();
            return ok ? OffscreenReadStatus.Done : OffscreenReadStatus.Failed;
        }
        return OffscreenReadStatus.Failed;
    }

    protected override void CancelReads()
    {
        // The GL names died with the context: forget them, the reads report Failed
        foreach (var read in _reads)
            (read.Buffer, read.Fence, read.Capacity) = (0, IntPtr.Zero, 0);
    }

    /// <summary>Frees the readback buffers (context current and alive); reads in flight report Failed.</summary>
    void DeleteReads()
    {
        foreach (var read in _reads)
        {
            if (read.Fence != IntPtr.Zero)
                glDeleteSync(read.Fence);
            if (read.Buffer != 0)
            {
                var buffer = read.Buffer;
                glDeleteBuffers(1, &buffer);
            }
            (read.Buffer, read.Fence, read.Capacity) = (0, IntPtr.Zero, 0);
        }
    }

    sealed class GlRead
    {
        public uint Buffer;
        public nint Capacity;
        public IntPtr Fence;
        public long Token;
        public IntPtr Destination;
        public int RowBytes, Width, Height;
        public SKColorType ColorType;

        public void Reset() => (Token, Destination) = (0, IntPtr.Zero);
    }

    /// <summary>The ring of the old size: its images may still be drawn for a frame, so it goes two frames later.</summary>
    protected override void Retire()
    {
        if (_textures[0] == 0 && _surfaces[0] == null)
            return;
        var gr = Context!;
        gr.Flush();
        gr.Submit();
        var textures = (uint[])_textures.Clone();
        var framebuffers = (uint[])_framebuffers.Clone();
        var skia = new IDisposable?[RingSize * 3];
        for (int i = 0; i < RingSize; i++)
            (skia[i * 3], skia[i * 3 + 1], skia[i * 3 + 2]) = (_images[i], _surfaces[i], _backendTextures[i]);
        Array.Clear(_images);
        Array.Clear(_surfaces);
        Array.Clear(_backendTextures);
        Array.Clear(_textures);
        Array.Clear(_framebuffers);
        FreeLater(alive =>
        {
            foreach (var d in skia)
                d?.Dispose();
            if (!alive)
                return; // the GL names died with the context
            fixed (uint* t = textures)
                glDeleteTextures(RingSize, t);
            fixed (uint* f = framebuffers)
                glDeleteFramebuffers(RingSize, f);
            Context?.ResetContext();
        });
    }

    protected override void Release()
    {
        if (_textures[0] == 0 && _surfaces[0] == null)
            return;
        var gr = Context!;
        // Skia's work on the old textures goes to GL before they go (GL itself keeps a texture until its work is done)
        gr.Flush();
        gr.Submit();
        _readback.Clear(deleteGl: true);
        DeleteReads();
        DisposeSkia();
        fixed (uint* textures = _textures)
            glDeleteTextures(RingSize, textures);
        fixed (uint* framebuffers = _framebuffers)
            glDeleteFramebuffers(RingSize, framebuffers);
        Array.Clear(_textures);
        Array.Clear(_framebuffers);
        gr.ResetContext();
    }

    void DisposeSkia()
    {
        for (int i = 0; i < RingSize; i++)
        {
            _images[i]?.Dispose();
            _surfaces[i]?.Dispose();
            _backendTextures[i]?.Dispose();
            (_images[i], _surfaces[i], _backendTextures[i]) = (null, null, null);
        }
    }

    /// <summary>The context died (device lost): its GL names died with it, only Skia's wrappers are released.</summary>
    protected void Forget()
    {
        FreeDue(all: true, alive: false);
        _readback.Clear(deleteGl: false);
        DisposeSkia();
        Array.Clear(_textures);
        Array.Clear(_framebuffers);
        Invalidate();
    }

    /// <summary>Releases the ring on a context that is current and alive (the subclass makes it current).</summary>
    protected void ReleaseNow()
    {
        Release();
        Invalidate();
    }

    /// <summary>The CPU side of the readback (no GL calls), after the GL side went with Release or Forget.</summary>
    protected void DisposeReadback() => _readback.Dispose();

    /// <summary>
    /// CPU copies of frames. Raster images must not change once made (Skia caches GPU uploads by image id), so each
    /// readback makes a new SKImage over pixel memory of a ring of four: the last two images handed out stay valid and
    /// their memory is never written to (a patch may hold an image for a frame). Async: glReadPixels into a pixel pack
    /// buffer per slot with a fence behind it; a finished buffer is mapped and copied into the slot's pixel memory.
    /// </summary>
    sealed class Readback(SKColorType colorType, Action<Action<bool>> freeLater) : IDisposable
    {
        const int Slots = 4;
        readonly uint[] _buffers = new uint[Slots];            // async: pixel pack buffers
        readonly IntPtr[] _fences = new IntPtr[Slots];         // async: the copy's fence, until it signalled
        readonly long[] _order = new long[Slots];              // async: frame number of the copy in a slot
        readonly SKBitmap?[] _bitmaps = new SKBitmap?[Slots];  // pixel memory
        Int2 _size;
        int _latestSlot = -1, _previousSlot = -1, _next;
        long _frame;
        SKImage? _previous;

        public SKImage? Latest { get; private set; }

        public SKImage? ReadSync(SKSurface surface, Int2 size)
        {
            Ensure(size);
            var slot = NextSlot();
            var bitmap = _bitmaps[slot]!;
            if (!surface.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0))
                return Latest;
            _order[slot] = ++_frame; // newer than any async copy still in flight
            return Publish(slot);
        }

        public SKImage? ReadAsync(GRContext gr, uint framebuffer, Int2 size, uint readFormat)
        {
            Ensure(size);
            var bytes = (nint)size.X * size.Y * 4;
            if (_buffers[0] == 0)
            {
                fixed (uint* buffers = _buffers)
                    glGenBuffers(Slots, buffers);
                for (int i = 0; i < Slots; i++)
                {
                    glBindBuffer(PIXEL_PACK_BUFFER, _buffers[i]);
                    glBufferData(PIXEL_PACK_BUFFER, bytes, null, STREAM_READ);
                }
            }

            // The newest finished copy becomes the image
            var newest = -1;
            for (int i = 0; i < Slots; i++)
            {
                if (_fences[i] == IntPtr.Zero)
                    continue;
                var status = glClientWaitSync(_fences[i], 0, 0);
                if (status != ALREADY_SIGNALED && status != CONDITION_SATISFIED && status != WAIT_FAILED)
                    continue;
                glDeleteSync(_fences[i]);
                _fences[i] = IntPtr.Zero;
                if (status != WAIT_FAILED && (newest < 0 || _order[i] > _order[newest]))
                    newest = i;
            }
            if (newest >= 0 && (_latestSlot < 0 || _order[newest] > _order[_latestSlot] || Latest == null))
            {
                glBindBuffer(PIXEL_PACK_BUFFER, _buffers[newest]);
                var mapped = glMapBufferRange(PIXEL_PACK_BUFFER, 0, bytes, MAP_READ_BIT);
                if (mapped != null)
                {
                    Buffer.MemoryCopy(mapped, (void*)_bitmaps[newest]!.GetPixels(), bytes, bytes);
                    glUnmapBuffer(PIXEL_PACK_BUFFER);
                    Publish(newest);
                }
            }

            // A free slot for this frame's copy (not the one shown, not one the GPU still writes): none, skip this frame
            var slot = -1;
            for (int k = 0; k < Slots; k++)
            {
                var i = (_next + k) % Slots;
                if (i != _latestSlot && i != _previousSlot && _fences[i] == IntPtr.Zero)
                {
                    slot = i;
                    break;
                }
            }
            if (slot >= 0)
            {
                _next = (slot + 1) % Slots;
                glBindFramebuffer(FRAMEBUFFER, framebuffer);
                glBindBuffer(PIXEL_PACK_BUFFER, _buffers[slot]);
                glPixelStorei(PACK_ROW_LENGTH, 0);
                glPixelStorei(PACK_ALIGNMENT, 4);
                glReadPixels(0, 0, size.X, size.Y, readFormat, UNSIGNED_BYTE, null); // into the buffer: no waiting
                _fences[slot] = glFenceSync(SYNC_GPU_COMMANDS_COMPLETE, 0);
                _order[slot] = ++_frame;
                glBindFramebuffer(FRAMEBUFFER, 0);
                glFlush(); // the fence must reach the GPU, or it never signals
            }
            glBindBuffer(PIXEL_PACK_BUFFER, 0);
            gr.ResetContext(); // bindings and pixel store changed behind Skia's back
            return Latest;
        }

        // A slot for a sync copy: not one of the two images handed out (an async copy in flight there is dropped)
        int NextSlot()
        {
            var slot = _next;
            while (slot == _latestSlot || slot == _previousSlot)
                slot = (slot + 1) % Slots;
            if (_fences[slot] != IntPtr.Zero)
            {
                glDeleteSync(_fences[slot]);
                _fences[slot] = IntPtr.Zero;
            }
            _next = (slot + 1) % Slots;
            return slot;
        }

        SKImage? Publish(int slot)
        {
            var bitmap = _bitmaps[slot]!;
            _previous?.Dispose();
            (_previous, _previousSlot) = (Latest, _latestSlot);
            Latest = SKImage.FromPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes);
            _latestSlot = slot;
            return Latest;
        }

        void Ensure(Int2 size)
        {
            if (size != _size)
            {
                // The images handed out (and their pixel memory) stay valid two more frames; GL buffers go now
                if (Latest != null || _previous != null)
                {
                    var (latest, previous, bitmaps) = (Latest, _previous, (SKBitmap?[])_bitmaps.Clone());
                    (Latest, _previous) = (null, null);
                    Array.Clear(_bitmaps);
                    freeLater(_ =>
                    {
                        latest?.Dispose();
                        previous?.Dispose();
                        foreach (var b in bitmaps)
                            b?.Dispose();
                    });
                }
                Clear(deleteGl: true);
                _size = size;
            }
            if (_bitmaps[0] == null)
                for (int i = 0; i < Slots; i++)
                    _bitmaps[i] = new SKBitmap(new SKImageInfo(size.X, size.Y, colorType, SKAlphaType.Premul));
        }

        /// <param name="deleteGl">The context is current and alive: delete the buffers and fences (otherwise they died with it).</param>
        public void Clear(bool deleteGl)
        {
            Latest?.Dispose();
            _previous?.Dispose();
            (Latest, _previous) = (null, null);
            (_latestSlot, _previousSlot) = (-1, -1);
            if (deleteGl)
            {
                for (int i = 0; i < Slots; i++)
                    if (_fences[i] != IntPtr.Zero)
                        glDeleteSync(_fences[i]);
                if (_buffers[0] != 0)
                    fixed (uint* buffers = _buffers)
                        glDeleteBuffers(Slots, buffers);
            }
            for (int i = 0; i < Slots; i++)
            {
                _bitmaps[i]?.Dispose();
                (_fences[i], _buffers[i], _bitmaps[i]) = (IntPtr.Zero, 0, null);
            }
            _size = default;
        }

        public void Dispose() => Clear(deleteGl: false);
    }
}
