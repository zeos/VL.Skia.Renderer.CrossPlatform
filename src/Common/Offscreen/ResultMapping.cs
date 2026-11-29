using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Lib.IO.Notifications;

namespace VL.Skia.Renderer.CrossPlatform.Offscreen;

/// <summary>
/// Renderer (OffScreen Cross-Platform)'s Result Bounds: maps mouse, touch and gesture positions from the window the
/// notifications come from into the off-screen image, for a Result drawn moved or scaled in that window. Bounds are
/// given in a space of that window (Normalized, DIP, DIPTopLeft, PixelTopLeft): a position goes from the window's
/// pixels into that space, then from Bounds into the image's pixels; ClientArea becomes the image size. Empty Bounds:
/// off, positions stay as they are (as with VL.Skia's Renderer (OffScreen)). Rotation and 3D placement are not mapped.
/// One instance per node, reused: only the transformed notification is new.
/// </summary>
internal sealed class ResultMapping : INotificationSpaceTransformer
{
    readonly SetSpaceUpstream2 _spaceLayer = new();
    Vector2 _clientArea = new(float.NaN);
    float _scaling = float.NaN;
    CommonSpace _preparedSpace;
    SKMatrix _fromPixels = SKMatrix.Identity;

    /// <summary>Where Result is drawn in the window, in <see cref="Space"/>. Empty: off.</summary>
    public RectangleF Bounds { get; set; }

    /// <summary>The space of <see cref="Bounds"/>.</summary>
    public CommonSpace Space { get; set; }

    /// <summary>The off-screen image's size in pixels.</summary>
    public Vector2 ImageSize { get; set; }

    public bool IsActive => Bounds.Width != 0 && Bounds.Height != 0 && ImageSize.X > 0 && ImageSize.Y > 0;

    /// <summary>The notification in the image's pixels, or the notification itself when off or without a position.</summary>
    public INotification Map(INotification n)
    {
        if (!IsActive || n is not NotificationWithPosition p)
            return n;
        Prepare(p.ClientArea, ScalingOf(p.Sender));
        return n.Transform(this);
    }

    /// <summary>The window's scale: our windows know it; other senders (VL.Skia's Renderer) get VL's DIP factor.</summary>
    static float ScalingOf(object? sender) => sender is SkiaWindow w && w.Scaling > 0 ? w.Scaling : VL.UI.Core.DIPHelpers.DIPFactor();

    void Prepare(Vector2 clientArea, float scaling)
    {
        if (clientArea == _clientArea && scaling == _scaling && Space == _preparedSpace)
            return;
        (_clientArea, _scaling, _preparedSpace) = (clientArea, scaling, Space);
        _spaceLayer.UpdateTransformation(new SKRect(0, 0, clientArea.X, clientArea.Y), Space, scaling);
        _fromPixels = _spaceLayer.Transformation.TryInvert(out var inverse) ? inverse : SKMatrix.Identity;
    }

    public Vector2 TransformPosition(Vector2 point)
    {
        var s = _fromPixels.MapPoint(point.X, point.Y);
        var b = Bounds;
        return new Vector2((s.X - b.X) / b.Width * ImageSize.X, (s.Y - b.Y) / b.Height * ImageSize.Y);
    }

    public Vector2 TransformSize(Vector2 size) => ImageSize;
}
