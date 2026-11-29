using Stride.Core.Mathematics;
using VL.Skia.Renderer.CrossPlatform.Mac;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class GeometryTests
{
    [Fact]
    public void ViewPointsToPixelsFromTheTopLeft()
    {
        // A 600x400 point view on Retina: AppKit (0,0) is the bottom left
        Assert.Equal(new Vector2(0, 800), Geometry.ToClientPixels(0, 0, 400, 2));
        Assert.Equal(new Vector2(600, 400), Geometry.ToClientPixels(300, 200, 400, 2));
        Assert.Equal(new Vector2(1200, 0), Geometry.ToClientPixels(600, 400, 400, 2));
        Assert.Equal(new Vector2(10, 390), Geometry.ToClientPixels(10, 10, 400, 1));
    }

    [Fact]
    public void ScreenRectangles()
    {
        // Primary screen 900 points high; a 600x400 window 100 points from the left and 50 from the top
        var vl = new RectangleF(100, 50, 600, 400);
        var cocoa = Geometry.TopLeftToCocoa(vl, 900);
        Assert.Equal(100, cocoa.Origin.X);
        Assert.Equal(450, cocoa.Origin.Y); // 900 - 50 - 400
        Assert.Equal(vl, Geometry.CocoaToTopLeft(cocoa, 900));
    }

    [Fact]
    public void ScreenAbovePrimary()
    {
        // A second screen above the primary one: Cocoa y beyond its height, VL y negative
        var r = Geometry.CocoaToTopLeft(new CGRect(0, 1000, 800, 600), 900);
        Assert.Equal(-700, r.Y);
    }

    [Theory]
    [InlineData(600, 400, 2, 1200, 800)]
    [InlineData(600.5, 400.3, 2, 1201, 801)]
    [InlineData(0, 0, 2, 1, 1)]
    [InlineData(333, 222, 1, 333, 222)]
    public void PixelSizes(double w, double h, double scale, int pw, int ph)
        => Assert.Equal((pw, ph), Geometry.ToPixelSize(new CGSize(w, h), scale));
}
