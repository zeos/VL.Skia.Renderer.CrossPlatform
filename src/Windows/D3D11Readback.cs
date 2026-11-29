using System.Runtime.Versioning;
using SkiaSharp;
using VL.Skia.Renderer.CrossPlatform.Offscreen;
using VL.Skia.Egl;
using static VL.Skia.Renderer.CrossPlatform.Gl.Gles;

namespace VL.Skia.Renderer.CrossPlatform.Windows;

/// <summary>
/// Readback on Windows off the main thread (as VL.WebRenderer's GpuReadback): the frame is copied on the GPU (a GL
/// blit in ANGLE) into a transfer texture, a D3D11 texture made shared with a keyed mutex on the device VL.Skia draws
/// with and seen by GL through an EGLImage. The readback thread opens it on a D3D11 device of its own (on the same
/// adapter), copies it into a staging texture, maps that and copies the rows into the caller's memory. VL.Skia's device
/// is never used off the main thread; the main thread only blits and flushes.
/// <para>
/// Keyed mutex: key 0 belongs to the main thread (blit), key 1 to the readback thread (copy); each side releases to
/// the other. The ring's textures (Result) have no mutex: renderers draw them freely. A few transfer textures, reused:
/// a read allocates nothing (a transfer texture is made again only for a new size, colour type or render context).
/// </para>
/// </summary>
[SupportedOSPlatform("windows6.1")]
internal sealed unsafe class D3D11Readback
{
    readonly Slot[] _slots = [new(), new(), new()];

    // The readback thread's device and its immediate context: made once (on the main thread, on the adapter of
    // VL.Skia's device), used only by the readback thread after
    static readonly object s_deviceLock = new();
    static IntPtr s_device, s_context;

    public int MaxReads => _slots.Length;

    public bool Owns(long token)
    {
        if (token == 0)
            return false;
        foreach (var slot in _slots)
            if (slot.Token == token)
                return true;
        return false;
    }

    /// <summary>
    /// Starts reading the frame in <paramref name="framebuffer"/> (a GL framebuffer of <paramref name="context"/>, which
    /// is current). False: all transfer textures busy, or the slot's texture is still held by the readback thread.
    /// Throws when a transfer texture cannot be made (the caller falls back to the GL readback).
    /// </summary>
    public bool BeginRead(RenderContext context, uint framebuffer, int width, int height, IntPtr destination, int rowBytes,
        SKColorType colorType, out long token)
    {
        token = 0;
        var slot = WorkerReadSlot.FindIdle(_slots);
        if (slot == null)
            return false;
        var format = colorType == SKColorType.Rgba8888 ? D3D11.FORMAT_R8G8B8A8_UNORM : D3D11.FORMAT_B8G8R8A8_UNORM;
        if (!ReferenceEquals(slot.Context, context) || slot.TextureWidth != width || slot.TextureHeight != height || slot.Format != format)
        {
            ReleaseMainSide(slot, glAlive: ReferenceEquals(slot.Context, context));
            CreateMainSide(slot, context, width, height, format);
        }
        if (!D3D11.AcquireSync(slot.Mutex, 0, 0))
        {
            // The readback thread never gave it back (a failed copy): a new transfer texture next time
            ReleaseMainSide(slot, glAlive: true);
            return false;
        }
        glBindFramebuffer(READ_FRAMEBUFFER, framebuffer);
        glBindFramebuffer(DRAW_FRAMEBUFFER, slot.Framebuffer);
        glBlitFramebuffer(0, 0, width, height, 0, 0, width, height, COLOR_BUFFER_BIT, NEAREST);
        glBindFramebuffer(FRAMEBUFFER, 0);
        glFlush(); // ANGLE hands the blit to Direct3D 11 before the texture goes to the other device
        D3D11.ReleaseSync(slot.Mutex, 1);
        context.SkiaContext.ResetContext(); // framebuffer bindings changed behind Skia's back
        (slot.Destination, slot.RowBytes, slot.ColorType, slot.Width, slot.Height) = (destination, rowBytes, colorType, width, height);
        slot.Cancelled = false;
        slot.Token = token = ReadTokens.Next();
        slot.SetState(WorkerReadSlot.Queued);
        ReadWorker.Enqueue(slot);
        return true;
    }

    public OffscreenReadStatus Poll(long token) => WorkerReadSlot.Poll(_slots, token);

    /// <summary>The render context went: reads in flight report Failed.</summary>
    public void Cancel()
    {
        foreach (var slot in _slots)
            if (slot.Token != 0)
                slot.Cancelled = true;
    }

    /// <summary>Frees the main thread's side of the slots not in flight (<paramref name="glAlive"/>: their context is
    /// current and alive, so GL names are deleted; otherwise they died with it).</summary>
    public void ReleaseIdle(bool glAlive)
    {
        foreach (var slot in _slots)
            if (slot.State != WorkerReadSlot.Queued)
                ReleaseMainSide(slot, glAlive);
    }

    /// <summary>Waits briefly for reads in flight, frees the main side and hands the rest to the readback thread.</summary>
    public void Dispose(bool glAlive)
    {
        var deadline = Environment.TickCount64 + 500;
        foreach (var slot in _slots)
            while (slot.State == WorkerReadSlot.Queued && Environment.TickCount64 < deadline)
                Thread.Sleep(1);
        foreach (var slot in _slots)
        {
            slot.Abandon(); // a read still in flight no longer writes into the caller's memory
            ReleaseMainSide(slot, glAlive);
            slot.Retired = true;
            ReadWorker.Enqueue(slot); // frees the readback thread's side there
        }
    }

    static void CreateMainSide(Slot slot, RenderContext context, int width, int height, uint format)
    {
        if (!context.EglContext.Display.TryGetD3D11Device(out var device) || device == IntPtr.Zero)
            throw new InvalidOperationException("VL.Skia's render context has no Direct3D 11 device");
        EnsureWorkerDevice(device);
        slot.Context = context;
        (slot.TextureWidth, slot.TextureHeight, slot.Format) = (width, height, format);
        var desc = new D3D11.Texture2DDesc
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleCount = 1,
            Usage = D3D11.USAGE_DEFAULT,
            BindFlags = D3D11.BIND_RENDER_TARGET | D3D11.BIND_SHADER_RESOURCE,
            MiscFlags = D3D11.MISC_SHARED_KEYEDMUTEX,
        };
        slot.Texture = D3D11.CreateTexture2D(device, desc);
        slot.Mutex = D3D11.KeyedMutex(slot.Texture);
        slot.SharedHandle = D3D11.GetSharedHandle(slot.Texture);
        slot.Image = context.EglContext.CreateImageFromD3D11Texture(slot.Texture);
        while (glGetError() != NO_ERROR) { }
        uint texture, framebuffer;
        glGenTextures(1, &texture);
        slot.GlTexture = texture;
        glBindTexture(TEXTURE_2D, texture);
        glEGLImageTargetTexture2DOES(TEXTURE_2D, slot.Image.DangerousGetHandle());
        glBindTexture(TEXTURE_2D, 0);
        glGenFramebuffers(1, &framebuffer);
        slot.Framebuffer = framebuffer;
        glBindFramebuffer(FRAMEBUFFER, framebuffer);
        glFramebufferTexture2D(FRAMEBUFFER, COLOR_ATTACHMENT0, TEXTURE_2D, texture, 0);
        var complete = glCheckFramebufferStatus(FRAMEBUFFER) == FRAMEBUFFER_COMPLETE;
        glBindFramebuffer(FRAMEBUFFER, 0);
        var error = glGetError();
        context.SkiaContext.ResetContext();
        slot.Generation++; // the readback thread opens the new texture
        if (error != NO_ERROR || !complete)
        {
            ReleaseMainSide(slot, glAlive: true);
            throw new InvalidOperationException($"No GL framebuffer on the shared D3D11 texture (GL error 0x{error:X}, complete: {complete})");
        }
    }

    static void ReleaseMainSide(Slot slot, bool glAlive)
    {
        if (glAlive)
        {
            if (slot.Framebuffer != 0)
            {
                var f = slot.Framebuffer;
                glDeleteFramebuffers(1, &f);
            }
            if (slot.GlTexture != 0)
            {
                var t = slot.GlTexture;
                glDeleteTextures(1, &t);
            }
        }
        (slot.Framebuffer, slot.GlTexture) = (0, 0);
        slot.Image?.Dispose();
        slot.Image = null;
        D3D11.Release(ref slot.Mutex);
        D3D11.Release(ref slot.Texture);
        slot.SharedHandle = IntPtr.Zero;
        slot.Context = null;
        (slot.TextureWidth, slot.TextureHeight, slot.Format) = (0, 0, 0);
    }

    static void EnsureWorkerDevice(IntPtr mainDevice)
    {
        lock (s_deviceLock)
        {
            if (s_device != IntPtr.Zero)
                return;
            (s_device, s_context) = D3D11.CreateDeviceOnAdapterOf(mainDevice);
        }
    }

    sealed class Slot : WorkerReadSlot
    {
        // Main thread
        public RenderContext? Context;
        public IntPtr Texture, Mutex, SharedHandle;
        public EglImage? Image;
        public uint GlTexture, Framebuffer, Format;
        public int TextureWidth, TextureHeight;
        public int Generation; // read by the readback thread after the slot was queued

        // Readback thread
        int _workerGeneration;
        IntPtr _workerTexture, _workerMutex, _staging;

        public override bool Complete()
        {
            if (s_device == IntPtr.Zero)
                return false;
            if (_workerGeneration != Generation)
            {
                FreeWorkerSide();
                _workerTexture = D3D11.OpenSharedTexture(s_device, SharedHandle);
                _workerMutex = D3D11.KeyedMutex(_workerTexture);
                var desc = D3D11.GetDesc(_workerTexture);
                desc.Usage = D3D11.USAGE_STAGING;
                desc.BindFlags = 0;
                desc.CPUAccessFlags = D3D11.CPU_ACCESS_READ;
                desc.MiscFlags = 0;
                _staging = D3D11.CreateTexture2D(s_device, desc);
                _workerGeneration = Generation;
            }
            if (!D3D11.AcquireSync(_workerMutex, 1, 2000))
                return false;
            D3D11.CopyResource(s_context, _staging, _workerTexture);
            D3D11.ReleaseSync(_workerMutex, 0); // the main thread may blit into it again
            if (!D3D11.Map(s_context, _staging, out var mapped))
                return false;
            try
            {
                // Not into the caller's memory once the surface was disposed (Dispose waits only so long)
                return WriteDestination(((IntPtr)mapped.Data, (nint)mapped.RowPitch), static (slot, m) =>
                    PixelCopy.CopyRows((byte*)m.Item1, m.Item2, (byte*)slot.Destination, slot.RowBytes, slot.Width, slot.Height, swapRedBlue: false));
            }
            finally
            {
                D3D11.Unmap(s_context, _staging);
            }
        }

        public override void FreeWorkerSide()
        {
            D3D11.Release(ref _staging);
            D3D11.Release(ref _workerMutex);
            D3D11.Release(ref _workerTexture);
            _workerGeneration = 0;
        }
    }
}
