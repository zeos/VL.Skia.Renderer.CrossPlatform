using SkiaSharp;
using VL.Core;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// Hands the app's Skia context to other code of the same app, as betty's FromTexture, which wraps a texture another API
/// wrote on the same GPU as an SKImage of this context with no copy. It is a service of the app, a <c>Func&lt;GRContext?&gt;</c>,
/// so nothing needs a reference to this package: it gives the context with its GPU context current on the calling thread,
/// the app's mainloop thread, or null while the app has no window or off-screen renderer.
/// </summary>
internal static class SharedContext
{
    public static void Share(object app, Func<GRContext?> current)
    {
        if (app is AppHost host)
            host.Services.RegisterService<Func<GRContext?>>(current);
    }
}
