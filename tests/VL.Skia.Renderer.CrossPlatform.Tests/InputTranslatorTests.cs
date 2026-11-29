using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Skia.Renderer.CrossPlatform.Input;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class InputTranslatorTests : IDisposable
{
    readonly object _sender = new();
    readonly InputTranslator _input;
    readonly List<INotification> _got = new();
    readonly IDisposable _subscriptions;

    public InputTranslatorTests()
    {
        _input = new InputTranslator(_sender) { ClientArea = new Vector2(800, 600) };
        _subscriptions = new System.Reactive.Disposables.CompositeDisposable(
            _input.Mouse.Notifications.Subscribe(_got.Add),
            _input.Keyboard.Notifications.Subscribe(_got.Add),
            _input.OtherNotifications.Subscribe(_got.Add));
    }

    public void Dispose()
    {
        _subscriptions.Dispose();
        _input.Dispose();
    }

    T Single<T>() where T : INotification => Assert.Single(_got.OfType<T>());

    [Fact]
    public void MouseDownMoveUpInPixels()
    {
        _input.MouseMove(new Vector2(10, 20));
        _input.MouseDown(new Vector2(10, 20), MouseButtons.Left);
        _input.MouseMove(new Vector2(30, 40));
        _input.MouseUp(new Vector2(30, 40), MouseButtons.Left);

        var down = Single<MouseDownNotification>();
        Assert.Equal(new Vector2(10, 20), down.Position);
        Assert.Equal(new Vector2(800, 600), down.ClientArea);
        Assert.Equal(MouseButtons.Left, down.Buttons);
        Assert.Same(_sender, down.Sender);
        Assert.Equal(new Vector2(30, 40), _got.OfType<MouseMoveNotification>().Last().Position);
        Assert.Equal(MouseButtons.Left, Single<MouseUpNotification>().Buttons);
        Assert.Equal(MouseButtons.None, _input.Mouse.PressedButtons);
        Assert.Single(_got.OfType<GotFocusNotification>()); // entering the client area
    }

    [Fact]
    public void ClickIsInjectedByVLsMouse()
    {
        _input.MouseDown(new Vector2(5, 5), MouseButtons.Right);
        _input.MouseUp(new Vector2(5, 5), MouseButtons.Right);
        var click = Single<MouseClickNotification>();
        Assert.Equal(MouseButtons.Right, click.Buttons);
        Assert.Equal(1, click.ClickCount);
    }

    [Fact]
    public void MovesOutsideOnlyWhileDragging()
    {
        _input.MouseMove(new Vector2(-5, 10));
        Assert.Empty(_got.OfType<MouseMoveNotification>());
        _input.MouseMove(new Vector2(5, 10));
        _input.MouseDown(new Vector2(5, 10), MouseButtons.Left);
        _input.MouseMove(new Vector2(-50, 10)); // dragged out of the window
        Assert.Equal(new Vector2(-50, 10), _got.OfType<MouseMoveNotification>().Last().Position);
        Assert.Empty(_got.OfType<LostFocusNotification>()); // still captured
        _input.MouseUp(new Vector2(-50, 10), MouseButtons.Left);
        Assert.Single(_got.OfType<LostFocusNotification>()); // released outside: left
    }

    [Fact]
    public void UpWithoutDownIsIgnored()
    {
        _input.MouseUp(new Vector2(1, 1), MouseButtons.Left);
        Assert.Empty(_got.OfType<MouseUpNotification>());
    }

    [Theory]
    [InlineData(0, MouseButtons.Left)]
    [InlineData(1, MouseButtons.Right)]
    [InlineData(2, MouseButtons.Middle)]
    [InlineData(3, MouseButtons.XButton1)]
    [InlineData(4, MouseButtons.XButton2)]
    [InlineData(7, MouseButtons.None)]
    public void Buttons(long number, MouseButtons expected) => Assert.Equal(expected, InputTranslator.ButtonFromNumber(number));

    [Fact]
    public void ClassicWheelNotch()
    {
        _input.Wheel(new Vector2(1, 2), 0, 1, precise: false, gestureBegan: false);
        _input.Wheel(new Vector2(1, 2), 0, -3, precise: false, gestureBegan: false);
        var wheels = _got.OfType<MouseWheelNotification>().Select(w => w.WheelDelta).ToArray();
        Assert.Equal([120, -360], wheels);
        Assert.Equal(new Vector2(1, 2), _got.OfType<MouseWheelNotification>().First().Position);
    }

    [Fact]
    public void PreciseScrollAccumulatesFractions()
    {
        // 0.25 points * 12 = 3 units per event: nothing lost over many small events
        for (int i = 0; i < 40; i++)
            _input.Wheel(default, 0, 0.25, precise: true, gestureBegan: false);
        Assert.Equal(120, _got.OfType<MouseWheelNotification>().Sum(w => w.WheelDelta));

        _got.Clear();
        _input.Wheel(default, 0, 0.05, precise: true, gestureBegan: false); // 0.6 units: carried over
        Assert.Empty(_got.OfType<MouseWheelNotification>());
        _input.Wheel(default, 0, 0.05, precise: true, gestureBegan: true); // new gesture: remainder dropped
        Assert.Empty(_got.OfType<MouseWheelNotification>());
        _input.Wheel(default, 0, 0.05, precise: true, gestureBegan: false);
        Assert.Equal(1, Single<MouseWheelNotification>().WheelDelta);
    }

    [Fact]
    public void HorizontalScrollPositiveIsRight()
    {
        _input.Wheel(default, -2, 0, precise: false, gestureBegan: false); // AppKit: negative deltaX = scroll right
        Assert.Equal(240, Single<MouseHorizontalWheelNotification>().WheelDelta);
        Assert.Empty(_got.OfType<MouseWheelNotification>());
    }

    [Fact]
    public void ShiftDownAndUpThroughFlagsChanged()
    {
        _input.FlagsChanged(0x38, KeyMapping.FlagShift | KeyMapping.DeviceLeftShift);
        Assert.Equal(Keys.Shift, _input.Modifiers);
        _input.KeyDown(Keys.A);
        _input.FlagsChanged(0x38, 0);

        var downs = _got.OfType<KeyDownNotification>().ToArray();
        Assert.Equal(Keys.ShiftKey, downs[0].KeyCode);
        Assert.Equal(Keys.Shift, downs[0].ModifierKeys);
        Assert.Equal(Keys.A, downs[1].KeyCode);
        Assert.Equal(Keys.Shift, downs[1].ModifierKeys);
        var up = Single<KeyUpNotification>();
        Assert.Equal(Keys.ShiftKey, up.KeyCode);
        Assert.Equal(Keys.None, up.ModifierKeys);
        Assert.Equal(Keys.None, _input.Keyboard.Modifiers);
    }

    [Fact]
    public void BothShiftKeys()
    {
        _input.FlagsChanged(0x38, KeyMapping.FlagShift | KeyMapping.DeviceLeftShift);
        _input.FlagsChanged(0x3C, KeyMapping.FlagShift | KeyMapping.DeviceLeftShift | KeyMapping.DeviceRightShift);
        _input.FlagsChanged(0x38, KeyMapping.FlagShift | KeyMapping.DeviceRightShift); // left released, right held
        Assert.Single(_got.OfType<KeyDownNotification>()); // one VL key: down with the first, up with the last
        Assert.Empty(_got.OfType<KeyUpNotification>());
        Assert.Equal(Keys.Shift, _input.Modifiers);
        _input.FlagsChanged(0x3C, 0);
        Assert.Equal(Keys.ShiftKey, Single<KeyUpNotification>().KeyCode);
    }

    [Fact]
    public void ControlAndCommandHeldTogetherAreOneControlKey()
    {
        _input.FlagsChanged(0x3B, KeyMapping.FlagControl | KeyMapping.DeviceLeftControl);
        _input.FlagsChanged(0x37, KeyMapping.FlagControl | KeyMapping.DeviceLeftControl | KeyMapping.FlagCommand | KeyMapping.DeviceLeftCommand);
        _input.FlagsChanged(0x37, KeyMapping.FlagControl | KeyMapping.DeviceLeftControl); // Command up, Control held
        Assert.Equal(Keys.ControlKey, Single<KeyDownNotification>().KeyCode);
        Assert.Empty(_got.OfType<KeyUpNotification>());
        Assert.Equal(Keys.Control, _input.Modifiers);
        _input.FlagsChanged(0x3B, 0);
        Assert.Equal(Keys.ControlKey, Single<KeyUpNotification>().KeyCode);
    }

    [Fact]
    public void DisposeReleasesWhatIsHeldAlsoWithoutFocus()
    {
        _input.MouseDown(new Vector2(5, 5), MouseButtons.Left); // first-mouse drag: the window never got the focus
        _input.KeyDown(Keys.A);
        _input.TouchDown(1, new Vector2(5, 5));
        _input.Dispose();
        Assert.Single(_got.OfType<MouseUpNotification>());
        Assert.Single(_got.OfType<KeyUpNotification>());
    }

    [Fact]
    public void CommandIsControlKey()
    {
        _input.FlagsChanged(0x37, KeyMapping.FlagCommand | KeyMapping.DeviceLeftCommand);
        var down = Single<KeyDownNotification>();
        Assert.Equal(Keys.ControlKey, down.KeyCode);
        Assert.Equal(Keys.Control, down.ModifierKeys);
        Assert.Equal(Keys.Control, _input.Keyboard.Modifiers);
    }

    [Fact]
    public void ModifierWithoutDeviceBitsToggles()
    {
        _input.FlagsChanged(0x3A, KeyMapping.FlagOption); // synthetic: no device bits
        _input.FlagsChanged(0x3A, 0);
        Assert.Equal(Keys.Menu, Single<KeyDownNotification>().KeyCode);
        Assert.Equal(Keys.Menu, Single<KeyUpNotification>().KeyCode);
    }

    [Fact]
    public void CapsLockIsAPress()
    {
        _input.FlagsChanged(0x39, KeyMapping.FlagCapsLock);
        Assert.Equal(Keys.CapsLock, Single<KeyDownNotification>().KeyCode);
        Assert.Equal(Keys.CapsLock, Single<KeyUpNotification>().KeyCode);
    }

    [Fact]
    public void TextInput()
    {
        _input.KeyPress('h');
        _input.KeyPress(''); // arrow: no text
        _input.KeyPress('\u007F'); // delete key: backspace
        var chars = _got.OfType<KeyPressNotification>().Select(k => k.KeyChar).ToArray();
        Assert.Equal(['h', '\b'], chars);
    }

    [Fact]
    public void LosingFocusReleasesButtonsAndModifiers()
    {
        _input.Focus(true);
        _input.MouseMove(new Vector2(10, 10));
        _input.MouseDown(new Vector2(10, 10), MouseButtons.Left);
        _input.FlagsChanged(0x3B, KeyMapping.FlagControl | KeyMapping.DeviceLeftControl);
        _got.Clear();

        _input.Focus(false);

        Assert.Equal(MouseButtons.Left, Single<MouseUpNotification>().Buttons);
        Assert.Equal(Keys.ControlKey, Single<KeyUpNotification>().KeyCode);
        Assert.NotEmpty(_got.OfType<LostFocusNotification>());
        Assert.Equal(MouseButtons.None, _input.Mouse.PressedButtons);
        Assert.Equal(Keys.None, _input.Keyboard.Modifiers);
        Assert.Equal(Keys.None, _input.Modifiers);
    }

    [Fact]
    public void FocusIsReportedOncePerChange()
    {
        _input.Focus(true);
        _input.Focus(true);
        Assert.Single(_got.OfType<GotFocusNotification>());
    }

    [Fact]
    public void ClientAreaChange()
    {
        _input.ClientAreaChanged(new Vector2(1024, 768));
        Assert.Equal(new Vector2(1024, 768), Single<NotificationWithClientArea>().ClientArea);
        _input.MouseDown(new Vector2(1000, 700), MouseButtons.Left);
        Assert.Equal(new Vector2(1024, 768), Single<MouseDownNotification>().ClientArea);
    }

    [Fact]
    public void ReleasesButtonsWhoseMouseUpWasLost()
    {
        // A mouse-down that started AppKit's live resize: the loop takes the mouse-up
        _input.MouseDown(new Vector2(795, 595), MouseButtons.Left);
        _input.MouseDown(new Vector2(795, 595), MouseButtons.Right);
        _input.ReleaseButtonsNotPressed(MouseButtons.Right, new Vector2(700, 500)); // right still held
        var up = Single<MouseUpNotification>();
        Assert.Equal(MouseButtons.Left, up.Buttons);
        Assert.Equal(new Vector2(700, 500), up.Position);
        Assert.Equal(MouseButtons.Right, _input.PressedButtons);
        _input.ReleaseButtonsNotPressed(MouseButtons.None, new Vector2(700, 500));
        Assert.Equal(MouseButtons.None, _input.PressedButtons);
        Assert.Equal(2, _got.OfType<MouseUpNotification>().Count());
        _input.ReleaseButtonsNotPressed(MouseButtons.None, new Vector2(700, 500)); // nothing held: nothing sent
        Assert.Equal(2, _got.OfType<MouseUpNotification>().Count());
    }

    [Theory]
    [InlineData(0UL, MouseButtons.None)]
    [InlineData(1UL, MouseButtons.Left)]
    [InlineData(2UL, MouseButtons.Right)]
    [InlineData(5UL, MouseButtons.Left | MouseButtons.Middle)]
    [InlineData(24UL, MouseButtons.XButton1 | MouseButtons.XButton2)]
    public void PressedMouseButtonsMask(ulong mask, MouseButtons expected)
        => Assert.Equal(expected, InputTranslator.ButtonsFromPressedMask(mask));

    [Fact]
    public void PinchAsWindowsZoomGesture()
    {
        var p = new Vector2(400, 300);
        _input.Magnify(p, 0.0, InputTranslator.PhaseBegan);
        _input.Magnify(p, 0.5, InputTranslator.PhaseChanged);
        _input.Magnify(p, -0.2, InputTranslator.PhaseEnded);
        var g = _got.OfType<GestureNotification>().ToList();
        Assert.Equal([GestureNotificationKind.GestureBegin, GestureNotificationKind.GestureZoom, GestureNotificationKind.GestureZoom,
            GestureNotificationKind.GestureZoom, GestureNotificationKind.GestureZoom, GestureNotificationKind.GestureEnd], g.Select(n => n.Kind));
        Assert.Equal(InputTranslator.GestureFlagBegin, g[1].Flags);
        Assert.Equal(1000, g[1].Arguments);             // the start distance
        Assert.Equal(1500, g[3].Arguments);             // 1.5x
        Assert.Equal(1200, g[4].Arguments);             // 1.5 * 0.8
        Assert.Equal(InputTranslator.GestureFlagEnd, g[4].Flags);
        Assert.All(g, n => Assert.Equal(p, n.Position));
        Assert.All(g, n => Assert.Equal(g[0].SequenceId, n.SequenceId));
    }

    [Fact]
    public void RotationAsWindowsRotateGesture()
    {
        var p = new Vector2(10, 10);
        _input.Rotate(p, 30, InputTranslator.PhaseBegan);
        _input.Rotate(p, 60, InputTranslator.PhaseEnded);
        var rotates = _got.OfType<GestureNotification>().Where(n => n.Kind == GestureNotificationKind.GestureRotate).ToList();
        Assert.Equal(0, InputTranslator.RotateAngle(rotates[0].Arguments), 3);
        Assert.Equal(Math.PI / 6, InputTranslator.RotateAngle(rotates[1].Arguments), 3);
        Assert.Equal(Math.PI / 2, InputTranslator.RotateAngle(rotates[2].Arguments), 3);
        Assert.Equal(GestureNotificationKind.GestureEnd, _got.OfType<GestureNotification>().Last().Kind);
    }

    [Fact]
    public void SmartZoomAsTwoFingerTap()
    {
        _input.SmartMagnify(new Vector2(5, 5));
        Assert.Contains(_got.OfType<GestureNotification>(), n => n.Kind == GestureNotificationKind.GestureTwoFingerTap);
    }

    [Fact]
    public void LosingFocusReleasesKeysButtonsAndGestures()
    {
        _input.Focus(true);
        _input.KeyDown(Keys.W);
        _input.MouseDown(new Vector2(5, 5), MouseButtons.Left);
        _input.Magnify(new Vector2(5, 5), 0.1, InputTranslator.PhaseBegan);
        _input.Focus(false);
        Assert.Contains(_got.OfType<KeyUpNotification>(), n => n.KeyCode == Keys.W);
        Assert.Equal(MouseButtons.None, _input.PressedButtons);
        Assert.Equal(GestureNotificationKind.GestureEnd, _got.OfType<GestureNotification>().Last().Kind);
        var count = _got.Count;
        _input.Focus(true);
        _input.Focus(false);
        Assert.Equal(count + 2, _got.Count); // only GotFocus and LostFocus: nothing held any more
    }
}
