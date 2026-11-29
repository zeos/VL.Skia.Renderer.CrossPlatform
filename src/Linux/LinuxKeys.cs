using VL.Lib.IO;

namespace VL.Skia.Renderer.CrossPlatform.Linux;

/// <summary>
/// SDL keys to VL's (WinForms) key codes. Letters and digits follow the keyboard layout (SDL's keycode, so Z is Z on a
/// German keyboard, as WinForms reports it); everything else goes by the key's position (SDL's scancode, USB HID usage).
/// </summary>
internal static class LinuxKeys
{
    public static Keys FromSdl(uint keycode, uint scancode)
    {
        if (keycode is >= 'a' and <= 'z')
            return Keys.A + (int)(keycode - 'a');
        if (keycode is >= '0' and <= '9')
            return Keys.D0 + (int)(keycode - '0');
        return FromScancode(scancode);
    }

    public static Keys FromScancode(uint s) => s switch
    {
        >= 4 and <= 29 => Keys.A + (int)(s - 4),
        >= 30 and <= 38 => Keys.D1 + (int)(s - 30),
        39 => Keys.D0,
        40 => Keys.Enter,
        41 => Keys.Escape,
        42 => Keys.Back,
        43 => Keys.Tab,
        44 => Keys.Space,
        45 => Keys.OemMinus,
        46 => Keys.Oemplus,
        47 => Keys.OemOpenBrackets,
        48 => Keys.OemCloseBrackets,
        49 or 50 => Keys.OemPipe,
        51 => Keys.OemSemicolon,
        52 => Keys.OemQuotes,
        53 => Keys.Oemtilde,
        54 => Keys.Oemcomma,
        55 => Keys.OemPeriod,
        56 => Keys.OemQuestion,
        57 => Keys.CapsLock,
        >= 58 and <= 69 => Keys.F1 + (int)(s - 58),
        70 => Keys.PrintScreen,
        71 => Keys.Scroll,
        72 => Keys.Pause,
        73 => Keys.Insert,
        74 => Keys.Home,
        75 => Keys.PageUp,
        76 => Keys.Delete,
        77 => Keys.End,
        78 => Keys.PageDown,
        79 => Keys.Right,
        80 => Keys.Left,
        81 => Keys.Down,
        82 => Keys.Up,
        83 => Keys.NumLock,
        84 => Keys.Divide,
        85 => Keys.Multiply,
        86 => Keys.Subtract,
        87 => Keys.Add,
        88 => Keys.Enter,
        >= 89 and <= 97 => Keys.NumPad1 + (int)(s - 89),
        98 => Keys.NumPad0,
        99 => Keys.Decimal,
        100 => Keys.OemBackslash,
        101 => Keys.Apps,
        >= 104 and <= 115 => Keys.F13 + (int)(s - 104),
        224 or 228 => Keys.ControlKey,
        225 or 229 => Keys.ShiftKey,
        226 or 230 => Keys.Menu,
        227 => Keys.LWin,
        231 => Keys.RWin,
        _ => Keys.None,
    };

    /// <summary>Shift, Control and Alt of SDL's key modifiers (the GUI key is not a VL modifier, as on Windows).</summary>
    public static Keys Modifiers(ushort mod)
    {
        var keys = Keys.None;
        if ((mod & (Sdl.KMOD_LSHIFT | Sdl.KMOD_RSHIFT)) != 0)
            keys |= Keys.Shift;
        if ((mod & (Sdl.KMOD_LCTRL | Sdl.KMOD_RCTRL)) != 0)
            keys |= Keys.Control;
        if ((mod & (Sdl.KMOD_LALT | Sdl.KMOD_RALT)) != 0)
            keys |= Keys.Alt;
        return keys;
    }

    /// <summary>Keys WinForms also reports as a typed character (SDL's text input does not): Enter, Backspace, Tab, Escape.</summary>
    public static char TypedControlChar(Keys key) => key switch
    {
        Keys.Enter => '\r',
        Keys.Back => '\b',
        Keys.Tab => '\t',
        Keys.Escape => '\u001B',
        _ => '\0',
    };

    /// <summary>The VL button of an SDL button (1 left, 2 middle, 3 right, 4/5 back/forward).</summary>
    public static MouseButtons Button(byte button) => button switch
    {
        1 => MouseButtons.Left,
        2 => MouseButtons.Middle,
        3 => MouseButtons.Right,
        4 => MouseButtons.XButton1,
        5 => MouseButtons.XButton2,
        _ => MouseButtons.None,
    };
}
