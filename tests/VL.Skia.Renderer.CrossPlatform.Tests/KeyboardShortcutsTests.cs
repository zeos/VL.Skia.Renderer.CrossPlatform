using System.Reactive.Linq;
using Stride.Core.Mathematics;
using VL.Core.Commands;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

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

    sealed class Command(bool enabled) : ICommand
    {
        public int Runs;
        public bool IsEnabled => enabled;
        public void Execute() => Runs++;
    }

    sealed class Commands(Dictionary<Keys, ICommand> bindings) : ICommandList
    {
        public bool TryGetCommand(Keys keys, out ICommand command) => bindings.TryGetValue(keys, out command!);
    }

    static KeyDownNotification Down(Keys key, Keys modifiers, object sender) => new(key, modifiers, sender);
    static KeyUpNotification Up(Keys key, Keys modifiers, object sender) => new(key, modifiers, sender);

    [Fact]
    public void CtrlTTogglesAlwaysOnTopAndF11OrAltEnterFullScreen()
    {
        var window = new FakeWindow();
        var shortcuts = new KeyboardShortcuts();
        var t = Down(Keys.T, Keys.Control, window);
        Assert.True(shortcuts.Handle(window, t, true));
        Assert.True(t.Handled); // the layer does not get it
        Assert.True(window.AlwaysOnTop);
        Assert.True(shortcuts.Handle(window, Up(Keys.T, Keys.Control, window), true)); // its key up neither
        Assert.True(window.AlwaysOnTop);
        Assert.True(shortcuts.Handle(window, Down(Keys.T, Keys.Control, window), true));
        Assert.False(window.AlwaysOnTop);
        Assert.True(shortcuts.Handle(window, Down(Keys.F11, Keys.None, window), true));
        Assert.True(window.FullScreen);
        Assert.True(shortcuts.Handle(window, Down(Keys.Enter, Keys.Alt, window), true));
        Assert.False(window.FullScreen);

        // Not shortcuts: for the layer
        foreach (var (key, modifiers) in new[] { (Keys.T, Keys.None), (Keys.T, Keys.Control | Keys.Shift), (Keys.F11, Keys.Control), (Keys.Enter, Keys.None) })
        {
            var n = Down(key, modifiers, window);
            Assert.False(shortcuts.Handle(window, n, true));
            Assert.False(n.Handled);
        }
        // Enable Keyboard Shortcuts off: none of them
        Assert.False(shortcuts.Handle(window, Down(Keys.T, Keys.Control, window), false));
        Assert.False(shortcuts.Handle(window, Down(Keys.F11, Keys.None, window), false));
        Assert.False(window.AlwaysOnTop);
        Assert.False(window.FullScreen);
    }

    [Fact]
    public void CommandsComeFirstAndWorkWithoutTheShortcuts()
    {
        var window = new FakeWindow();
        var save = new Command(enabled: true);
        var off = new Command(enabled: false);
        var f11 = new Command(enabled: true);
        var shortcuts = new KeyboardShortcuts
        {
            Commands = new Commands(new() { [Keys.S | Keys.Control] = save, [Keys.D] = off, [Keys.F11] = f11 }),
        };
        var n = Down(Keys.S, Keys.Control, window);
        Assert.True(shortcuts.Handle(window, n, enableShortcuts: false));
        Assert.True(n.Handled);
        Assert.Equal(1, save.Runs);
        Assert.True(shortcuts.Handle(window, Up(Keys.S, Keys.Control, window), false)); // taken, not run again
        Assert.Equal(1, save.Runs);
        Assert.True(shortcuts.Handle(window, Down(Keys.D, Keys.None, window), false)); // disabled: taken, not run
        Assert.Equal(0, off.Runs);
        Assert.True(shortcuts.Handle(window, Down(Keys.F11, Keys.None, window), true)); // the patch's F11 wins
        Assert.Equal(1, f11.Runs);
        Assert.False(window.FullScreen);
        Assert.False(shortcuts.Handle(window, Down(Keys.S, Keys.None, window), true));
        Assert.False(shortcuts.Handle(window, new KeyPressNotification('s', Keys.None, window), true)); // typed text: the layer's
    }

    [Fact]
    public void CtrlTWritesBackIntoTheAlwaysOnTopChannel()
    {
        var window = new FakeWindow();
        var channel = VL.Lib.Reactive.Channel.Create(false);
        var shortcuts = new KeyboardShortcuts { AlwaysOnTop = channel };
        Assert.True(shortcuts.Handle(window, Down(Keys.T, Keys.Control, window), true));
        Assert.True(window.AlwaysOnTop);
        Assert.True(channel.Value); // the patch sees it
        Assert.True(shortcuts.Handle(window, Down(Keys.T, Keys.Control, window), true));
        Assert.False(window.AlwaysOnTop);
        Assert.False(channel.Value);
    }

    [Fact]
    public void CtrlOneShowsThePatchInTheEditor()
    {
        var window = new FakeWindow();
        var shown = 0;
        var shortcuts = new KeyboardShortcuts();
        Assert.False(shortcuts.Handle(window, Down(Keys.D1, Keys.Control, window), true)); // export: no patch to show
        shortcuts.ShowPatch = () => shown++;
        Assert.True(shortcuts.Handle(window, Down(Keys.D1, Keys.Control, window), true));
        Assert.Equal(1, shown);
        Assert.False(shortcuts.Handle(window, Down(Keys.D1, Keys.Control, window), false));
        Assert.Equal(1, shown);
    }

    [Fact]
    public void EditorCommandsAreTheQuadMenusAsInVLSkia()
    {
        // The editor's command list as vvvv's: the quad menu's shortcuts (Save All is Ctrl+Alt+S), not the active
        // document's Save (Ctrl+S), so Ctrl+S goes to the layer as in VL.Skia's Renderer
        var window = new FakeWindow();
        var saveAll = new Command(true);
        var editor = new Commands(new() { [Keys.S | Keys.Control | Keys.Alt] = saveAll });
        var shortcuts = new KeyboardShortcuts { EditorCommands = () => editor };
        var ctrlS = Down(Keys.S, Keys.Control, window);
        Assert.False(shortcuts.Handle(window, ctrlS, true));
        Assert.False(ctrlS.Handled);
        Assert.True(shortcuts.Handle(window, Down(Keys.S, Keys.Control | Keys.Alt, window), true));
        Assert.True(shortcuts.Handle(window, Up(Keys.S, Keys.Control | Keys.Alt, window), true));
        Assert.Equal(1, saveAll.Runs);
        Assert.False(shortcuts.Handle(window, Down(Keys.S, Keys.Control | Keys.Alt, window), false)); // shortcuts off
        Assert.Equal(1, saveAll.Runs);

        // The patch's commands and the renderer's own come first
        var patch = new Command(true);
        shortcuts.Commands = new Commands(new() { [Keys.S | Keys.Control | Keys.Alt] = patch });
        var onTop = new Command(true);
        editor = new Commands(new() { [Keys.T | Keys.Control] = onTop, [Keys.S | Keys.Control | Keys.Alt] = saveAll });
        Assert.True(shortcuts.Handle(window, Down(Keys.S, Keys.Control | Keys.Alt, window), true));
        Assert.True(shortcuts.Handle(window, Down(Keys.T, Keys.Control, window), true));
        Assert.Equal(1, patch.Runs);
        Assert.Equal(1, saveAll.Runs);
        Assert.Equal(0, onTop.Runs);
        Assert.True(window.AlwaysOnTop);
    }

    [Fact]
    public void NoEditorNoEditorCommands()
    {
        var window = new FakeWindow();
        var shortcuts = new KeyboardShortcuts { EditorCommands = () => null }; // an export
        Assert.False(shortcuts.Handle(window, Down(Keys.S, Keys.Control | Keys.Alt, window), true));
    }
}
