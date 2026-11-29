using VL.Lib.IO;

namespace VL.Skia.Renderer.CrossPlatform.Input;

/// <summary>
/// macOS virtual key codes (Carbon kVK_*, the same on every Mac keyboard) and modifier flags to VL's <see cref="Keys"/>
/// (the Windows virtual keys). Pure functions: unit-tested without AppKit.
/// </summary>
internal static class KeyMapping
{
    // NSEventModifierFlags
    public const ulong FlagCapsLock = 1 << 16;
    public const ulong FlagShift = 1 << 17;
    public const ulong FlagControl = 1 << 18;
    public const ulong FlagOption = 1 << 19;
    public const ulong FlagCommand = 1 << 20;
    public const ulong FlagNumericPad = 1 << 21;
    public const ulong FlagFunction = 1 << 23;

    // Device-dependent bits of the modifier flags (IOKit NX_DEVICE*KEYMASK): which side is down
    public const ulong DeviceLeftControl = 0x0001;
    public const ulong DeviceLeftShift = 0x0002;
    public const ulong DeviceRightShift = 0x0004;
    public const ulong DeviceLeftCommand = 0x0008;
    public const ulong DeviceRightCommand = 0x0010;
    public const ulong DeviceLeftOption = 0x0020;
    public const ulong DeviceRightOption = 0x0040;
    public const ulong DeviceRightControl = 0x2000;

    /// <summary>
    /// The Command key counts as Control (modifier and key code), so patches written for Windows (Ctrl+C, Ctrl+drag,
    /// ImGui shortcuts) work with the keys Mac users press. The physical Control key is Control as well.
    /// </summary>
    public static bool CommandIsControl { get; set; } = true;

    /// <summary>VL modifier keys (Shift, Control, Alt) from NSEvent modifier flags.</summary>
    public static Keys ModifiersFromFlags(ulong flags)
    {
        var keys = Keys.None;
        if ((flags & FlagShift) != 0)
            keys |= Keys.Shift;
        if ((flags & FlagControl) != 0 || (CommandIsControl && (flags & FlagCommand) != 0))
            keys |= Keys.Control;
        if ((flags & FlagOption) != 0)
            keys |= Keys.Alt;
        return keys;
    }

    /// <summary>
    /// The key behind a flagsChanged event (a modifier went down or up), the device bit that tells whether it is down
    /// now, and its generic VL key (ShiftKey, ControlKey, Menu, ...), as WinForms reports modifier keys.
    /// </summary>
    public static bool TryGetModifierKey(ushort keyCode, out Keys key, out ulong downMask)
    {
        (key, downMask) = keyCode switch
        {
            0x38 => (Keys.ShiftKey, DeviceLeftShift),
            0x3C => (Keys.ShiftKey, DeviceRightShift),
            0x3B => (Keys.ControlKey, DeviceLeftControl),
            0x3E => (Keys.ControlKey, DeviceRightControl),
            0x3A => (Keys.Menu, DeviceLeftOption),
            0x3D => (Keys.Menu, DeviceRightOption),
            0x37 => (CommandIsControl ? Keys.ControlKey : Keys.LWin, DeviceLeftCommand),
            0x36 => (CommandIsControl ? Keys.ControlKey : Keys.RWin, DeviceRightCommand),
            0x39 => (Keys.CapsLock, FlagCapsLock),
            _ => (Keys.None, 0UL),
        };
        return key != Keys.None;
    }

    /// <summary>The device bits of all physical keys behind a generic VL modifier key.</summary>
    public static ulong GroupMask(Keys key) => key switch
    {
        Keys.ShiftKey => DeviceLeftShift | DeviceRightShift,
        Keys.ControlKey => DeviceLeftControl | DeviceRightControl | (CommandIsControl ? DeviceLeftCommand | DeviceRightCommand : 0),
        Keys.Menu => DeviceLeftOption | DeviceRightOption,
        Keys.LWin => DeviceLeftCommand,
        Keys.RWin => DeviceRightCommand,
        _ => 0,
    };

    /// <summary>
    /// The VL key of a key event. Letters and digits follow the keyboard layout (as Windows virtual keys do): they come
    /// from the character the key types without modifiers. Everything else by position.
    /// </summary>
    /// <param name="keyCode">NSEvent keyCode</param>
    /// <param name="unmodified">first character of charactersIgnoringModifiers, or '\0'</param>
    public static Keys FromMacKeyCode(ushort keyCode, char unmodified = '\0')
    {
        if (!IsKeypad(keyCode))
        {
            var c = char.ToUpperInvariant(unmodified);
            if (c is >= 'A' and <= 'Z')
                return Keys.A + (c - 'A');
            if (c is >= '0' and <= '9' && IsDigitRowOrLetter(keyCode))
                return Keys.D0 + (c - '0');
        }
        return keyCode < s_byKeyCode.Length ? s_byKeyCode[keyCode] : Keys.None;
    }

    static bool IsKeypad(ushort keyCode) => keyCode is 0x41 or 0x43 or 0x45 or 0x47 or 0x4B or 0x4C or 0x4E or 0x51 or (>= 0x52 and <= 0x5C and not 0x5A);

    // Keys that type letters or digits on some layout (not the keypad, not function keys)
    static bool IsDigitRowOrLetter(ushort keyCode) => keyCode <= 0x32 && keyCode is not (0x24 or 0x30 or 0x31);

    static readonly Keys[] s_byKeyCode = BuildTable();

    static Keys[] BuildTable()
    {
        var t = new Keys[0x80];
        void K(int code, Keys key) => t[code] = key;
        // Letters (ANSI positions; layout-aware mapping above wins when the character is a letter)
        K(0x00, Keys.A); K(0x0B, Keys.B); K(0x08, Keys.C); K(0x02, Keys.D); K(0x0E, Keys.E); K(0x03, Keys.F);
        K(0x05, Keys.G); K(0x04, Keys.H); K(0x22, Keys.I); K(0x26, Keys.J); K(0x28, Keys.K); K(0x25, Keys.L);
        K(0x2E, Keys.M); K(0x2D, Keys.N); K(0x1F, Keys.O); K(0x23, Keys.P); K(0x0C, Keys.Q); K(0x0F, Keys.R);
        K(0x01, Keys.S); K(0x11, Keys.T); K(0x20, Keys.U); K(0x09, Keys.V); K(0x0D, Keys.W); K(0x07, Keys.X);
        K(0x10, Keys.Y); K(0x06, Keys.Z);
        // Digit row
        K(0x1D, Keys.D0); K(0x12, Keys.D1); K(0x13, Keys.D2); K(0x14, Keys.D3); K(0x15, Keys.D4);
        K(0x17, Keys.D5); K(0x16, Keys.D6); K(0x1A, Keys.D7); K(0x1C, Keys.D8); K(0x19, Keys.D9);
        // Punctuation (US positions, Windows OEM keys)
        K(0x18, Keys.Oemplus); K(0x1B, Keys.OemMinus); K(0x1E, Keys.OemCloseBrackets); K(0x21, Keys.OemOpenBrackets);
        K(0x27, Keys.OemQuotes); K(0x29, Keys.OemSemicolon); K(0x2A, Keys.OemPipe); K(0x2B, Keys.Oemcomma);
        K(0x2C, Keys.OemQuestion); K(0x2F, Keys.OemPeriod); K(0x32, Keys.Oemtilde); K(0x0A, Keys.OemBackslash);
        // Editing and navigation
        K(0x24, Keys.Return); K(0x30, Keys.Tab); K(0x31, Keys.Space); K(0x33, Keys.Back); K(0x35, Keys.Escape);
        K(0x75, Keys.Delete); K(0x72, Keys.Insert); K(0x73, Keys.Home); K(0x77, Keys.End); K(0x74, Keys.PageUp);
        K(0x79, Keys.PageDown); K(0x7B, Keys.Left); K(0x7C, Keys.Right); K(0x7D, Keys.Down); K(0x7E, Keys.Up);
        // Modifiers (key events for them come as flagsChanged; see TryGetModifierKey)
        K(0x38, Keys.ShiftKey); K(0x3C, Keys.ShiftKey); K(0x3B, Keys.ControlKey); K(0x3E, Keys.ControlKey);
        K(0x3A, Keys.Menu); K(0x3D, Keys.Menu); K(0x37, Keys.LWin); K(0x36, Keys.RWin); K(0x39, Keys.CapsLock);
        // Function keys
        K(0x7A, Keys.F1); K(0x78, Keys.F2); K(0x63, Keys.F3); K(0x76, Keys.F4); K(0x60, Keys.F5); K(0x61, Keys.F6);
        K(0x62, Keys.F7); K(0x64, Keys.F8); K(0x65, Keys.F9); K(0x6D, Keys.F10); K(0x67, Keys.F11); K(0x6F, Keys.F12);
        K(0x69, Keys.F13); K(0x6B, Keys.F14); K(0x71, Keys.F15); K(0x6A, Keys.F16); K(0x40, Keys.F17);
        K(0x4F, Keys.F18); K(0x50, Keys.F19); K(0x5A, Keys.F20);
        // Keypad
        K(0x52, Keys.NumPad0); K(0x53, Keys.NumPad1); K(0x54, Keys.NumPad2); K(0x55, Keys.NumPad3);
        K(0x56, Keys.NumPad4); K(0x57, Keys.NumPad5); K(0x58, Keys.NumPad6); K(0x59, Keys.NumPad7);
        K(0x5B, Keys.NumPad8); K(0x5C, Keys.NumPad9); K(0x41, Keys.Decimal); K(0x43, Keys.Multiply);
        K(0x45, Keys.Add); K(0x4B, Keys.Divide); K(0x4E, Keys.Subtract); K(0x4C, Keys.Return); K(0x51, Keys.Oemplus);
        K(0x47, Keys.Clear);
        // Media
        K(0x48, Keys.VolumeUp); K(0x49, Keys.VolumeDown); K(0x4A, Keys.VolumeMute);
        return t;
    }

    /// <summary>
    /// A character typed by a key, as WinForms' KeyPress reports it, or false for none: AppKit's private-use
    /// characters for arrows and function keys (U+F700..U+F8FF) are dropped, Delete (0x7F) becomes Backspace,
    /// Enter (0x03) becomes Return.
    /// </summary>
    public static bool TryGetTypedChar(char c, out char typed)
    {
        typed = c switch
        {
            '\u007F' => '\b',
            '\u0003' => '\r',
            _ => c,
        };
        if (typed is >= '' and <= '')
            return false;
        if (typed < ' ' && typed is not ('\b' or '\r' or '\t' or '\u001B'))
            return false;
        return true;
    }
}
