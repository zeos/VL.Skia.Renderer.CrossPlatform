using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Skia.CrossPlatform.Windows;
using static VL.Skia.CrossPlatform.Windows.Gles;

namespace VL.Skia.CrossPlatform.Offscreen;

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

    /// <param name="internalFormat">GL format of the textures (BGRA8_EXT on ANGLE, RGBA8 elsewhere).</param>
    /// <param name="readFormat">GL format of the async readback (BGRA_EXT on ANGLE, RGBA elsewhere).</param>
    /// <param name="colorType">Skia's color type for both.</param>
    protected GlTarget(uint internalFormat, uint readFormat, SKColorType colorType)
    {
        Gles.Init();
        (_internalFormat, _readFormat, _colorType) = (internalFormat, readFormat, colorType);
        _readback = new Readback(colorType);
    }

    public override SKSurface? Surface(int index) => _surfaces[index];
    protected override SKImage? ImageOf(int index) => _images[index];

    protected override bool Create(Int2 size)
    {
        var gr = Context!;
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
            _surfaces[i] = SKSurface.Create(gr, backend, GRSurfaceOrigin.TopLeft, 1, _colorType);
            _images[i] = SKImage.FromTexture(gr, backend, GRSurfaceOrigin.TopLeft, _colorType, SKAlphaType.Premul);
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

    protected override void Release()
    {
        if (_textures[0] == 0 && _surfaces[0] == null)
            return;
        var gr = Context!;
        // Skia's work on the old textures goes to GL before they go (GL itself keeps a texture until its work is done)
        gr.Flush();
        gr.Submit();
        _readback.Clear(deleteGl: true);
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
    /// readback makes a new SKImage over pixel memory of a ring of three: the image handed out last is never written to.
    /// Async: glReadPixels into a pixel pack buffer per slot with a fence behind it; a finished buffer is mapped and copied
    /// into the slot's pixel memory.
    /// </summary>
    sealed class Readback(SKColorType colorType) : IDisposable
    {
        const int Slots = 3;
        readonly uint[] _buffers = new uint[Slots];            // async: pixel pack buffers
        readonly IntPtr[] _fences = new IntPtr[Slots];         // async: the copy's fence, until it signalled
        readonly long[] _order = new long[Slots];              // async: frame number of the copy in a slot
        readonly SKBitmap?[] _bitmaps = new SKBitmap?[Slots];  // pixel memory
        Int2 _size;
        int _latestSlot = -1, _next;
        long _frame;

        public SKImage? Latest { get; private set; }

        public SKImage? ReadSync(SKSurface surface, Int2 size)
        {
            Ensure(size);
            var slot = NextSlot();
            var bitmap = _bitmaps[slot]!;
            if (!surface.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0))
                return Latest;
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
                if (i != _latestSlot && _fences[i] == IntPtr.Zero)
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

        int NextSlot()
        {
            var slot = _next == _latestSlot ? (_next + 1) % Slots : _next;
            _next = (slot + 1) % Slots;
            return slot;
        }

        SKImage? Publish(int slot)
        {
            var bitmap = _bitmaps[slot]!;
            Latest?.Dispose();
            Latest = SKImage.FromPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes);
            _latestSlot = slot;
            return Latest;
        }

        void Ensure(Int2 size)
        {
            if (size != _size)
            {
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
            Latest = null;
            _latestSlot = -1;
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
