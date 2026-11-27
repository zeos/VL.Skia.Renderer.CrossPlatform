using System.Runtime.InteropServices;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Skia.CrossPlatform.Offscreen;
using VL.Skia.Egl;
using static VL.Skia.CrossPlatform.Windows.Gles;

namespace VL.Skia.CrossPlatform.Windows;

/// <summary>
/// The GPU target on Windows: a ring of GL textures on VL.Skia's own render context (ANGLE on Direct3D 11, the
/// GRContext the app's VL.Skia renderers, Renderer (OffScreen) and the Windows Renderer (Cross-Platform) share), each
/// wrapped once into a surface (to draw into) and an image (to draw elsewhere). The image shares the texture: drawing
/// it in any renderer of the app copies nothing, and VL.Skia's nodes take it as one of their own. A frame allocates
/// nothing (VL.Skia's Renderer (OffScreen) makes a snapshot image per frame).
/// <para>
/// Readback to the CPU only on request: <see cref="ReadSync"/> waits for the GPU; <see cref="ReadAsync"/> reads the
/// texture into a pixel buffer behind the frame's work and hands out the newest copy the GPU has finished, one or two
/// frames late, without waiting.
/// </para>
/// <para>Every call that touches the GPU runs between <see cref="MakeCurrent"/> and the end of its scope.</para>
/// </summary>
internal sealed unsafe class AngleTarget : OffscreenTarget
{
    readonly Func<RenderContext> _getContext;
    readonly IDisposable? _lostSubscription;
    readonly uint[] _textures = new uint[RingSize];
    readonly uint[] _framebuffers = new uint[RingSize];    // the textures as read framebuffers (async readback)
    readonly GRBackendTexture?[] _backendTextures = new GRBackendTexture?[RingSize];
    readonly SKSurface?[] _surfaces = new SKSurface?[RingSize];
    readonly SKImage?[] _images = new SKImage?[RingSize];
    readonly Readback _readback = new();
    RenderContext? _context;

    /// <param name="getContext">The render context to draw with, asked for each frame (a new one after a device loss).</param>
    /// <param name="deviceLost">Fires before the render context goes (VL.Skia's RenderContextProvider.OnDeviceLost).</param>
    public AngleTarget(Func<RenderContext> getContext, IObservable<System.Reactive.Unit>? deviceLost)
    {
        Gles.Init();
        _getContext = getContext;
        using (MakeCurrent())
        {
            var renderer = glGetString(RENDERER);
            Description = renderer != null ? Marshal.PtrToStringAnsi((IntPtr)renderer)! : "ANGLE";
        }
        _lostSubscription = deviceLost?.Subscribe(_ => Lost());
    }

    /// <summary>On VL.Skia's render context of the app (on this thread), as VL.Skia's own renderers.</summary>
    public static AngleTarget ForApp(AppHost app)
    {
        var provider = app.GetRenderContextProvider();
        return new AngleTarget(provider.GetRenderContext, provider.OnDeviceLost);
    }

    public override GRContext? Context => _context?.SkiaContext;

    /// <summary>"ANGLE (NVIDIA, NVIDIA GeForce ... Direct3D11 ...)": the GL renderer string.</summary>
    public override string Description { get; }

    public override SKSurface? Surface(int index) => _surfaces[index];
    protected override SKImage? ImageOf(int index) => _images[index];

    /// <summary>
    /// Makes the render context current for drawing (with its own Direct3D 11 device context state, as VL.Skia's
    /// Renderer (OffScreen) does) until the scope ends; the context that was current before comes back then.
    /// </summary>
    public EglContext.Scope MakeCurrent()
    {
        var context = _getContext();
        if (!ReferenceEquals(context, _context))
        {
            if (_context != null)
                Lost(); // a new context without OnDeviceLost: the old ring is gone with the old context
            _context = context;
        }
        return context.MakeCurrent(forRendering: true);
    }

    protected override bool Create(Int2 size)
    {
        var gr = _context!.SkiaContext;
        for (int i = 0; i < RingSize; i++)
        {
            uint texture, framebuffer;
            glGenTextures(1, &texture);
            _textures[i] = texture;
            glBindTexture(TEXTURE_2D, texture);
            glTexStorage2D(TEXTURE_2D, 1, BGRA8_EXT, size.X, size.Y);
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
            var backend = _backendTextures[i] = new GRBackendTexture(size.X, size.Y, false, new GRGlTextureInfo(TEXTURE_2D, _textures[i], BGRA8_EXT));
            _surfaces[i] = SKSurface.Create(gr, backend, GRSurfaceOrigin.TopLeft, 1, SKColorType.Bgra8888);
            _images[i] = SKImage.FromTexture(gr, backend, GRSurfaceOrigin.TopLeft, SKColorType.Bgra8888, SKAlphaType.Premul);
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
        _context!.SkiaContext.Submit();
        return Image;
    }

    public override SKImage? ReadSync()
    {
        var surface = Surface(Current);
        return surface == null ? _readback.Latest : _readback.ReadSync(surface, Size);
    }

    public override SKImage? ReadAsync()
    {
        if (Current < 0 || _context == null)
            return _readback.Latest;
        return _readback.ReadAsync(_context.SkiaContext, _framebuffers[Current], Size);
    }

    protected override void Release()
    {
        if (_textures[0] == 0 && _surfaces[0] == null)
            return;
        var gr = _context!.SkiaContext;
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

    /// <summary>
    /// The ring's context goes. Still alive (a new context without a device loss): the ring is released on it.
    /// Lost: the GL names die with the context, only Skia's wrappers are released (as VL.Skia's Renderer (OffScreen) does).
    /// </summary>
    void Lost()
    {
        var old = _context;
        if (old != null && !old.IsDisposed && !old.IsLost)
        {
            try
            {
                using (old.MakeCurrent(forRendering: false))
                    Release();
                Invalidate();
                return;
            }
            catch (Exception)
            {
                // lost meanwhile: forget the GL names below
            }
        }
        _readback.Clear(deleteGl: false);
        DisposeSkia();
        Array.Clear(_textures);
        Array.Clear(_framebuffers);
        Invalidate();
    }

    public override void Dispose()
    {
        _lostSubscription?.Dispose();
        if (_context != null && !_context.IsDisposed && !_context.IsLost)
        {
            try
            {
                using (_context.MakeCurrent(forRendering: false))
                    base.Dispose();
            }
            catch (Exception)
            {
                Lost(); // the context went meanwhile
            }
        }
        else
            Lost();
        _readback.Dispose();
    }

    /// <summary>
    /// CPU copies of frames. Raster images must not change once made (Skia caches GPU uploads by image id), so each
    /// readback makes a new SKImage over pixel memory of a ring of three: the image handed out last is never written to.
    /// Async: glReadPixels into a pixel pack buffer per slot with a fence behind it; a finished buffer is mapped and copied
    /// into the slot's pixel memory.
    /// </summary>
    sealed class Readback : IDisposable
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

        public SKImage? ReadAsync(GRContext gr, uint framebuffer, Int2 size)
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
                glReadPixels(0, 0, size.X, size.Y, BGRA_EXT, UNSIGNED_BYTE, null); // into the buffer: no waiting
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
                    _bitmaps[i] = new SKBitmap(new SKImageInfo(size.X, size.Y, SKColorType.Bgra8888, SKAlphaType.Premul));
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
