using System.Reactive.Linq;
using System.Text;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Skia.Renderer.CrossPlatform.Input;

namespace VL.Skia.Renderer.CrossPlatform.Linux;

/// <summary>
/// A window on Linux: SDL 3 (X11, Wayland or KMS/DRM), drawn with Skia on the app's shared GL context (EGL, OpenGL ES 3),
/// presented with SDL_GL_SwapWindow. Closing hides it (the patch decides, as on the Mac). Input goes through the shared
/// <see cref="InputTranslator"/>: mouse, wheel, keys, text, touch (every contact gets its TouchUp, also on cancel,
/// focus loss, hide and dispose). Main thread only; a frame allocates nothing.
/// </summary>
internal sealed unsafe class LinuxWindow : SkiaWindow
{
    readonly LinuxGpu.Handle _gpu;
    IntPtr _window; // zero while closed on Wayland (destroyed, made again by Show)
    readonly InputTranslator _input;
    readonly IObservable<INotification> _notifications;
    readonly char[] _text = new char[64];
    readonly Decoder _utf8 = Encoding.UTF8.GetDecoder(); // a text event of any length, in pieces of _text
    SKSurface? _surface;
    GRBackendRenderTarget? _target;
    Int2 _pixels;
    Vector2 _size;
    string _title = "";
    bool _open = true, _fullScreen, _focused, _showCursor = true, _cursorHidden, _disposed, _minimized, _occluded;
    int _swapInterval = int.MinValue;

    public LinuxWindow(object app, RectangleF bounds, string title)
    {
        _gpu = LinuxGpu.Acquire(app);
        _title = title;
        try
        {
            CreateNative(bounds.Width > 0 ? (int)bounds.Width : 600, bounds.Height > 0 ? (int)bounds.Height : 400);
        }
        catch
        {
            _gpu.Dispose();
            throw;
        }
        DecorationSwitch = DestroyOnClose = LinuxApplication.IsWayland; // SDL runs (LinuxGpu.Acquire started it)
        try
        {
            if (bounds.Width > 0 && bounds.Height > 0)
                Sdl.SDL_SetWindowPosition(_window, (int)bounds.X, (int)bounds.Y);
            _input = new InputTranslator(this);
            _notifications = Observable.Merge<INotification>(_input.Mouse.Notifications, _input.Keyboard.Notifications,
                _input.OtherNotifications, _input.TouchNotifications);
            LinuxApplication.Register(this);
            Sdl.SDL_ShowWindow(_window);
            Sdl.SDL_StartTextInput(_window);
            UpdateSize();
        }
        catch
        {
            // the SDL window and the reference to the app's GL context go with the failed constructor
            LinuxApplication.Unregister(this);
            Sdl.SDL_DestroyWindow(_window);
            _window = IntPtr.Zero;
            _gpu.Dispose();
            throw;
        }
    }

    void CreateNative(int w, int h)
    {
        fixed (byte* t = Sdl.Utf8(_title))
            _window = Sdl.SDL_CreateWindow(t, w, h, Sdl.WINDOW_OPENGL | Sdl.WINDOW_RESIZABLE | Sdl.WINDOW_HIGH_PIXEL_DENSITY | Sdl.WINDOW_HIDDEN);
        if (_window == IntPtr.Zero)
            throw new InvalidOperationException($"SDL_CreateWindow failed: {Sdl.Error()}");
        Id = Sdl.SDL_GetWindowID(_window);
        _swapInterval = int.MinValue;
    }

    /// <summary>
    /// Destroys the SDL window (its wl_surface and EGL surface) and the Skia surface on it. On Wayland a hidden window
    /// kept its last picture on screen in WSLg until it was destroyed: the close button took only the libdecor title
    /// bar away. The app's GL context stays (current with the helper window).
    /// </summary>
    void DestroyNative()
    {
        if (_window == IntPtr.Zero)
            return;
        LinuxApplication.UnregisterId(Id); // keeps its place in the order; Dispose removes it
        var gpu = Gpu;
        try
        {
            gpu.MakeCurrent(_window);
            _surface?.Dispose();
            _target?.Dispose();
            gpu.GRContext.Flush(); // nothing of this window's frames left in Skia's queue
            gpu.GRContext.Submit(true);
        }
        catch (InvalidOperationException)
        {
            // the context could not be made current: the window goes anyway, the context stays for the others
        }
        finally
        {
            _surface = null;
            _target = null;
            try
            {
                gpu.Forget(_window);
            }
            finally
            {
                Sdl.SDL_DestroyWindow(_window);
                _window = IntPtr.Zero;
                _fullScreen = false;
                _restoreDecoration = false;
            }
        }
    }

    /// <summary>Whether Close destroys the SDL window rather than hiding it (Wayland; tests turn it on elsewhere).</summary>
    internal bool DestroyOnClose { get; set; }

    /// <summary>Whether the SDL window exists (false while closed on Wayland).</summary>
    internal bool HasNativeWindow => _window != IntPtr.Zero;

    public uint Id { get; private set; }

    /// <summary>Per-frame timing (VL_SKIA_FRAME_LOG), null when off.</summary>
    internal FrameLog? Log { get; } = FrameLog.CreateIfEnabled();

    public LinuxGpu Gpu => _gpu.Gpu;

    public override string Title
    {
        get => _title;
        set
        {
            if (value == _title || _disposed)
                return;
            _title = value;
            if (_window == IntPtr.Zero)
                return; // used when the window is made again
            fixed (byte* t = Sdl.Utf8(value))
                Sdl.SDL_SetWindowTitle(_window, t);
        }
    }

    public override RectangleF ClientBounds
    {
        get
        {
            int x = 0, y = 0;
            if (_window != IntPtr.Zero)
                Sdl.SDL_GetWindowPosition(_window, &x, &y); // Wayland gives no positions: 0, 0
            return new RectangleF(x, y, _size.X, _size.Y);
        }
    }

    public override void SetClientBounds(RectangleF bounds)
    {
        if (_window == IntPtr.Zero)
        {
            _size = new Vector2(Math.Max(1, bounds.Width), Math.Max(1, bounds.Height)); // the size it is made again with
            return;
        }
        Sdl.SDL_SetWindowSize(_window, Math.Max(1, (int)bounds.Width), Math.Max(1, (int)bounds.Height));
        Sdl.SDL_SetWindowPosition(_window, (int)bounds.X, (int)bounds.Y);
        UpdateSize();
    }

    public override Int2 SizeInPixels => _pixels;

    /// <summary>The client area in DIP (SDL's window size: logical on Wayland, pixels on X11).</summary>
    public Vector2 ViewSize => _size;

    public override float Scaling => _size.X > 0 ? _pixels.X / _size.X : 1;

    public override bool IsOpen => _open && !_disposed;

    public override bool IsFocused => _focused;

    /// <summary>Whether drawing makes sense: open and not minimized.</summary>
    public bool CanDraw => IsOpen && !_minimized;

    /// <summary>Whether the window can be seen: drawn and not covered by other windows (as far as the compositor says).</summary>
    public bool IsVisible => CanDraw && !_occluded;

    public override bool AlwaysOnTop
    {
        get => !_disposed && _window != IntPtr.Zero && (Sdl.SDL_GetWindowFlags(_window) & Sdl.WINDOW_ALWAYS_ON_TOP) != 0;
        set
        {
            if (value != AlwaysOnTop && !_disposed && _window != IntPtr.Zero)
                Sdl.SDL_SetWindowAlwaysOnTop(_window, value); // X11: _NET_WM_STATE_ABOVE; Wayland has no such request
        }
    }

    public override bool FullScreen
    {
        get => _fullScreen;
        set
        {
            if (value == _fullScreen || _disposed || _window == IntPtr.Zero)
                return;
            if (value)
                HideDecoration();
            if (Sdl.SDL_SetWindowFullscreen(_window, value))
                _fullScreen = value;
            if (!_fullScreen)
                RestoreDecoration(); // left full screen, or entering it failed
        }
    }

    // Under WSLg's Wayland, libdecor's title bar and shadow stay over a full-screen window: the window is borderless
    // while full screen, and gets its decoration back afterwards only if it had one before. Wayland only: on X11
    // (WSLg) a window made borderless before full screen stays without its title bar after it.
    bool _restoreDecoration;

    void HideDecoration()
    {
        if (!DecorationSwitch || _restoreDecoration || (Sdl.SDL_GetWindowFlags(_window) & Sdl.WINDOW_BORDERLESS) != 0)
            return;
        if (Sdl.SDL_SetWindowBordered(_window, false))
            _restoreDecoration = true;
    }

    void RestoreDecoration()
    {
        if (!_restoreDecoration)
            return;
        _restoreDecoration = false;
        Sdl.SDL_SetWindowBordered(_window, true);
    }

    /// <summary>Whether full screen switches the decoration off and on (Wayland; tests turn it on elsewhere).</summary>
    internal bool DecorationSwitch { get; set; }

    /// <summary>Whether the window is borderless now (for tests).</summary>
    internal bool IsBorderless => _window != IntPtr.Zero && (Sdl.SDL_GetWindowFlags(_window) & Sdl.WINDOW_BORDERLESS) != 0;

    public bool ShowCursor
    {
        get => _showCursor;
        set => _showCursor = value;
    }

    public bool VSync { get; set; } = true;

    public override Mouse Mouse => _input.Mouse;
    public override Keyboard Keyboard => _input.Keyboard;
    public override IObservable<INotification> Notifications => _notifications;

    /// <summary>The refresh rate of the window's display in Hz, 0 when unknown.</summary>
    public float RefreshRate
    {
        get
        {
            if (_window == IntPtr.Zero)
                return 0;
            var mode = Sdl.SDL_GetCurrentDisplayMode(Sdl.SDL_GetDisplayForWindow(_window));
            return mode == null ? 0 : *(float*)(mode + Sdl.DisplayModeRefreshRate);
        }
    }

    public override void Show()
    {
        if (_disposed)
            return;
        if (_window == IntPtr.Zero)
        {
            CreateNative(Math.Max(1, (int)_size.X), Math.Max(1, (int)_size.Y));
            LinuxApplication.RegisterId(this);
            _minimized = _occluded = false; // a new window: not minimized or covered until SDL says so
            Sdl.SDL_StartTextInput(_window);
        }
        _destroyPending = false; // closed and shown again within one frame: the window stays
        _open = true;
        Sdl.SDL_ShowWindow(_window);
        Sdl.SDL_RaiseWindow(_window);
        UpdateSize();
    }

    public override void Close()
    {
        if (!_open || _disposed)
            return;
        _open = false;
        Focus(false);
        Log?.Write(RefreshRate);
        if (DestroyOnClose && _inFrame)
        {
            // The frame still draws into this window's surface: hide it now, destroy it in EndFrame
            Sdl.SDL_HideWindow(_window);
            _destroyPending = true;
        }
        else if (DestroyOnClose)
            DestroyNative(); // a hidden Wayland window kept its last picture on screen (WSLg): gone at once instead
        else
            Sdl.SDL_HideWindow(_window);
    }

    // Between BeginFrame (a surface given out) and EndFrame; a Wayland close in it destroys the window at EndFrame
    bool _inFrame, _destroyPending;

    void Focus(bool focused)
    {
        _focused = focused;
        _input.Focus(focused); // focus loss releases buttons, keys and touch contacts
    }

    void UpdateSize()
    {
        if (_window == IntPtr.Zero)
            return;
        int w, h, pw, ph;
        Sdl.SDL_GetWindowSize(_window, &w, &h);
        Sdl.SDL_GetWindowSizeInPixels(_window, &pw, &ph);
        var pixels = new Int2(Math.Max(pw, 1), Math.Max(ph, 1));
        _size = new Vector2(w, h);
        if (pixels != _pixels)
        {
            _pixels = pixels;
            _input.ClientAreaChanged(new Vector2(pixels.X, pixels.Y));
        }
    }

    // Positions from SDL are in window coordinates (DIP); VL's are pixels of the client area
    Vector2 ToPixels(float x, float y) => new(x * Scaling, y * Scaling);

    /// <summary>One SDL event for this window (from <see cref="LinuxApplication.Pump"/>).</summary>
    internal void HandleEvent(in Sdl.Event e)
    {
        if (_disposed)
            return;
        switch (e.Type)
        {
            case Sdl.EVENT_WINDOW_RESIZED:
            case Sdl.EVENT_WINDOW_PIXEL_SIZE_CHANGED:
            case Sdl.EVENT_WINDOW_DISPLAY_SCALE_CHANGED:
                UpdateSize();
                break;
            case Sdl.EVENT_WINDOW_MINIMIZED:
                _minimized = true;
                _input.CancelTouches(); // hidden: its contacts end, also without a focus loss
                break;
            case Sdl.EVENT_WINDOW_HIDDEN:
                _input.CancelTouches();
                break;
            case Sdl.EVENT_WINDOW_RESTORED:
            case Sdl.EVENT_WINDOW_SHOWN:
            case Sdl.EVENT_WINDOW_EXPOSED:
                _minimized = false;
                _occluded = false;
                break;
            case Sdl.EVENT_WINDOW_OCCLUDED:
                _occluded = true;
                break;
            case Sdl.EVENT_WINDOW_ENTER_FULLSCREEN:
                _fullScreen = true;
                HideDecoration(); // also when the window manager made it full screen
                break;
            case Sdl.EVENT_WINDOW_LEAVE_FULLSCREEN:
                _fullScreen = false;
                RestoreDecoration();
                break;
            case Sdl.EVENT_WINDOW_FOCUS_GAINED:
                Focus(true);
                break;
            case Sdl.EVENT_WINDOW_FOCUS_LOST:
                Focus(false);
                break;
            case Sdl.EVENT_WINDOW_CLOSE_REQUESTED:
                if (CloseRequested?.Invoke() != true)
                    Close();
                break;
            case Sdl.EVENT_WINDOW_MOUSE_LEAVE:
                if (_input.PressedButtons == MouseButtons.None)
                    _input.MouseMove(new Vector2(-1, -1));
                break;
            case Sdl.EVENT_MOUSE_MOTION:
                _input.MouseMove(ToPixels(Sdl.Read<float>(e, Sdl.MotionX), Sdl.Read<float>(e, Sdl.MotionY)));
                break;
            case Sdl.EVENT_MOUSE_BUTTON_DOWN:
                _input.MouseDown(ToPixels(Sdl.Read<float>(e, Sdl.ButtonX), Sdl.Read<float>(e, Sdl.ButtonY)), LinuxKeys.Button(Sdl.Read<byte>(e, Sdl.ButtonButton)));
                break;
            case Sdl.EVENT_MOUSE_BUTTON_UP:
                _input.MouseUp(ToPixels(Sdl.Read<float>(e, Sdl.ButtonX), Sdl.Read<float>(e, Sdl.ButtonY)), LinuxKeys.Button(Sdl.Read<byte>(e, Sdl.ButtonButton)));
                break;
            case Sdl.EVENT_MOUSE_WHEEL:
            {
                var flip = Sdl.Read<uint>(e, Sdl.WheelDirection) == Sdl.MOUSEWHEEL_FLIPPED ? -1 : 1;
                // SDL: y > 0 away from the user, x > 0 right, in notches (fractions for precise devices)
                _input.Wheel(ToPixels(Sdl.Read<float>(e, Sdl.WheelMouseX), Sdl.Read<float>(e, Sdl.WheelMouseY)),
                    -flip * Sdl.Read<float>(e, Sdl.WheelX), flip * Sdl.Read<float>(e, Sdl.WheelY), precise: false, gestureBegan: false);
                break;
            }
            case Sdl.EVENT_KEY_DOWN:
            case Sdl.EVENT_KEY_UP:
            {
                var key = LinuxKeys.FromSdl(Sdl.Read<uint>(e, Sdl.KeyKeycode), Sdl.Read<uint>(e, Sdl.KeyScancode));
                // SDL's modifiers already include a modifier's own key going down (and not one going up), as WinForms has them
                _input.SetModifiers(LinuxKeys.Modifiers(Sdl.Read<ushort>(e, Sdl.KeyMod)));
                if (e.Type == Sdl.EVENT_KEY_DOWN)
                {
                    _input.KeyDown(key);
                    var typed = LinuxKeys.TypedControlChar(key);
                    if (typed != default)
                        _input.KeyPress(typed);
                }
                else
                    _input.KeyUp(key);
                break;
            }
            case Sdl.EVENT_TEXT_INPUT:
            {
                var text = Sdl.Read<IntPtr>(e, Sdl.TextText);
                if (text == IntPtr.Zero)
                    break;
                var utf8 = new ReadOnlySpan<byte>((byte*)text, StrLen((byte*)text));
                _utf8.Reset();
                var completed = false;
                while (!completed)
                {
                    _utf8.Convert(utf8, _text, flush: true, out var used, out var count, out completed);
                    utf8 = utf8[used..];
                    for (int i = 0; i < count; i++)
                        _input.KeyPress(_text[i]);
                }
                break;
            }
            case Sdl.EVENT_FINGER_DOWN:
                _input.TouchDown(Sdl.Read<long>(e, Sdl.FingerId), FingerPosition(e));
                break;
            case Sdl.EVENT_FINGER_MOTION:
                _input.TouchMove(Sdl.Read<long>(e, Sdl.FingerId), FingerPosition(e));
                break;
            case Sdl.EVENT_FINGER_UP:
                _input.TouchUp(Sdl.Read<long>(e, Sdl.FingerId), FingerPosition(e));
                break;
            case Sdl.EVENT_FINGER_CANCELED:
                _input.TouchUp(Sdl.Read<long>(e, Sdl.FingerId), FingerPosition(e)); // cancel: its TouchUp
                break;
        }
    }

    // Finger positions are normalized to the window (0..1)
    Vector2 FingerPosition(in Sdl.Event e) => new(Sdl.Read<float>(e, Sdl.FingerX) * _pixels.X, Sdl.Read<float>(e, Sdl.FingerY) * _pixels.Y);

    static int StrLen(byte* s)
    {
        var n = 0;
        while (s[n] != 0)
            n++;
        return n;
    }

    /// <summary>Applies title-independent state each frame: cursor visibility.</summary>
    public void Update()
    {
        UpdateSize();
        var hide = _open && !_showCursor && _input.IsInside;
        if (hide != _cursorHidden)
        {
            _cursorHidden = hide;
            if (hide)
                Sdl.SDL_HideCursor();
            else
                Sdl.SDL_ShowCursor();
        }
    }

    /// <summary>Why the last frame could not start (null: it did). Set by <see cref="BeginFrame"/>.</summary>
    public Exception? FrameError { get; private set; }

    /// <summary>Makes the GL context current on this window and returns the surface of its back buffer; null when the
    /// window cannot draw or the context cannot be made current (<see cref="FrameError"/>, tried again next frame).</summary>
    public SKSurface? BeginFrame()
    {
        _inFrame = false;
        if (!CanDraw)
            return null;
        var gpu = Gpu;
        Log?.BeginDrawable(false);
        try
        {
            gpu.MakeCurrent(_window);
        }
        catch (InvalidOperationException e)
        {
            FrameError = e;
            return null;
        }
        FrameError = null;
        var interval = VSync && LinuxApplication.IsVSyncWindow(this) ? 1 : 0;
        // EGL keeps the interval per drawable; SDL's Wayland backend keeps one for the process: set it each frame there
        if (interval != _swapInterval || LinuxApplication.IsWayland)
        {
            _swapInterval = interval;
            Sdl.SDL_GL_SetSwapInterval(interval); // EGL: for the drawable of this window, which is current now
        }
        if (_surface == null || _target == null || _target.Width != _pixels.X || _target.Height != _pixels.Y)
        {
            _surface?.Dispose();
            _target?.Dispose();
            // The window's default framebuffer (0), RGB 8 bit and an 8 bit stencil, origin bottom left as GL has it
            _target = new GRBackendRenderTarget(_pixels.X, _pixels.Y, 0, 8, new GRGlFramebufferInfo(0, 0x8051 /* GL_RGB8 */));
            _surface = SKSurface.Create(gpu.GRContext, _target, GRSurfaceOrigin.BottomLeft, SKColorType.Rgb888x);
        }
        Log?.EndDrawable(IntPtr.Zero);
        Log?.SetSize(_pixels.X, _pixels.Y, false);
        _inFrame = _surface != null;
        return _surface;
    }

    /// <summary>Sends Skia's drawing to GL and presents it.</summary>
    public void EndFrame()
    {
        _inFrame = false;
        _surface?.Flush();
        Gpu.GRContext.Submit();
        Log?.EndFlush();
        if (!_open || _window == IntPtr.Zero)
        {
            SwapsSkippedAfterClose++; // closed during the frame: nothing is presented on a closed window
            if (_destroyPending)
            {
                _destroyPending = false;
                DestroyNative();
            }
            return;
        }
        Log?.BeginPresent();
        Sdl.SDL_GL_SwapWindow(_window);
        Log?.EndPresent();
    }

    /// <summary>Frames that ended after the window was closed and were not presented (for tests).</summary>
    internal int SwapsSkippedAfterClose { get; private set; }

    public override void Dispose()
    {
        if (_disposed)
            return;
        Focus(false);
        Log?.Write(RefreshRate);
        _disposed = true;
        _input.Dispose();
        try
        {
            DestroyNative(); // nothing left to do when the window went already on close (Wayland)
        }
        finally
        {
            LinuxApplication.Unregister(this); // out of the order too
            _gpu.Dispose(); // the app's GL context goes with its last user
        }
    }
}
