using VL.Lib.IO;
using VL.Skia.Renderer.CrossPlatform.Input;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class KeyMappingTests
{
    [Theory]
    [InlineData(0x00, 'a', Keys.A)]
    [InlineData(0x06, 'z', Keys.Z)]
    [InlineData(0x06, 'y', Keys.Y)]   // German layout: the key at ANSI Z types y
    [InlineData(0x10, 'z', Keys.Z)]   // ... and the key at ANSI Y types z
    [InlineData(0x0C, 'a', Keys.A)]   // French layout: ANSI Q types a
    [InlineData(0x00, '\0', Keys.A)]  // no character: by position
    [InlineData(0x12, '1', Keys.D1)]
    [InlineData(0x12, '&', Keys.D1)]  // French digit row types & without Shift: still D1, by position
    [InlineData(0x1D, '0', Keys.D0)]
    [InlineData(0x53, '1', Keys.NumPad1)]
    [InlineData(0x52, '0', Keys.NumPad0)]
    [InlineData(0x5C, '9', Keys.NumPad9)]
    [InlineData(0x43, '*', Keys.Multiply)]
    [InlineData(0x4C, '\u0003', Keys.Return)]
    [InlineData(0x24, '\r', Keys.Return)]
    [InlineData(0x30, '\t', Keys.Tab)]
    [InlineData(0x31, ' ', Keys.Space)]
    [InlineData(0x33, '\u007F', Keys.Back)]
    [InlineData(0x75, '', Keys.Delete)]
    [InlineData(0x35, '\u001B', Keys.Escape)]
    [InlineData(0x7B, '', Keys.Left)]
    [InlineData(0x7C, '', Keys.Right)]
    [InlineData(0x7D, '', Keys.Down)]
    [InlineData(0x7E, '', Keys.Up)]
    [InlineData(0x73, '', Keys.Home)]
    [InlineData(0x77, '', Keys.End)]
    [InlineData(0x74, '', Keys.PageUp)]
    [InlineData(0x79, '', Keys.PageDown)]
    [InlineData(0x7A, '', Keys.F1)]
    [InlineData(0x78, '', Keys.F2)]
    [InlineData(0x67, '', Keys.F11)]
    [InlineData(0x6F, '', Keys.F12)]
    [InlineData(0x1B, '-', Keys.OemMinus)]
    [InlineData(0x18, '=', Keys.Oemplus)]
    [InlineData(0x2B, ',', Keys.Oemcomma)]
    [InlineData(0x2F, '.', Keys.OemPeriod)]
    [InlineData(0x32, '`', Keys.Oemtilde)]
    public void KeyCodes(int keyCode, char unmodified, Keys expected)
        => Assert.Equal(expected, KeyMapping.FromMacKeyCode((ushort)keyCode, unmodified));

    [Fact]
    public void UnknownKeyCodeIsNone() => Assert.Equal(Keys.None, KeyMapping.FromMacKeyCode(0x7F + 50));

    [Fact]
    public void Modifiers()
    {
        Assert.Equal(Keys.None, KeyMapping.ModifiersFromFlags(0));
        Assert.Equal(Keys.Shift, KeyMapping.ModifiersFromFlags(KeyMapping.FlagShift));
        Assert.Equal(Keys.Control, KeyMapping.ModifiersFromFlags(KeyMapping.FlagControl));
        Assert.Equal(Keys.Alt, KeyMapping.ModifiersFromFlags(KeyMapping.FlagOption));
        Assert.Equal(Keys.Control, KeyMapping.ModifiersFromFlags(KeyMapping.FlagCommand));
        Assert.Equal(Keys.Shift | Keys.Control | Keys.Alt,
            KeyMapping.ModifiersFromFlags(KeyMapping.FlagShift | KeyMapping.FlagCommand | KeyMapping.FlagOption | KeyMapping.FlagCapsLock));
    }

    [Fact]
    public void CommandCanBeItsOwnKey()
    {
        try
        {
            KeyMapping.CommandIsControl = false;
            Assert.Equal(Keys.None, KeyMapping.ModifiersFromFlags(KeyMapping.FlagCommand));
            Assert.True(KeyMapping.TryGetModifierKey(0x37, out var key, out _));
            Assert.Equal(Keys.LWin, key);
        }
        finally
        {
            KeyMapping.CommandIsControl = true;
        }
    }

    [Theory]
    [InlineData(0x38, Keys.ShiftKey, KeyMapping.DeviceLeftShift)]
    [InlineData(0x3C, Keys.ShiftKey, KeyMapping.DeviceRightShift)]
    [InlineData(0x3B, Keys.ControlKey, KeyMapping.DeviceLeftControl)]
    [InlineData(0x3E, Keys.ControlKey, KeyMapping.DeviceRightControl)]
    [InlineData(0x3A, Keys.Menu, KeyMapping.DeviceLeftOption)]
    [InlineData(0x3D, Keys.Menu, KeyMapping.DeviceRightOption)]
    [InlineData(0x37, Keys.ControlKey, KeyMapping.DeviceLeftCommand)]
    [InlineData(0x36, Keys.ControlKey, KeyMapping.DeviceRightCommand)]
    [InlineData(0x39, Keys.CapsLock, KeyMapping.FlagCapsLock)]
    public void ModifierKeys(int keyCode, Keys expected, ulong mask)
    {
        Assert.True(KeyMapping.TryGetModifierKey((ushort)keyCode, out var key, out var downMask));
        Assert.Equal(expected, key);
        Assert.Equal(mask, downMask);
    }

    [Fact]
    public void NotAModifierKey() => Assert.False(KeyMapping.TryGetModifierKey(0x00, out _, out _));

    [Theory]
    [InlineData('a', true, 'a')]
    [InlineData('Ä', true, 'Ä')]
    [InlineData('€', true, '€')]
    [InlineData('\u007F', true, '\b')]
    [InlineData('\u0003', true, '\r')]
    [InlineData('\r', true, '\r')]
    [InlineData('\t', true, '\t')]
    [InlineData('\u001B', true, '\u001B')]
    [InlineData('', false, '\0')]
    [InlineData('', false, '\0')]
    [InlineData('\u0001', false, '\0')]
    public void TypedCharacters(char c, bool typed, char expected)
    {
        Assert.Equal(typed, KeyMapping.TryGetTypedChar(c, out var result));
        if (typed)
            Assert.Equal(expected, result);
    }
}
