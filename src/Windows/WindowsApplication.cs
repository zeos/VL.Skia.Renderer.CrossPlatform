using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Threading;
using static VL.Skia.Renderer.CrossPlatform.Windows.Win32;

namespace VL.Skia.Renderer.CrossPlatform.Windows;

/// <summary>
/// The window class and the message pump all Windows windows of the process share, on the mainloop's thread.
/// <para>
/// Pump: in the vvvv editor (and a WinExe export) WinForms runs the thread's message loop and dispatches our messages;
/// a console export has none, so window nodes call <see cref="Pump"/> from their Update: it drains the thread's
/// messages without blocking.
/// </para>
/// <para>
/// Modal loops: DefWindowProc runs its own loop while a window is moved or resized, a system menu is open or a caption
/// button is held. In a console export a frame is a message on the main thread's
/// <see cref="SingleThreadedSynchronizationContext"/> (VL's mainloop timer sends one per tick), and the pump runs inside
/// such a frame, so it must not enter that loop there: the messages that start one (WM_SYSCOMMAND, non-client mouse
/// downs) go to DefWindowProc after the frame (<see cref="Defer"/>), the pump stops for this frame so the messages
/// behind stay queued in order. While DefWindowProc loops, a message every millisecond (<see cref="ModalWaker"/>; WM_TIMER
/// is too coarse: 30 fps) and every WM_SIZE run the messages waiting in the synchronization context, frames included,
/// each a complete frame (as the Mac's run loop timer does).
/// </para>
/// </summary>
internal static unsafe class WindowsApplication
{
    // One class per load of this assembly: a second load (another load context) cannot reuse the first one's, whose
    // window procedure lives in the other copy
    static readonly string ClassName = "VL.Skia.Renderer.CrossPlatform." + Guid.NewGuid().ToString("N")[..8];
    const uint WM_DRAIN = 0x8000 + 0x5653; // WM_APP + "VS": run waiting frames inside a modal loop

    static readonly Dictionary<IntPtr, Win32Window> s_windows = new();
    static readonly List<Win32Window> s_order = new(); // oldest first
    static MSG s_msg;
    // VL_SKIA_DEBUG_EVENTS=1 (stderr) or a file path: logs keyboard, focus and activation messages of our windows
    static readonly TextWriter? s_debug = OpenDebugLog(Environment.GetEnvironmentVariable("VL_SKIA_DEBUG_EVENTS"));

    static TextWriter? OpenDebugLog(string? value)
    {
        if (string.IsNullOrEmpty(value) || value == "0")
            return null;
        if (value == "1")
            return Console.Error;
        try
        {
            return TextWriter.Synchronized(new StreamWriter(value, append: true) { AutoFlush = true });
        }
        catch (Exception)
        {
            return Console.Error;
        }
    }

    static void Debug(string where, IntPtr hwnd, uint msg, nint w, nint l)
    {
        if (msg is (>= WM_KEYDOWN and <= 0x0109) or WM_SETFOCUS or WM_KILLFOCUS or WM_ACTIVATE or WM_ACTIVATEAPP
            or WM_GETDLGCODE or 0x0021 /* WM_MOUSEACTIVATE */ or WM_LBUTTONDOWN or WM_LBUTTONUP or (>= 0x010D and <= 0x010F) /* IME */)
            s_debug!.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [VL.Skia.Renderer.CrossPlatform] {where} hwnd {hwnd:X} msg 0x{msg:X4} w 0x{w:X} l 0x{l:X} focus {GetFocus():X} fg {GetForegroundWindow():X} ctx {SynchronizationContext.Current?.GetType().Name}");
    }

    [DllImport("user32.dll")] static extern IntPtr GetFocus();
    static ushort s_class;
    [ThreadStatic] static IntPtr t_charHook;
    static Win32Window? s_creating;
    static bool s_pumping, s_stopPump;
    static (IntPtr Hwnd, uint Msg, nint W, nint L) s_deferred;

    /// <summary>Messages dispatched by <see cref="Pump"/> (test hook).</summary>
    public static long MessagesPumped { get; private set; }

    /// <summary>How often the synchronization context was drained inside DefWindowProc's modal loops (test hook): each
    /// drain runs what waits then (VL's frame, if its timer sent one, and continuations), not necessarily a frame.</summary>
    public static long DrainsInModalLoop { get; private set; }

    /// <summary>Whether this thread has the character hook (test hook): from the first window until the last one goes.</summary>
    internal static bool HasCharHook => t_charHook != IntPtr.Zero;

    /// <summary>Inside DefWindowProc's modal loop started by a deferred message: <see cref="Pump"/> does nothing.</summary>
    public static bool InModalLoop { get; private set; }

    /// <summary>Whether this thread needs our pump: no WinForms message loop runs it (console export, test host).</summary>
    public static bool NeedsPump
        => SynchronizationContext.Current?.GetType().FullName != "System.Windows.Forms.WindowsFormsSynchronizationContext";

    /// <summary>Registers the window class once, and the character hook on this thread while it has windows.</summary>
    public static void EnsureClass()
    {
        if (t_charHook == IntPtr.Zero)
            t_charHook = SetWindowsHookExW(WH_GETMESSAGE, &GetMessageHook, IntPtr.Zero, GetCurrentThreadId());
        if (s_class != 0)
            return;
        fixed (char* name = ClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                style = CS_OWNDC,
                lpfnWndProc = &WndProc,
                hInstance = GetModuleHandleW(null),
                hCursor = LoadCursorW(IntPtr.Zero, IDC_ARROW),
                lpszClassName = name,
            };
            s_class = RegisterClassExW(&wc);
            if (s_class == 0)
                throw new InvalidOperationException($"RegisterClassExW failed: {Marshal.GetLastPInvokeErrorMessage()}");
        }
    }

    /// <summary>Creates the HWND of <paramref name="window"/> (messages during CreateWindowExW already go to it).</summary>
    public static IntPtr Create(Win32Window window, uint style, uint exStyle, int x, int y, int width, int height, string title)
    {
        EnsureClass();
        s_creating = window;
        try
        {
            IntPtr hwnd;
            fixed (char* c = ClassName)
            fixed (char* t = title)
                hwnd = CreateWindowExW(exStyle, c, t, style, x, y, width, height, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                // Failed after its first messages: no registration may stay behind (it would count as a window)
                foreach (var (h, w) in s_windows.ToArray())
                    if (ReferenceEquals(w, window))
                        s_windows.Remove(h);
                s_order.Remove(window);
            }
            return hwnd;
        }
        finally
        {
            s_creating = null;
        }
    }

    public static void Register(IntPtr hwnd, Win32Window window)
    {
        s_windows[hwnd] = window;
        if (!s_order.Contains(window))
            s_order.Add(window);
    }

    public static void Unregister(IntPtr hwnd, Win32Window window)
    {
        s_windows.Remove(hwnd);
        s_order.Remove(window);
        if (s_windows.Count == 0 && t_charHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(t_charHook); // the next window installs it again
            t_charHook = IntPtr.Zero;
        }
    }

    /// <summary>Whether the app is active: the foreground window is one of ours.</summary>
    public static bool IsActive
    {
        get
        {
            var fg = GetForegroundWindow();
            return fg != IntPtr.Zero && s_windows.ContainsKey(fg);
        }
    }

    /// <summary>
    /// Whether this window's swap waits for the display (VSync). Only one window does: the oldest one that is drawn
    /// with VSync on (with every window waiting, two windows would wait two vblanks per frame); the others present
    /// right away.
    /// </summary>
    public static bool IsVSyncWindow(Win32Window window)
    {
        foreach (var w in s_order)
            if (w.CanDraw && w.VSync)
                return ReferenceEquals(w, window);
        return false;
    }

    /// <summary>Drains the thread's messages without blocking. Does nothing inside a modal loop or where WinForms
    /// pumps. Allocates nothing.</summary>
    public static void Pump()
    {
        // A message waits for DefWindowProc after this frame: the messages behind it stay queued for every window
        if (InModalLoop || s_pumping || !NeedsPump || s_deferred.Hwnd != IntPtr.Zero)
            return;
        s_pumping = true;
        s_stopPump = false;
        try
        {
            fixed (MSG* m = &s_msg)
            {
                while (!s_stopPump && PeekMessageW(m, IntPtr.Zero, 0, 0, PM_REMOVE) != 0)
                {
                    if (m->message == WM_QUIT)
                    {
                        PostQuitMessage((int)m->wParam); // not ours: back for whoever quits (as WM_QUIT, retrieved last)
                        break;
                    }
                    MessagesPumped++;
                    TranslateMessage(m);
                    DispatchMessageW(m);
                }
            }
        }
        finally
        {
            s_pumping = false;
        }
    }

    /// <summary>Whether <paramref name="msg"/> may start a modal loop and should go to DefWindowProc after this frame:
    /// only inside a frame of a console app (its frames run on a SingleThreadedSynchronizationContext).</summary>
    static bool ShouldDefer(uint msg)
        => s_pumping && !InModalLoop && s_deferred.Hwnd == IntPtr.Zero && msg is WM_SYSCOMMAND or WM_NCLBUTTONDOWN or WM_NCLBUTTONDBLCLK or WM_NCRBUTTONDOWN or WM_NCRBUTTONUP
        && SynchronizationContext.Current?.GetType().FullName == "Microsoft.VisualStudio.Threading.SingleThreadedSynchronizationContext";

    static void Defer(IntPtr hwnd, uint msg, nint w, nint l)
    {
        s_deferred = (hwnd, msg, w, l);
        s_stopPump = true; // the messages behind it stay queued, in order, for the next frame (or DefWindowProc's loop)
        ModalLoop.Post(); // after this frame: RunDeferred
    }

    /// <summary>Gives the deferred message to DefWindowProc, outside any frame; a modal loop it starts runs frames
    /// from its timer.</summary>
    internal static void RunDeferred()
    {
        var (hwnd, msg, w, l) = s_deferred;
        s_deferred = default;
        if (hwnd == IntPtr.Zero || !s_windows.ContainsKey(hwnd))
            return;
        using var dpi = DpiScope.PerMonitorV2();
        InModalLoop = true;
        ModalWaker.Start(hwnd);
        try
        {
            DefWindowProcW(hwnd, msg, w, l); // returns when DefWindowProc's loop, if any, ends
        }
        finally
        {
            InModalLoop = false;
            ModalWaker.Stop();
            if (s_windows.TryGetValue(hwnd, out var window))
                window.AfterModalLoop();
        }
    }

    static void Drain()
    {
        if (InModalLoop && ModalLoop.Drain())
            DrainsInModalLoop++;
    }

    /// <summary>
    /// Wakes the thread every millisecond while DefWindowProc runs a modal loop: a thread on a high resolution waitable
    /// timer posts WM_DRAIN to the window (one at a time), which the loop dispatches. Sleeps on an event otherwise.
    /// </summary>
    static class ModalWaker
    {
        const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x2, TIMER_ALL_ACCESS = 0x1F0003;
        [DllImport("kernel32.dll")] static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint access);
        [DllImport("kernel32.dll")] static extern int SetWaitableTimer(IntPtr timer, long* dueTime, int period, IntPtr completion, IntPtr arg, int resume);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        static readonly AutoResetEvent s_wake = new(false);
        static Thread? s_thread;
        static volatile bool s_active;
        static IntPtr s_hwnd;
        static int s_pending;

        public static void Start(IntPtr hwnd)
        {
            s_hwnd = hwnd;
            s_pending = 0;
            s_active = true;
            if (s_thread == null)
            {
                s_thread = new Thread(Run) { IsBackground = true, Name = "VL.Skia.Renderer.CrossPlatform modal loop waker", Priority = ThreadPriority.AboveNormal };
                s_thread.Start();
            }
            s_wake.Set();
        }

        public static void Stop() => s_active = false;

        public static void Received() => Volatile.Write(ref s_pending, 0);

        static void Run()
        {
            var timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
            long due = -10_000; // 1 ms, relative, in 100 ns
            while (true)
            {
                if (!s_active)
                    s_wake.WaitOne();
                if (timer != IntPtr.Zero && SetWaitableTimer(timer, &due, 0, IntPtr.Zero, IntPtr.Zero, 0) != 0)
                    WaitForSingleObject(timer, 100);
                else
                    Thread.Sleep(1);
                if (s_active && Interlocked.Exchange(ref s_pending, 1) == 0)
                    PostMessageW(s_hwnd, WM_DRAIN, 0, 0);
            }
        }
    }

    /// <summary>The console app's synchronization context: frames after the current one, frames inside a modal loop.
    /// Its own class, so Microsoft.VisualStudio.Threading (which the console app ships) loads only there.</summary>
    internal static class ModalLoop
    {
        static readonly SendOrPostCallback s_runDeferred = _ => RunDeferred();
        // A drain ends with the last stop posted: one left behind by a drain that threw does not end the next one early
        static readonly SendOrPostCallback s_stop = f =>
        {
            if (--s_stopsPosted == 0)
                ((SingleThreadedSynchronizationContext.Frame)f!).Continue = false;
        };
        static int s_stopsPosted;
        static readonly SingleThreadedSynchronizationContext.Frame s_drainFrame = new();
        static SingleThreadedSynchronizationContext? s_context;
        static bool s_draining;

        public static void Post()
        {
            s_context = (SingleThreadedSynchronizationContext)SynchronizationContext.Current!;
            s_context.Post(s_runDeferred, null);
        }

        /// <summary>Runs what waits in the synchronization context (a frame VL's timer sent, continuations) and returns.</summary>
        public static bool Drain()
        {
            var context = s_context;
            if (s_draining || context == null)
                return false;
            s_draining = true;
            try
            {
                if (!s_drainFrame.Continue)
                    s_drainFrame.Continue = true;
                s_stopsPosted++;
                context.Post(s_stop, s_drainFrame);
                context.PushFrame(s_drainFrame);
                return true;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[VL.Skia.Renderer.CrossPlatform] frame during a modal loop: {e}");
                return false;
            }
            finally
            {
                s_draining = false;
            }
        }
    }

    /// <summary>
    /// Typed characters (WM_CHAR) of our windows go to them as soon as the thread's loop takes them from the queue,
    /// whoever runs that loop. The vvvv editor's WinForms loop hands keyboard messages of windows it does not know to
    /// IsDialogMessage, which swallows WM_CHAR for a top-level window (key downs and ups get through: WM_GETDLGCODE);
    /// our own pump gets the same path, so a character arrives once either way.
    /// </summary>
    [UnmanagedCallersOnly]
    static nint GetMessageHook(int code, nint w, nint l)
    {
        try
        {
            var m = (MSG*)l;
            if (s_debug != null && code >= 0 && w == PM_REMOVE && s_windows.ContainsKey(m->hwnd))
                Debug("queue", m->hwnd, m->message, m->wParam, m->lParam);
            if (code >= 0 && w == PM_REMOVE && m->message == WM_CHAR && s_windows.TryGetValue(m->hwnd, out var window))
            {
                window.HandleMessage(WM_CHAR, m->wParam, m->lParam, out _);
                m->message = WM_NULL; // handled: nobody else sees it
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[VL.Skia.Renderer.CrossPlatform] character hook: {e}");
        }
        return CallNextHookEx(IntPtr.Zero, code, w, l);
    }

    [UnmanagedCallersOnly]
    static nint WndProc(IntPtr hwnd, uint msg, nint w, nint l)
    {
        try
        {
            if (s_debug != null)
                Debug("wndproc", hwnd, msg, w, l);
            if (!s_windows.TryGetValue(hwnd, out var window))
            {
                if (s_creating == null)
                    return DefWindowProcW(hwnd, msg, w, l);
                window = s_creating;
                Register(hwnd, window);
                window.Attach(hwnd);
            }
            if (msg == WM_DRAIN)
            {
                ModalWaker.Received();
                Drain();
                return 0;
            }
            if (msg == WM_SYSCOMMAND && ((uint)w & 0xFFF0) == SC_KEYMENU && l == 0)
                return 0; // Alt or F10 alone: no keyboard menu mode (it would take the next keys); Alt+Space still opens the system menu
            if (ShouldDefer(msg))
            {
                Defer(hwnd, msg, w, l);
                return 0;
            }
            if (window.HandleMessage(msg, w, l, out var result))
                return result;
            if (msg == WM_SIZE && InModalLoop)
                Drain(); // live resize: a frame at the new size now
            return DefWindowProcW(hwnd, msg, w, l);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[VL.Skia.Renderer.CrossPlatform] window message 0x{msg:X4}: {e}");
            return DefWindowProcW(hwnd, msg, w, l);
        }
    }
}
