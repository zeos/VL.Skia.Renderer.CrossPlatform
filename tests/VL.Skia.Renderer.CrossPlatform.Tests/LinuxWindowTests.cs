using System.Reactive.Linq;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Skia.Renderer.CrossPlatform.Linux;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

/// <summary>Key mapping of the Linux window (any system).</summary>
public class LinuxKeysTests
{
    [Theory]
    [InlineData('a', 4u, Keys.A)]
    [InlineData('z', 29u, Keys.Z)]
    [InlineData('y', 29u, Keys.Y)]      // German layout: the key at Z's place types y
    [InlineData('0', 39u, Keys.D0)]
    [InlineData('7', 36u, Keys.D7)]
    [InlineData(0x4000003Au, 58u, Keys.F1)]
    [InlineData(0x40000045u, 69u, Keys.F12)]
    [InlineData(13u, 40u, Keys.Enter)]
    [InlineData(27u, 41u, Keys.Escape)]
    [InlineData(8u, 42u, Keys.Back)]
    [InlineData(' ', 44u, Keys.Space)]
    [InlineData(0x4000004Fu, 79u, Keys.Right)]
    [InlineData(0x40000052u, 82u, Keys.Up)]
    [InlineData(0x400000E1u, 225u, Keys.ShiftKey)]
    [InlineData(0x400000E4u, 228u, Keys.ControlKey)]
    [InlineData(0x400000E6u, 230u, Keys.Menu)]
    [InlineData(0x400000E3u, 227u, Keys.LWin)]
    [InlineData(0x40000059u, 89u, Keys.NumPad1)]
    [InlineData(0x40000062u, 98u, Keys.NumPad0)]
    [InlineData(0x40000058u, 88u, Keys.Enter)]
    [InlineData('-', 45u, Keys.OemMinus)]
    public void MapsKeys(uint keycode, uint scancode, Keys expected) => Assert.Equal(expected, LinuxKeys.FromSdl(keycode, scancode));

    [Theory]
    [InlineData(true, true, null, 2f, "12")]   // WSLg on Wayland at 200 %: a 24 px buffer, shown as it is
    [InlineData(true, true, "", 2f, "12")]
    [InlineData(true, true, null, 1.5f, "16")] // 150 %
    [InlineData(true, true, null, 3f, "8")]    // 300 %
    [InlineData(true, true, null, 1f, null)]   // 100 %: nothing to correct
    [InlineData(true, true, "32", 2f, null)]   // the user's size wins
    [InlineData(false, true, null, 2f, null)]  // WSLg on X11: unchanged
    [InlineData(true, false, null, 2f, null)]  // a real Wayland desktop: unchanged
    public void ScalesTheCursorDownOnlyUnderWslgOnWayland(bool wayland, bool wsl, string? user, float density, string? expected) =>
        Assert.Equal(expected, LinuxApplication.WslCursorSize(wayland, wsl, user, density));

    [Theory]
    [InlineData(null, null, "wayland-0", null, "wayland,x11")]        // a Wayland session (also WSLg): Wayland first, X11 if it fails
    [InlineData(null, null, "wayland-0", ":0", "wayland,x11")]
    [InlineData(null, null, null, ":0", null)]                         // X11 only: SDL's order
    [InlineData(null, null, "", ":0", null)]
    [InlineData(null, null, null, null, "kmsdrm,offscreen")]           // no display server: the console, else off-screen on the GPU
    [InlineData(null, null, "", "", "kmsdrm,offscreen")]
    [InlineData("x11", null, "wayland-0", null, null)]                 // the user's choice wins
    [InlineData("wayland", null, "wayland-0", null, null)]
    [InlineData(null, "x11", "wayland-0", null, null)]                 // also the older variable
    [InlineData("offscreen", null, null, null, null)]
    public void PrefersWaylandUnlessADriverIsSet(string? hint, string? legacy, string? waylandDisplay, string? x11Display, string? expected) =>
        Assert.Equal(expected, LinuxApplication.PreferredVideoDrivers(hint, legacy, waylandDisplay, x11Display));

    [Fact]
    public void MapsModifiersAndButtons()
    {
        Assert.Equal(Keys.Shift | Keys.Control, LinuxKeys.Modifiers(Sdl.KMOD_RSHIFT | Sdl.KMOD_LCTRL));
        Assert.Equal(Keys.Alt, LinuxKeys.Modifiers(Sdl.KMOD_LALT | Sdl.KMOD_CAPS | Sdl.KMOD_LGUI));
        Assert.Equal(MouseButtons.Left, LinuxKeys.Button(1));
        Assert.Equal(MouseButtons.Middle, LinuxKeys.Button(2));
        Assert.Equal(MouseButtons.Right, LinuxKeys.Button(3));
        Assert.Equal(MouseButtons.XButton2, LinuxKeys.Button(5));
        Assert.Equal('\r', LinuxKeys.TypedControlChar(Keys.Enter));
        Assert.Equal('\0', LinuxKeys.TypedControlChar(Keys.A));
    }
}

/// <summary>
/// The Linux window itself, with SDL's offscreen video driver (EGL without a display: nothing appears), events pushed
/// into SDL's queue as a window system would send them. Linux only.
/// </summary>
[Collection("SDL")] // one SDL, one main thread: not in parallel
public class LinuxWindowTests
{
    static readonly object s_app = new();

    static LinuxWindowTests()
    {
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER") == null)
            Environment.SetEnvironmentVariable("SDL_VIDEO_DRIVER", "offscreen");
    }

    static unsafe void Push(uint type, Action<IntPtr> fill)
    {
        var e = new Sdl.Event { Type = type };
        fill((IntPtr)(&e));
        Assert.True(Sdl.SDL_PushEvent(&e), Sdl.Error());
    }

    static unsafe void Set<T>(IntPtr e, int offset, T value) where T : unmanaged => *(T*)((byte*)e + offset) = value;

    [Fact]
    public void DrawsWithGlAndPresents()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 320, 200), "test");
        LinuxApplication.Pump();
        window.Update();
        Assert.Equal(new Int2(320, 200), window.SizeInPixels);
        Assert.False(string.IsNullOrEmpty(window.Gpu.Renderer));
        var surface = window.BeginFrame()!;
        Assert.NotNull(surface);
        surface.Canvas.Clear(SKColors.Red);
        surface.Canvas.Flush();
        var info = new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixel = new byte[4];
        unsafe
        {
            fixed (byte* p = pixel)
                Assert.True(surface.ReadPixels(info, (IntPtr)p, 4, 10, 10));
        }
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, pixel);
        window.EndFrame();
        Assert.Same(surface, window.BeginFrame()); // the same surface while the size stays
        window.EndFrame();
    }

    [Fact]
    public void AFrameAllocatesNothing()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 200, 100), "test");
        using var paint = new SKPaint { Color = SKColors.Orange };
        void Frame()
        {
            LinuxApplication.Pump();
            window.Update();
            window.BeginFrame()!.Canvas.DrawRect(0, 0, 50, 50, paint);
            window.EndFrame();
        }
        for (int i = 0; i < 4; i++)
            Frame();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            Frame();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void TranslatesMouseKeysTextAndTouch()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 200, 100), "test");
        var received = new List<INotification>();
        using var _ = window.Notifications.Subscribe(received.Add);
        var id = window.Id;
        Push(Sdl.EVENT_WINDOW_FOCUS_GAINED, e => Set(e, Sdl.WindowId, id));
        Push(Sdl.EVENT_MOUSE_MOTION, e => { Set(e, Sdl.WindowId, id); Set(e, Sdl.MotionX, 20f); Set(e, Sdl.MotionY, 30f); });
        Push(Sdl.EVENT_MOUSE_BUTTON_DOWN, e => { Set(e, Sdl.WindowId, id); Set<byte>(e, Sdl.ButtonButton, 1); Set(e, Sdl.ButtonX, 20f); Set(e, Sdl.ButtonY, 30f); });
        Push(Sdl.EVENT_MOUSE_BUTTON_UP, e => { Set(e, Sdl.WindowId, id); Set<byte>(e, Sdl.ButtonButton, 1); Set(e, Sdl.ButtonX, 21f); Set(e, Sdl.ButtonY, 31f); });
        Push(Sdl.EVENT_MOUSE_WHEEL, e => { Set(e, Sdl.WindowId, id); Set(e, Sdl.WheelY, 1f); Set(e, Sdl.WheelMouseX, 20f); Set(e, Sdl.WheelMouseY, 30f); });
        Push(Sdl.EVENT_KEY_DOWN, e => { Set(e, Sdl.WindowId, id); Set(e, Sdl.KeyKeycode, (uint)'a'); Set(e, Sdl.KeyScancode, 4u); Set(e, Sdl.KeyMod, Sdl.KMOD_LSHIFT); });
        Push(Sdl.EVENT_KEY_UP, e => { Set(e, Sdl.WindowId, id); Set(e, Sdl.KeyKeycode, (uint)'a'); Set(e, Sdl.KeyScancode, 4u); });
        Push(Sdl.EVENT_KEY_DOWN, e => { Set(e, Sdl.WindowId, id); Set(e, Sdl.KeyKeycode, 13u); Set(e, Sdl.KeyScancode, 40u); });
        Push(Sdl.EVENT_FINGER_DOWN, e => { Set(e, Sdl.FingerWindowId, id); Set(e, Sdl.FingerId, 77L); Set(e, Sdl.FingerX, 0.5f); Set(e, Sdl.FingerY, 0.5f); });
        Push(Sdl.EVENT_FINGER_MOTION, e => { Set(e, Sdl.FingerWindowId, id); Set(e, Sdl.FingerId, 77L); Set(e, Sdl.FingerX, 0.25f); Set(e, Sdl.FingerY, 0.5f); });
        Push(Sdl.EVENT_FINGER_DOWN, e => { Set(e, Sdl.FingerWindowId, id); Set(e, Sdl.FingerId, 78L); Set(e, Sdl.FingerX, 0.1f); Set(e, Sdl.FingerY, 0.1f); });
        Push(Sdl.EVENT_FINGER_CANCELED, e => { Set(e, Sdl.FingerWindowId, id); Set(e, Sdl.FingerId, 77L); Set(e, Sdl.FingerX, 0.25f); Set(e, Sdl.FingerY, 0.5f); });
        LinuxApplication.Pump();

        var down = Assert.Single(received.OfType<MouseDownNotification>());
        Assert.Equal(MouseButtons.Left, down.Buttons);
        Assert.Equal(new Vector2(20, 30), down.Position);
        Assert.Single(received.OfType<MouseUpNotification>());
        Assert.Equal(120, Assert.Single(received.OfType<MouseWheelNotification>()).WheelDelta);
        var keyDown = received.OfType<KeyDownNotification>().First();
        Assert.Equal(Keys.A, keyDown.KeyCode);
        Assert.Equal(Keys.Shift, keyDown.ModifierKeys);
        Assert.Contains(received.OfType<KeyUpNotification>(), k => k.KeyCode == Keys.A);
        Assert.Contains(received.OfType<KeyPressNotification>(), k => k.KeyChar == '\r');

        var touches = received.OfType<TouchNotification>().ToList();
        Assert.Equal(4, touches.Count);
        Assert.True(touches[0].IsTouchDown && touches[0].Primary);
        Assert.Equal(new Vector2(100, 50), touches[0].Position);
        Assert.True(touches[1].IsTouchMove);
        Assert.Equal(new Vector2(50, 50), touches[1].Position);
        Assert.True(touches[2].IsTouchDown && !touches[2].Primary);
        Assert.True(touches[3].IsTouchUp && touches[3].Id == touches[0].Id); // the canceled contact ends

        // Focus loss: the other contact gets its TouchUp too
        received.Clear();
        Push(Sdl.EVENT_WINDOW_FOCUS_LOST, e => Set(e, Sdl.WindowId, id));
        LinuxApplication.Pump();
        var up = Assert.Single(received.OfType<TouchNotification>());
        Assert.True(up.IsTouchUp && up.Id == touches[2].Id);
    }

    [Fact]
    public unsafe void ATextEventOfAnyLengthArrivesWhole()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 100, 100), "test");
        var received = new List<INotification>();
        using var _ = window.Notifications.Subscribe(received.Add);
        var id = window.Id;
        // a long input method commit: 2- and 3-byte characters across the 64-char pieces, a 4-byte one (a surrogate pair)
        var text = "a" + new string('ä', 40) + new string('日', 50) + "\U0001F600" + "z";
        var bytes = System.Text.Encoding.UTF8.GetBytes(text + "\0");
        var memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(bytes.Length);
        try
        {
            System.Runtime.InteropServices.Marshal.Copy(bytes, 0, memory, bytes.Length);
            Push(Sdl.EVENT_TEXT_INPUT, e => { Set(e, Sdl.WindowId, id); Set(e, Sdl.TextText, memory); });
            LinuxApplication.Pump();
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(memory);
        }
        Assert.Equal(text, new string(received.OfType<KeyPressNotification>().Select(k => k.KeyChar).ToArray()));
    }

    [Fact]
    public void MinimizeAndHideEndTheContactsWithoutAFocusLoss()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 100, 100), "test");
        var received = new List<INotification>();
        using var _ = window.Notifications.Subscribe(received.Add);
        var id = window.Id;
        foreach (var hide in new[] { Sdl.EVENT_WINDOW_MINIMIZED, Sdl.EVENT_WINDOW_HIDDEN })
        {
            received.Clear();
            Push(Sdl.EVENT_FINGER_DOWN, e => { Set(e, Sdl.FingerWindowId, id); Set(e, Sdl.FingerId, 5L); Set(e, Sdl.FingerX, 0.5f); Set(e, Sdl.FingerY, 0.5f); });
            Push(hide, e => Set(e, Sdl.WindowId, id));
            LinuxApplication.Pump();
            var touches = received.OfType<TouchNotification>().ToList();
            Assert.Equal(2, touches.Count);
            Assert.True(touches[0].IsTouchDown);
            Assert.True(touches[1].IsTouchUp && touches[1].Id == touches[0].Id);
            Assert.Empty(received.OfType<LostFocusNotification>());
            Push(Sdl.EVENT_WINDOW_RESTORED, e => Set(e, Sdl.WindowId, id));
            LinuxApplication.Pump();
        }
    }

    [Fact]
    public void SeveralWindowsShareTheContextAndGetTheirOwnInput()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var first = new LinuxWindow(s_app, new RectangleF(0, 0, 200, 100), "first");
        using var second = new LinuxWindow(s_app, new RectangleF(0, 0, 300, 150), "second");
        Assert.Same(first.Gpu, second.Gpu);
        Assert.NotEqual(first.Id, second.Id);
        Assert.True(LinuxApplication.IsVSyncWindow(first));
        Assert.False(LinuxApplication.IsVSyncWindow(second));

        var toFirst = new List<INotification>();
        var toSecond = new List<INotification>();
        using var a = first.Notifications.Subscribe(toFirst.Add);
        using var b = second.Notifications.Subscribe(toSecond.Add);
        var id = second.Id;
        Push(Sdl.EVENT_MOUSE_BUTTON_DOWN, e => { Set(e, Sdl.WindowId, id); Set<byte>(e, Sdl.ButtonButton, 3); Set(e, Sdl.ButtonX, 5f); Set(e, Sdl.ButtonY, 6f); });
        LinuxApplication.Pump();
        Assert.Empty(toFirst.OfType<MouseDownNotification>());
        Assert.Equal(MouseButtons.Right, Assert.Single(toSecond.OfType<MouseDownNotification>()).Buttons);

        // Both draw in one frame; an image of one draws in the other (one GRContext)
        var s1 = first.BeginFrame()!;
        s1.Canvas.Clear(SKColors.Blue);
        using var image = s1.Snapshot();
        first.EndFrame();
        var s2 = second.BeginFrame()!;
        s2.Canvas.Clear(SKColors.Black);
        s2.Canvas.DrawImage(image, 0, 0);
        s2.Canvas.Flush();
        var pixel = new byte[4];
        unsafe
        {
            fixed (byte* p = pixel)
                Assert.True(s2.ReadPixels(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Premul), (IntPtr)p, 4, 10, 10));
        }
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixel);
        second.EndFrame();

        // The first one closed: the second one waits for the display now
        first.Close();
        Assert.True(LinuxApplication.IsVSyncWindow(second));
    }

    [Fact]
    public void CloseHidesAndShowOpensAgain()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 100, 100), "test");
        var id = window.Id;
        Push(Sdl.EVENT_WINDOW_CLOSE_REQUESTED, e => Set(e, Sdl.WindowId, id));
        LinuxApplication.Pump();
        Assert.False(window.IsOpen);
        Assert.Null(window.BeginFrame());
        window.Show();
        Assert.True(window.IsOpen);
    }

    [Fact]
    public void AlwaysOnTopAndItsShortcut()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 100, 100), "test");
        Assert.False(window.AlwaysOnTop);
        window.AlwaysOnTop = true;
        Assert.True(window.AlwaysOnTop);
        Assert.True(new KeyboardShortcuts().Handle(window, new KeyDownNotification(Keys.T, Keys.Control, window), true));
        Assert.False(window.AlwaysOnTop);
        Assert.True(new KeyboardShortcuts().Handle(window, new KeyDownNotification(Keys.F11, Keys.None, window), true));
        Assert.True(window.FullScreen);
        window.FullScreen = false;
    }

    [Fact]
    public void FullScreenIsBorderlessAndWindowedGetsItsDecorationBack()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 100, 100), "test");
        Assert.False(window.DecorationSwitch); // the offscreen driver: as on X11, nothing changes
        window.FullScreen = true;
        Assert.False(window.IsBorderless);
        window.FullScreen = false;
        window.DecorationSwitch = true;        // as on Wayland
        Assert.False(window.IsBorderless);
        for (int i = 0; i < 3; i++)
        {
            window.FullScreen = true;
            Assert.True(window.FullScreen);
            Assert.True(window.IsBorderless);
            window.FullScreen = false;
            Assert.False(window.FullScreen);
            Assert.False(window.IsBorderless);
        }
        // the window manager makes it full screen and back (SDL's events)
        var id = window.Id;
        Push(Sdl.EVENT_WINDOW_ENTER_FULLSCREEN, e => Set(e, Sdl.WindowId, id));
        LinuxApplication.Pump();
        Assert.True(window.FullScreen);
        Assert.True(window.IsBorderless);
        Push(Sdl.EVENT_WINDOW_LEAVE_FULLSCREEN, e => Set(e, Sdl.WindowId, id));
        LinuxApplication.Pump();
        Assert.False(window.FullScreen);
        Assert.False(window.IsBorderless);
    }

    [Fact]
    public void CloseDestroysTheWindowOnWaylandAndShowMakesItAgain()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 120, 80), "test");
        Assert.False(window.DestroyOnClose); // the offscreen driver: hidden, as on X11
        window.DestroyOnClose = true;        // as on Wayland
        Assert.NotNull(window.BeginFrame());
        window.EndFrame();
        var id = window.Id;
        Push(Sdl.EVENT_WINDOW_CLOSE_REQUESTED, e => Set(e, Sdl.WindowId, id));
        LinuxApplication.Pump();
        Assert.False(window.IsOpen);
        Assert.False(window.HasNativeWindow);
        Assert.Null(window.BeginFrame());
        window.Title = "while closed";
        window.FullScreen = true;            // nothing to do without a window, no crash
        Assert.False(window.FullScreen);
        Assert.Equal(120, window.ClientBounds.Width);
        window.Show();
        Assert.True(window.IsOpen);
        Assert.True(window.HasNativeWindow);
        Assert.NotEqual(id, window.Id);
        Assert.Equal(120, window.ClientBounds.Width);
        Assert.NotNull(window.BeginFrame()); // draws on the new window, same GL context
        window.EndFrame();
        window.Close();
        window.Dispose();                    // after a close: nothing destroyed twice
        window.Dispose();
    }

    [Fact]
    public void AFrameEndingAfterTheCloseIsNotPresented()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 100, 100), "test");
        window.DestroyOnClose = true;
        var surface = window.BeginFrame();
        Assert.NotNull(surface);
        window.Close();                       // the patch closes it during its frame (a layer's Render)
        Assert.False(window.IsOpen);
        Assert.True(window.HasNativeWindow);  // still there: the frame goes on drawing into its surface
        surface!.Canvas.Clear(SKColors.Red);  // as the renderer does after the layer (restore, F2 meter, Ctrl+2)
        surface.Canvas.DrawRect(0, 0, 10, 10, new SKPaint());
        window.EndFrame();
        Assert.Equal(1, window.SwapsSkippedAfterClose);
        Assert.False(window.HasNativeWindow); // destroyed at the end of the frame
        window.Show();                        // and made again
        Assert.True(window.HasNativeWindow);
        Assert.NotNull(window.BeginFrame());
        window.EndFrame();
    }

    [Fact]
    public void ATouchUpWithoutAWindowThatClosesAWindowDoesNotBreakThePump()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var first = new LinuxWindow(s_app, new RectangleF(0, 0, 100, 100), "first");
        using var second = new LinuxWindow(s_app, new RectangleF(0, 0, 100, 100), "second");
        first.DestroyOnClose = second.DestroyOnClose = true; // as on Wayland: a close unregisters the window
        var id = first.Id;
        Push(Sdl.EVENT_FINGER_DOWN, e => { Set(e, Sdl.FingerWindowId, id); Set(e, Sdl.FingerId, 9L); Set(e, Sdl.FingerX, 0.5f); Set(e, Sdl.FingerY, 0.5f); });
        LinuxApplication.Pump();
        using var _ = first.Notifications.OfType<TouchNotification>().Subscribe(t =>
        {
            if (t.Kind == TouchNotificationKind.TouchUp)
                first.Close(); // the patch closes the window on the finger going up
        });
        // a finger up without a window (some drivers): every window ends its contacts
        Push(Sdl.EVENT_FINGER_UP, e => { Set(e, Sdl.FingerWindowId, 0u); Set(e, Sdl.FingerId, 9L); Set(e, Sdl.FingerX, 0.5f); Set(e, Sdl.FingerY, 0.5f); });
        LinuxApplication.Pump(); // threw "collection was modified" before
        Assert.False(first.IsOpen);
        Assert.True(second.IsOpen);
    }

    [Fact]
    public void Ctrl2ReadsTheWindowsGlFramebufferBack()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vlskia-glcapture-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 64, 48), "capture");
            var surface = window.BeginFrame();
            Assert.NotNull(surface);
            surface!.Canvas.Clear(new SKColor(255, 0, 0));
            using (var green = new SKPaint { Color = new SKColor(0, 255, 0) })
                surface.Canvas.DrawRect(0, 0, 10000, 4, green); // the top rows: the PNG must not be upside down
            var capture = new FrameCapture { FolderOverride = folder };
            capture.Request(toFile: true);
            capture.AfterRender(surface, "capture", Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
            window.EndFrame();
#pragma warning disable xUnit1031 // blocking on purpose: the GL window must be disposed on this thread
            capture.LastSave.Wait(); // not await: the GL window must be disposed on this thread
#pragma warning restore xUnit1031
            var file = Assert.Single(Directory.GetFiles(folder, "capture *.png"));
            using var bitmap = SKBitmap.Decode(file);
            Assert.Equal(window.SizeInPixels.X, bitmap.Width);
            var pixel = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
            Assert.Equal((byte)255, pixel.Red); // GL_RGB8 with a bottom-left origin read back right side up and in color
            Assert.Equal((byte)0, pixel.Blue);
            Assert.Equal((byte)255, bitmap.GetPixel(bitmap.Width / 2, 1).Green); // top stays top (GL is bottom-left)
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    [Fact]
    public unsafe void Ctrl2PutsAPngOnSdlsClipboard()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 64, 48), "clipboard");
        var png = new byte[] { 1, 2, 3, 4, 5 };
        Assert.Null(LinuxClipboard.SetPng(png));
        Assert.Null(LinuxClipboard.SetPng([.. png, 6])); // the first block is freed by SDL's cleanup, the second offered
        nuint size;
        void* data;
        fixed (byte* mime = "image/png\0"u8)
            data = Sdl.SDL_GetClipboardData(mime, &size); // this process owns it: SDL answers from the callback
        Assert.True(data != null);
        try
        {
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, new ReadOnlySpan<byte>(data, (int)size).ToArray());
        }
        finally
        {
            Sdl.SDL_free(data);
        }
    }

    [Fact]
    public void AWindowMadeAgainKeepsItsPlaceForVSync()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var first = new LinuxWindow(s_app, new RectangleF(0, 0, 100, 100), "first");
        using var second = new LinuxWindow(s_app, new RectangleF(0, 0, 100, 100), "second");
        first.DestroyOnClose = true;
        Assert.True(LinuxApplication.IsVSyncWindow(first));  // the oldest drawn window waits for VSync
        first.Close();
        Assert.True(LinuxApplication.IsVSyncWindow(second)); // while it is closed, the next one does
        first.Show();                                         // made again with a new SDL window
        Assert.True(LinuxApplication.IsVSyncWindow(first));  // and back in its place, not behind the second
    }

    [Fact]
    public void ClosedAndShownAgainWithinAFrameKeepsTheWindow()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 100, 100), "test");
        window.DestroyOnClose = true;
        Assert.NotNull(window.BeginFrame());
        var id = window.Id;
        window.Close();
        window.Show();
        window.EndFrame();
        Assert.True(window.HasNativeWindow);
        Assert.Equal(id, window.Id);
    }

    [Fact]
    public void CloseRequestedCanKeepTheWindowOpen()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 100, 100), "test");
        var id = window.Id;
        var keep = true;
        window.CloseRequested = () => keep;
        Push(Sdl.EVENT_WINDOW_CLOSE_REQUESTED, e => Set(e, Sdl.WindowId, id));
        LinuxApplication.Pump();
        Assert.True(window.IsOpen);
        keep = false;
        Push(Sdl.EVENT_WINDOW_CLOSE_REQUESTED, e => Set(e, Sdl.WindowId, id));
        LinuxApplication.Pump();
        Assert.False(window.IsOpen);
    }

    [Fact]
    public void ForegroundFollowsFocusOcclusionAndMinimize()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 100, 100), "test");
        var id = window.Id;
        void Send(uint type)
        {
            Push(type, e => Set(e, Sdl.WindowId, id));
            LinuxApplication.Pump();
        }
        Send(Sdl.EVENT_WINDOW_FOCUS_GAINED);
        Assert.True(LinuxApplication.IsActive);
        Assert.True(window.IsVisible);
        Send(Sdl.EVENT_WINDOW_OCCLUDED);
        Assert.False(window.IsVisible); // covered: Background FPS applies
        Assert.True(window.CanDraw);
        Send(Sdl.EVENT_WINDOW_EXPOSED);
        Assert.True(window.IsVisible);
        Send(Sdl.EVENT_WINDOW_MINIMIZED);
        Assert.False(window.IsVisible);
        Assert.False(window.CanDraw);
        Send(Sdl.EVENT_WINDOW_RESTORED);
        Send(Sdl.EVENT_WINDOW_FOCUS_LOST);
        Assert.False(LinuxApplication.IsActive); // the app in the background, though the window is visible
        Assert.True(window.IsVisible);
    }
}

/// <summary>The off-screen GL ring on Linux, on the app's GL context (SDL's offscreen driver: nothing appears). Linux only.</summary>
[Collection("SDL")]
public class LinuxGlTargetTests
{
    static readonly object s_app = new();

    static LinuxGlTargetTests()
    {
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER") == null)
            Environment.SetEnvironmentVariable("SDL_VIDEO_DRIVER", "offscreen");
    }

    static SKColor Pixel(SKImage image, int x, int y)
    {
        using var copy = image.IsTextureBacked ? image.ToRasterImage(ensurePixelData: true) : null;
        using var bitmap = SKBitmap.FromImage(copy ?? image);
        return bitmap.GetPixel(x, y);
    }

    [Fact]
    public void DrawsIntoTheRingWithFeedbackAndAllocatesNothing()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var target = new LinuxGlTarget(s_app);
        Assert.StartsWith("OpenGL", target.Description);
        target.MakeCurrent();
        var surface = target.Begin(new Int2(64, 32))!;
        surface.Canvas.Clear(SKColors.Red);
        surface.Canvas.DrawRect(0, 0, 4, 2, new SKPaint { Color = SKColors.White });
        var first = target.End()!;
        Assert.True(first.IsTextureBacked);
        Assert.Equal(SKColors.Red, Pixel(first, 10, 10));
        Assert.Equal(SKColors.White, Pixel(first, 1, 1)); // top left is the top left

        var second = target.Begin(new Int2(64, 32))!;
        second.Canvas.Clear(SKColors.Blue);
        second.Canvas.DrawImage(first, 32, 0);
        var image = target.End()!;
        Assert.Equal(SKColors.Blue, Pixel(image, 10, 10));
        Assert.Equal(SKColors.Red, Pixel(image, 40, 10));
        Assert.Same(surface, target.Begin(new Int2(64, 32)));
        target.End();

        using var paint = new SKPaint { Color = SKColors.Orange };
        for (int i = 0; i < 4; i++)
        {
            target.Begin(new Int2(256, 256))!.Canvas.DrawRect(0, 0, 100, 100, paint);
            target.End();
        }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            target.MakeCurrent();
            target.Begin(new Int2(256, 256))!.Canvas.DrawRect(0, 0, 100, 100, paint);
            target.End();
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public unsafe void ASizeTheGpuCannotMakeIsTriedOnceWithoutGlErrors()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var target = new LinuxGlTarget(s_app);
        target.MakeCurrent();
        int max;
        Gl.Gles.glGetIntegerv(Gl.Gles.MAX_TEXTURE_SIZE, &max);
        Assert.True(max >= 2048);
        foreach (var size in new[] { new Int2(0, 0), new Int2(0, 16), new Int2(max + 1, 16), new Int2(16, max + 1) })
        {
            Assert.Null(target.Begin(size));
            Assert.Equal(Gl.Gles.NO_ERROR, Gl.Gles.glGetError());
            for (int i = 0; i < 4; i++)
                Assert.Null(target.Begin(size)); // the ring of the size before goes (once)
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
                Assert.Null(target.Begin(size));
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Null(target.ReadAsync());
            target.Begin(new Int2(32, 32))!.Canvas.Clear(SKColors.Orange);
            Assert.Equal(SKColors.Orange, Pixel(target.End()!, 4, 4));
        }
    }

    [Fact]
    public void ReadsBackSyncAndAsync()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var target = new LinuxGlTarget(s_app);
        target.MakeCurrent();
        var surface = target.Begin(new Int2(40, 20))!;
        surface.Canvas.Clear(SKColors.Lime);
        surface.Canvas.DrawRect(0, 0, 4, 2, new SKPaint { Color = SKColors.Red });
        target.End();
        var sync = target.ReadSync()!;
        Assert.False(sync.IsTextureBacked);
        Assert.Equal(SKColors.Lime, Pixel(sync, 5, 5));
        Assert.Equal(SKColors.Red, Pixel(sync, 1, 1));

        // Async on a target of its own (until its first copy lands, a target hands out its last sync copy)
        using var asyncTarget = new LinuxGlTarget(s_app);
        SKImage? copy = null;
        var colors = new[] { SKColors.Red, SKColors.Green, SKColors.Blue };
        for (int frame = 0; frame < 200 && copy == null; frame++)
        {
            asyncTarget.MakeCurrent();
            var s = asyncTarget.Begin(new Int2(40, 20))!;
            s.Canvas.Clear(colors[frame % 3]);
            s.Canvas.DrawRect(0, 0, 4, 2, new SKPaint { Color = SKColors.White });
            asyncTarget.End();
            copy = asyncTarget.ReadAsync();
            if (copy == null)
                Thread.Sleep(2);
        }
        Assert.NotNull(copy);
        Assert.False(copy!.IsTextureBacked);
        Assert.True(colors.Contains(Pixel(copy, 5, 5)), $"{Pixel(copy, 5, 5)} {Pixel(copy, 1, 1)} {copy.ColorType}");
        Assert.Equal(SKColors.White, Pixel(copy, 1, 1));
    }

    [Fact]
    public void ResultDrawsInAWindowOfTheApp()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var target = new LinuxGlTarget(s_app);
        using var window = new LinuxWindow(s_app, new RectangleF(0, 0, 64, 64), "test");
        Assert.Same(window.Gpu.GRContext, target.Context);
        target.MakeCurrent();
        target.Begin(new Int2(32, 32))!.Canvas.Clear(SKColors.Orange);
        var image = target.End()!;
        var surface = window.BeginFrame()!;
        surface.Canvas.Clear(SKColors.Black);
        surface.Canvas.DrawImage(image, SKRect.Create(0, 0, 64, 64));
        surface.Canvas.Flush();
        var pixel = new byte[4];
        unsafe
        {
            fixed (byte* p = pixel)
                Assert.True(surface.ReadPixels(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Premul), (IntPtr)p, 4, 30, 30));
        }
        Assert.Equal(new byte[] { 255, 165, 0, 255 }, pixel);
        window.EndFrame();
    }
}
