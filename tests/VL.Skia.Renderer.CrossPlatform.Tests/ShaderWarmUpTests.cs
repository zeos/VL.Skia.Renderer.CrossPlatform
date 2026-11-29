using SkiaSharp;
using VL.Skia.Renderer.CrossPlatform.Mac;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class ShaderWarmUpTests
{
    // The GPU path runs in the test host; here the drawing itself (every SkiaSharp call valid, no exception) on the CPU
    [Fact]
    public void DrawsTheSetOnARasterCanvas()
    {
        using var surface = SKSurface.Create(new SKImageInfo(256, 256, SKColorType.Bgra8888, SKAlphaType.Premul));
        ShaderWarmUp.Draw(surface.Canvas);
        using var pixels = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(pixels);
        Assert.NotEqual(SKColors.Black, bitmap.GetPixel(20, 20)); // the first rect
    }
}
