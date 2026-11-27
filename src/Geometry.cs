using Stride.Core.Mathematics;
using VL.Skia.CrossPlatform.Interop;

namespace VL.Skia.CrossPlatform;

/// <summary>Coordinate conversions between AppKit (points, origin bottom left) and VL (top left). Pure functions.</summary>
internal static class Geometry
{
    /// <summary>A position in a view (points, origin bottom left) as pixels from the top left.</summary>
    public static Vector2 ToClientPixels(double x, double y, double viewHeight, double scale)
        => new((float)(x * scale), (float)((viewHeight - y) * scale));

    /// <summary>
    /// A Cocoa screen rectangle (origin at the bottom left of the primary screen, y up) as a VL rectangle (origin at
    /// the top left of the primary screen, y down), in points (= DIP).
    /// </summary>
    public static RectangleF CocoaToTopLeft(CGRect r, double primaryScreenHeight)
        => new((float)r.Origin.X, (float)(primaryScreenHeight - r.Origin.Y - r.Size.Height), (float)r.Size.Width, (float)r.Size.Height);

    public static CGRect TopLeftToCocoa(RectangleF r, double primaryScreenHeight)
        => new(r.X, primaryScreenHeight - r.Y - r.Height, r.Width, r.Height);

    /// <summary>Drawable size in pixels for a view size in points.</summary>
    public static (int Width, int Height) ToPixelSize(CGSize points, double scale)
        => (Math.Max(1, (int)Math.Round(points.Width * scale)), Math.Max(1, (int)Math.Round(points.Height * scale)));
}
