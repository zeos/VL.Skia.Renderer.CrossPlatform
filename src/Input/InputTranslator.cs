using System.Reactive.Subjects;
using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;

namespace VL.Skia.CrossPlatform.Input;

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
        if (key != Keys.None)
            _keys.OnNext(new KeyDownNotification(key, Modifiers, _sender));
    }

    public void KeyUp(Keys key)
    {
        if (key != Keys.None)
            _keys.OnNext(new KeyUpNotification(key, Modifiers, _sender));
    }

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

    /// <summary>Releases what is held when the window loses focus: buttons and modifier keys.</summary>
    void LoseFocus()
    {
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
        _other.OnNext(new LostFocusNotification(_sender, Modifiers));
    }

    static readonly MouseButtons[] s_buttons = [MouseButtons.Left, MouseButtons.Right, MouseButtons.Middle, MouseButtons.XButton1, MouseButtons.XButton2];
    static readonly Keys[] s_modifierKeys = [Keys.ShiftKey, Keys.ControlKey, Keys.Menu, Keys.LWin, Keys.RWin];

    public void ClientAreaChanged(Vector2 clientArea)
    {
        ClientArea = clientArea;
        _other.OnNext(new NotificationWithClientArea(clientArea, Modifiers, _sender));
    }

    bool Contains(Vector2 p) => p.X >= 0 && p.Y >= 0 && p.X < ClientArea.X && p.Y < ClientArea.Y;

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

    public void Dispose()
    {
        _mouse.OnCompleted();
        _keys.OnCompleted();
        _other.OnCompleted();
        _mouse.Dispose();
        _keys.Dispose();
        _other.Dispose();
    }
}
