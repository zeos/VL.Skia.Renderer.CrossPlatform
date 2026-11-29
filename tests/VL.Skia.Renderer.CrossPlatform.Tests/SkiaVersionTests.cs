using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class SkiaVersionTests
{
    [Fact]
    public void ShowsThePackageVersionNotTheAssemblyVersion()
        => Assert.StartsWith("SkiaSharp 2.88.8", RendererInfo.SkiaVersions());
}
