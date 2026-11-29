using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Skia.Renderer.CrossPlatform.Windows;
using VL.Skia.Egl;
using Xunit;
using static VL.Skia.Renderer.CrossPlatform.Windows.Win32;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

/// <summary>
/// Our own Windows window (Win32 + an EGL window surface on a VL.Skia render context), hidden: nothing appears on the
/// desktop (no test shows one). Messages are posted into the thread's queue as Windows would send them and pumped by
/// <see cref="WindowsApplication.Pump"/>. Windows only.
/// </summary>
[Collection("Win32")] // one thread at a time owns the windows and the GL context
public unsafe class Win32WindowTests
{
    /// <summary>A VL.Skia render context as an app gets one, without the app (D3D11 device, EGL display and context).</summary>
    sealed class Gpu : IDisposable
    {
        readonly EglDevice _device;
        readonly EglDisplay _display;
        public RenderContext Context;

        public Gpu()
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1))
                throw new PlatformNotSupportedException();
            _device = EglDevice.NewD3D11();
            _display = EglDisplay.FromDevice(_device);
            Context = RenderContext.New(EglContext.New(_display));
        }

        public void Dispose()
        {
            Context.Dispose();
            _display.Dispose();
            _device.Dispose();
        }
    }

    sealed class Drawer(Action<SKSurface> draw) : Win32Window.IFrameDrawer
    {
        public void Draw(SKSurface surface) => draw(surface);
    }

    static nint Lp(int x, int y) => (nint)((y << 16) | (x & 0xFFFF));

    // Posted as a per-monitor aware sender, so mouse coordinates arrive as they are (an unaware sender's get scaled)
    static void Post(Win32Window window, uint msg, nint w, nint l)
    {
        using (DpiScope.PerMonitorV2())
            Assert.NotEqual(0, PostMessageW(window.Handle, msg, w, l));
    }

    [Fact]
    public void DrawsIntoTheWindowsBackBuffer()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 320, 200), "test", show: false);
        try
        {
            window.Update();
            Assert.True(window.CanDraw);
            Assert.True(window.SizeInPixels.X >= 320 && window.SizeInPixels.Y >= 200, $"{window.SizeInPixels}");
            SKColor center = default;
            Int2 size = default;
            Assert.True(window.Render(new Drawer(surface =>
            {
                surface.Canvas.Clear(SKColors.Red);
                surface.Canvas.DrawRect(0, 0, 10, 10, new SKPaint { Color = SKColors.Lime });
                surface.Canvas.Flush();
                using var pixels = new SKBitmap(surface.Canvas.DeviceClipBounds.Width, surface.Canvas.DeviceClipBounds.Height);
                size = new Int2(pixels.Width, pixels.Height);
                Assert.True(surface.ReadPixels(pixels.Info, pixels.GetPixels(), pixels.RowBytes, 0, 0));
                center = pixels.GetPixel(pixels.Width / 2, pixels.Height / 2);
                Assert.Equal(SKColors.Lime, pixels.GetPixel(5, 5)); // top left: origin and orientation as in VL.Skia
            })));
            Assert.Equal(SKColors.Red, center);
            Assert.Equal(window.SizeInPixels, size);
            Assert.StartsWith("ANGLE", window.Renderer);
            Assert.Same(gpu.Context, window.Context);
        }
        finally
        {
            window.Close();
        }
        Assert.False(window.IsOpen);
        Assert.False(window.Render(new Drawer(_ => throw new Exception("closed windows do not draw"))));
    }

    [Fact]
    public void AFrameAllocatesNothing()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 64, 64), "test", show: false);
        var drawer = new Drawer(s => s.Canvas.Clear(SKColors.Blue));
        window.VSync = false; // no waiting for a hidden window's vblanks
        for (int i = 0; i < 300; i++) // warm: JIT tiers, Skia's caches
        {
            WindowsApplication.Pump();
            window.Update();
            window.Render(drawer);
        }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 300; i++)
        {
            WindowsApplication.Pump();
            window.Update();
            window.Render(drawer);
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        window.Close();
    }

    [Fact]
    public void ANewRenderContextGetsANewSurface()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        var lost = new Subject<Unit>();
        using var window = new Win32Window(() => gpu.Context, lost, new RectangleF(100, 100, 64, 64), "test", show: false);
        SKSurface? first = null, second = null;
        Assert.True(window.Render(new Drawer(s => first = s)));
        // The device goes (as VL.Skia's provider says before it makes a new one)
        lost.OnNext(Unit.Default);
        var old = gpu.Context;
        gpu.Context = RenderContext.New(EglContext.New(old.EglContext.Display));
        try
        {
            Assert.True(window.Render(new Drawer(s =>
            {
                second = s;
                s.Canvas.Clear(SKColors.Red);
            })));
            Assert.NotSame(first, second);
            Assert.Same(gpu.Context, window.Context);
        }
        finally
        {
            window.Close();
            old.Dispose();
        }
    }

    [Fact]
    public void PumpsMouseKeysAndText()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 200, 100), "test", show: false);
        var got = new List<INotification>();
        using var _ = window.Notifications.Subscribe(got.Add);
        window.Update();

        Post(window, WM_MOUSEMOVE, 0, Lp(10, 20));
        Post(window, WM_LBUTTONDOWN, 1, Lp(10, 20));
        Post(window, WM_MOUSEMOVE, 1, Lp(-30, 20)); // dragged outside: the window keeps the mouse
        Post(window, WM_LBUTTONUP, 0, Lp(-30, 20));
        Post(window, WM_XBUTTONDOWN, 2 << 16, Lp(10, 20));
        Post(window, WM_XBUTTONUP, 2 << 16, Lp(10, 20));
        Post(window, WM_KEYDOWN, (nint)Keys.A, 0x001E0001);
        Post(window, WM_CHAR, 'ä', 0x001E0001);
        Post(window, WM_CHAR, 3, 0x002E0001); // Ctrl+C: no text
        Post(window, WM_KEYUP, (nint)Keys.A, unchecked((nint)0xC01E0001));
        WindowsApplication.Pump();

        // Windows adds moves of the real mouse (WM_MOUSELEAVE, a move after the capture goes): not checked
        var mouse = got.OfType<MouseNotification>().ToList();
        var moves = mouse.OfType<MouseMoveNotification>().Select(n => n.Position).ToList();
        Assert.Equal(new Vector2(10, 20), moves[0]);
        Assert.Contains(new Vector2(-30, 20), moves); // dragged outside: still the window's

        Assert.Collection(mouse.Where(n => n is MouseDownNotification or MouseUpNotification), // (VL adds clicks)
            n => Assert.Equal(MouseButtons.Left, ((MouseDownNotification)n).Buttons),
            n => Assert.Equal(MouseButtons.Left, ((MouseUpNotification)n).Buttons),
            n => Assert.Equal(MouseButtons.XButton2, ((MouseDownNotification)n).Buttons),
            n => Assert.Equal(MouseButtons.XButton2, ((MouseUpNotification)n).Buttons));
        Assert.Equal(new Vector2(window.SizeInPixels.X, window.SizeInPixels.Y), mouse[0].ClientArea);
        var keys = got.OfType<KeyNotification>().ToList();
        Assert.Collection(keys.Where(n => n is not KeyPressNotification),
            n => Assert.Equal(Keys.A, ((KeyDownNotification)n).KeyCode),
            n => Assert.Equal(Keys.A, ((KeyUpNotification)n).KeyCode));
        // 'ä' as posted; the key down also typed its character of the keyboard layout (TranslateMessage); Ctrl+C none
        var typed = keys.OfType<KeyPressNotification>().Select(n => n.KeyChar).ToList();
        Assert.Contains('ä', typed);
        Assert.DoesNotContain('\r', typed);
        Assert.DoesNotContain('\u0003', typed);
        Assert.Equal(IntPtr.Zero, GetCapture()); // released with the last button
        window.Close();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int IsDialogMessageW(IntPtr dialog, MSG* msg);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetFocus();

    /// <summary>
    /// The vvvv editor's WinForms message loop gives keyboard messages of windows that are not WinForms controls to
    /// IsDialogMessage (dialog navigation for native dialogs): the window must ask for all keys and characters
    /// (WM_GETDLGCODE), or the keys never reach it.
    /// </summary>
    [Fact]
    public void KeysArriveThroughAWinFormsStyleLoop()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 200, 100), "test", show: false);
        var got = new List<KeyNotification>();
        using var _ = window.Notifications.OfType<KeyNotification>().Subscribe(got.Add);
        SetFocus(window.Handle); // IsDialogMessage hands characters to the focused window
        var focused = GetFocus();
        if (focused != window.Handle)
            return; // a session without a desktop gives no keyboard focus: WinForms' loop cannot be replayed here
        Post(window, WM_KEYDOWN, (nint)Keys.Left, 0x014B0001);
        Post(window, WM_KEYDOWN, (nint)Keys.Tab, 0x000F0001);
        Post(window, WM_KEYDOWN, (nint)Keys.Enter, 0x001C0001);
        Post(window, WM_CHAR, 'x', 0x002D0001);
        Post(window, WM_KEYUP, (nint)Keys.Left, unchecked((nint)0xC14B0001));
        MSG m;
        var trace = new List<string>();
        while (PeekMessageW(&m, IntPtr.Zero, 0, 0, PM_REMOVE) != 0)
        {
            trace.Add($"{m.message:X}/{m.wParam:X}:{got.Count}");
            if (m.message is >= WM_KEYDOWN and <= 0x0109 && IsDialogMessageW(window.Handle, &m) != 0)
            {
                trace.Add("dlg:" + got.Count);
                continue;
            } // as WinForms' PreTranslateMessage does for a window it does not know
            TranslateMessage(&m);
            DispatchMessageW(&m);
        }
        var downs = got.OfType<KeyDownNotification>().Select(n => n.KeyCode).ToList();
        Assert.Equal([Keys.Left, Keys.Tab, Keys.Enter], downs);
        Assert.True(got.Any(n => n is KeyPressNotification { KeyChar: 'x' }), string.Join(" ", trace));
        Assert.Contains(got, n => n is KeyUpNotification { KeyCode: Keys.Left });
    }

    [Fact]
    public void WheelUsesClientPositionsAndNotches()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 200, 100), "test", show: false);
        var got = new List<MouseNotification>();
        using var _ = window.Mouse.Notifications.Subscribe(got.Add);
        window.Update();
        var origin = new POINT();
        using (DpiScope.PerMonitorV2())
            ClientToScreen(window.Handle, &origin);
        Post(window, WM_MOUSEWHEEL, 120 << 16, Lp(origin.X + 5, origin.Y + 6));
        Post(window, WM_MOUSEWHEEL, 60 << 16, Lp(origin.X + 5, origin.Y + 6));  // half a notch (precision touchpad)
        Post(window, WM_MOUSEWHEEL, 60 << 16, Lp(origin.X + 5, origin.Y + 6));
        Post(window, WM_MOUSEHWHEEL, 120 << 16, Lp(origin.X + 5, origin.Y + 6)); // right
        WindowsApplication.Pump();
        var wheels = got.OfType<MouseWheelNotification>().ToList();
        Assert.Equal([120, 60, 60], wheels.Select(n => n.WheelDelta));
        Assert.Equal(new Vector2(5, 6), wheels[0].Position);
        Assert.Equal(120, got.OfType<MouseHorizontalWheelNotification>().Single().WheelDelta);
        window.Close();
    }

    [Fact]
    public void EveryTouchContactGetsItsTouchUp()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 200, 100), "test", show: false);
        var got = new List<TouchNotification>();
        using var _ = window.Notifications.OfType<TouchNotification>().Subscribe(got.Add);
        window.Update();

        window.Touch(WM_POINTERDOWN, 7, new Vector2(10, 10), canceled: false);
        window.Touch(WM_POINTERDOWN, 8, new Vector2(20, 10), canceled: false);
        window.Touch(WM_POINTERDOWN, 9, new Vector2(30, 10), canceled: false);
        window.Touch(WM_POINTERUPDATE, 7, new Vector2(11, 10), canceled: false);
        window.Touch(WM_POINTERUPDATE, 7, new Vector2(12, 10), canceled: true);  // Windows cancels the contact
        window.Touch(WM_POINTERCAPTURECHANGED, 8, new Vector2(20, 10), canceled: false); // another window took it
        Assert.Equal(1, got.Count(n => n.Kind == TouchNotificationKind.TouchUp && n.Id == 0));
        Assert.Equal(1, got.Count(n => n.Kind == TouchNotificationKind.TouchUp && n.Id == 1));
        window.Close(); // hiding ends the last one
        Assert.Equal(3, got.Count(n => n.Kind == TouchNotificationKind.TouchDown));
        Assert.Equal(3, got.Count(n => n.Kind == TouchNotificationKind.TouchUp));
        window.Touch(WM_POINTERUP, 9, new Vector2(30, 10), canceled: false); // late up: nothing more
        Assert.Equal(3, got.Count(n => n.Kind == TouchNotificationKind.TouchUp));
    }

    [Fact]
    public void TheVSyncWindowIsTheOldestDrawnOneWithVSyncOn()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var first = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 64, 64), "first", show: false);
        using var second = new Win32Window(() => gpu.Context, null, new RectangleF(200, 100, 64, 64), "second", show: false);
        Assert.True(WindowsApplication.IsVSyncWindow(first));
        first.VSync = false;
        Assert.False(WindowsApplication.IsVSyncWindow(first));
        Assert.True(WindowsApplication.IsVSyncWindow(second));
    }

    /// <summary>
    /// A console export: a message that may start DefWindowProc's modal loop (here a non-client click) goes to
    /// DefWindowProc after the frame, and no window's pump of the same frame may take the messages behind it (the
    /// button-up the loop needs). After the frame they come in order.
    /// </summary>
    [Fact]
    public void ADeferredMessageHoldsTheQueueForEveryWindow()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var a = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 64, 64), "a", show: false);
        using var b = new Win32Window(() => gpu.Context, null, new RectangleF(200, 100, 64, 64), "b", show: false);
        var got = new List<KeyNotification>();
        using var _ = b.Notifications.OfType<KeyNotification>().Subscribe(got.Add);
        var previous = SynchronizationContext.Current;
        var context = new Microsoft.VisualStudio.Threading.SingleThreadedSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            Post(a, WM_NCLBUTTONDOWN, HTCLIENT, 0); // DefWindowProc: nothing to track on the client area
            Post(b, WM_KEYDOWN, (nint)Keys.B, 0x00300001);
            WindowsApplication.Pump(); // window a's frame: defers the click, stops
            WindowsApplication.Pump(); // window b's frame: must leave the queue alone
            Assert.Empty(got);
            var frame = new Microsoft.VisualStudio.Threading.SingleThreadedSynchronizationContext.Frame();
            context.Post(f => ((Microsoft.VisualStudio.Threading.SingleThreadedSynchronizationContext.Frame)f!).Continue = false, frame);
            context.PushFrame(frame); // after the frame: the deferred click goes to DefWindowProc
            WindowsApplication.Pump();
            Assert.Contains(got, n => n is KeyDownNotification { KeyCode: Keys.B });
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void TheCharacterHookGoesWithTheLastWindow()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        var a = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 64, 64), "a", show: false);
        var b = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 64, 64), "b", show: false);
        Assert.True(WindowsApplication.HasCharHook);
        a.Dispose();
        Assert.True(WindowsApplication.HasCharHook);
        b.Dispose();
        Assert.False(WindowsApplication.HasCharHook);
        using var c = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 64, 64), "c", show: false);
        Assert.True(WindowsApplication.HasCharHook); // installed again: typed characters still arrive
        var got = new List<KeyNotification>();
        using var _ = c.Notifications.OfType<KeyNotification>().Subscribe(got.Add);
        Post(c, WM_CHAR, 'k', 0x00250001);
        WindowsApplication.Pump();
        Assert.Contains(got, n => n is KeyPressNotification { KeyChar: 'k' });
    }

    [Fact]
    public void AModalLoopDrainThatThrewDoesNotEndTheNextOneEarly()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var previous = SynchronizationContext.Current;
        var context = new Microsoft.VisualStudio.Threading.SingleThreadedSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        var error = Console.Error;
        Console.SetError(TextWriter.Null);
        try
        {
            WindowsApplication.ModalLoop.Post(); // takes this context (and runs nothing deferred)
            Assert.True(WindowsApplication.ModalLoop.Drain());
            context.Post(_ => throw new InvalidOperationException("a frame that throws"), null);
            Assert.False(WindowsApplication.ModalLoop.Drain()); // its stop stays queued
            var ran = 0;
            context.Post(_ => ran++, null); // the next frame VL's timer sends
            Assert.True(WindowsApplication.ModalLoop.Drain());
            Assert.Equal(1, ran);
        }
        finally
        {
            Console.SetError(error);
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void CtrlTTogglesAlwaysOnTop()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 64, 64), "test", show: false);
        Assert.False(window.AlwaysOnTop);
        window.AlwaysOnTop = true;
        if (!window.AlwaysOnTop)
            return; // Windows ignores topmost requests of a process in the background (a long test run): nothing to check
        Assert.True(window.AlwaysOnTop); // WS_EX_TOPMOST
        Assert.Equal(0, IsWindowVisible(window.Handle)); // a hidden window stays hidden
        window.AlwaysOnTop = false;
        Assert.False(window.AlwaysOnTop);

        // Ctrl+T (the modifiers come from the keyboard state, so the notification is made here): the renderer's
        // shortcut toggles it and the layer does not get it
        var t = new KeyDownNotification(Keys.T, Keys.Control, window);
        Assert.True(new KeyboardShortcuts().Handle(window, t, true));
        Assert.True(t.Handled);
        Assert.True(window.AlwaysOnTop);
        Assert.True(new KeyboardShortcuts().Handle(window, new KeyDownNotification(Keys.T, Keys.Control, window), true));
        Assert.False(window.AlwaysOnTop);
        Assert.False(new KeyboardShortcuts().Handle(window, new KeyDownNotification(Keys.T, Keys.None, window), true)); // T alone: the layer's
        Assert.False(window.AlwaysOnTop);
    }

    [Fact]
    public void AQuitMessageDoesNotHoldBackInput()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 64, 64), "test", show: false);
        var got = new List<KeyNotification>();
        using var _ = window.Notifications.OfType<KeyNotification>().Subscribe(got.Add);
        PostMessageW(IntPtr.Zero, WM_QUIT, 7, 0); // somebody's quit, before the input
        Post(window, WM_KEYDOWN, (nint)Keys.Q, 0x00100001);
        for (int i = 0; i < 3; i++)
            WindowsApplication.Pump();
        Assert.Contains(got, n => n is KeyDownNotification { KeyCode: Keys.Q });
        MSG m; // the quit is still there for its owner, retrieved last
        Assert.NotEqual(0, PeekMessageW(&m, IntPtr.Zero, WM_QUIT, WM_QUIT, PM_REMOVE));
        Assert.Equal(7, (int)m.wParam);
    }

    [Fact]
    public void ADeviceLossWhileTheLayerDrawsDropsTheSurfaceAfterTheFrame()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        var lost = new Subject<Unit>();
        using var window = new Win32Window(() => gpu.Context, lost, new RectangleF(100, 100, 64, 64), "test", show: false);
        window.VSync = false;
        SKSurface? first = null, second = null;
        Assert.True(window.Render(new Drawer(s =>
        {
            first = s;
            lost.OnNext(Unit.Default); // a layer asks for the render context and VL.Skia finds the device lost
            s.Canvas.Clear(SKColors.Red); // still drawable: the frame ends normally
        })));
        Assert.True(window.Render(new Drawer(s => second = s)));
        Assert.NotSame(first, second); // a new surface after the frame
    }

    [Fact]
    public void ThePatchDrawsWithTheThreadsOwnDpiAwareness()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 64, 64), "test", show: false);
        window.VSync = false;
        var outside = GetThreadDpiAwarenessContext();
        IntPtr inside = default;
        Assert.True(window.Render(new Drawer(_ => inside = GetThreadDpiAwarenessContext())));
        Assert.NotEqual(0, AreDpiAwarenessContextsEqual(outside, inside));
        Assert.NotEqual(0, AreDpiAwarenessContextsEqual(outside, GetThreadDpiAwarenessContext()));
    }

    [Fact]
    public void AFrameThatCannotStartThrowsNothingAndKeepsTheThreadsDpiAwareness()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        var broken = new Gpu();
        broken.Dispose(); // a context whose device went: making it current fails
        RenderContext? context = null; // null: getting the context throws (device removed while VL.Skia makes a new one)
        using var window = new Win32Window(() => context ?? throw new InvalidOperationException("device removed"), null,
            new RectangleF(100, 100, 64, 64), "test", show: false);
        window.VSync = false;
        var outside = GetThreadDpiAwarenessContext();
        var drawn = 0;
        var drawer = new Drawer(_ => drawn++);
        for (int i = 0; i < 3; i++)
        {
            Assert.False(window.Render(drawer));
            Assert.Equal("device removed", window.FrameError?.Message);
            Assert.NotEqual(0, AreDpiAwarenessContextsEqual(outside, GetThreadDpiAwarenessContext()));
        }
        context = broken.Context;
        Assert.False(window.Render(drawer));
        Assert.NotNull(window.FrameError);
        Assert.NotEqual(0, AreDpiAwarenessContextsEqual(outside, GetThreadDpiAwarenessContext()));
        Assert.Equal(0, drawn);

        context = gpu.Context; // a working context again: the next frame draws
        Assert.True(window.Render(drawer));
        Assert.Null(window.FrameError);
        Assert.Equal(1, drawn);
        Assert.NotEqual(0, AreDpiAwarenessContextsEqual(outside, GetThreadDpiAwarenessContext()));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetThreadDpiAwarenessContext();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);

    [Fact]
    public void ADpiChangeTakesTheSuggestedRectangleOrTheScreenInFullScreen()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 200, 100), "test", show: false);
        using var dpi = DpiScope.PerMonitorV2();
        RECT before, now;
        GetWindowRect(window.Handle, &before);
        var suggested = new RECT { Left = before.Left + 10, Top = before.Top + 20, Right = before.Left + 10 + 360, Bottom = before.Top + 20 + 240 };
        Assert.True(window.HandleMessage(WM_DPICHANGED, 0x00C000C0, (nint)(&suggested), out _));
        GetWindowRect(window.Handle, &now);
        Assert.Equal((suggested.Left, suggested.Top, suggested.Width, suggested.Height), (now.Left, now.Top, now.Width, now.Height));
        RECT client;
        GetClientRect(window.Handle, &client);
        Assert.Equal(new Int2(client.Width, client.Height), window.SizeInPixels); // the client area follows at once

        window.FullScreen = true;
        var info = new MONITORINFOEXW { cbSize = (uint)sizeof(MONITORINFOEXW) };
        Assert.NotEqual(0, GetMonitorInfoW(MonitorFromWindow(window.Handle, MONITOR_DEFAULTTONEAREST), &info));
        Assert.True(window.HandleMessage(WM_DPICHANGED, 0x00C000C0, (nint)(&suggested), out _));
        GetWindowRect(window.Handle, &now);
        Assert.Equal((info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Width, info.rcMonitor.Height), (now.Left, now.Top, now.Width, now.Height));
        window.FullScreen = false;
    }

    [Fact]
    public void LeavingFullScreenKeepsAClosedWindowHidden()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 64, 64), "test", show: false);
        window.FullScreen = true;
        window.Close();
        window.FullScreen = false;
        Assert.False(window.FullScreen);
        Assert.Equal(0, IsWindowVisible(window.Handle));
    }

    [Fact]
    public void CloseRequestedCanKeepTheWindowOpen()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 64, 64), "test", show: false);
        var asked = 0;
        var keep = true;
        window.CloseRequested = () => { asked++; return keep; }; // Bound to Document: the document's answer
        Post(window, WM_CLOSE, 0, 0);
        WindowsApplication.Pump();
        Assert.Equal(1, asked);
        Assert.True(window.IsOpen);
        keep = false;
        Post(window, WM_CLOSE, 0, 0);
        WindowsApplication.Pump();
        Assert.Equal(2, asked);
        Assert.False(window.IsOpen);
    }

    [Fact]
    public void ClosingHides()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 100, 200, 100), "test", show: false);
        Assert.True(window.IsOpen);
        Post(window, WM_CLOSE, 0, 0);
        WindowsApplication.Pump();
        Assert.False(window.IsOpen);
        Assert.Equal(0, IsWindowVisible(window.Handle));
        Assert.NotEqual(IntPtr.Zero, window.Handle); // hidden, not destroyed: Show brings it back
    }

    [Fact]
    public void ClientBoundsAreDipFromThePrimaryScreen()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var gpu = new Gpu();
        using var window = new Win32Window(() => gpu.Context, null, new RectangleF(100, 120, 300, 200), "test", show: false);
        window.Update();
        var b = window.ClientBounds;
        Assert.Equal(300, b.Width, 0.6f);
        Assert.Equal(200, b.Height, 0.6f);
        Assert.Equal(100, b.X, 0.6f);
        Assert.Equal(120, b.Y, 0.6f);
        window.SetClientBounds(new RectangleF(150, 160, 250, 150));
        b = window.ClientBounds;
        Assert.Equal(new RectangleF(150, 160, 250, 150).Width, b.Width, 0.6f);
        Assert.Equal(160, b.Y, 0.6f);
        Assert.Equal(window.Scaling, GetDpiForWindow(window.Handle) / 96f);
        window.Title = "renamed";
        Assert.Equal("renamed", window.Title);
    }

    [Fact]
    public void DwmGivesTheVblankOnTheStopwatchClock()
    {
        if (!OperatingSystem.IsWindows())
            return;
        if (!DwmTiming.TryGet(out var vblank, out var period, out var hz))
            return; // no desktop composition (a service or CI session without a desktop): nothing to compare
        var now = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
        Assert.InRange(period, 1 / 500.0, 1 / 20.0);
        Assert.InRange(now - vblank, -period, 60.0); // DWM updates it only while it composes
        Assert.InRange(1 / period, hz * 0.99, hz * 1.01);
        Assert.InRange(hz, 20, 500);
    }
}
