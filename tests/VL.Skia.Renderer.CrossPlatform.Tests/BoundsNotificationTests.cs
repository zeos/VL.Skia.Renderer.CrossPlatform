using System.Reactive.Linq;
using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

/// <summary>Renderer (Cross-Platform)'s Bounds Notifications (VL.Skia's Form Bounds Notifications).</summary>
public class BoundsNotificationTests
{
    sealed class Window : SkiaWindow
    {
        public RectangleF Bounds = new(100, 100, 400, 300);
        public Int2 Pixels = new(800, 600);
        public float Scale = 2;
        public override string Title { get; set; } = "";
        public override RectangleF ClientBounds => Bounds;
        public override void SetClientBounds(RectangleF bounds) { }
        public override Int2 SizeInPixels => Pixels;
        public override float Scaling => Scale;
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

    [Fact]
    public void OneNotificationPerChangeAndTheLatestOnSubscribing()
    {
        var window = new Window();
        using var notifier = new BoundsNotifier();
        var seen = new List<WindowBoundsNotification>();
        using var _ = notifier.Notifications.Subscribe(seen.Add);
        notifier.Update(window); // the first frame
        notifier.Update(window);
        Assert.Single(seen);
        Assert.Equal(new WindowBoundsNotification(new RectangleF(100, 100, 400, 300), new Int2(800, 600), 2, window), seen[0]);

        window.Bounds = new RectangleF(150, 100, 400, 300); // moved
        notifier.Update(window);
        window.Bounds = new RectangleF(150, 100, 500, 300); // resized
        window.Pixels = new Int2(1000, 600);
        notifier.Update(window);
        window.Scale = 1;                                   // another screen
        notifier.Update(window);
        notifier.Update(window);
        Assert.Equal(4, seen.Count);
        Assert.Equal(1, seen[3].Scaling);

        var late = new List<WindowBoundsNotification>();
        using var __ = notifier.Notifications.Subscribe(late.Add);
        Assert.Same(seen[3], Assert.Single(late)); // the latest at once, as VL.Skia's BehaviorSubject
    }

    [Fact]
    public void AFrameWithoutAChangeAllocatesNothing()
    {
        var window = new Window();
        using var notifier = new BoundsNotifier();
        using var _ = notifier.Notifications.Subscribe(_ => { });
        notifier.Update(window);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            notifier.Update(window);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
