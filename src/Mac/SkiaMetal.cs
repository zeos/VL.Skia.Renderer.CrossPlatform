using System.Reflection;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace VL.Skia.Renderer.CrossPlatform.Mac;

/// <summary>
/// Skia's Metal backend from the net6.0 SkiaSharp 2.88.8 that vvvv loads. Its native library has Metal
/// (gr_direct_context_make_metal, gr_backendrendertarget_new_metal), but only the macOS/iOS builds of the managed
/// assembly expose it. So: the native functions directly, and the handles wrapped into SkiaSharp's own GRContext and
/// GRBackendRenderTarget through their internal constructors (looked up once). The same code runs on SkiaSharp 4 as
/// well, which a host such as betty may load in 2.88's place: there the render target's native maker takes no sample
/// count and GRContext.GetObject takes a third flag.
/// </summary>
internal static class SkiaMetal
{
    [DllImport("libSkiaSharp")] static extern IntPtr gr_direct_context_make_metal(IntPtr device, IntPtr queue);

    // gr_mtl_textureinfo_t is { const void* fTexture; }: a pointer to the MTLTexture pointer
    [DllImport("libSkiaSharp")] static extern IntPtr gr_backendrendertarget_new_metal(int width, int height, int samples, ref IntPtr textureInfo);

    // SkiaSharp 3 and later: the sample count is gone, a Metal render target has one sample
    [DllImport("libSkiaSharp", EntryPoint = "gr_backendrendertarget_new_metal")] static extern IntPtr gr_backendrendertarget_new_metal_3(int width, int height, ref IntPtr textureInfo);

    static readonly bool s_skia3 = typeof(GRContext).Assembly.GetName().Version?.Major >= 3;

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
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        if (typeof(GRContext).GetMethod("GetObject", flags, [typeof(IntPtr), typeof(bool)]) is { } m)
            return m.CreateDelegate<Func<IntPtr, bool, GRContext>>();
        // SkiaSharp 3 and later: GetObject(handle, owns, unrefExisting)
        var m3 = typeof(GRContext).GetMethod("GetObject", flags, [typeof(IntPtr), typeof(bool), typeof(bool)])
            ?? throw new MissingMethodException("GRContext.GetObject(IntPtr, bool)");
        var get = m3.CreateDelegate<Func<IntPtr, bool, bool, GRContext>>();
        return (h, owns) => get(h, owns, true);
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
        var handle = s_skia3 ? gr_backendrendertarget_new_metal_3(width, height, ref info) : gr_backendrendertarget_new_metal(width, height, 1, ref info);
        if (handle == IntPtr.Zero)
            throw new InvalidOperationException("gr_backendrendertarget_new_metal returned null");
        return s_wrapRenderTarget(handle, true);
    }
}
