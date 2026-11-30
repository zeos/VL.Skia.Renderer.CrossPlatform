using System.Runtime.InteropServices;

namespace VL.Skia.Renderer.CrossPlatform.Linux;

/// <summary>
/// SDL's video subsystem for the process and the one event pump all Linux windows share. vvvv's console export runs
/// the mainloop on the main thread (checked with tests/MainThreadProbe on Linux) and nothing else pumps SDL there, so
/// window nodes call <see cref="Pump"/> from their Update: it drains the waiting events without blocking and hands each
/// to the window it belongs to. Main thread only.
/// </summary>
internal static unsafe class LinuxApplication
{
    static readonly Dictionary<uint, LinuxWindow> s_windows = new();
    static readonly List<LinuxWindow> s_order = new(); // oldest first
    static Sdl.Event s_event;
    static bool s_started;

    /// <summary>The video driver SDL picked: "x11", "wayland", "kmsdrm".</summary>
    public static string VideoDriver { get; private set; } = "";

    /// <summary>Whether SDL runs on Wayland.</summary>
    public static bool IsWayland { get; private set; }

    /// <summary>Starts SDL's video subsystem once. EGL on every driver (also X11, not GLX), the GL context is OpenGL ES 3, or desktop OpenGL 3.3 where a driver has no GLES (LinuxGpu).</summary>
    public static void EnsureStarted()
    {
        if (s_started)
            return;
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("The SDL window is for Linux");
        Sdl.SetHint("SDL_VIDEO_FORCE_EGL", "1");
        Sdl.SetHint("SDL_APP_NAME", "vvvv");
        Sdl.SetHint("SDL_QUIT_ON_LAST_WINDOW_CLOSE", "0");       // closing hides, the patch decides
        Sdl.SetHint("SDL_NO_SIGNAL_HANDLERS", "1");              // Ctrl+C stays the export host's
        Sdl.SetHint("SDL_MOUSE_FOCUS_CLICKTHROUGH", "1");        // the first click into an inactive window counts
        Sdl.SetHint("SDL_VIDEO_X11_NET_WM_BYPASS_COMPOSITOR", "0");
        var drivers = PreferredVideoDrivers(Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER") ?? Sdl.GetHint("SDL_VIDEO_DRIVER"),Environment.GetEnvironmentVariable("SDL_VIDEODRIVER"),
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"), Environment.GetEnvironmentVariable("DISPLAY"));
        if (drivers != null)
            Sdl.SetHint("SDL_VIDEO_DRIVER", drivers);
        if (!Sdl.SDL_Init(Sdl.INIT_VIDEO))
            throw new InvalidOperationException($"SDL_Init(VIDEO) failed: {Sdl.Error()}");
        VideoDriver = Marshal.PtrToStringUTF8((IntPtr)Sdl.SDL_GetCurrentVideoDriver()) ?? "";
        IsWayland = VideoDriver == "wayland";
        var cursorSize = WslCursorSize(IsWayland, Directory.Exists("/mnt/wslg") || Environment.GetEnvironmentVariable("WSL_DISTRO_NAME") != null,
            Environment.GetEnvironmentVariable("XCURSOR_SIZE"), IsWayland ? PrimaryPixelDensity() : 1);
        if (cursorSize != null)
        {
            // SDL reads XCURSOR_SIZE from its own copy of the environment when it loads the first cursor
            fixed (byte* n = Sdl.Utf8("XCURSOR_SIZE"), v = Sdl.Utf8(cursorSize))
                Sdl.SDL_SetEnvironmentVariable(Sdl.SDL_GetEnvironment(), n, v, false);
            CursorNote = $"XCURSOR_SIZE {cursorSize} under WSLg on Wayland (WSLg shows SDL's cursor buffer at its full, scaled size)";
        }
        s_started = true;
    }

    /// <summary>
    /// The video drivers to ask SDL for, null to leave SDL's own order: Wayland first when a Wayland display is there
    /// (SDL 3 picks X11 on compositors without fifo-v1, e.g. WSLg), X11 if Wayland fails to start; SDL's order (X11
    /// first) with only an X11 display. Without any display server (a headless server, a container, a service): KMS/DRM
    /// for windows on a console that has one, else SDL's off-screen driver, whose EGL context renders on the GPU without
    /// a display, so Renderer (OffScreen Cross-Platform) stays on the GPU. A driver set by the user (SDL_VIDEO_DRIVER as
    /// variable or hint, or the older SDL_VIDEODRIVER) wins.
    /// </summary>
    internal static string? PreferredVideoDrivers(string? driverHint, string? legacyDriverVariable, string? waylandDisplay, string? x11Display)
    {
        if (!string.IsNullOrEmpty(driverHint) || !string.IsNullOrEmpty(legacyDriverVariable))
            return null;
        if (!string.IsNullOrEmpty(waylandDisplay))
            return "wayland,x11";
        return string.IsNullOrEmpty(x11Display) ? "kmsdrm,offscreen" : null;
    }

    /// <summary>What was set for the cursor at start (for the log), null when nothing.</summary>
    public static string? CursorNote { get; private set; }

    /// <summary>
    /// The cursor size to ask SDL for under WSLg on Wayland, null to leave it. SDL loads the Xcursor theme at size x
    /// window scale (48 px at 24 and scale 2) and asks the compositor through a viewport to show it at 24; WSLg sends
    /// the cursor buffer to Windows as it is, so the cursor came out twice as large (and Windows scales it again).
    /// The default 24 divided by the pixel density gives a 24 px buffer: the size the cursor has on X11 (12 at scale
    /// 2, 16 at 1.5). At density 1 nothing changes. A size set by the user wins.
    /// </summary>
    internal static string? WslCursorSize(bool wayland, bool wsl, string? userCursorSize, float pixelDensity)
    {
        if (!wayland || !wsl || !string.IsNullOrEmpty(userCursorSize) || !(pixelDensity > 1.01f) || !float.IsFinite(pixelDensity))
            return null;
        return Math.Max(8, (int)MathF.Round(24 / pixelDensity)).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The primary display's pixel density (SDL started), 1 when unknown.</summary>
    static float PrimaryPixelDensity()
    {
        var display = Sdl.SDL_GetPrimaryDisplay();
        var mode = display != 0 ? Sdl.SDL_GetCurrentDisplayMode(display) : null;
        var density = mode != null ? *(float*)(mode + Sdl.DisplayModePixelDensity) : 0;
        return density > 0 ? density : 1;
    }

    public static void Register(LinuxWindow window)
    {
        s_windows[window.Id] = window;
        s_order.Add(window);
    }

    public static void Unregister(LinuxWindow window)
    {
        s_windows.Remove(window.Id);
        s_order.Remove(window);
    }

    /// <summary>The window's SDL window went (Wayland close) or came back with a new id: events go by id, the window
    /// keeps its place in the order (the oldest drawn window is the one that waits for VSync).</summary>
    public static void UnregisterId(uint id) => s_windows.Remove(id);

    public static void RegisterId(LinuxWindow window) => s_windows[window.Id] = window;

    /// <summary>Whether the app is active: one of its windows has the keyboard focus.</summary>
    public static bool IsActive
    {
        get
        {
            foreach (var w in s_order)
                if (w.IsFocused)
                    return true;
            return false;
        }
    }

    /// <summary>
    /// Whether this window's swap waits for the display (VSync). Only one window does: the oldest one that is drawn
    /// with VSync on.
    /// With every window waiting, two windows would wait two vblanks per frame (30 fps on 60 Hz); the others swap
    /// right away and show their frame at the next vblank of their own (tearing is up to the compositor).
    /// </summary>
    public static bool IsVSyncWindow(LinuxWindow window)
    {
        foreach (var w in s_order)
            if (w.CanDraw && w.VSync)
                return ReferenceEquals(w, window);
        return false;
    }

    /// <summary>Drains SDL's event queue and hands each event to its window. Allocates nothing.</summary>
    public static void Pump()
    {
        if (!s_started)
            return;
        fixed (Sdl.Event* e = &s_event)
        {
            while (Sdl.SDL_PollEvent(e))
            {
                var windowId = e->Type is >= Sdl.EVENT_FINGER_DOWN and <= Sdl.EVENT_FINGER_CANCELED
                    ? Sdl.Read<uint>(*e, Sdl.FingerWindowId)
                    : e->Type is >= 0x200 and < 0x500 ? Sdl.Read<uint>(*e, Sdl.WindowId) : 0;
                if (windowId != 0 && s_windows.TryGetValue(windowId, out var window))
                    window.HandleEvent(*e);
                else if (windowId == 0 && e->Type is Sdl.EVENT_FINGER_UP or Sdl.EVENT_FINGER_CANCELED)
                {
                    // Touch without a window (some drivers): every window ends its contacts. Over a copy: a TouchUp can
                    // close a window, which unregisters it on Wayland.
                    var count = s_order.Count;
                    if (s_snapshot.Length < count)
                        s_snapshot = new LinuxWindow[Math.Max(count, s_snapshot.Length * 2)];
                    s_order.CopyTo(s_snapshot);
                    for (int i = 0; i < count; i++)
                    {
                        var w = s_snapshot[i];
                        s_snapshot[i] = null!;
                        w.HandleEvent(*e);
                    }
                }
            }
        }
    }

    static LinuxWindow[] s_snapshot = new LinuxWindow[4];
}
