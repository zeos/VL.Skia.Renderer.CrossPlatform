using VL.Core.Commands;
using VL.Lang.PublicAPI;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Lib.Reactive;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// The keys a renderer window handles before the layer, as VL.Skia's Renderer: first the patch's Commands, then (with
/// Enable Keyboard Shortcuts) the renderer's own shortcuts and the editor's commands (<see cref="SessionNodes.DevCommands"/>,
/// none in an export). A key bound to a command never reaches the layer, also its key up. Main thread.
/// <para>Own shortcuts: F11 or Alt+Enter full screen, Ctrl+T Always On Top (macOS: Cmd+T, as Command counts as
/// Control), Ctrl+1 or the editor's "one up" key: show the patch of the node (editor only), Ctrl+2 (macOS: Cmd+2) a
/// screenshot onto the clipboard, Shift+Ctrl+2 (macOS: Shift+Cmd+2) into a file, F2 the performance meter.</para>
/// <para>The editor's commands are the shortcuts of its quad menu (the editor's ICommandList searches only that menu):
/// Ctrl+Alt+S Save All, Ctrl+N, Ctrl+O, the editor's windows, Quit. Ctrl+S (Save) is in the active document's menu,
/// not in the quad menu, so neither VL.Skia's Renderer nor this one saves with it; it goes to the layer
/// (VL.Skia 2026.8.0-0399 and -0439: SkiaRendererNode, CommandService.TryGetCommand, NavigationMenuProvider).</para>
/// </summary>
internal sealed class KeyboardShortcuts
{
    /// <summary>The Commands pin.</summary>
    public ICommandList? Commands { get; set; }

    /// <summary>The Always On Top pin: Ctrl+T writes into it (and the window follows it).</summary>
    public IChannel<bool>? AlwaysOnTop { get; set; }

    /// <summary>The editor's commands, after the patch's and the renderer's own; null in an export.</summary>
    public Func<ICommandList?> EditorCommands { get; set; } = () => SessionNodes.DevCommands;

    /// <summary>Shows the patch the renderer node is in (editor only); null: no such shortcut.</summary>
    public Action? ShowPatch { get; set; }

    /// <summary>Ctrl+2 (macOS: Cmd+2): a screenshot onto the clipboard (false), with Shift into a file (true), as
    /// VL.Skia's Renderer; null: no such shortcut.</summary>
    public Action<bool>? Screenshot { get; set; }

    /// <summary>F2: the performance meter on or off, as VL.Skia's Renderer; null: no such shortcut.</summary>
    public Action? TogglePerfMeter { get; set; }

    /// <summary>Handles <paramref name="n"/> if a command or shortcut is bound to its key; true then (and Handled).</summary>
    public bool Handle(SkiaWindow window, INotification n, bool enableShortcuts)
    {
        if (n is not KeyCodeNotification k)
            return false;
        var handled = TryExecute(Commands, k)
            || (enableShortcuts && (Own(window, k) || TryExecute(EditorCommands(), k)));
        if (handled)
            n.Handled = true;
        return handled;
    }

    /// <summary>As VL.Core.Commands' CommandList.TryExecute: a bound key is taken (down and up), its command runs on
    /// key down when enabled.</summary>
    static bool TryExecute(ICommandList? list, KeyCodeNotification k)
    {
        if (list == null || !list.TryGetCommand(k.KeyData, out var command))
            return false;
        if (k.IsKeyDown && command.IsEnabled)
            command.Execute();
        return true;
    }

    bool Own(SkiaWindow window, KeyCodeNotification k)
    {
        var key = k.KeyData;
        if (key == Keys.F11 || key == (Keys.Enter | Keys.Alt))
        {
            if (k.IsKeyDown)
                window.FullScreen = !window.FullScreen;
            return true;
        }
        if (key == (Keys.T | Keys.Control))
        {
            if (k.IsKeyDown)
            {
                window.AlwaysOnTop = !window.AlwaysOnTop;
                if (AlwaysOnTop != null)
                    AlwaysOnTop.Value = window.AlwaysOnTop; // what the window really is (Wayland: never on top) into the patch's channel
            }
            return true;
        }
        if (Screenshot != null && (key == (Keys.D2 | Keys.Control) || key == (Keys.D2 | Keys.Control | Keys.Shift)))
        {
            if (k.IsKeyDown)
                Screenshot((key & Keys.Shift) != 0);
            return true;
        }
        if (TogglePerfMeter != null && key == Keys.F2)
        {
            if (k.IsKeyDown)
                TogglePerfMeter();
            return true;
        }
        if (ShowPatch != null && (key == (Keys.D1 | Keys.Control) || (SessionNodes.OneUp != Keys.None && key == SessionNodes.OneUp)))
        {
            if (k.IsKeyDown)
                ShowPatch();
            return true;
        }
        return false;
    }
}
