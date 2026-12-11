using System.Runtime.InteropServices;
using VL.Skia.Renderer.CrossPlatform.Interop;

namespace VL.Skia.Renderer.CrossPlatform.Linux;

/// <summary>
/// The SDL 3 calls of the Linux window (libSDL3.so from the package, native/sdl3/build.sh). Event layouts and constants
/// are SDL 3.4's (checked against its headers with offsetof). All blittable: a call allocates nothing.
/// </summary>
internal static unsafe class Sdl
{
    const string Lib = NativeLibraries.SDL3;

    static Sdl() => NativeLibraries.Register();

    public const uint INIT_VIDEO = 0x20;

    public const ulong WINDOW_ALWAYS_ON_TOP = 0x10000, WINDOW_OPENGL = 0x2, WINDOW_HIDDEN = 0x8, WINDOW_RESIZABLE = 0x20,
        WINDOW_HIGH_PIXEL_DENSITY = 0x2000, WINDOW_BORDERLESS = 0x10;

    // SDL_GLAttr
    public const int GL_RED_SIZE = 0, GL_GREEN_SIZE = 1, GL_BLUE_SIZE = 2, GL_ALPHA_SIZE = 3, GL_DOUBLEBUFFER = 5,
        GL_DEPTH_SIZE = 6, GL_STENCIL_SIZE = 7, GL_CONTEXT_MAJOR_VERSION = 0x11, GL_CONTEXT_MINOR_VERSION = 0x12,
        GL_CONTEXT_PROFILE_MASK = 0x14;
    public const int GL_CONTEXT_PROFILE_CORE = 0x1, GL_CONTEXT_PROFILE_ES = 0x4;

    // Event types
    public const uint EVENT_WINDOW_SHOWN = 0x202, EVENT_WINDOW_HIDDEN = 0x203, EVENT_WINDOW_EXPOSED = 0x204,
        EVENT_WINDOW_RESIZED = 0x206, EVENT_WINDOW_PIXEL_SIZE_CHANGED = 0x207,
        EVENT_WINDOW_MINIMIZED = 0x209, EVENT_WINDOW_RESTORED = 0x20B,
        EVENT_WINDOW_MOUSE_LEAVE = 0x20D, EVENT_WINDOW_FOCUS_GAINED = 0x20E, EVENT_WINDOW_FOCUS_LOST = 0x20F,
        EVENT_WINDOW_CLOSE_REQUESTED = 0x210, EVENT_WINDOW_DISPLAY_SCALE_CHANGED = 0x214,
        EVENT_WINDOW_OCCLUDED = 0x216, EVENT_WINDOW_ENTER_FULLSCREEN = 0x217, EVENT_WINDOW_LEAVE_FULLSCREEN = 0x218;
    public const uint EVENT_KEY_DOWN = 0x300, EVENT_KEY_UP = 0x301, EVENT_TEXT_INPUT = 0x303;
    public const uint EVENT_MOUSE_MOTION = 0x400, EVENT_MOUSE_BUTTON_DOWN = 0x401, EVENT_MOUSE_BUTTON_UP = 0x402, EVENT_MOUSE_WHEEL = 0x403;
    public const uint EVENT_FINGER_DOWN = 0x700, EVENT_FINGER_UP = 0x701, EVENT_FINGER_MOTION = 0x702, EVENT_FINGER_CANCELED = 0x703;

    // SDL_Keymod
    public const ushort KMOD_LSHIFT = 0x1, KMOD_RSHIFT = 0x2, KMOD_LCTRL = 0x40, KMOD_RCTRL = 0x80, KMOD_LALT = 0x100,
        KMOD_RALT = 0x200, KMOD_LGUI = 0x400, KMOD_CAPS = 0x2000;

    public const uint MOUSEWHEEL_FLIPPED = 1;

    /// <summary>SDL_Event: 128 bytes, read by offset (see the field offsets below).</summary>
    [StructLayout(LayoutKind.Sequential, Size = 128)]
    public struct Event
    {
        public uint Type;
    }

    // Offsets in SDL_Event (SDL 3.4, 64-bit)
    public const int WindowId = 16;                       // window, key, text, mouse events
    public const int KeyScancode = 24, KeyKeycode = 28, KeyMod = 32, KeyDown = 36;
    public const int TextText = 24;
    public const int MotionX = 28, MotionY = 32;
    public const int ButtonButton = 24, ButtonX = 28, ButtonY = 32;
    public const int WheelX = 24, WheelY = 28, WheelDirection = 32, WheelMouseX = 36, WheelMouseY = 40;
    public const int FingerId = 24, FingerX = 32, FingerY = 36, FingerWindowId = 52;
    public const int DisplayModePixelDensity = 16, DisplayModeRefreshRate = 20;

    public static T Read<T>(in Event e, int offset) where T : unmanaged
    {
        fixed (Event* p = &e)
            return *(T*)((byte*)p + offset);
    }

    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_Init(uint flags);
    [DllImport(Lib)] public static extern void SDL_QuitSubSystem(uint flags);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_SetHint(byte* name, byte* value);
    [DllImport(Lib)] public static extern byte* SDL_GetError();
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_SetClipboardData(
        delegate* unmanaged[Cdecl]<IntPtr, byte*, nuint*, IntPtr> callback, delegate* unmanaged[Cdecl]<IntPtr, void> cleanup,
        IntPtr userdata, byte** mimeTypes, nuint count);
    [DllImport(Lib)] public static extern void* SDL_GetClipboardData(byte* mimeType, nuint* size);
    [DllImport(Lib)] public static extern void SDL_free(void* memory);
    [DllImport(Lib)] public static extern byte* SDL_GetCurrentVideoDriver();
    [DllImport(Lib)] public static extern int SDL_GetVersion();

    [DllImport(Lib)] public static extern IntPtr SDL_CreateWindow(byte* title, int w, int h, ulong flags);
    [DllImport(Lib)] public static extern void SDL_DestroyWindow(IntPtr window);
    [DllImport(Lib)] public static extern uint SDL_GetWindowID(IntPtr window);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_SetWindowTitle(IntPtr window, byte* title);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_ShowWindow(IntPtr window);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_HideWindow(IntPtr window);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_RaiseWindow(IntPtr window);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_SetWindowFullscreen(IntPtr window, [MarshalAs(UnmanagedType.U1)] bool fullscreen);
    [DllImport(Lib)] public static extern ulong SDL_GetWindowFlags(IntPtr window);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_SyncWindow(IntPtr window);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_SetWindowBordered(IntPtr window, [MarshalAs(UnmanagedType.U1)] bool bordered);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_SetWindowAlwaysOnTop(IntPtr window, [MarshalAs(UnmanagedType.U1)] bool onTop);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_GetWindowSize(IntPtr window, int* w, int* h);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_GetWindowSizeInPixels(IntPtr window, int* w, int* h);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_GetWindowPosition(IntPtr window, int* x, int* y);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_SetWindowPosition(IntPtr window, int x, int y);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_SetWindowSize(IntPtr window, int w, int h);
    [DllImport(Lib)] public static extern uint SDL_GetDisplayForWindow(IntPtr window);
    [DllImport(Lib)] public static extern uint SDL_GetPrimaryDisplay();
    [DllImport(Lib)] public static extern float SDL_GetDisplayContentScale(uint display);
    [DllImport(Lib)] public static extern byte* SDL_GetCurrentDisplayMode(uint display);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_StartTextInput(IntPtr window);

    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_ShowCursor();
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_HideCursor();

    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_PollEvent(Event* e);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_PushEvent(Event* e);

    [DllImport(Lib)] public static extern void SDL_GL_ResetAttributes();
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_GL_SetAttribute(int attr, int value);
    [DllImport(Lib)] public static extern IntPtr SDL_GL_CreateContext(IntPtr window);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_GL_DestroyContext(IntPtr context);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_GL_MakeCurrent(IntPtr window, IntPtr context);
    [DllImport(Lib)] public static extern IntPtr SDL_GL_GetCurrentContext();
    [DllImport(Lib)] public static extern IntPtr SDL_GL_GetProcAddress(byte* name);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_GL_SetSwapInterval(int interval);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_GL_SwapWindow(IntPtr window);

    public static string Error() => Marshal.PtrToStringUTF8((IntPtr)SDL_GetError()) ?? "";

    [DllImport(Lib)] public static extern byte* SDL_GetHint(byte* name);
    [DllImport(Lib)] public static extern IntPtr SDL_GetEnvironment();
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SDL_SetEnvironmentVariable(IntPtr env, byte* name, byte* value, [MarshalAs(UnmanagedType.U1)] bool overwrite);

    /// <summary>A hint's value (set in the process or from the environment variable of the same name), null when unset.</summary>
    public static string? GetHint(string name)
    {
        fixed (byte* pn = Utf8(name))
            return Marshal.PtrToStringUTF8((IntPtr)SDL_GetHint(pn));
    }

    public static bool SetHint(string name, string value)
    {
        var n = Utf8(name);
        var v = Utf8(value);
        fixed (byte* pn = n, pv = v)
            return SDL_SetHint(pn, pv);
    }

    /// <summary>Zero-terminated UTF-8 (allocates: not for per-frame use).</summary>
    public static byte[] Utf8(string s)
    {
        var bytes = new byte[System.Text.Encoding.UTF8.GetByteCount(s) + 1];
        System.Text.Encoding.UTF8.GetBytes(s, bytes);
        return bytes;
    }

    /// <summary>The version as "3.4.20".</summary>
    public static string Version()
    {
        var v = SDL_GetVersion();
        return $"{v / 1000000}.{v / 1000 % 1000}.{v % 1000}";
    }
}
