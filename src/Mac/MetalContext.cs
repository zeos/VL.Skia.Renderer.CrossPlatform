using System.Runtime.InteropServices;
using SkiaSharp;
using VL.Core;
using VL.Skia.Renderer.CrossPlatform.Interop;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace VL.Skia.Renderer.CrossPlatform.Mac;

/// <summary>
/// The GPU context of an app on macOS: the system default Metal device, one command queue and Skia's GRContext on it.
/// Shared by all windows and off-screen renderers of one <see cref="AppHost"/>, reference counted, and used on
/// the thread of the app's mainloop only.
/// </summary>
internal sealed class MetalContext
{
    [DllImport("/System/Library/Frameworks/Metal.framework/Metal")] static extern IntPtr MTLCreateSystemDefaultDevice();

    static readonly Dictionary<object, MetalContext> s_byApp = new();

    readonly object _key;
    int _refCount;

    public IntPtr Device { get; }
    public IntPtr Queue { get; }
    public GRContext GRContext { get; }
    public string DeviceName { get; }

    MetalContext(object key)
    {
        _key = key;
        MacApplication.LoadFrameworks();
        Device = MTLCreateSystemDefaultDevice();
        if (Device == IntPtr.Zero)
            throw new InvalidOperationException("MTLCreateSystemDefaultDevice returned null: no Metal GPU");
        Queue = P(Device, Sel.NewCommandQueue);
        DeviceName = ToManagedString(P(Device, Sel.Name)) ?? "Metal";
        GRContext = SkiaMetal.CreateContext(Device, Queue);
        if (ShaderWarmUp.Enabled)
            WarmUpMilliseconds = ShaderWarmUp.Run(GRContext);
    }

    /// <summary>Time the shader warm-up took when the context was created (ms), NaN when it did not run.</summary>
    public double WarmUpMilliseconds { get; } = double.NaN;

    /// <summary>The context of the given app, created on first use. Dispose the handle when done.</summary>
    public static Handle Acquire(object app)
    {
        if (!s_byApp.TryGetValue(app, out var context))
        {
            // Metal, Skia and the shader warm-up autorelease objects: callers need not have a pool
            var pool = objc_autoreleasePoolPush();
            try
            {
                s_byApp[app] = context = new MetalContext(app);
                SharedContext.Share(app, () => s_byApp.TryGetValue(app, out var c) ? c.GRContext : null);
                SharedContext.ShareMetal(app, () => s_byApp.TryGetValue(app, out var c) ? (c.Device, c.Queue) : default);
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }
        context._refCount++;
        return new Handle(context);
    }

    void ReleaseRef()
    {
        if (--_refCount > 0)
            return;
        s_byApp.Remove(_key);
        GRContext.Flush();
        GRContext.Submit(synchronous: true);
        GRContext.Dispose();
        V(Queue, Sel.Release);
        V(Device, Sel.Release);
    }

    public sealed class Handle(MetalContext context) : IDisposable
    {
        MetalContext? _context = context;

        public MetalContext Context => _context ?? throw new ObjectDisposedException(nameof(MetalContext));

        public void Dispose()
        {
            _context?.ReleaseRef();
            _context = null;
        }
    }
}
