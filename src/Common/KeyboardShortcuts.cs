using VL.Lib.IO;
using VL.Lib.IO.Notifications;

namespace VL.Skia.CrossPlatform;

/// <summary>
/// The renderer's own shortcuts (Enable Keyboard Shortcuts), as VL.Skia's Renderer has them: F11 or Alt+Enter toggle
/// full screen, Ctrl+T toggles Always On Top (on macOS Cmd+T, as Command counts as Control). Handled shortcuts do not
/// reach the layer.
/// </summary>
internal static class KeyboardShortcuts
{
    /// <summary>Handles <paramref name="n"/> if it is one of the shortcuts; true then.</summary>
    public static bool Handle(SkiaWindow window, INotification n)
    {
        if (n is not KeyDownNotification k)
            return false;
        if ((k.KeyCode == Keys.F11 && k.ModifierKeys == Keys.None) || (k.KeyCode == Keys.Enter && k.ModifierKeys == Keys.Alt))
            window.FullScreen = !window.FullScreen;
        else if (k.KeyCode == Keys.T && k.ModifierKeys == Keys.Control)
            window.AlwaysOnTop = !window.AlwaysOnTop;
        else
            return false;
        n.Handled = true;
        return true;
    }
}
