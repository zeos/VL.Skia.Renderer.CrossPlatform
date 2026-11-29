using System.Reflection;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace VL.Skia.Renderer.CrossPlatform.Mac;

/// <summary>
/// Skia's Metal backend from the net6.0 SkiaSharp 2.88.8 that vvvv loads. Its native library has Metal
/// (gr_direct_context_make_metal, gr_backendrendertarget_new_metal), but only the macOS/iOS builds of the managed
/// assembly expose it. So: the native functions directly, and the handles wrapped into SkiaSharp's own GRContext and
/// GRBackendRenderTarget through their internal constructors (looked up once).
/// </summary>
internal static class SkiaMetal
{
    [DllImport("libSkiaSharp")] static extern IntPtr gr_direct_context_make_metal(IntPtr device, IntPtr queue);

    // gr_mtl_textureinfo_t is { const void* fTexture; }: a pointer to the MTLTexture pointer
    [DllImport("libSkiaSharp")] static extern IntPtr gr_backendrendertarget_new_metal(int width, int height, int samples, ref IntPtr textureInfo);

    [DllImport("libSkiaSharp")] static extern IntPtr gr_backendtexture_new_metal(int width, int height, [MarshalAs(UnmanagedType.I1)] bool mipmapped, ref IntPtr textureInfo);

    static readonly Func<IntPtr, bool, GRContext> s_wrapContext = CreateContextWrapper();
    static readonly Func<IntPtr, bool, GRBackendTexture> s_wrapTexture = CreateTextureWrapper();

    static Func<IntPtr, bool, GRBackendTexture> CreateTextureWrapper()
    {
        var c = typeof(GRBackendTexture).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, [typeof(IntPtr), typeof(bool)])
            ?? throw new MissingMethodException("GRBackendTexture(IntPtr, bool)");
        return (h, owns) => (GRBackendTexture)c.Invoke([h, owns]);
    }

    /// <summary>A backend texture for a Metal texture (not mipmapped). Allocates: callers cache it.</summary>
    public static GRBackendTexture CreateBackendTexture(int width, int height, IntPtr texture)
    {
        var info = texture;
        var handle = gr_backendtexture_new_metal(width, height, false, ref info);
        if (handle == IntPtr.Zero)
            throw new InvalidOperationException("gr_backendtexture_new_metal returned null");
        return s_wrapTexture(handle, true);
    }
    static readonly Func<IntPtr, bool, GRBackendRenderTarget> s_wrapRenderTarget = CreateRenderTargetWrapper();

    static Func<IntPtr, bool, GRContext> CreateContextWrapper()
    {
        var m = typeof(GRContext).GetMethod("GetObject", BindingFlags.NonPublic | BindingFlags.Static, [typeof(IntPtr), typeof(bool)])
            ?? throw new MissingMethodException("GRContext.GetObject(IntPtr, bool)");
        return m.CreateDelegate<Func<IntPtr, bool, GRContext>>();
    }

    static Func<IntPtr, bool, GRBackendRenderTarget> CreateRenderTargetWrapper()
    {
        var c = typeof(GRBackendRenderTarget).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, [typeof(IntPtr), typeof(bool)])
            ?? throw new MissingMethodException("GRBackendRenderTarget(IntPtr, bool)");
        return (h, owns) => (GRBackendRenderTarget)c.Invoke([h, owns]);
    }

    public static GRContext CreateContext(IntPtr device, IntPtr queue)
    {
        var handle = gr_direct_context_make_metal(device, queue);
        if (handle == IntPtr.Zero)
            throw new InvalidOperationException("gr_direct_context_make_metal returned null");
        return s_wrapContext(handle, true);
    }

    /// <summary>A render target for a Metal texture. Allocates: callers cache it per texture.</summary>
    public static GRBackendRenderTarget CreateRenderTarget(int width, int height, IntPtr texture)
    {
        var info = texture;
        var handle = gr_backendrendertarget_new_metal(width, height, 1, ref info);
        if (handle == IntPtr.Zero)
            throw new InvalidOperationException("gr_backendrendertarget_new_metal returned null");
        return s_wrapRenderTarget(handle, true);
    }
}
