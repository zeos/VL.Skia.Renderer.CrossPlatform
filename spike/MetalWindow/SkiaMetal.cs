using System.Reflection;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace MetalWindow;

/// <summary>
/// Skia's Metal backend from the net6.0 SkiaSharp 2.88.8 that vvvv loads. Its native library has Metal
/// (gr_direct_context_make_metal, gr_backendrendertarget_new_metal), but only the macOS/iOS builds of the managed
/// assembly expose it (GRContext.CreateMetal, GRMtlTextureInfo). So: the native functions directly, and the handles
/// wrapped into SkiaSharp's own GRContext and GRBackendRenderTarget through their internal constructors.
/// </summary>
static class SkiaMetal
{
    [DllImport("libSkiaSharp")] static extern IntPtr gr_direct_context_make_metal(IntPtr device, IntPtr queue);

    // gr_mtl_textureinfo_t is { const void* fTexture; }: a pointer to the MTLTexture pointer
    [DllImport("libSkiaSharp")] static extern IntPtr gr_backendrendertarget_new_metal(int width, int height, int samples, ref IntPtr textureInfo);

    static readonly MethodInfo s_contextGetObject = typeof(GRContext).GetMethod("GetObject", BindingFlags.NonPublic | BindingFlags.Static, [typeof(IntPtr), typeof(bool)])
        ?? throw new MissingMethodException("GRContext.GetObject(IntPtr, bool)");

    static readonly ConstructorInfo s_renderTargetCtor = typeof(GRBackendRenderTarget).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, [typeof(IntPtr), typeof(bool)])
        ?? throw new MissingMethodException("GRBackendRenderTarget(IntPtr, bool)");

    public static GRContext CreateContext(IntPtr device, IntPtr queue)
    {
        var handle = gr_direct_context_make_metal(device, queue);
        if (handle == IntPtr.Zero)
            throw new InvalidOperationException("gr_direct_context_make_metal returned null");
        return (GRContext)s_contextGetObject.Invoke(null, [handle, true])!;
    }

    public static GRBackendRenderTarget CreateRenderTarget(int width, int height, IntPtr texture)
    {
        var info = texture;
        var handle = gr_backendrendertarget_new_metal(width, height, 1, ref info);
        if (handle == IntPtr.Zero)
            throw new InvalidOperationException("gr_backendrendertarget_new_metal returned null");
        return (GRBackendRenderTarget)s_renderTargetCtor.Invoke([handle, true]);
    }
}
