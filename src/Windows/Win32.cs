using System.Runtime.InteropServices;

namespace VL.Skia.Renderer.CrossPlatform.Windows;

/// <summary>The Win32 calls, messages and structs of the Windows window (user32, kernel32, dwmapi). Blittable
/// signatures only: a call marshals nothing and allocates nothing.</summary>
internal static unsafe class Win32
{
    const string User32 = "user32.dll", Kernel32 = "kernel32.dll", Dwmapi = "dwmapi.dll";

    // Messages
    public const uint WM_CREATE = 0x0001, WM_DESTROY = 0x0002, WM_MOVE = 0x0003, WM_SIZE = 0x0005, WM_ACTIVATE = 0x0006,
        WM_SETFOCUS = 0x0007, WM_KILLFOCUS = 0x0008, WM_PAINT = 0x000F, WM_CLOSE = 0x0010, WM_ERASEBKGND = 0x0014,
        WM_SHOWWINDOW = 0x0018, WM_ACTIVATEAPP = 0x001C, WM_SETCURSOR = 0x0020, WM_GETMINMAXINFO = 0x0024,
        WM_WINDOWPOSCHANGED = 0x0047, WM_NCCREATE = 0x0081, WM_NCLBUTTONDOWN = 0x00A1, WM_NCLBUTTONDBLCLK = 0x00A3,
        WM_NCRBUTTONDOWN = 0x00A4, WM_NCRBUTTONUP = 0x00A5,
        WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_CHAR = 0x0102, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105,
        WM_SYSCHAR = 0x0106, WM_SYSCOMMAND = 0x0112, WM_TIMER = 0x0113, WM_ENTERMENULOOP = 0x0211, WM_EXITMENULOOP = 0x0212,
        WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203,
        WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205, WM_RBUTTONDBLCLK = 0x0206, WM_MBUTTONDOWN = 0x0207,
        WM_MBUTTONUP = 0x0208, WM_MBUTTONDBLCLK = 0x0209, WM_MOUSEWHEEL = 0x020A, WM_XBUTTONDOWN = 0x020B,
        WM_XBUTTONUP = 0x020C, WM_XBUTTONDBLCLK = 0x020D, WM_MOUSEHWHEEL = 0x020E, WM_CAPTURECHANGED = 0x0215,
        WM_POINTERUPDATE = 0x0245, WM_POINTERDOWN = 0x0246,
        WM_POINTERUP = 0x0247, WM_POINTERLEAVE = 0x024A, WM_POINTERCAPTURECHANGED = 0x024C, WM_MOUSELEAVE = 0x02A3,
        WM_DPICHANGED = 0x02E0, WM_DISPLAYCHANGE = 0x007E, WM_QUIT = 0x0012, WM_NULL = 0x0000;

    public const uint WM_GETDLGCODE = 0x0087;
    public const int DLGC_WANTARROWS = 0x0001, DLGC_WANTTAB = 0x0002, DLGC_WANTALLKEYS = 0x0004, DLGC_WANTCHARS = 0x0080;
    public const uint SC_KEYMENU = 0xF100;
    public const int SIZE_MINIMIZED = 1;
    public const int HTCLIENT = 1;
    public const int PT_TOUCH = 2;
    public const uint POINTER_MESSAGE_FLAG_CANCELED = 0x8000;

    // Styles
    public const uint WS_OVERLAPPEDWINDOW = 0x00CF0000, WS_POPUP = 0x80000000, WS_VISIBLE = 0x10000000,
        WS_CLIPCHILDREN = 0x02000000, WS_CLIPSIBLINGS = 0x04000000;
    public const uint WS_EX_APPWINDOW = 0x00040000;
    public const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    public const uint WS_EX_TOPMOST = 0x00000008;
    public static readonly IntPtr HWND_TOPMOST = -1, HWND_NOTOPMOST = -2;
    public const uint CS_OWNDC = 0x0020;

    public const int SW_HIDE = 0, SW_SHOWNORMAL = 1, SW_SHOW = 5, SW_RESTORE = 9;
    public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010,
        SWP_FRAMECHANGED = 0x0020, SWP_NOOWNERZORDER = 0x0200;
    public const uint PM_REMOVE = 0x0001;
    public const uint TME_LEAVE = 0x00000002;
    public const uint MONITOR_DEFAULTTONEAREST = 2, MONITOR_DEFAULTTOPRIMARY = 1;
    public const int IDC_ARROW = 32512;
    public const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_RETURN = 0x0D, VK_F4 = 0x73;
    public const int ENUM_CURRENT_SETTINGS = -1;
    public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG { public IntPtr hwnd; public uint message; public nint wParam; public nint lParam; public uint time; public POINT pt; }

    [StructLayout(LayoutKind.Sequential)]
    public struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public delegate* unmanaged<IntPtr, uint, nint, nint, nint> lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public char* lpszMenuName, lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TRACKMOUSEEVENT { public uint cbSize, dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFOEXW
    {
        public uint cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
        public fixed char szDevice[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT { public uint length, flags, showCmd; public POINT ptMinPosition, ptMaxPosition; public RECT rcNormalPosition; }

    // DEVMODEW up to dmDisplayFrequency (its full size is 220 bytes; dmSize says how much the caller has)
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    public struct DEVMODEW
    {
        [FieldOffset(68)] public ushort dmSize;
        [FieldOffset(184)] public uint dmDisplayFrequency;
    }

    [DllImport(User32, SetLastError = true)] public static extern ushort RegisterClassExW(WNDCLASSEXW* wc);
    [DllImport(User32, SetLastError = true)] public static extern IntPtr CreateWindowExW(uint exStyle, char* className, char* title, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport(User32)] public static extern int DestroyWindow(IntPtr hwnd);
    [DllImport(User32)] public static extern int OpenClipboard(IntPtr hwnd);
    [DllImport(User32)] public static extern int CloseClipboard();
    [DllImport(User32)] public static extern int EmptyClipboard();
    [DllImport(User32)] public static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    [DllImport(User32)] public static extern uint RegisterClipboardFormatW(char* name);
    [DllImport(Kernel32)] public static extern IntPtr GlobalAlloc(uint flags, nuint bytes);
    [DllImport(Kernel32)] public static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport(Kernel32)] public static extern int GlobalUnlock(IntPtr memory);
    [DllImport(Kernel32)] public static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport(User32)] public static extern nint DefWindowProcW(IntPtr hwnd, uint msg, nint wParam, nint lParam);
    [DllImport(User32)] public static extern int PeekMessageW(MSG* msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport(User32)] public static extern int TranslateMessage(MSG* msg);
    [DllImport(User32)] public static extern nint DispatchMessageW(MSG* msg);
    [DllImport(User32)] public static extern int PostMessageW(IntPtr hwnd, uint msg, nint wParam, nint lParam);
    [DllImport(User32)] public static extern void PostQuitMessage(int exitCode);
    [DllImport(User32)] public static extern int ShowWindow(IntPtr hwnd, int cmd);
    [DllImport(User32)] public static extern int SetForegroundWindow(IntPtr hwnd);
    [DllImport(User32)] public static extern IntPtr GetForegroundWindow();
    [DllImport(User32)] public static extern IntPtr SetFocus(IntPtr hwnd);
    [DllImport(User32)] public static extern int IsIconic(IntPtr hwnd);
    [DllImport(User32)] public static extern int IsWindowVisible(IntPtr hwnd);
    [DllImport(User32)] public static extern int SetWindowTextW(IntPtr hwnd, char* text);
    [DllImport(User32)] public static extern int GetClientRect(IntPtr hwnd, RECT* rect);
    [DllImport(User32)] public static extern int GetWindowRect(IntPtr hwnd, RECT* rect);
    [DllImport(User32)] public static extern int ClientToScreen(IntPtr hwnd, POINT* point);
    [DllImport(User32)] public static extern int ScreenToClient(IntPtr hwnd, POINT* point);
    [DllImport(User32, SetLastError = true)] public static extern int SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport(User32)] public static extern int AdjustWindowRectExForDpi(RECT* rect, uint style, int menu, uint exStyle, uint dpi);
    [DllImport(User32)] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport(User32)] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport(User32, SetLastError = true)] public static extern int SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport(User32)] public static extern IntPtr GetDpiAwarenessContextForProcess(IntPtr process);
    [DllImport(User32)] public static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);
    /// <summary>DPI_AWARENESS: 0 unaware, 1 system aware, 2 per-monitor aware (or -1 invalid).</summary>
    public static int ProcessDpiAwareness() => GetAwarenessFromDpiAwarenessContext(GetDpiAwarenessContextForProcess(IntPtr.Zero));
    [DllImport(User32)] public static extern nint GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport(User32)] public static extern nint SetWindowLongPtrW(IntPtr hwnd, int index, nint value);
    [DllImport(User32)] public static extern int GetWindowPlacement(IntPtr hwnd, WINDOWPLACEMENT* placement);
    [DllImport(User32)] public static extern int SetWindowPlacement(IntPtr hwnd, WINDOWPLACEMENT* placement);
    [DllImport(User32)] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport(User32)] public static extern IntPtr MonitorFromPoint(POINT point, uint flags);
    [DllImport(User32)] public static extern int GetMonitorInfoW(IntPtr monitor, MONITORINFOEXW* info);
    [DllImport(User32)] public static extern int EnumDisplaySettingsW(char* device, int mode, DEVMODEW* devMode);
    [DllImport(User32)] public static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport(User32)] public static extern int ReleaseCapture();
    [DllImport(User32)] public static extern IntPtr GetCapture();
    [DllImport(User32)] public static extern int TrackMouseEvent(TRACKMOUSEEVENT* tme);
    [DllImport(User32)] public static extern IntPtr LoadCursorW(IntPtr instance, nint name);
    [DllImport(User32)] public static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport(User32)] public static extern short GetKeyState(int key);
    [DllImport(User32)] public static extern int GetPointerType(uint pointerId, int* type);
    [DllImport(Kernel32)] public static extern IntPtr GetModuleHandleW(char* name);
    [DllImport(Kernel32)] public static extern uint GetCurrentThreadId();
    [DllImport(User32)] public static extern IntPtr SetWindowsHookExW(int idHook, delegate* unmanaged<int, nint, nint, nint> proc, IntPtr module, uint threadId);
    [DllImport(User32)] public static extern nint CallNextHookEx(IntPtr hook, int code, nint wParam, nint lParam);
    [DllImport(User32)] public static extern int UnhookWindowsHookEx(IntPtr hook);
    public const int WH_GETMESSAGE = 3;
    [DllImport(Dwmapi)] public static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, byte* timingInfo);

    public static short LoWord(nint v) => (short)(v & 0xFFFF);
    public static short HiWord(nint v) => (short)((v >> 16) & 0xFFFF);

    /// <summary>Runs Win32 calls of this thread per-monitor DPI aware (v2) until disposed: positions and sizes are
    /// physical pixels, whatever awareness the process has (a console export has none in its manifest).</summary>
    public readonly struct DpiScope : IDisposable
    {
        readonly IntPtr _old;
        DpiScope(IntPtr old) => _old = old;
        public static DpiScope PerMonitorV2() => new(SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2));
        public void Dispose()
        {
            if (_old != IntPtr.Zero)
                SetThreadDpiAwarenessContext(_old);
        }
    }

    /// <summary>DWM's composition timing (DWM_TIMING_INFO, packed, 292 bytes): the display's refresh period and the
    /// last vblank, in QPC ticks (the clock of <see cref="System.Diagnostics.Stopwatch"/>).</summary>
    public static class DwmTiming
    {
        const int Size = 292, RateRefresh = 4, RefreshPeriod = 12, VBlank = 28;
        static readonly byte[] s_buffer = GC.AllocateArray<byte>(Size, pinned: true);

        /// <summary>The last vblank (s) and the refresh period (s); false when DWM does not say (no composition).</summary>
        public static bool TryGet(out double vblank, out double period, out double refreshRate)
        {
            vblank = period = refreshRate = 0;
            fixed (byte* p = s_buffer)
            {
                *(uint*)p = Size;
                if (DwmGetCompositionTimingInfo(IntPtr.Zero, p) != 0)
                    return false;
                var ticks = (double)System.Diagnostics.Stopwatch.Frequency;
                vblank = *(ulong*)(p + VBlank) / ticks;
                period = *(ulong*)(p + RefreshPeriod) / ticks;
                var num = *(uint*)(p + RateRefresh);
                var den = *(uint*)(p + RateRefresh + 4);
                refreshRate = den != 0 ? (double)num / den : 0;
                return period > 0;
            }
        }
    }
}
