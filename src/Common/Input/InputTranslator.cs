using System.Reactive.Subjects;
using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;

namespace VL.Skia.Renderer.CrossPlatform.Input;

/// <summary>
/// Turns platform input (already in VL terms: pixels from the top left of the client area, VL buttons and keys) into
/// VL.Core notifications and the <see cref="VL.Lib.IO.Mouse"/> / <see cref="VL.Lib.IO.Keyboard"/> devices, the way
/// VL.Skia's Windows renderer does. Platform independent, so the Mac and later Linux windows share it and it can be
/// unit-tested.
/// </summary>
internal sealed class InputTranslator : IDisposable
{
    readonly Subject<MouseNotification> _mouse = new();
    readonly Subject<KeyNotification> _keys = new();
    readonly Subject<INotification> _other = new();
    readonly object _sender;
    MouseButtons _pressed;
    Keys _modifierKeysDown; // ShiftKey/ControlKey/Menu/LWin/RWin/CapsLock that are down, as flags of a small set
    ulong _deviceFlags;
    bool _inside;
    bool _focused;
    double _wheelRemainderY, _wheelRemainderX;

    /// <summary>Wheel units (Windows: 120 per notch) per point of a precise (trackpad, Magic Mouse) scroll.</summary>
    public const double WheelPerPoint = 12; // AppKit scrolls 10 points per line; one line = one notch = 120

    /// <summary>Wheel units per line of a classic wheel (one notch, possibly accelerated by macOS).</summary>
    public const double WheelPerLine = 120;

    public InputTranslator(object sender)
    {
        _sender = sender;
        Mouse = new Mouse(_mouse);
        Keyboard = new Keyboard(_keys);
    }

    public Mouse Mouse { get; }
    public Keyboard Keyboard { get; }

    /// <summary>Notifications that are neither mouse nor key: focus, client area.</summary>
    public IObservable<INotification> OtherNotifications => _other;

    /// <summary>Client area in pixels.</summary>
    public Vector2 ClientArea { get; set; }

    /// <summary>Current modifiers (Shift, Control, Alt).</summary>
    public Keys Modifiers { get; private set; }

    public MouseButtons PressedButtons => _pressed;

    public bool IsInside => _inside;

    public void SetModifierFlags(ulong flags) => Modifiers = KeyMapping.ModifiersFromFlags(flags);

    /// <summary>Sets the modifiers directly (Shift, Control, Alt), for systems that report them as such (SDL).</summary>
    public void SetModifiers(Keys modifiers) => Modifiers = modifiers & (Keys.Shift | Keys.Control | Keys.Alt);

    public void MouseMove(Vector2 position)
    {
        var inside = Contains(position);
        if (inside && !_inside)
        {
            _inside = true;
            _other.OnNext(new GotFocusNotification(_sender, Modifiers));
        }
        else if (!inside && _inside && _pressed == MouseButtons.None)
        {
            // While a button is held the window keeps the mouse: it leaves on release
            _inside = false;
            _other.OnNext(new LostFocusNotification(_sender, Modifiers));
        }
        // Moves outside the window only while dragging (the window keeps the mouse), as on Windows
        if (inside || _pressed != MouseButtons.None)
            _mouse.OnNext(new MouseMoveNotification(position, ClientArea, Modifiers, _sender));
    }

    public void MouseDown(Vector2 position, MouseButtons button)
    {
        if (button == MouseButtons.None)
            return;
        _pressed |= button;
        _mouse.OnNext(new MouseDownNotification(position, ClientArea, button, Modifiers, _sender));
    }

    public void MouseUp(Vector2 position, MouseButtons button)
    {
        if (button == MouseButtons.None || (_pressed & button) == 0)
            return;
        _pressed &= ~button;
        _mouse.OnNext(new MouseUpNotification(position, ClientArea, button, Modifiers, _sender));
        if (!Contains(position) && _pressed == MouseButtons.None && _inside)
        {
            _inside = false;
            _other.OnNext(new LostFocusNotification(_sender, Modifiers));
        }
    }

    /// <summary>
    /// A scroll event. Precise deltas (trackpad, Magic Mouse) are in points, others in lines. Deltas follow the
    /// user's scroll direction setting as AppKit reports them; vertical sign as on Windows (positive = away from the
    /// user / content moves down), horizontal positive = right. Fractions carry over to the next event; a new gesture
    /// (phase began) starts from zero.
    /// </summary>
    public void Wheel(Vector2 position, double deltaX, double deltaY, bool precise, bool gestureBegan)
    {
        if (gestureBegan)
            _wheelRemainderX = _wheelRemainderY = 0;
        var factor = precise ? WheelPerPoint : WheelPerLine;
        var y = TakeWhole(ref _wheelRemainderY, deltaY * factor);
        var x = TakeWhole(ref _wheelRemainderX, -deltaX * factor);
        if (y != 0)
            _mouse.OnNext(new MouseWheelNotification(position, ClientArea, y, Modifiers, _sender));
        if (x != 0)
            _mouse.OnNext(new MouseHorizontalWheelNotification(position, ClientArea, x, Modifiers, _sender));
    }

    static int TakeWhole(ref double remainder, double delta)
    {
        remainder += delta;
        var whole = (int)Math.Truncate(remainder);
        remainder -= whole;
        return whole;
    }

    public void KeyDown(Keys key)
    {
        if (key == Keys.None)
            return;
        if ((int)key is > 0 and < 256)
            _keysDown[(int)key] = true;
        _keys.OnNext(new KeyDownNotification(key, Modifiers, _sender));
    }

    public void KeyUp(Keys key)
    {
        if (key == Keys.None)
            return;
        if ((int)key is > 0 and < 256)
            _keysDown[(int)key] = false;
        _keys.OnNext(new KeyUpNotification(key, Modifiers, _sender));
    }

    // Keys that are down (by key code), so losing the focus can release them: their key-up goes to another window
    readonly bool[] _keysDown = new bool[256];

    public void KeyPress(char c)
    {
        if (KeyMapping.TryGetTypedChar(c, out var typed))
            _keys.OnNext(new KeyPressNotification(typed, Modifiers, _sender));
    }

    /// <summary>
    /// A modifier key went down or up (AppKit's flagsChanged). Emits KeyDown/KeyUp for ShiftKey, ControlKey, Menu (or
    /// LWin/RWin for Command when it does not count as Control) as WinForms does; CapsLock toggles.
    /// </summary>
    public void FlagsChanged(ushort keyCode, ulong flags)
    {
        var before = _deviceFlags;
        _deviceFlags = flags;
        SetModifierFlags(flags);
        if (!KeyMapping.TryGetModifierKey(keyCode, out var key, out var mask))
            return;
        if (key == Keys.CapsLock)
        {
            // One flagsChanged per toggle: report a press
            KeyDown(key);
            KeyUp(key);
            return;
        }
        var isDown = (flags & mask) != 0;
        var wasDown = (before & mask) != 0;
        if (isDown == wasDown)
            isDown = !IsModifierDown(key); // no device bits (synthetic events): toggle by our own state
        else
        {
            // Two physical keys behind one VL key (left and right Shift; Control and Command when Command counts as
            // Control): down with the first, up with the last
            isDown = (flags & KeyMapping.GroupMask(key)) != 0;
            if (isDown == IsModifierDown(key))
                return;
        }
        if (isDown)
        {
            MarkModifier(key, true);
            KeyDown(key);
        }
        else
        {
            MarkModifier(key, false);
            KeyUp(key);
        }
    }

    bool IsModifierDown(Keys key) => (_modifierKeysDown & ModifierBit(key)) != 0;

    void MarkModifier(Keys key, bool down)
    {
        if (down)
            _modifierKeysDown |= ModifierBit(key);
        else
            _modifierKeysDown &= ~ModifierBit(key);
    }

    static Keys ModifierBit(Keys key) => key switch
    {
        Keys.ShiftKey => Keys.Shift,
        Keys.ControlKey => Keys.Control,
        Keys.Menu => Keys.Alt,
        Keys.LWin => (Keys)0x1000_0000,
        Keys.RWin => (Keys)0x2000_0000,
        _ => Keys.None,
    };

    /// <summary>The window became key (focused) or lost it.</summary>
    public void Focus(bool focused)
    {
        if (focused == _focused)
            return;
        _focused = focused;
        if (focused)
            _other.OnNext(new GotFocusNotification(_sender, Modifiers));
        else
            LoseFocus();
    }

    /// <summary>Releases what is held when the window loses focus (also when it closes): buttons, keys, gestures,
    /// touches; then one LostFocus.</summary>
    void LoseFocus()
    {
        ReleaseHeld();
        _other.OnNext(new LostFocusNotification(_sender, Modifiers));
    }

    /// <summary>MouseUp, KeyUp, GestureEnd and TouchUp for everything still down, whether the window has focus or not.</summary>
    void ReleaseHeld()
    {
        _inside = false; // the mouse-ups below are outside: no LostFocus of their own
        foreach (var b in s_buttons)
            if ((_pressed & b) != 0)
                MouseUp(new Vector2(-1, -1), b);
        foreach (var k in s_modifierKeys)
            if (IsModifierDown(k))
            {
                MarkModifier(k, false);
                Modifiers = Keys.None;
                KeyUp(k);
            }
        _deviceFlags = 0;
        Modifiers = Keys.None;
        for (int k = 1; k < _keysDown.Length; k++)
            if (_keysDown[k])
                KeyUp((Keys)k);
        EndGestures(new Vector2(-1, -1));
        CancelTouches();
    }

    static readonly MouseButtons[] s_buttons = [MouseButtons.Left, MouseButtons.Right, MouseButtons.Middle, MouseButtons.XButton1, MouseButtons.XButton2];
    static readonly Keys[] s_modifierKeys = [Keys.ShiftKey, Keys.ControlKey, Keys.Menu, Keys.LWin, Keys.RWin];

    // Touch contacts (VL ids are slots 0..MaxTouches-1, in pixels of the client area). The rule of this package: every
    // contact that went down gets its TouchUp, also when the system cancels it, the window loses focus, hides or goes
    // away (VL has no TouchCancel yet, vvvv/VL.StandardLibs#728), so no ghost contacts stay in a layer's touch state.
    public const int MaxTouches = 16;
    readonly long[] _touchFingers = new long[MaxTouches];
    readonly bool[] _touchActive = new bool[MaxTouches];
    readonly Vector2[] _touchPositions = new Vector2[MaxTouches];
    int _touchPrimary = -1;
    readonly Subject<TouchNotification> _touch = new();

    /// <summary>Touch notifications; a window merges them into its Notifications.</summary>
    public IObservable<TouchNotification> TouchNotifications => _touch;

    /// <summary>Contacts down now.</summary>
    public int ActiveTouches
    {
        get
        {
            var n = 0;
            for (int i = 0; i < MaxTouches; i++)
                if (_touchActive[i])
                    n++;
            return n;
        }
    }

    public void TouchDown(long finger, Vector2 position)
    {
        if (FindTouch(finger) >= 0)
        {
            TouchMove(finger, position);
            return;
        }
        var slot = Array.IndexOf(_touchActive, false);
        if (slot < 0)
            return; // more contacts than slots: ignored, also its move and up
        var primary = ActiveTouches == 0;
        if (primary)
            _touchPrimary = slot;
        (_touchFingers[slot], _touchActive[slot], _touchPositions[slot]) = (finger, true, position);
        Touch(TouchNotificationKind.TouchDown, slot, position);
    }

    public void TouchMove(long finger, Vector2 position)
    {
        var slot = FindTouch(finger);
        if (slot < 0)
            return;
        _touchPositions[slot] = position;
        Touch(TouchNotificationKind.TouchMove, slot, position);
    }

    public void TouchUp(long finger, Vector2 position)
    {
        var slot = FindTouch(finger);
        if (slot < 0)
            return;
        _touchPositions[slot] = position;
        Release(slot, position);
    }

    /// <summary>TouchUp for every contact still down, at its last position (cancel, focus loss, hide, dispose).</summary>
    public void CancelTouches()
    {
        for (int i = 0; i < MaxTouches; i++)
            if (_touchActive[i])
                Release(i, _touchPositions[i]);
    }

    void Release(int slot, Vector2 position)
    {
        Touch(TouchNotificationKind.TouchUp, slot, position);
        _touchActive[slot] = false;
        if (slot == _touchPrimary)
            _touchPrimary = -1;
    }

    int FindTouch(long finger)
    {
        for (int i = 0; i < MaxTouches; i++)
            if (_touchActive[i] && _touchFingers[i] == finger)
                return i;
        return -1;
    }

    void Touch(TouchNotificationKind kind, int slot, Vector2 position)
    {
        var n = new TouchNotification(kind, position, ClientArea, slot, slot == _touchPrimary, Vector2.Zero, 0, Modifiers, _sender);
        _touch.OnNext(n);
    }

    public void ClientAreaChanged(Vector2 clientArea)
    {
        ClientArea = clientArea;
        _other.OnNext(new NotificationWithClientArea(clientArea, Modifiers, _sender));
    }

    bool Contains(Vector2 p) => p.X >= 0 && p.Y >= 0 && p.X < ClientArea.X && p.Y < ClientArea.Y;

    // Trackpad gestures as VL's GestureNotification, which is shaped after Windows' WM_GESTURE (what VL.Skia sends on
    // Windows): a GestureBegin, then Zoom/Rotate notifications whose Arguments are absolute (zoom: the distance between
    // the fingers, rotate: GID_ROTATE_ANGLE_TO_ARGUMENT of the angle since the start), GF_BEGIN/GF_END in Flags, then
    // a GestureEnd. macOS reports relative steps (magnification, rotation in degrees), so they are summed up here.
    public const int GestureFlagBegin = 1, GestureFlagEnd = 4;

    /// <summary>Distance between the fingers (Arguments of a zoom) at the start of a pinch: macOS gives only the scale.</summary>
    public const double ZoomBaseDistance = 1000;

    /// <summary>Phases of NSEvent.phase.</summary>
    public const ulong PhaseBegan = 1, PhaseChanged = 4, PhaseEnded = 8, PhaseCancelled = 16;

    double _zoomScale = 1, _rotationRadians;
    bool _zooming, _rotating;
    int _gestureSequence;

    /// <summary>A pinch step: <paramref name="magnification"/> is NSEvent.magnification (scale change - 1).</summary>
    public void Magnify(Vector2 position, double magnification, ulong phase)
    {
        if ((phase & PhaseBegan) != 0 || !_zooming)
        {
            _zooming = true;
            _zoomScale = 1;
            Gesture(GestureNotificationKind.GestureBegin, position, GestureFlagBegin, 0);
            Gesture(GestureNotificationKind.GestureZoom, position, GestureFlagBegin, ZoomArgument());
        }
        _zoomScale = Math.Clamp(_zoomScale * (1 + magnification), 1e-3, 1e6);
        var end = (phase & (PhaseEnded | PhaseCancelled)) != 0;
        Gesture(GestureNotificationKind.GestureZoom, position, end ? GestureFlagEnd : 0, ZoomArgument());
        if (end)
        {
            _zooming = false;
            Gesture(GestureNotificationKind.GestureEnd, position, GestureFlagEnd, 0);
        }
    }

    /// <summary>A rotation step: <paramref name="degrees"/> is NSEvent.rotation (counterclockwise positive).</summary>
    public void Rotate(Vector2 position, double degrees, ulong phase)
    {
        if ((phase & PhaseBegan) != 0 || !_rotating)
        {
            _rotating = true;
            _rotationRadians = 0;
            Gesture(GestureNotificationKind.GestureBegin, position, GestureFlagBegin, 0);
            Gesture(GestureNotificationKind.GestureRotate, position, GestureFlagBegin, RotateArgument(0));
        }
        _rotationRadians += degrees * Math.PI / 180;
        var end = (phase & (PhaseEnded | PhaseCancelled)) != 0;
        Gesture(GestureNotificationKind.GestureRotate, position, end ? GestureFlagEnd : 0, RotateArgument(_rotationRadians));
        if (end)
        {
            _rotating = false;
            Gesture(GestureNotificationKind.GestureEnd, position, GestureFlagEnd, 0);
        }
    }

    /// <summary>Smart zoom (double tap with two fingers): Windows' two-finger tap.</summary>
    public void SmartMagnify(Vector2 position)
    {
        Gesture(GestureNotificationKind.GestureBegin, position, GestureFlagBegin, 0);
        Gesture(GestureNotificationKind.GestureTwoFingerTap, position, GestureFlagBegin | GestureFlagEnd, 0);
        Gesture(GestureNotificationKind.GestureEnd, position, GestureFlagEnd, 0);
    }

    /// <summary>Ends a pinch or rotation in progress (focus lost, window closed): VL never keeps a gesture open.</summary>
    public void EndGestures(Vector2 position)
    {
        if (_zooming)
            Magnify(position, 0, PhaseCancelled);
        if (_rotating)
            Rotate(position, 0, PhaseCancelled);
    }

    long ZoomArgument() => (long)Math.Round(ZoomBaseDistance * _zoomScale);

    /// <summary>Windows' GID_ROTATE_ANGLE_TO_ARGUMENT: radians in [-2π, 2π] to 0..65535.</summary>
    public static long RotateArgument(double radians)
        => (ushort)((Math.Clamp(radians, -2 * Math.PI, 2 * Math.PI) + 2 * Math.PI) / (4 * Math.PI) * 65535.0);

    /// <summary>Windows' GID_ROTATE_ANGLE_FROM_ARGUMENT.</summary>
    public static double RotateAngle(long argument) => argument / 65535.0 * 4 * Math.PI - 2 * Math.PI;

    void Gesture(GestureNotificationKind kind, Vector2 position, int flags, long arguments)
    {
        if (kind == GestureNotificationKind.GestureBegin)
            _gestureSequence++;
        _other.OnNext(new GestureNotification(kind, position, ClientArea, (int)kind, _gestureSequence, 0, flags, arguments, 0, Modifiers, _sender));
    }

    /// <summary>The buttons of +[NSEvent pressedMouseButtons] (bit 0 left, 1 right, 2 middle, 3/4 back/forward).</summary>
    public static MouseButtons ButtonsFromPressedMask(ulong mask)
    {
        var buttons = MouseButtons.None;
        for (int i = 0; i < 5; i++)
            if ((mask & (1UL << i)) != 0)
                buttons |= ButtonFromNumber(i);
        return buttons;
    }

    /// <summary>
    /// Releases (MouseUp) the buttons VL holds that are no longer pressed. AppKit's own loops (resizing or moving the
    /// window, a menu) take the mouse-up of a click that started them, so VL would think the button is still held.
    /// </summary>
    public void ReleaseButtonsNotPressed(MouseButtons pressed, Vector2 position)
    {
        if (_pressed == MouseButtons.None)
            return;
        foreach (var b in s_buttons)
            if ((_pressed & b) != 0 && (pressed & b) == 0)
                MouseUp(position, b);
    }

    /// <summary>The VL button for an AppKit buttonNumber (0 left, 1 right, 2 middle, 3/4 back/forward).</summary>
    public static MouseButtons ButtonFromNumber(long buttonNumber) => buttonNumber switch
    {
        0 => MouseButtons.Left,
        1 => MouseButtons.Right,
        2 => MouseButtons.Middle,
        3 => MouseButtons.XButton1,
        4 => MouseButtons.XButton2,
        _ => MouseButtons.None,
    };

    bool _disposed;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_focused)
            Focus(false); // held buttons, keys and gestures are released before the devices complete
        else
            ReleaseHeld(); // also without focus (a first-mouse drag, a late focus event)
        _mouse.OnCompleted();
        _keys.OnCompleted();
        _other.OnCompleted();
        _touch.OnCompleted();
        _touch.Dispose();
        _mouse.Dispose();
        _keys.Dispose();
        _other.Dispose();
    }
}
