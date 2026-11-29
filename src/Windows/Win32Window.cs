using System.Reactive.Linq;
using System.Runtime.InteropServices;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Skia.Renderer.CrossPlatform.Input;
using VL.Skia.Egl;
using static VL.Skia.Renderer.CrossPlatform.Windows.Win32;

namespace VL.Skia.Renderer.CrossPlatform.Windows;

/// <summary>
/// A window on Windows without WinForms: a Win32 window (per-monitor DPI aware v2) drawn with Skia on the app's
/// VL.Skia render context (ANGLE on Direct3D 11, the GRContext VL.Skia's renderers and Renderer (OffScreen
/// Cross-Platform) use, so their images draw here without a copy) through an EGL window surface, presented with
/// eglSwapBuffers. Closing hides it (the patch decides, as on the Mac). Input goes through the shared
/// <see cref="InputTranslator"/>: mouse, wheel, keys, text, touch (WM_POINTER; every contact gets its TouchUp, also on
/// cancel, capture loss, focus loss, hide and dispose). Bounds are in DIP from the top left of the primary screen
/// (pixels divided by the window's scale). Every Win32 or EGL call that sees sizes runs per-monitor DPI aware (v2),
/// whatever the process is (a console export is DPI unaware). Main thread only; a frame allocates nothing.
/// </summary>
internal sealed unsafe class Win32Window : SkiaWindow
{
    /// <summary>Draws one frame of a window into its back buffer (the render context is current).</summary>
    public interface IFrameDrawer
    {
        void Draw(SKSurface surface);
    }

    const uint Style = WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN | WS_CLIPSIBLINGS;
    const uint ExStyle = WS_EX_APPWINDOW;

    readonly Func<RenderContext> _getContext;
    readonly IDisposable? _lostSubscription;
    readonly InputTranslator _input;
    readonly IObservable<INotification> _notifications;
    IntPtr _hwnd;
    RenderContext? _context;
    EglSurface? _eglSurface;
    GRBackendRenderTarget? _target;
    SKSurface? _surface;
    bool _inFrame, _dropPending;
    Int2 _pixels;
    float _scale = 1;
    string _title;
    bool _open = true, _fullScreen, _focused, _showCursor = true, _disposed, _minimized, _trackingLeave;
    int _swapInterval = int.MinValue;
    WINDOWPLACEMENT _restorePlacement;
    IntPtr _monitor;
    float _refreshRate;
    Vector2 _lastMouse = new(-1, -1);

    /// <param name="getContext">The render context to draw with, asked for each frame (a new one after a device loss).</param>
    /// <param name="deviceLost">Fires before the render context goes (VL.Skia's RenderContextProvider.OnDeviceLost).</param>
    /// <param name="bounds">Client bounds in DIP; empty: 600 x 400, centered on the primary screen.</param>
    /// <param name="title">Window title.</param>
    /// <param name="show">Show the window at once. False (tests): it stays hidden but counts as open and draws.</param>
    public Win32Window(Func<RenderContext> getContext, IObservable<System.Reactive.Unit>? deviceLost, RectangleF bounds, string title, bool show = true)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063))
            throw new PlatformNotSupportedException("The Win32 window needs Windows 10 1703 or later (per-monitor DPI awareness v2)");
        _getContext = getContext;
        _title = title;
        _input = new InputTranslator(this);
        _notifications = Observable.Merge<INotification>(_input.Mouse.Notifications, _input.Keyboard.Notifications,
            _input.OtherNotifications, _input.TouchNotifications);
        using (DpiScope.PerMonitorV2())
        {
            if (WindowsApplication.Create(this, Style, ExStyle, unchecked((int)0x80000000), 0, 600, 400, title) == IntPtr.Zero) // CW_USEDEFAULT
            {
                _hwnd = IntPtr.Zero;
                var reason = Marshal.GetLastPInvokeErrorMessage();
                _input.Dispose();
                throw new InvalidOperationException($"CreateWindowExW failed: {reason}");
            }
            PlaceInitially(bounds);
        }
        _lostSubscription = deviceLost?.Subscribe(_ => DropSurface(lost: true));
        UpdateSize();
        UpdateMonitor();
        if (show)
        {
            ShowWindow(_hwnd, SW_SHOW);
            SetForegroundWindow(_hwnd);
        }
    }

    /// <summary>Called by <see cref="WindowsApplication"/> with the new HWND during CreateWindowExW.</summary>
    internal void Attach(IntPtr hwnd) => _hwnd = hwnd;

    public IntPtr Handle => _hwnd;

    /// <summary>Per-frame timing (VL_SKIA_FRAME_LOG), null when off.</summary>
    internal FrameLog? Log { get; } = FrameLog.CreateIfEnabled();

    /// <summary>The render context of the last frame (null before the first).</summary>
    public RenderContext? Context => _context;

    /// <summary>ANGLE's GL renderer string ("ANGLE (NVIDIA, NVIDIA GeForce ... Direct3D11 ...)"), after the first frame.</summary>
    public string Renderer { get; private set; } = "";

    // Bounds in DIP: pixels divided by the scale of the screen the window is on. The scale is the window's own DPI
    // (GetDpiForMonitor would answer for the process' awareness, none in a console export), so the window goes there
    // first and is placed again at the DPI it got
    void PlaceInitially(RectangleF bounds)
    {
        var centered = !(bounds.Width > 0 && bounds.Height > 0);
        var info = new MONITORINFOEXW { cbSize = (uint)sizeof(MONITORINFOEXW) };
        GetMonitorInfoW(MonitorFromPoint(default, MONITOR_DEFAULTTOPRIMARY), &info);
        var dpi = GetDpiForWindow(_hwnd);
        for (int pass = 0; pass < 3; pass++)
        {
            var scale = dpi / 96f;
            RECT r;
            if (centered)
            {
                int w = (int)MathF.Round(600 * scale), h = (int)MathF.Round(400 * scale);
                var work = info.rcWork;
                r = new RECT { Left = work.Left + (work.Width - w) / 2, Top = work.Top + (work.Height - h) / 2 };
                r.Right = r.Left + w;
                r.Bottom = r.Top + h;
            }
            else
            {
                r = new RECT { Left = (int)MathF.Round(bounds.X * scale), Top = (int)MathF.Round(bounds.Y * scale) };
                r.Right = r.Left + (int)MathF.Round(bounds.Width * scale);
                r.Bottom = r.Top + (int)MathF.Round(bounds.Height * scale);
            }
            AdjustWindowRectExForDpi(&r, Style, 0, ExStyle, dpi);
            SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOZORDER | SWP_NOACTIVATE);
            var now = GetDpiForWindow(_hwnd);
            if (now == dpi)
                break;
            dpi = now;
        }
    }

    public override string Title
    {
        get => _title;
        set
        {
            if (value == _title || _disposed)
                return;
            _title = value;
            fixed (char* t = value)
                SetWindowTextW(_hwnd, t);
        }
    }

    public override RectangleF ClientBounds
    {
        get
        {
            var p = new POINT();
            using (DpiScope.PerMonitorV2())
                ClientToScreen(_hwnd, &p);
            return new RectangleF(p.X / _scale, p.Y / _scale, _pixels.X / _scale, _pixels.Y / _scale);
        }
    }

    public override void SetClientBounds(RectangleF bounds)
    {
        if (_disposed)
            return;
        using (DpiScope.PerMonitorV2())
        {
            var r = new RECT { Left = (int)MathF.Round(bounds.X * _scale), Top = (int)MathF.Round(bounds.Y * _scale) };
            r.Right = r.Left + Math.Max(1, (int)MathF.Round(bounds.Width * _scale));
            r.Bottom = r.Top + Math.Max(1, (int)MathF.Round(bounds.Height * _scale));
            AdjustWindowRectExForDpi(&r, (uint)GetWindowLongPtrW(_hwnd, GWL_STYLE), 0, (uint)GetWindowLongPtrW(_hwnd, GWL_EXSTYLE), GetDpiForWindow(_hwnd));
            SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOZORDER | SWP_NOACTIVATE);
        }
        UpdateSize();
    }

    public override Int2 SizeInPixels => _pixels;

    /// <summary>The client area in DIP.</summary>
    public Vector2 ViewSize => new(_pixels.X / _scale, _pixels.Y / _scale);

    public override float Scaling => _scale;

    public override bool IsOpen => _open && !_disposed;

    public override bool IsFocused => _focused;

    /// <summary>Whether drawing makes sense: open and not minimized.</summary>
    public bool CanDraw => IsOpen && !_minimized;

    /// <summary>Whether the window can be seen (open, not minimized).</summary>
    public bool IsVisible => CanDraw;

    public override bool AlwaysOnTop
    {
        get => !_disposed && ((uint)GetWindowLongPtrW(_hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
        set
        {
            if (value == AlwaysOnTop || _disposed)
                return;
            SetWindowPos(_hwnd, value ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    public override bool FullScreen
    {
        get => _fullScreen;
        set
        {
            if (value == _fullScreen || _disposed)
                return;
            using var _ = DpiScope.PerMonitorV2();
            var style = (uint)GetWindowLongPtrW(_hwnd, GWL_STYLE);
            if (value)
            {
                // Borderless over the whole screen the window is on (as VL.Skia's renderer does it)
                var info = new MONITORINFOEXW { cbSize = (uint)sizeof(MONITORINFOEXW) };
                fixed (WINDOWPLACEMENT* p = &_restorePlacement)
                {
                    p->length = (uint)sizeof(WINDOWPLACEMENT);
                    GetWindowPlacement(_hwnd, p);
                }
                GetMonitorInfoW(MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST), &info);
                SetWindowLongPtrW(_hwnd, GWL_STYLE, (nint)((style & ~WS_OVERLAPPEDWINDOW) | WS_POPUP));
                var m = info.rcMonitor;
                SetWindowPos(_hwnd, IntPtr.Zero, m.Left, m.Top, m.Width, m.Height, SWP_NOOWNERZORDER | SWP_FRAMECHANGED);
            }
            else
            {
                SetWindowLongPtrW(_hwnd, GWL_STYLE, (nint)((style & ~WS_POPUP) | WS_OVERLAPPEDWINDOW));
                fixed (WINDOWPLACEMENT* p = &_restorePlacement)
                {
                    if (!_open)
                        p->showCmd = SW_HIDE; // closed meanwhile: it stays hidden
                    SetWindowPlacement(_hwnd, p);
                }
                SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_FRAMECHANGED);
            }
            _fullScreen = value;
            UpdateSize();
        }
    }

    public bool ShowCursor
    {
        get => _showCursor;
        set => _showCursor = value;
    }

    public bool VSync { get; set; } = true;

    public override Mouse Mouse => _input.Mouse;
    public override Keyboard Keyboard => _input.Keyboard;
    public override IObservable<INotification> Notifications => _notifications;

    /// <summary>The refresh rate of the window's screen in Hz, 0 when unknown.</summary>
    public float RefreshRate => _refreshRate;

    public override void Show()
    {
        if (_disposed)
            return;
        _open = true;
        ShowWindow(_hwnd, _minimized ? SW_RESTORE : SW_SHOW);
        SetForegroundWindow(_hwnd);
    }

    public override void Close()
    {
        if (!_open || _disposed)
            return;
        _open = false;
        ShowWindow(_hwnd, SW_HIDE);
        Focus(false);
        _input.CancelTouches(); // also when it never had the focus
        Log?.Write(RefreshRate);
    }

    void Focus(bool focused)
    {
        _focused = focused;
        _input.Focus(focused); // focus loss releases buttons, keys and touch contacts
    }

    void UpdateSize()
    {
        using var _ = DpiScope.PerMonitorV2();
        RECT r;
        GetClientRect(_hwnd, &r); // physical pixels: the window is per-monitor aware
        var pixels = new Int2(Math.Max(r.Width, 1), Math.Max(r.Height, 1));
        var dpi = GetDpiForWindow(_hwnd);
        _scale = dpi > 0 ? dpi / 96f : 1;
        if (pixels != _pixels)
        {
            _pixels = pixels;
            _input.ClientAreaChanged(new Vector2(pixels.X, pixels.Y));
        }
    }

    void UpdateMonitor()
    {
        var monitor = MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == _monitor)
            return;
        _monitor = monitor;
        var info = new MONITORINFOEXW { cbSize = (uint)sizeof(MONITORINFOEXW) };
        var mode = new DEVMODEW { dmSize = (ushort)sizeof(DEVMODEW) };
        _refreshRate = GetMonitorInfoW(monitor, &info) != 0 && EnumDisplaySettingsW(info.szDevice, ENUM_CURRENT_SETTINGS, &mode) != 0
            && mode.dmDisplayFrequency > 1 ? mode.dmDisplayFrequency : 0;
        // DWM knows the exact rate (59.94 ...) of the screen it composes for: take it when it is the same within 1 Hz
        if (DwmTiming.TryGet(out _, out _, out var dwmRate) && Math.Abs(dwmRate - _refreshRate) < 1)
            _refreshRate = (float)dwmRate;
    }

    /// <summary>Applies state each frame: size, monitor, minimized, cursor.</summary>
    public void Update()
    {
        if (_disposed)
            return;
        using var _ = DpiScope.PerMonitorV2();
        UpdateSize();
        UpdateMonitor();
        _minimized = IsIconic(_hwnd) != 0;
    }

    /// <summary>After DefWindowProc's modal loop (move, size, system menu): sizes, and buttons it took the release of.</summary>
    internal void AfterModalLoop()
    {
        UpdateSize();
        if (_input.PressedButtons != MouseButtons.None && GetCapture() != _hwnd)
            _input.ReleaseButtonsNotPressed(MouseButtons.None, _lastMouse);
    }

    // Client position (pixels) of a message's lParam
    static Vector2 ClientPosition(nint l) => new(LoWord(l), HiWord(l));

    Vector2 ScreenToClientPosition(nint l)
    {
        var p = new POINT { X = LoWord(l), Y = HiWord(l) };
        ScreenToClient(_hwnd, &p);
        return new Vector2(p.X, p.Y);
    }

    static Keys CurrentModifiers()
    {
        var m = Keys.None;
        if (GetKeyState(VK_SHIFT) < 0)
            m |= Keys.Shift;
        if (GetKeyState(VK_CONTROL) < 0)
            m |= Keys.Control;
        if (GetKeyState(VK_MENU) < 0)
            m |= Keys.Alt;
        return m;
    }

    void MouseDown(Vector2 position, MouseButtons button)
    {
        _input.SetModifiers(CurrentModifiers());
        if (_input.PressedButtons == MouseButtons.None)
            SetCapture(_hwnd); // the window keeps the mouse while a button is held, also outside
        _input.MouseDown(position, button);
    }

    void MouseUp(Vector2 position, MouseButtons button)
    {
        _input.SetModifiers(CurrentModifiers());
        _input.MouseUp(position, button);
        if (_input.PressedButtons == MouseButtons.None && GetCapture() == _hwnd)
            ReleaseCapture();
    }

    void Touch(uint msg, nint w, nint l)
    {
        var id = (uint)(w & 0xFFFF);
        int type;
        if (GetPointerType(id, &type) == 0 || type != PT_TOUCH)
            return;
        Touch(msg, id, ScreenToClientPosition(l), ((uint)(w >> 16) & POINTER_MESSAGE_FLAG_CANCELED) != 0);
    }

    /// <summary>A touch pointer message (also the test hook: synthetic pointer ids have no pointer type).</summary>
    internal void Touch(uint msg, uint id, Vector2 position, bool canceled)
    {
        switch (msg)
        {
            case WM_POINTERDOWN when !canceled:
                _input.TouchDown(id, position);
                break;
            case WM_POINTERUPDATE when !canceled:
                _input.TouchMove(id, position);
                break;
            default: // up, canceled, capture lost, left: its TouchUp (the cancel rule)
                _input.TouchUp(id, position);
                break;
        }
    }

    /// <summary>A message for this window (from <see cref="WindowsApplication"/>'s window procedure). True: handled,
    /// <paramref name="result"/> is the answer; false: DefWindowProc gets it too.</summary>
    internal bool HandleMessage(uint msg, nint w, nint l, out nint result)
    {
        result = 0;
        if (_disposed)
            return false;
        switch (msg)
        {
            case WM_CLOSE:
                if (CloseRequested?.Invoke() != true)
                    Close();
                return true;
            case WM_GETDLGCODE:
                // All keys and characters are ours: the vvvv editor's WinForms loop hands keyboard messages of windows
                // it does not know to IsDialogMessage, which keeps them (dialog navigation) unless the window asks
                result = DLGC_WANTALLKEYS | DLGC_WANTARROWS | DLGC_WANTTAB | DLGC_WANTCHARS;
                return true;
            case WM_ERASEBKGND:
                result = 1; // the swap chain covers the client area: no flicker from GDI
                return true;
            case WM_SIZE:
                _minimized = w == SIZE_MINIMIZED;
                if (!_minimized)
                    UpdateSize();
                return false;
            case WM_DPICHANGED:
            {
                var r = *(RECT*)l; // the suggested window rectangle at the new DPI
                if (_fullScreen)
                {
                    // Full screen: cover the screen the window is on, not the suggested rectangle
                    var info = new MONITORINFOEXW { cbSize = (uint)sizeof(MONITORINFOEXW) };
                    if (GetMonitorInfoW(MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST), &info) != 0)
                        r = info.rcMonitor;
                }
                SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOZORDER | SWP_NOACTIVATE);
                UpdateSize();
                return true;
            }
            case WM_DISPLAYCHANGE:
                _monitor = IntPtr.Zero; // the refresh rate may have changed
                return false;
            case WM_SETFOCUS:
                Focus(true);
                return false;
            case WM_KILLFOCUS:
                Focus(false);
                return false;
            case WM_SETCURSOR:
                if (!_showCursor && LoWord(l) == HTCLIENT)
                {
                    SetCursor(IntPtr.Zero);
                    result = 1;
                    return true;
                }
                return false;
            case WM_MOUSEMOVE:
            {
                if (!_trackingLeave)
                {
                    var tme = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TME_LEAVE, hwndTrack = _hwnd };
                    _trackingLeave = TrackMouseEvent(&tme) != 0;
                }
                _input.SetModifiers(CurrentModifiers());
                _lastMouse = ClientPosition(l);
                _input.MouseMove(_lastMouse);
                return true;
            }
            case WM_MOUSELEAVE:
                _trackingLeave = false;
                if (_input.PressedButtons == MouseButtons.None)
                    _input.MouseMove(new Vector2(-1, -1));
                return true;
            case WM_LBUTTONDOWN or WM_LBUTTONDBLCLK:
                MouseDown(ClientPosition(l), MouseButtons.Left);
                return true;
            case WM_RBUTTONDOWN or WM_RBUTTONDBLCLK:
                MouseDown(ClientPosition(l), MouseButtons.Right);
                return true;
            case WM_MBUTTONDOWN or WM_MBUTTONDBLCLK:
                MouseDown(ClientPosition(l), MouseButtons.Middle);
                return true;
            case WM_XBUTTONDOWN or WM_XBUTTONDBLCLK:
                MouseDown(ClientPosition(l), HiWord(w) == 1 ? MouseButtons.XButton1 : MouseButtons.XButton2);
                result = 1;
                return true;
            case WM_LBUTTONUP:
                MouseUp(ClientPosition(l), MouseButtons.Left);
                return true;
            case WM_RBUTTONUP:
                MouseUp(ClientPosition(l), MouseButtons.Right);
                return false; // DefWindowProc: WM_CONTEXTMENU (nothing for us)
            case WM_MBUTTONUP:
                MouseUp(ClientPosition(l), MouseButtons.Middle);
                return true;
            case WM_XBUTTONUP:
                MouseUp(ClientPosition(l), HiWord(w) == 1 ? MouseButtons.XButton1 : MouseButtons.XButton2);
                result = 1;
                return true;
            case WM_CAPTURECHANGED:
                if (l != _hwnd && _input.PressedButtons != MouseButtons.None)
                    _input.ReleaseButtonsNotPressed(MouseButtons.None, _lastMouse); // another window took the mouse
                return true;
            case WM_MOUSEWHEEL:
                _input.SetModifiers(CurrentModifiers());
                // Positive away from the user, 120 per notch (precision touchpads send fractions)
                _input.Wheel(ScreenToClientPosition(l), 0, HiWord(w) / 120.0, precise: false, gestureBegan: false);
                return true;
            case WM_MOUSEHWHEEL:
                _input.SetModifiers(CurrentModifiers());
                // Positive to the right; the translator's horizontal delta is AppKit's (positive left)
                _input.Wheel(ScreenToClientPosition(l), -HiWord(w) / 120.0, 0, precise: false, gestureBegan: false);
                return true;
            case WM_KEYDOWN or WM_SYSKEYDOWN:
                _input.SetModifiers(CurrentModifiers());
                _input.KeyDown((Keys)(int)w); // VL's Keys are the virtual key codes, as in WinForms
                return msg == WM_KEYDOWN; // WM_SYSKEYDOWN: DefWindowProc for Alt+F4 and Alt+Space
            case WM_KEYUP or WM_SYSKEYUP:
                _input.SetModifiers(CurrentModifiers());
                _input.KeyUp((Keys)(int)w);
                return msg == WM_KEYUP;
            case WM_CHAR:
            {
                // Text, IME results included; control characters only as WinForms' KeyPress has them for keys
                var c = (char)w;
                if (c >= ' ' || c is '\b' or '\r' or '\t' or '\u001B')
                    _input.KeyPress(c);
                return true;
            }
            case WM_SYSCHAR:
                return w == '\r'; // Alt+Enter (full screen): no beep
            case WM_POINTERDOWN or WM_POINTERUPDATE or WM_POINTERUP or WM_POINTERCAPTURECHANGED or WM_POINTERLEAVE:
                Touch(msg, w, l);
                return false; // DefWindowProc: the mouse messages Windows makes from the primary touch
            case WM_DESTROY:
                return true;
        }
        return false;
    }

    /// <summary>Draws a frame: makes the render context current on this window's surface, lets
    /// <paramref name="drawer"/> draw into the back buffer, sends Skia's drawing to the GPU, presents, and makes the
    /// previous context current again. False when the window cannot draw (closed, minimized) or the frame could not
    /// start (no render context, no window surface, not current: <see cref="FrameError"/>; tried again next frame).</summary>
    public bool Render(IFrameDrawer drawer)
    {
        if (!CanDraw || _inFrame)
            return false;
        // Per-monitor aware while ANGLE sizes its swap chain from the client area (an unaware thread gets scaled
        // sizes); not while the patch draws. Restored however the frame ends.
        var dpi = DpiScope.PerMonitorV2();
        try
        {
            RenderContext context;
            EglSurface eglSurface;
            EglContext.Scope scope;
            try
            {
                context = _getContext();
                if (!ReferenceEquals(context, _context))
                {
                    DropSurface(lost: _context == null || _context.IsLost || _context.IsDisposed);
                    _context = context;
                }
                Log?.BeginDrawable(false);
                eglSurface = _eglSurface ??= context.EglContext.CreatePlatformWindowSurface(_hwnd, directComposition: false);
                scope = context.MakeCurrent(forRendering: true, eglSurface);
            }
            catch (Exception e)
            {
                // Device removed, driver reset, no window surface: as a device loss, the surface goes and the next
                // frame starts over; nothing is thrown out of the node every frame
                FrameError = e;
                DropSurface(lost: _context == null || _context.IsLost || _context.IsDisposed);
                return false;
            }
            FrameError = null;
            using (scope)
                return Draw(drawer, context, eglSurface, ref dpi);
        }
        finally
        {
            dpi.Dispose();
        }
    }

    /// <summary>Why the last frame could not start (null: it did). Set by <see cref="Render"/>.</summary>
    public Exception? FrameError { get; private set; }

    bool Draw(IFrameDrawer drawer, RenderContext context, EglSurface eglSurface, ref DpiScope dpi)
    {
        _inFrame = true;
        try
        {
            if (Renderer.Length == 0)
            {
                var renderer = Gl.Gles.glGetString(Gl.Gles.RENDERER);
                Renderer = renderer != null ? Marshal.PtrToStringAnsi((IntPtr)renderer) ?? "ANGLE" : "ANGLE";
            }
            var interval = VSync && WindowsApplication.IsVSyncWindow(this) ? 1 : 0;
            if (interval != _swapInterval)
            {
                _swapInterval = interval;
                context.EglContext.SwapInterval(interval); // for the surface current now
            }
            // ANGLE resizes its swap chain to the client area when it is made current or swapped
            var size = eglSurface.Size;
            if (size.X <= 0 || size.Y <= 0)
                size = _pixels;
            if (_surface == null || _target == null || _target.Width != size.X || _target.Height != size.Y)
            {
                _surface?.Dispose();
                _target?.Dispose();
                // The window's default framebuffer (0), RGBA 8 bit, the context's samples and an 8 bit stencil, origin bottom left
                _target = new GRBackendRenderTarget(size.X, size.Y, context.SampleCount, 8, new GRGlFramebufferInfo(0, 0x8058 /* GL_RGBA8 */));
                _surface = SKSurface.Create(context.SkiaContext, _target, GRSurfaceOrigin.BottomLeft, SKColorType.Rgba8888,
                    context.UseLinearColorspace ? SKColorSpace.CreateSrgbLinear() : null);
            }
            Log?.EndDrawable(IntPtr.Zero);
            Log?.SetSize(size.X, size.Y, WindowsApplication.InModalLoop);
            var surface = _surface;
            dpi.Dispose();
            try
            {
                drawer.Draw(surface);
            }
            finally
            {
                dpi = DpiScope.PerMonitorV2();
                surface.Flush();
                context.SkiaContext.Submit();
                Log?.EndFlush();
                Log?.BeginPresent();
                if (!context.EglContext.SwapBuffers(eglSurface) && context.IsLost)
                    _dropPending = true;
                Log?.EndPresent();
            }
            return true;
        }
        finally
        {
            _inFrame = false;
            if (_dropPending)
            {
                _dropPending = false;
                DropSurface(lost: true); // a device loss during the frame: the surface goes after it
            }
        }
    }

    /// <summary>The surface goes (another context, device lost, dispose). Lost: only Skia's wrappers are released.</summary>
    void DropSurface(bool lost)
    {
        if (_inFrame)
        {
            _dropPending = true; // the frame still draws into it (a layer may report the device loss)
            return;
        }
        if (_surface == null && _target == null && _eglSurface == null)
            return;
        var context = _context;
        if (!lost && context != null && !context.IsDisposed && !context.IsLost && !_inFrame)
        {
            try
            {
                using (context.MakeCurrent(forRendering: false))
                {
                    _surface?.Dispose();
                    _target?.Dispose();
                }
            }
            catch (Exception)
            {
                // lost meanwhile
            }
        }
        else
        {
            _surface?.Dispose();
            _target?.Dispose();
        }
        _surface = null;
        _target = null;
        try
        {
            _eglSurface?.Dispose();
        }
        catch (Exception)
        {
            // the display went with the device
        }
        _eglSurface = null;
        _swapInterval = int.MinValue;
    }

    public override void Dispose()
    {
        if (_disposed)
            return;
        Focus(false);
        _input.CancelTouches();
        Log?.Write(RefreshRate);
        _disposed = true;
        _input.Dispose();
        _lostSubscription?.Dispose();
        DropSurface(lost: false);
        WindowsApplication.Unregister(_hwnd, this);
        DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
    }
}
