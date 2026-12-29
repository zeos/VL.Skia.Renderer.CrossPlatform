using Stride.Core.Mathematics;
using VL.Skia.Renderer.CrossPlatform;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class SpaceBoundsTests
{
    [Theory]
    [InlineData(CommonSpace.Normalized, 800, 400, 1, -2, -1, 4, 2)]
    [InlineData(CommonSpace.DIPTopLeft, 800, 400, 1, 0, 0, 8, 4)]
    [InlineData(CommonSpace.DIPTopLeft, 800, 400, 2, 0, 0, 4, 2)]
    [InlineData(CommonSpace.PixelTopLeft, 800, 400, 2, 0, 0, 8, 4)]
    public void TheClientAreaIsInTheSpaceOfTheLayer(CommonSpace space, int width, int height, float scale, float x, float y, float w, float h)
    {
        var bounds = new SpaceBounds().Of(new Int2(width, height), scale, space);
        Assert.Equal(new[] { x, y, w, h }, new[] { bounds.X, bounds.Y, bounds.Width, bounds.Height }.Select(v => MathF.Round(v, 3)));
    }

    [Fact]
    public void AnAreaOfNoSizeIsEmpty() => Assert.Equal(default, new SpaceBounds().Of(default, 1, CommonSpace.Normalized));
}
