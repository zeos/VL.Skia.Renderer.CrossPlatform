using System.Reactive.Linq;
using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Skia.Renderer.CrossPlatform.Offscreen;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

/// <summary>Renderer (OffScreen Cross-Platform)'s Result Bounds: mouse positions mapped onto a moved or scaled Result.</summary>
public class ResultMappingTests
{
    sealed class Window(float scaling) : SkiaWindow
    {
        public override string Title { get; set; } = "";
        public override RectangleF ClientBounds => default;
        public override void SetClientBounds(RectangleF bounds) { }
        public override Int2 SizeInPixels => default;
        public override float Scaling => scaling;
        public override bool IsOpen => true;
        public override bool IsFocused => true;
        public override bool FullScreen { get; set; }
        public override bool AlwaysOnTop { get; set; }
        public override Mouse Mouse => null!;
        public override Keyboard Keyboard => null!;
        public override IObservable<INotification> Notifications => Observable.Empty<INotification>();
        public override void Show() { }
        public override void Close() { }
        public override void Dispose() { }
    }

    static readonly Vector2 Client = new(800, 600);

    static Vector2 Map(ResultMapping m, Vector2 position, float scaling = 1)
    {
        var n = new MouseDownNotification(position, Client, MouseButtons.Left, Keys.None, new Window(scaling));
        var mapped = Assert.IsType<MouseDownNotification>(m.Map(n));
        Assert.Equal(MouseButtons.Left, mapped.Buttons);
        Assert.Equal(m.ImageSize, mapped.ClientArea); // the layer sees the image as its window
        return mapped.Position;
    }

    [Fact]
    public void PixelTopLeft()
    {
        // one unit is 100 px: Result drawn at 100,50 with 400 x 300 px, the image is 200 x 150
        var m = new ResultMapping { Bounds = new RectangleF(1, 0.5f, 4, 3), Space = CommonSpace.PixelTopLeft, ImageSize = new Vector2(200, 150) };
        Assert.Equal(new Vector2(100, 75), Map(m, new Vector2(300, 200)));
        Assert.Equal(new Vector2(0, 0), Map(m, new Vector2(100, 50)));
        Assert.Equal(new Vector2(-50, -25), Map(m, new Vector2(0, 0))); // outside: still delivered (drags)
    }

    [Fact]
    public void Normalized()
    {
        // 800 x 600: one unit is 300 px, origin in the center; Result fills the square -1..1
        var m = new ResultMapping { Bounds = new RectangleF(-1, -1, 2, 2), Space = CommonSpace.Normalized, ImageSize = new Vector2(100, 100) };
        AssertNear(new Vector2(50, 50), Map(m, new Vector2(400, 300)));
        AssertNear(new Vector2(0, 0), Map(m, new Vector2(100, 0)));
        AssertNear(new Vector2(100, 100), Map(m, new Vector2(700, 600)));
    }

    [Fact]
    public void DipUsesTheWindowsScale()
    {
        // DIP at scale 2: one unit is 200 px, origin in the center
        var m = new ResultMapping { Bounds = new RectangleF(0, -1, 2, 2), Space = CommonSpace.DIP, ImageSize = new Vector2(100, 100) };
        AssertNear(new Vector2(50, 50), Map(m, new Vector2(600, 300), scaling: 2));
        AssertNear(new Vector2(0, 0), Map(m, new Vector2(400, 100), scaling: 2));
    }

    [Fact]
    public void OffOrWithoutPositionTheNotificationIsUnchanged()
    {
        var m = new ResultMapping { Space = CommonSpace.PixelTopLeft, ImageSize = new Vector2(100, 100) };
        var down = new MouseDownNotification(new Vector2(10, 10), Client, MouseButtons.Left, Keys.None, new Window(1));
        Assert.Same(down, m.Map(down)); // empty Result Bounds: as VL.Skia's Renderer (OffScreen)
        m.Bounds = new RectangleF(0, 0, 1, 1);
        var key = new KeyDownNotification(Keys.A, Keys.None, new Window(1));
        Assert.Same(key, m.Map(key));
        var wheel = new MouseWheelNotification(new Vector2(50, 50), Client, 120, Keys.None, new Window(1));
        var mapped = Assert.IsType<MouseWheelNotification>(m.Map(wheel));
        Assert.Equal(120, mapped.WheelDelta);
        Assert.Equal(new Vector2(50, 50), mapped.Position); // 0,0 .. 100,100 px onto 100 x 100
    }

    static void AssertNear(Vector2 expected, Vector2 actual)
    {
        Assert.InRange(actual.X, expected.X - 0.01f, expected.X + 0.01f);
        Assert.InRange(actual.Y, expected.Y - 0.01f, expected.Y + 0.01f);
    }
}
