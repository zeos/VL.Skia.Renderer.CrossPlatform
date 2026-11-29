using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class WindowTitleTests
{
    [Fact]
    public void ADefaultPinGetsTheDescriptiveTitle()
    {
        var d = WindowTitle.ForMac();
        Assert.Equal("Skia.CrossPlatform (macOS / Metal / AppKit)", d);
        Assert.Same(d, WindowTitle.Choose("Skia", d));
        Assert.Same(d, WindowTitle.Choose("", d));
        Assert.Same(d, WindowTitle.Choose(null, d));
        Assert.Equal("My App", WindowTitle.Choose("My App", d));
        Assert.Equal("skia", WindowTitle.Choose("skia", d)); // only VL.Skia's default exactly
        Assert.Equal(" ", WindowTitle.Choose(" ", d));
    }

    [Fact]
    public void ThePlatformsTitles()
    {
        Assert.Equal("Skia.CrossPlatform (Windows / ANGLE D3D11 / Win32)",
            WindowTitle.ForWindows("ANGLE (NVIDIA, NVIDIA GeForce RTX 4070 Ti SUPER (0x00002705) Direct3D11 vs_5_0 ps_5_0, D3D11-32.0.16.1088)"));
        Assert.Equal("Skia.CrossPlatform (Windows / ANGLE D3D11 / Win32)", WindowTitle.ForWindows(""));
        Assert.Equal("Skia.CrossPlatform (Windows / ANGLE D3D11 software (WARP) / Win32)",
            WindowTitle.ForWindows("ANGLE (Microsoft, Microsoft Basic Render Driver Direct3D11 vs_5_0 ps_5_0)"));
        Assert.Equal("Skia.CrossPlatform (Linux / OpenGL ES / Wayland)", WindowTitle.ForLinux("OpenGL ES", "D3D12 (NVIDIA GeForce RTX 4070 Ti SUPER)", "wayland"));
        Assert.Equal("Skia.CrossPlatform (Linux / OpenGL ES / X11)", WindowTitle.ForLinux("OpenGL ES", "V3D 7.1", "x11"));
        Assert.Equal("Skia.CrossPlatform (Linux / OpenGL software (llvmpipe) / X11)", WindowTitle.ForLinux("OpenGL", "llvmpipe (LLVM 20.1.2, 256 bits)", "x11"));
        Assert.Equal("Skia.CrossPlatform (Linux / OpenGL ES / KMS/DRM)", WindowTitle.ForLinux("OpenGL ES", "V3D 7.1", "kmsdrm"));
    }
}
