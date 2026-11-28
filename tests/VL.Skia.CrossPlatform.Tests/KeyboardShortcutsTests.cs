using System.Reactive.Linq;
using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using Xunit;

namespace VL.Skia.CrossPlatform.Tests;

public class KeyboardShortcutsTests
{
    sealed class FakeWindow : SkiaWindow
    {
        public override string Title { get; set; } = "";
        public override RectangleF ClientBounds => default;
        public override void SetClientBounds(RectangleF bounds) { }
        public override Int2 SizeInPixels => default;
        public override float Scaling => 1;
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
    public void CtrlTTogglesAlwaysOnTopAndF11OrAltEnterFullScreen()
    {
        var window = new FakeWindow();
        var t = new KeyDownNotification(Keys.T, Keys.Control, window);
        Assert.True(KeyboardShortcuts.Handle(window, t));
        Assert.True(t.Handled); // the layer does not get it
        Assert.True(window.AlwaysOnTop);
        Assert.True(KeyboardShortcuts.Handle(window, new KeyDownNotification(Keys.T, Keys.Control, window)));
        Assert.False(window.AlwaysOnTop);
        Assert.True(KeyboardShortcuts.Handle(window, new KeyDownNotification(Keys.F11, Keys.None, window)));
        Assert.True(window.FullScreen);
        Assert.True(KeyboardShortcuts.Handle(window, new KeyDownNotification(Keys.Enter, Keys.Alt, window)));
        Assert.False(window.FullScreen);

        // Not shortcuts: for the layer
        foreach (var (key, modifiers) in new[] { (Keys.T, Keys.None), (Keys.T, Keys.Control | Keys.Shift), (Keys.F11, Keys.Control), (Keys.Enter, Keys.None) })
        {
            var n = new KeyDownNotification(key, modifiers, window);
            Assert.False(KeyboardShortcuts.Handle(window, n));
            Assert.False(n.Handled);
        }
        Assert.False(KeyboardShortcuts.Handle(window, new KeyUpNotification(Keys.T, Keys.Control, window)));
        Assert.False(window.AlwaysOnTop);
        Assert.False(window.FullScreen);
    }
}
