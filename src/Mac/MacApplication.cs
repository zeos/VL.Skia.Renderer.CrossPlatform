using VL.Core;
using System.Runtime.InteropServices;
using VL.Skia.Renderer.CrossPlatform.Interop;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace VL.Skia.Renderer.CrossPlatform.Mac;

/// <summary>
/// The process's NSApplication, set up once on the main thread: a regular app (Dock icon, focus) with a small menu
/// (Hide, Hide Others, Show All, Quit; Full Screen), and the one event pump all windows share. vvvv's console export
/// runs the mainloop on the main thread and nothing pumps AppKit there, so window nodes call <see cref="Pump"/> from
/// their Update: it drains the waiting events without blocking and hands each to the window it belongs to before
/// AppKit sees it.
/// <para>A host may run AppKit's own loop on the main thread instead, as an editor window does ([NSApp run]), and run the
/// frames from it: the loop then takes the events before the pump sees them. The windows are of a class of their own whose
/// sendEvent: hands an event the pump did not send to its window, so keys and the mouse reach the patch either way.</para>
/// </summary>
internal static unsafe class MacApplication
{
    [DllImport("/usr/lib/libSystem.B.dylib")] static extern int pthread_main_np();

    const ulong NSEventMaskAny = ulong.MaxValue;

    static readonly Dictionary<IntPtr, MacWindow> s_windows = new();
    static IntPtr s_app, s_delegate, s_distantPast, s_runLoopMode;
    static bool s_started, s_frameworksLoaded;
    static readonly bool s_debugEvents = Environment.GetEnvironmentVariable("VL_SKIA_DEBUG_EVENTS") == "1";

    public static IntPtr ViewClass { get; private set; }

    /// <summary>The windows' class: an NSWindow whose sendEvent: hands over what another loop dispatches.</summary>
    public static IntPtr WindowClass { get; private set; }

    /// <summary>Events this pump (or <see cref="ModalLoop"/>) is sending to AppKit now; AppKit's dispatch of those, and of
    /// anything a loop of its own runs inside them, has been seen by the windows already.</summary>
    static int s_sending;

    public static IntPtr App => s_app;

    /// <summary>Calls of <see cref="Pump"/> so far (one per frame of each window).</summary>
    public static long FramesPumped { get; private set; }

    public static bool IsMainThread => pthread_main_np() == 1;

    public static void LoadFrameworks()
    {
        if (s_frameworksLoaded)
            return;
        foreach (var name in new[] { "Foundation", "AppKit", "QuartzCore", "Metal", "CoreGraphics" })
            NativeLibrary.Load($"/System/Library/Frameworks/{name}.framework/{name}");
        s_frameworksLoaded = true;
    }

    public static void EnsureStarted()
    {
        if (s_started)
            return;
        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("The Metal window needs macOS");
        if (!IsMainThread)
            throw new InvalidOperationException("AppKit windows must be created on the main thread (vvvv's console export runs its mainloop there)");
        LoadFrameworks();

        var pool = objc_autoreleasePoolPush();
        try
        {
            s_app = P(Class("NSApplication"), Sel.SharedApplication);
            B(s_app, Sel.SetActivationPolicy, 0); // NSApplicationActivationPolicyRegular

            ViewClass = RegisterViewClass();
            WindowClass = RegisterWindowClass();
            s_delegate = P(P(RegisterAppDelegateClass(), Sel.Alloc), Sel.Init);
            V(s_app, Sel.SetDelegate, s_delegate);

            if (P(s_app, Sel.MainMenu) == IntPtr.Zero)
                V(s_app, Sel.SetMainMenu, CreateMenu());
            V(s_app, Sel.FinishLaunching);
            if (AppHost.CurrentOrGlobal is { IsExported: true })
                InstallQuitHandler(); // after finishLaunching, which installs AppKit's own

            s_distantPast = P(P(Class("NSDate"), Sel.DistantPast), Sel.Retain);
            s_runLoopMode = Marshal.ReadIntPtr(NativeLibrary.GetExport(
                NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation"), "NSDefaultRunLoopMode"));
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
        s_started = true;
    }

    /// <summary>Whether this app is the active (frontmost) application.</summary>
    public static bool IsActive => s_started && B(s_app, Sel.IsActive) != 0;

    /// <summary>Whether the app is hidden (Cmd+H, Hide Others): its windows are not visible but stay open.</summary>
    public static bool IsHidden => s_started && B(s_app, Sel.IsHidden) != 0;

    public static void Activate() => V(s_app, Sel.ActivateIgnoringOtherApps, (byte)1);

    public static void Register(MacWindow window) => s_windows[window.Handle] = window;

    public static void Unregister(MacWindow window) => s_windows.Remove(window.Handle);

    public static void ReleaseStuckButtons()
    {
        foreach (var window in s_windows.Values)
            window.ReleaseStuckButtons();
    }

    /// <summary>
    /// Drains all waiting events without blocking. Call inside an autorelease pool. Cheap when nothing is waiting, so
    /// every window may call it each frame.
    /// </summary>
    public static void Pump()
    {
        FramesPumped++;
        if (ModalLoop.Active || ModalLoop.Pending)
            return; // AppKit's own loop takes the events, or a deferred event must reach AppKit first (see ModalLoop)
        if (B(s_app, Sel.IsRunning) != 0)
            return; // the host runs AppKit's loop, which takes every event: one taken here, as the mouse-up that ends a
                    // resize, would be missing there, and the resize would never end
        IntPtr e;
        while ((e = NextEvent(s_app, Sel.NextEventMatchingMask, NSEventMaskAny, s_distantPast, s_runLoopMode, 1)) != IntPtr.Zero)
        {
            var target = P(e, Sel.Window);
            if (s_debugEvents)
                Console.Error.WriteLine($"[VL.Skia.Renderer.CrossPlatform] event type {U(e, Sel.Type)} window {target:X}");
            if (target != IntPtr.Zero)
            {
                if (s_windows.TryGetValue(target, out var window))
                    window.OnEvent(e, fromScreen: false);
            }
            else if (U(e, Sel.Type) is 22 or 29 or 30 or 18 or 31 or 32 && WindowAt(Point(e, Sel.LocationInWindow)) is { } under)
            {
                // Scroll and gesture events without a window (e.g. posted from a CGEvent): the window under the
                // mouse; their location is in screen coordinates then
                under.OnEvent(e, fromScreen: true);
            }
            if (ModalLoop.ShouldDefer(U(e, Sel.Type)))
            {
                ModalLoop.Defer(e); // AppKit gets it after this frame: it may start a loop of its own
                break;
            }
            Send(e);
        }
        V(s_app, Sel.UpdateWindows);
    }

    /// <summary>Hands an event the windows have already seen on to AppKit.</summary>
    public static void Send(IntPtr e)
    {
        s_sending++;
        try
        {
            V(s_app, Sel.SendEvent, e);
        }
        finally
        {
            s_sending--;
        }
    }

    static MacWindow? WindowAt(CGPoint screenLocation)
    {
        var number = WindowNumberAtPoint(Class("NSWindow"), Sel.WindowNumberAtPoint, screenLocation, 0);
        foreach (var w in s_windows.Values)
            if (w.WindowNumber == number)
                return w;
        return null;
    }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern long WindowNumberAtPoint(IntPtr r, IntPtr s, CGPoint point, long below);

    static IntPtr CreateMenu()
    {
        var menuBar = P(P(Class("NSMenu"), Sel.Alloc), Sel.Init);

        var appItem = P(P(Class("NSMenuItem"), Sel.Alloc), Sel.Init);
        V(menuBar, Sel.AddItem, appItem);
        var appMenu = P(P(Class("NSMenu"), Sel.Alloc), Sel.Init);
        var name = Path.GetFileNameWithoutExtension(Environment.ProcessPath) ?? "vvvv";
        V(appMenu, Sel.AddItem, InitMenuItem(P(Class("NSMenuItem"), Sel.Alloc), Sel.InitWithTitleActionKeyEquivalent,
            NSString($"Hide {name}"), sel_registerName("hide:"), NSString("h")));
        var hideOthers = InitMenuItem(P(Class("NSMenuItem"), Sel.Alloc), Sel.InitWithTitleActionKeyEquivalent,
            NSString("Hide Others"), sel_registerName("hideOtherApplications:"), NSString("h"));
        V(hideOthers, Sel.SetKeyEquivalentModifierMask, (long)(KeyModifierCommand | KeyModifierOption));
        V(appMenu, Sel.AddItem, hideOthers);
        V(appMenu, Sel.AddItem, InitMenuItem(P(Class("NSMenuItem"), Sel.Alloc), Sel.InitWithTitleActionKeyEquivalent,
            NSString("Show All"), sel_registerName("unhideAllApplications:"), NSString("")));
        V(appMenu, Sel.AddItem, P(Class("NSMenuItem"), sel_registerName("separatorItem")));
        V(appMenu, Sel.AddItem, InitMenuItem(P(Class("NSMenuItem"), Sel.Alloc), Sel.InitWithTitleActionKeyEquivalent,
            NSString($"Quit {name}"), Sel.Terminate, NSString("q")));
        V(appItem, Sel.SetSubmenu, appMenu);

        var viewItem = P(P(Class("NSMenuItem"), Sel.Alloc), Sel.Init);
        V(menuBar, Sel.AddItem, viewItem);
        var viewMenu = P(P(Class("NSMenu"), Sel.Alloc), Sel.InitWithTitle, NSString("View"));
        var fullScreen = InitMenuItem(P(Class("NSMenuItem"), Sel.Alloc), Sel.InitWithTitleActionKeyEquivalent,
            NSString("Toggle Full Screen"), Sel.ToggleFullScreen, NSString("f"));
        V(fullScreen, Sel.SetKeyEquivalentModifierMask, (long)(KeyModifierCommand | KeyModifierControl));
        V(viewMenu, Sel.AddItem, fullScreen);
        V(viewItem, Sel.SetSubmenu, viewMenu);
        return menuBar;
    }

    const ulong KeyModifierControl = 1 << 18;
    const ulong KeyModifierOption = 1 << 19;
    const ulong KeyModifierCommand = 1 << 20;

    // The content view: a plain NSView that takes key focus and ignores key events itself (they reach the window
    // object through the pump; without this AppKit beeps for every key nobody handles).
    static IntPtr RegisterViewClass()
    {
        var existing = objc_getClass("VLSkiaMetalView");
        if (existing != IntPtr.Zero)
            return existing;
        var cls = objc_allocateClassPair(Class("NSView"), "VLSkiaMetalView", IntPtr.Zero);
        class_addMethod(cls, Sel.AcceptsFirstResponder, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, byte>)&Yes, "c@:");
        class_addMethod(cls, Sel.AcceptsFirstMouse, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, byte>)&YesWithArg, "c@:@");
        class_addMethod(cls, Sel.KeyDown, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&Ignore, "v@:@");
        class_addMethod(cls, Sel.MouseDown, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&MouseDown, "v@:@");
        class_addMethod(cls, Sel.RightMouseDown, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&MouseDown, "v@:@");
        class_addMethod(cls, Sel.OtherMouseDown, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&MouseDown, "v@:@");
        class_addMethod(cls, Sel.KeyUp, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&Ignore, "v@:@");
        class_addMethod(cls, Sel.FlagsChanged, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&Ignore, "v@:@");
        class_addMethod(cls, Sel.SetFrameSize, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, CGSize, void>)&SetFrameSize, "v@:{CGSize=dd}");
        objc_registerClassPair(cls);
        return cls;
    }

    // The window: an NSWindow that hands its window object each event AppKit dispatches to it from a loop other than the
    // pump (a host's [NSApp run]), before AppKit handles it as usual.
    static IntPtr RegisterWindowClass()
    {
        var existing = objc_getClass("VLSkiaWindow");
        if (existing != IntPtr.Zero)
            return existing;
        var cls = objc_allocateClassPair(Class("NSWindow"), "VLSkiaWindow", IntPtr.Zero);
        class_addMethod(cls, Sel.SendEvent, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&WindowSendEvent, "v@:@");
        objc_registerClassPair(cls);
        return cls;
    }

    static IntPtr s_nsWindow;

    [UnmanagedCallersOnly]
    static void WindowSendEvent(IntPtr self, IntPtr sel, IntPtr e)
    {
        if (s_sending == 0 && s_windows.TryGetValue(self, out var window))
        {
            if (s_debugEvents)
                Console.Error.WriteLine($"[VL.Skia.Renderer.CrossPlatform] event type {U(e, Sel.Type)} window {self:X} (host loop)");
            try
            {
                window.OnEvent(e, fromScreen: false);
            }
            catch (Exception x)
            {
                Console.Error.WriteLine($"[VL.Skia.Renderer.CrossPlatform] event: {x}");
            }
        }
        if (s_nsWindow == IntPtr.Zero)
            s_nsWindow = Class("NSWindow");
        var super = new ObjCSuper { Receiver = self, SuperClass = s_nsWindow };
        SendSuper(ref super, sel, e);
    }

    // The app delegate: Quit closes the windows (the patch's Dispose and the export's shutdown run as usual) instead
    // of exit() inside -[NSApplication terminate:]; in an export it also answers the quit Apple event.
    static IntPtr RegisterAppDelegateClass()
    {
        var existing = objc_getClass("VLSkiaAppDelegate");
        if (existing != IntPtr.Zero)
            return existing;
        var cls = objc_allocateClassPair(Class("NSObject"), "VLSkiaAppDelegate", IntPtr.Zero);
        class_addMethod(cls, Sel.ApplicationShouldTerminate, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, ulong>)&ShouldTerminate, "Q@:@");
        class_addMethod(cls, Sel.HandleQuitEvent, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, void>)&HandleQuitEvent, "v@:@@");
        objc_registerClassPair(cls);
        return cls;
    }

    [UnmanagedCallersOnly]
    static void MouseDown(IntPtr self, IntPtr sel, IntPtr e)
    {
        try
        {
            if (s_windows.TryGetValue(P(self, Sel.Window), out var window))
                window.OnMouseDown(e);
        }
        catch (Exception x)
        {
            Console.Error.WriteLine($"[VL.Skia.Renderer.CrossPlatform] mouse down: {x}");
        }
    }

    [UnmanagedCallersOnly] static byte Yes(IntPtr self, IntPtr sel) => 1;
    [UnmanagedCallersOnly] static byte YesWithArg(IntPtr self, IntPtr sel, IntPtr arg) => 1;
    [UnmanagedCallersOnly] static void Ignore(IntPtr self, IntPtr sel, IntPtr arg) { }

    [StructLayout(LayoutKind.Sequential)]
    struct ObjCSuper { public IntPtr Receiver, SuperClass; }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSendSuper")]
    static extern void SendSuper(ref ObjCSuper super, IntPtr sel, CGSize size);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSendSuper")]
    static extern void SendSuper(ref ObjCSuper super, IntPtr sel, IntPtr arg);

    static IntPtr s_nsView;

    // While the user resizes a window AppKit runs its own event loop inside sendEvent:. Where VL's frames cannot run
    // during it (ModalLoop), the mainloop stands still until the mouse is released; then, like WM_PAINT for VL.Skia on
    // Windows, the window draws the last layer at each new size, so the content follows the frame.
    [UnmanagedCallersOnly]
    static void SetFrameSize(IntPtr self, IntPtr sel, CGSize size)
    {
        if (s_nsView == IntPtr.Zero)
            s_nsView = Class("NSView");
        var super = new ObjCSuper { Receiver = self, SuperClass = s_nsView };
        SendSuper(ref super, sel, size);
        if (B(self, Sel.InLiveResize) == 0)
            return;
        // VL's frames run during the resize (ModalLoop) and draw at the new size; draw here only when they do not
        if (ModalLoop.Active && FrameLog.CACurrentMediaTime() - ModalLoop.LastFrameInLoop < 0.1)
            return;
        foreach (var window in s_windows.Values)
        {
            if (window.View == self)
            {
                try
                {
                    window.OnLiveResize();
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"[VL.Skia.Renderer.CrossPlatform] live resize: {e}");
                }
                break;
            }
        }
    }

    [UnmanagedCallersOnly]
    static ulong ShouldTerminate(IntPtr self, IntPtr sel, IntPtr app)
    {
        // Quit from the app itself (Cmd+Q, the app menu): nobody waits for an answer (a quit Apple event, from
        // AppleScript, the Dock or logout, comes to HandleQuitEvent instead). Each window open now closes in its next
        // Update; in an export the whole app ends (AppQuit). In the editor only the windows close; once only: a window
        // the patch opens again afterwards stays open
        Quit(null);
        // NSTerminateCancel: the app ends through its own loop (patch disposed), not exit() inside AppKit. Not
        // NSTerminateLater: -[NSApplication terminate:] then runs a loop of its own until the reply, inside this frame,
        // so the host's loop could not end the app before the reply
        return 0;
    }

    static void Quit(Action<bool>? answer)
    {
        foreach (var window in s_windows.Values)
            window.RequestQuit();
        try
        {
            // The process's stdout: VL's export host replaces Console.Out with a writer that drops line breaks
            AppQuit.Request(AppHost.CurrentOrGlobal, message =>
                Logging.ConsoleMirrorLogger.Stdout.Write("VL.Skia.Renderer.CrossPlatform: " + message + Environment.NewLine), answer);
        }
        catch (Exception)
        {
            // never throw into AppKit
        }
    }

    const uint kCoreEventClass = 0x61657674; // 'aevt'
    const uint kAEQuitApplication = 0x71756974; // 'quit'
    const uint keyErrorNumber = 0x6572726E; // 'errn'
    const int userCanceledErr = -128;

    // An exported app answers the quit Apple event (AppleScript's quit, the Dock's Quit, logout, restart, shut down)
    // itself: AppKit's handler would call terminate:, which can only refuse (see ShouldTerminate), and the sender would
    // be told -128 (logout is cancelled). The event is suspended and answered when the app has ended (AppQuit).
    static void InstallQuitHandler()
    {
        var manager = P(Class("NSAppleEventManager"), Sel.SharedAppleEventManager);
        SetEventHandler(manager, Sel.SetEventHandler, s_delegate, Sel.HandleQuitEvent, kCoreEventClass, kAEQuitApplication);
    }

    [UnmanagedCallersOnly]
    static void HandleQuitEvent(IntPtr self, IntPtr sel, IntPtr e, IntPtr reply)
    {
        try
        {
            var manager = P(Class("NSAppleEventManager"), Sel.SharedAppleEventManager);
            var suspension = P(manager, Sel.SuspendCurrentAppleEvent);
            var answered = 0;
            Quit(ended =>
            {
                if (Interlocked.Exchange(ref answered, 1) != 0 || suspension == IntPtr.Zero)
                    return;
                var pool = objc_autoreleasePoolPush();
                try
                {
                    if (!ended)
                    {
                        // The app keeps running (something still holds it): the sender is told no
                        var answer = P(manager, Sel.ReplyAppleEventForSuspensionID, suspension);
                        SetParam(answer, Sel.SetParamDescriptor, P(Class("NSAppleEventDescriptor"), Sel.DescriptorWithInt32, (long)userCanceledErr), keyErrorNumber);
                    }
                    V(manager, Sel.ResumeWithSuspensionID, suspension);
                }
                finally
                {
                    objc_autoreleasePoolPop(pool);
                }
            });
        }
        catch (Exception)
        {
            // never throw into AppKit
        }
    }
}
