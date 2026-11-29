using SkiaSharp;
using VL.Skia.Renderer.CrossPlatform.Gl;
using VL.Skia.Renderer.CrossPlatform.Offscreen;

namespace VL.Skia.Renderer.CrossPlatform.Linux;

/// <summary>
/// The GPU target of Renderer (OffScreen Cross-Platform) on Linux: the GL ring (<see cref="GlTarget"/>, RGBA) on the
/// app's GL context, the one its Renderer (Cross-Platform) windows share, so Result draws in them without a copy. The
/// context needs no window of its own (a hidden helper window owns it). Call <see cref="MakeCurrent"/> before a frame.
/// </summary>
internal sealed class LinuxGlTarget : GlTarget
{
    const uint RGBA8 = 0x8058, RGBA = 0x1908;

    readonly LinuxGpu.Handle _gpu;

    public LinuxGlTarget(object app) : base(RGBA8, RGBA, SKColorType.Rgba8888)
    {
        _gpu = LinuxGpu.Acquire(app);
        Description = $"{_gpu.Gpu.Api} on {_gpu.Gpu.Renderer}";
    }

    public override GRContext? Context => _gpu.Gpu.GRContext;

    /// <summary>"OpenGL ES on D3D12 (NVIDIA ...)", "OpenGL ES on V3D 7.1" (Raspberry Pi 5), "... llvmpipe" (software).</summary>
    public override string Description { get; }

    /// <summary>Makes the app's GL context current (it stays current: no other GL user in the app).</summary>
    public void MakeCurrent() => _gpu.Gpu.MakeCurrent();

    public override void Dispose()
    {
        MakeCurrent();
        base.Dispose();
        DisposeReadback();
        _gpu.Dispose();
    }
}
