using System.Reactive.Linq;
using System.Runtime.InteropServices;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Skia.Renderer.CrossPlatform.Input;
using VL.Skia.Renderer.CrossPlatform.Interop;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace VL.Skia.Renderer.CrossPlatform.Mac;

/// <summary>
/// An NSWindow whose content view hosts a CAMetalLayer that Skia draws into through Metal. Lives on the main thread:
/// the owner calls <see cref="Update"/> once per frame (state, size, focus) and <see cref="BeginFrame"/> /
/// <see cref="EndFrame"/> to draw. Input arrives through <see cref="MacApplication.Pump"/>.
/// </summary>
internal sealed class MacWindow : SkiaWindow, IProjectionSpace, IWorldSpace2d
{
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")] static extern IntPtr CGColorSpaceCreateWithName(IntPtr name);
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")] static extern void CGColorSpaceRelease(IntPtr space);

    // NSEventType
    const ulong LeftMouseDown = 1, LeftMouseUp = 2, RightMouseDown = 3, RightMouseUp = 4, MouseMoved = 5,
        LeftMouseDragged = 6, RightMouseDragged = 7, KeyDownType = 10, KeyUpType = 11, FlagsChangedType = 12,
        ScrollWheel = 22, Rotate = 18, Magnify = 30, SmartMagnify = 32, OtherMouseDown = 25, OtherMouseUp = 26, OtherMouseDragged = 27;

    // NSWindowStyleMask
    const ulong Titled = 1, Closable = 2, Miniaturizable = 4, Resizable = 8, FullScreenMask = 1 << 14;
    const ulong NSEventPhaseBegan = 1, NSEventPhaseMayBegin = 1 << 5;
    const long MTLPixelFormatBGRA8Unorm = 80;
    const ulong NSWindowOcclusionStateVisible = 1 << 1;

    readonly MetalContext.Handle _gpu;
    readonly InputTranslator _input;
    readonly IObservable<INotification> _notifications;
    readonly IntPtr _window, _view, _layer;
    readonly SurfaceCache _surfaces = new();
    readonly PresentQueue _presented = new();
    string _title = "";
    bool _eventFromScreen, _liveResize;
    // During a live resize: present in the window's transaction (presentsWithTransaction), so the content resizes with
    // the frame and a frame never waits for a drawable. On the M1 (runs 6-9, 2026-11-27) the longest on-screen gaps
    // while resizing were 350-983 ms this way vs 1717-2083 ms presenting as usual. VL_SKIA_RESIZE_TRANSACTION=0: as usual.
    static readonly bool s_resizeTransaction = Environment.GetEnvironmentVariable("VL_SKIA_RESIZE_TRANSACTION") != "0";
    bool _quitRequested;
    bool _open = true, _focused, _vsync = true, _showCursor = true, _cursorHidden, _disposed;
    double _scale, _viewWidth, _viewHeight;
    int _pixelWidth, _pixelHeight;

    public MacWindow(object app, RectangleF bounds, string title)
    {
        MacApplication.EnsureStarted();
        _gpu = MetalContext.Acquire(app);
        _input = new InputTranslator(this);
        _notifications = Observable.Merge<INotification>(_input.Mouse.Notifications, _input.Keyboard.Notifications, _input.OtherNotifications);

        var pool = objc_autoreleasePoolPush();
        try
        {
            var content = bounds.Width > 0 && bounds.Height > 0
                ? Geometry.TopLeftToCocoa(bounds, PrimaryScreenHeight())
                : new CGRect(0, 0, 600, 400);
            _window = InitWindow(P(MacApplication.WindowClass, Sel.Alloc), Sel.InitWithContentRect, content,
                Titled | Closable | Miniaturizable | Resizable, 2 /* buffered */, 0);
            V(_window, Sel.SetReleasedWhenClosed, (byte)0);
            V(_window, Sel.SetAcceptsMouseMovedEvents, (byte)1);
            V(_window, Sel.SetCollectionBehavior, 1L << 7); // NSWindowCollectionBehaviorFullScreenPrimary
            V(_window, Sel.SetTabbingMode, 2L); // NSWindowTabbingModeDisallowed
            V(_window, Sel.SetMinSize, new CGSize(64, 48));
            if (bounds.Width <= 0 || bounds.Height <= 0)
                V(_window, Sel.Center);

            _layer = P(P(Class("CAMetalLayer"), Sel.Layer), Sel.Retain);
            var gpu = _gpu.Context;
            V(_layer, Sel.SetDevice, gpu.Device);
            V(_layer, Sel.SetPixelFormat, MTLPixelFormatBGRA8Unorm);
            V(_layer, Sel.SetFramebufferOnly, (byte)0);
            V(_layer, Sel.SetDisplaySyncEnabled, (byte)1);
            V(_layer, Sel.SetMaximumDrawableCount, 3L);
            V(_layer, Sel.SetOpaque, (byte)1);
            var srgb = CGColorSpaceCreateWithName(Marshal.ReadIntPtr(NativeLibrary.GetExport(
                NativeLibrary.Load("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics"), "kCGColorSpaceSRGB")));
            V(_layer, Sel.SetColorspace, srgb);
            CGColorSpaceRelease(srgb);

            // Layer-hosting view: setLayer before setWantsLayer
            _view = P(P(MacApplication.ViewClass, Sel.Alloc), Sel.Init);
            V(_view, Sel.SetLayer, _layer);
            V(_view, Sel.SetWantsLayer, (byte)1);
            V(_window, Sel.SetContentView, _view);
            V(_window, Sel.MakeFirstResponder, _view);

            Title = title;
            MacApplication.Register(this);
            V(_window, Sel.MakeKeyAndOrderFront, IntPtr.Zero);
            MacApplication.Activate();
            UpdateState();
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    public IntPtr Handle => _window;

    /// <summary>The buttons VL holds (after a MouseDown, until its MouseUp).</summary>
    internal VL.Lib.IO.MouseButtons PressedButtons => _input.PressedButtons;
    public IntPtr View => _view;

    /// <summary>Called while the user resizes the window (AppKit's live resize loop): draw a frame at the new size.</summary>
    public Action? LiveResize { get; set; }

    public void OnLiveResize()
    {
        if (_disposed || !_open)
            return;
        var pool = objc_autoreleasePoolPush();
        try
        {
            UpdateState();
            LiveResize?.Invoke();
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }
    public long WindowNumber => L(_window, Sel.WindowNumber);
    public MetalContext Gpu => _gpu.Context;

    /// <summary>A recent vsync (when the display showed one of this window's frames), CACurrentMediaTime; 0 unknown.</summary>
    public double LastVsync
    {
        get
        {
            _presented.Pending();
            return _presented.LastShown;
        }
    }

    /// <summary>Per-frame timing (VL_SKIA_FRAME_LOG), null when off.</summary>
    internal FrameLog? Log { get; } = FrameLog.CreateIfEnabled();
    public string DeviceName => _gpu.Context.DeviceName;

    public override string Title
    {
        get => _title;
        set
        {
            value ??= "";
            if (string.Equals(value, _title, StringComparison.Ordinal))
                return;
            _title = value;
            var pool = objc_autoreleasePoolPush();
            V(_window, Sel.SetTitle, NSString(value));
            objc_autoreleasePoolPop(pool);
        }
    }

    public bool VSync
    {
        get => _vsync;
        set
        {
            if (value == _vsync)
                return;
            _vsync = value;
            V(_layer, Sel.SetDisplaySyncEnabled, value ? (byte)1 : (byte)0);
        }
    }

    public bool ShowCursor
    {
        get => _showCursor;
        set
        {
            _showCursor = value;
            UpdateCursor();
        }
    }

    // Read by the patch (Client Bounds) outside the frame's autorelease pool: what autoreleases has a pool of its own
    public override RectangleF ClientBounds
    {
        get
        {
            var pool = objc_autoreleasePoolPush();
            try
            {
                var frame = Rect(_window, Sel.Frame);
                var content = Rect(_window, Sel.ContentRectForFrameRect, frame);
                return Geometry.CocoaToTopLeft(content, PrimaryScreenHeight());
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }
    }

    public override void SetClientBounds(RectangleF bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || FullScreen)
            return;
        var pool = objc_autoreleasePoolPush();
        try
        {
            var content = Geometry.TopLeftToCocoa(bounds, PrimaryScreenHeight());
            var frame = Rect(_window, Sel.FrameRectForContentRect, content);
            V(_window, Sel.SetFrameDisplay, frame, 1);
            UpdateState();
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    public override Int2 SizeInPixels => new(_pixelWidth, _pixelHeight);
    /// <summary>Size of the client area in points.</summary>
    public Vector2 ViewSize => new((float)_viewWidth, (float)_viewHeight);

    static int s_maxFpsSupported; // 0 unknown, 1 yes, -1 no (NSScreen.maximumFramesPerSecond is macOS 12+)

    /// <summary>The maximum refresh rate of the screen the window is on (Hz), 0 when unknown.</summary>
    public float RefreshRate
    {
        get
        {
            var pool = objc_autoreleasePoolPush(); // -[NSWindow screen] autoreleases
            try
            {
                var screen = P(_window, Sel.Screen);
                if (screen == IntPtr.Zero)
                    return 0;
                if (s_maxFpsSupported == 0)
                    s_maxFpsSupported = B(screen, Sel.RespondsToSelector, (long)Sel.MaximumFramesPerSecond) != 0 ? 1 : -1;
                return s_maxFpsSupported > 0 ? L(screen, Sel.MaximumFramesPerSecond) : 0;
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }
    }
    public override float Scaling => (float)_scale;
    public override bool IsOpen => _open;
    public override bool IsFocused => _focused;
    public override Mouse Mouse => _input.Mouse;
    public override Keyboard Keyboard => _input.Keyboard;
    public override IObservable<INotification> Notifications => _notifications;

    const long NormalWindowLevel = 0, FloatingWindowLevel = 3;

    public override bool AlwaysOnTop
    {
        get => L(_window, Sel.Level) >= FloatingWindowLevel;
        set
        {
            if (value != AlwaysOnTop)
                V(_window, Sel.SetLevel, value ? FloatingWindowLevel : NormalWindowLevel);
        }
    }

    public override bool FullScreen
    {
        get => (U(_window, Sel.StyleMask) & FullScreenMask) != 0;
        set
        {
            if (value != FullScreen && _open)
                V(_window, Sel.ToggleFullScreen, IntPtr.Zero);
        }
    }

    /// <summary>Whether drawing makes sense: open, not minimized, at least partly visible on screen.</summary>
    public bool CanDraw => _open && (U(_window, Sel.OcclusionState) & NSWindowOcclusionStateVisible) != 0
        && B(_window, Sel.IsMiniaturized) == 0;

    public override void Show()
    {
        if (_disposed)
            return;
        _open = true;
        var pool = objc_autoreleasePoolPush();
        V(_window, Sel.MakeKeyAndOrderFront, IntPtr.Zero);
        MacApplication.Activate();
        objc_autoreleasePoolPop(pool);
    }

    public override void Close()
    {
        if (!_open)
            return;
        var pool = objc_autoreleasePoolPush();
        V(_window, Sel.OrderOut, IntPtr.Zero);
        objc_autoreleasePoolPop(pool);
        OnClosed();
    }

    void OnClosed()
    {
        _open = false;
        _input.Focus(false);
        UpdateCursor();
    }

    /// <summary>Once per frame, inside an autorelease pool: open/closed, size, Retina scale, focus.</summary>
    public void Update()
    {
        if (_disposed)
            return;
        if (_quitRequested)
        {
            _quitRequested = false;
            if (_open)
                Close();
        }
        UpdateState();
    }

    /// <summary>The user chose Quit: the window closes in its next <see cref="Update"/>.</summary>
    public void RequestQuit() => _quitRequested = true;

    /// <summary>A button VL holds that the mouse no longer presses (its mouse-up went to AppKit's resize or move
    /// loop) is released at the mouse's position. Called when such a loop ended.</summary>
    public void ReleaseStuckButtons()
    {
        if (_disposed || _input.PressedButtons == MouseButtons.None)
            return;
        var pressed = InputTranslator.ButtonsFromPressedMask(U(Class("NSEvent"), Sel.PressedMouseButtons));
        if ((_input.PressedButtons & ~pressed) == MouseButtons.None)
            return;
        var p = Point(_window, Sel.ConvertPointFromScreen, Point(Class("NSEvent"), Sel.MouseLocation));
        _input.ReleaseButtonsNotPressed(pressed, Geometry.ToClientPixels(p.X, p.Y, _viewHeight, _scale));
    }

    void UpdateState()
    {
        if (_open && B(_window, Sel.IsVisible) == 0 && B(_window, Sel.IsMiniaturized) == 0 && !MacApplication.IsHidden)
            OnClosed(); // the close button orders the window out (it is not released); a hidden app's windows stay open
        if (!_open)
            return;

        var size = Rect(_view, Sel.Bounds).Size;
        var scale = D(_window, Sel.BackingScaleFactor);
        if (size.Width != _viewWidth || size.Height != _viewHeight || scale != _scale)
        {
            (_viewWidth, _viewHeight, _scale) = (size.Width, size.Height, scale);
            (_pixelWidth, _pixelHeight) = Geometry.ToPixelSize(size, scale);
            V(_layer, Sel.SetContentsScale, scale);
            V(_layer, Sel.SetDrawableSize, new CGSize(_pixelWidth, _pixelHeight));
            _surfaces.Clear();
            _input.ClientAreaChanged(new Vector2(_pixelWidth, _pixelHeight));
        }
        _input.Focus(B(_window, Sel.IsKeyWindow) != 0);
        _focused = B(_window, Sel.IsKeyWindow) != 0;
    }

    void UpdateCursor()
    {
        var hide = _open && !_showCursor && _input.IsInside;
        if (hide == _cursorHidden)
            return;
        _cursorHidden = hide;
        V(Class("NSCursor"), hide ? Sel.Hide : Sel.Unhide);
    }

    /// <summary>
    /// The next drawable's surface, or null when nothing can be drawn now. With VSync the layer paces this to the
    /// display (it waits only when three frames are already queued, as a swap chain does). Call inside an autorelease
    /// pool and finish with <see cref="EndFrame"/> in the same pool.
    /// </summary>
    public SKSurface? BeginFrame(out IntPtr drawable, bool timerPaced = false)
    {
        drawable = IntPtr.Zero;
        if (_disposed || !CanDraw)
            return null;
        // Paced by the mainloop's timer: never wait for a drawable. When two frames are still waiting for the display and
        // the older of them was presented more than three refresh periods ago, the display is behind and this frame is
        // skipped (it has enough to show); waiting would make this frame late and the timer and the display beat against
        // each other. Two frames that waited less are the compositor's own queue: a window's frame takes two periods from
        // its present to the screen, and one whose drawing still runs on the GPU then, as a patch with a 3D scene hands
        // over, up to three, so skipping after two dropped up to every sixth frame of such a patch.
        // Faster loops (Max FPS 0) wait for a drawable: that paces them to the display.
        // During a live resize the window server shows only some frames (in step with its resize): presentedTime is late
        // or never set then, so nothing counts as waiting and no frame is skipped
        var inLiveResize = B(_view, Sel.InLiveResize) != 0;
        var liveResize = s_resizeTransaction && inLiveResize;
        if (liveResize != _liveResize)
        {
            _liveResize = liveResize;
            V(_layer, Sel.SetPresentsWithTransaction, liveResize ? (byte)1 : (byte)0);
        }
        if (timerPaced && _vsync && !inLiveResize && _presented.Pending(out var oldest) >= PresentQueue.MaxPending && Behind(oldest))
        {
            Log?.Skip();
            return null;
        }
        Log?.BeginDrawable(timerPaced);
        drawable = P(_layer, Sel.NextDrawable);
        Log?.EndDrawable(drawable);
        Log?.SetSize(_pixelWidth, _pixelHeight, inLiveResize);
        if (drawable == IntPtr.Zero)
            return null;
        var texture = P(drawable, Sel.Texture);
        return _surfaces.Get(_gpu.Context.GRContext, texture);
    }

    /// <summary>Whether a frame presented at that time (CACurrentMediaTime) and not shown yet waited more than three refresh
    /// periods, longer than the GPU and the compositor keep a frame that is on its way.</summary>
    bool Behind(double presented)
    {
        var hz = RefreshRate;
        return FrameLog.CACurrentMediaTime() - presented > 3.0 / (hz > 0 ? hz : 60);
    }

    /// <summary>Flushes Skia's work and presents the drawable after it on the same queue.</summary>
    public void EndFrame(SKSurface surface, IntPtr drawable)
    {
        var gr = _gpu.Context.GRContext;
        surface.Flush();
        gr.Submit();
        Log?.EndFlush();
        Log?.BeginPresent();
        var commandBuffer = P(_gpu.Context.Queue, Sel.CommandBuffer);
        if (_liveResize)
        {
            // In the window's own transaction, so the content changes size together with the frame (no stretching)
            V(commandBuffer, Sel.Commit);
            V(commandBuffer, Sel.WaitUntilScheduled);
            V(drawable, Sel.Present);
        }
        else
        {
            V(commandBuffer, Sel.PresentDrawable, drawable);
            V(commandBuffer, Sel.Commit);
        }
        _presented.Add(drawable);
        Log?.EndPresent();
    }

    /// <summary>An AppKit event for this window, before AppKit handles it. A mouse-down comes by <see cref="OnMouseDown"/>.</summary>
    public void OnEvent(IntPtr e, bool fromScreen)
    {
        _eventFromScreen = fromScreen;
        if (_disposed)
            return;
        var type = U(e, Sel.Type);
        switch (type)
        {
            case LeftMouseUp or RightMouseUp or OtherMouseUp:
                _input.SetModifierFlags(U(e, Sel.ModifierFlags));
                _input.MouseUp(Position(e), Button(type, e));
                UpdateCursor();
                break;
            case MouseMoved or LeftMouseDragged or RightMouseDragged or OtherMouseDragged:
                _input.SetModifierFlags(U(e, Sel.ModifierFlags));
                if (type == MouseMoved && _input.PressedButtons != MouseButtons.None)
                    _input.ReleaseButtonsNotPressed(MouseButtons.None, Position(e)); // a move without a button: a mouse-up was lost
                _input.MouseMove(Position(e));
                UpdateCursor();
                break;
            case ScrollWheel:
                {
                    _input.SetModifierFlags(U(e, Sel.ModifierFlags));
                    var p = Position(e);
                    if (!Inside(p))
                        break;
                    var phase = U(e, Sel.Phase);
                    _input.Wheel(p, D(e, Sel.ScrollingDeltaX), D(e, Sel.ScrollingDeltaY),
                        B(e, Sel.HasPreciseScrollingDeltas) != 0, (phase & (NSEventPhaseBegan | NSEventPhaseMayBegin)) != 0);
                    break;
                }
            case Magnify or Rotate or SmartMagnify:
                {
                    _input.SetModifierFlags(U(e, Sel.ModifierFlags));
                    var p = Position(e);
                    if (type == SmartMagnify)
                        _input.SmartMagnify(p);
                    else if (type == Magnify)
                        _input.Magnify(p, D(e, Sel.Magnification), U(e, Sel.Phase));
                    else
                        _input.Rotate(p, F(e, Sel.Rotation), U(e, Sel.Phase));
                    break;
                }
            case KeyDownType:
                OnKeyDown(e);
                break;
            case KeyUpType:
                {
                    _input.SetModifierFlags(U(e, Sel.ModifierFlags));
                    var keyCode = (ushort)U(e, Sel.KeyCode);
                    _input.KeyUp(KeyMapping.FromMacKeyCode(keyCode, FirstChar(P(e, Sel.CharactersIgnoringModifiers))));
                    break;
                }
            case FlagsChangedType:
                _input.FlagsChanged((ushort)U(e, Sel.KeyCode), U(e, Sel.ModifierFlags));
                break;
        }
    }

    /// <summary>A mouse-down AppKit gave the content view. It keeps those that resize or move the window: the zone that resizes
    /// reaches into the content, so told of them before AppKit a patch saw a press, and a drag at the edge did both.</summary>
    public void OnMouseDown(IntPtr e)
    {
        if (_disposed)
            return;
        _eventFromScreen = false;
        _input.SetModifierFlags(U(e, Sel.ModifierFlags));
        _input.MouseDown(Position(e), Button(U(e, Sel.Type), e));
    }

    void OnKeyDown(IntPtr e)
    {
        var flags = U(e, Sel.ModifierFlags);
        _input.SetModifierFlags(flags);
        var keyCode = (ushort)U(e, Sel.KeyCode);
        _input.KeyDown(KeyMapping.FromMacKeyCode(keyCode, FirstChar(P(e, Sel.CharactersIgnoringModifiers))));
        // Text: what the key types, unless it is a shortcut (Command or Control held)
        if ((flags & (KeyMapping.FlagCommand | KeyMapping.FlagControl)) != 0)
            return;
        var chars = P(e, Sel.Characters);
        var n = Length(chars);
        for (long i = 0; i < n; i++)
            _input.KeyPress(CharacterAt(chars, i));
    }

    // Left and right by event type (synthetic events may lack the button number), others by number
    static MouseButtons Button(ulong type, IntPtr e) => type switch
    {
        LeftMouseDown or LeftMouseUp => MouseButtons.Left,
        RightMouseDown or RightMouseUp => MouseButtons.Right,
        _ => InputTranslator.ButtonFromNumber(L(e, Sel.ButtonNumber)),
    };

    static char FirstChar(IntPtr nsString) => Length(nsString) > 0 ? CharacterAt(nsString, 0) : '\0';

    Vector2 Position(IntPtr e)
    {
        var p = Point(e, Sel.LocationInWindow);
        if (_eventFromScreen)
            p = Point(_window, Sel.ConvertPointFromScreen, p);
        return Geometry.ToClientPixels(p.X, p.Y, _viewHeight, _scale);
    }

    bool Inside(Vector2 p) => p.X >= 0 && p.Y >= 0 && p.X < _pixelWidth && p.Y < _pixelHeight;

    static IntPtr s_nsScreen;

    // +[NSScreen screens] is autoreleased: a pool of its own, so callers outside a pool (Client Bounds) leak nothing
    static double PrimaryScreenHeight()
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            if (s_nsScreen == IntPtr.Zero)
                s_nsScreen = Class("NSScreen");
            var screens = P(s_nsScreen, Sel.Screens);
            if (U(screens, Sel.Count) == 0)
                return 0;
            return Rect(P(screens, Sel.ObjectAtIndex, 0L), Sel.Frame).Size.Height;
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    // IProjectionSpace / IWorldSpace2d, as VL.Skia's renderer window: notifications are in pixels
    public void MapFromPixels(INotificationWithPosition notification, out Vector2 inNormalizedProjection, out Vector2 inProjection)
        => SpaceHelpers.DoMapFromPixels(notification.Position, notification.ClientArea, out inNormalizedProjection, out inProjection);

    public Vector2 MapFromPixels(INotificationWithPosition notification) => notification.Position;

    public override void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        var pool = objc_autoreleasePoolPush();
        try
        {
            if (_cursorHidden)
                V(Class("NSCursor"), Sel.Unhide);
            _cursorHidden = false;
            Log?.Write(RefreshRate);
            MacApplication.Unregister(this);
            _surfaces.Clear();
            _presented.Clear();
            V(_window, Sel.OrderOut, IntPtr.Zero);
            V(_window, Sel.Close);
            V(_window, Sel.Release);
            V(_view, Sel.Release);
            V(_layer, Sel.Release);
            _input.Dispose();
            _gpu.Dispose();
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>
    /// SKSurfaces for the layer's drawable textures. CAMetalLayer cycles through a few textures of the same size, so
    /// wrapping each once keeps the frame free of allocations. Textures are retained while cached, so a pointer always
    /// means the same texture; a size change clears the cache. Each surface has its texture's size (a drawable made
    /// before a size change keeps the old one), not the window's.
    /// </summary>
    internal sealed class SurfaceCache
    {
        const int Capacity = 4;
        readonly IntPtr[] _textures = new IntPtr[Capacity];
        readonly GRBackendRenderTarget?[] _targets = new GRBackendRenderTarget?[Capacity];
        readonly SKSurface?[] _surfaces = new SKSurface?[Capacity];
        int _count;

        public SKSurface? Get(GRContext context, IntPtr texture)
        {
            for (int i = 0; i < _count; i++)
                if (_textures[i] == texture)
                    return _surfaces[i];
            if (_count == Capacity)
                Clear();
            var target = SkiaMetal.CreateRenderTarget((int)U(texture, Sel.Width), (int)U(texture, Sel.Height), texture);
            var surface = SKSurface.Create(context, target, GRSurfaceOrigin.TopLeft, SKColorType.Bgra8888);
            if (surface == null)
            {
                target.Dispose();
                return null;
            }
            V(texture, Sel.Retain);
            _textures[_count] = texture;
            _targets[_count] = target;
            _surfaces[_count] = surface;
            _count++;
            return surface;
        }

        public void Clear()
        {
            for (int i = 0; i < _count; i++)
            {
                _surfaces[i]?.Dispose();
                _targets[i]?.Dispose();
                V(_textures[i], Sel.Release);
                (_surfaces[i], _targets[i], _textures[i]) = (null, null, IntPtr.Zero);
            }
            _count = 0;
        }
    }

    /// <summary>
    /// The last drawables presented (retained), to count the frames that wait for the display: those after the newest
    /// one the display has shown (CAMetalDrawable.presentedTime is set when a drawable appears on screen). No allocations.
    /// </summary>
    sealed class PresentQueue
    {
        public static readonly int MaxPending = int.TryParse(Environment.GetEnvironmentVariable("VL_SKIA_MAX_PENDING"), out var n) && n > 0 ? n : 2;

        // A drawable not shown this long after its present never will be (the window was hidden, or a newer one replaced it)
        const double StaleSeconds = 0.1;
        const int Capacity = 4;
        readonly IntPtr[] _drawables = new IntPtr[Capacity]; // newest at _head - 1
        readonly double[] _times = new double[Capacity];
        int _head, _count;

        public void Add(IntPtr drawable)
        {
            if (_count == Capacity)
                V(_drawables[_head], Sel.Release);
            else
                _count++;
            V(drawable, Sel.Retain);
            _drawables[_head] = drawable;
            _times[_head] = FrameLog.CACurrentMediaTime();
            _head = (_head + 1) % Capacity;
        }

        /// <summary>When the display last showed one of our frames (a vsync, CACurrentMediaTime), 0 when unknown.</summary>
        public double LastShown { get; private set; }

        /// <summary>Frames presented that the display has not shown yet.</summary>
        public int Pending() => Pending(out _);

        /// <summary>Frames presented that the display has not shown yet, and when the oldest of them was presented
        /// (CACurrentMediaTime; 0 when none waits).</summary>
        public int Pending(out double oldest)
        {
            var now = FrameLog.CACurrentMediaTime();
            var pending = 0;
            oldest = 0;
            for (int i = 1; i <= _count; i++)
            {
                var k = (_head - i + Capacity) % Capacity;
                if (now - _times[k] > StaleSeconds)
                    break;
                var shown = D(_drawables[k], Sel.PresentedTime);
                if (shown > 0)
                {
                    LastShown = shown;
                    break;
                }
                pending++;
                oldest = _times[k];
            }
            return pending;
        }

        public void Clear()
        {
            for (int i = 0; i < _count; i++)
                V(_drawables[(_head - 1 - i + Capacity) % Capacity], Sel.Release);
            _count = 0;
            _head = 0;
        }
    }
}
