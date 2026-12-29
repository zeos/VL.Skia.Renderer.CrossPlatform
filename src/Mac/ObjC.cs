using System.Runtime.InteropServices;

namespace VL.Skia.Renderer.CrossPlatform.Mac;

[StructLayout(LayoutKind.Sequential)]
internal struct CGPoint(double x, double y) { public double X = x, Y = y; }

[StructLayout(LayoutKind.Sequential)]
internal struct CGSize(double width, double height) { public double Width = width, Height = height; }
[StructLayout(LayoutKind.Sequential)] internal struct MTLOrigin(ulong x, ulong y, ulong z) { public ulong X = x, Y = y, Z = z; }
[StructLayout(LayoutKind.Sequential)] internal struct MTLSize(ulong w, ulong h, ulong d) { public ulong Width = w, Height = h, Depth = d; }

[StructLayout(LayoutKind.Sequential)]
internal struct CGRect(double x, double y, double width, double height)
{
    public CGPoint Origin = new(x, y);
    public CGSize Size = new(width, height);
    public override readonly string ToString() => $"{Origin.X},{Origin.Y} {Size.Width}x{Size.Height}";
}

/// <summary>
/// The Objective-C runtime, enough for AppKit, QuartzCore and Metal. All signatures are blittable, so calls do not
/// allocate. objc_msgSend returns structs of up to four doubles in registers on arm64; on x86_64 a CGRect (32 bytes)
/// comes back through objc_msgSend_stret, which the Rect helpers handle.
/// </summary>
internal static unsafe class ObjC
{
    const string Lib = "/usr/lib/libobjc.A.dylib";

    [DllImport(Lib)] public static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Lib)] public static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Lib)] public static extern IntPtr objc_allocateClassPair(IntPtr superclass, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, IntPtr extraBytes);
    [DllImport(Lib)] public static extern void objc_registerClassPair(IntPtr cls);
    [DllImport(Lib)] public static extern byte class_addMethod(IntPtr cls, IntPtr sel, IntPtr imp, [MarshalAs(UnmanagedType.LPUTF8Str)] string types);
    [DllImport(Lib)] public static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(Lib)] public static extern void objc_autoreleasePoolPop(IntPtr pool);

    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr P(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr P(IntPtr r, IntPtr s, IntPtr a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr P(IntPtr r, IntPtr s, IntPtr a, IntPtr b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr P(IntPtr r, IntPtr s, IntPtr a, IntPtr b, IntPtr c);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr P(IntPtr r, IntPtr s, long a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr P(IntPtr r, IntPtr s, byte* utf8);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s, IntPtr a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s, long a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s, byte a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s, double a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s, CGSize a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s, CGRect a, byte b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern byte B(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr P(IntPtr r, IntPtr s, ulong a, ulong b, ulong c, byte d);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr P(IntPtr r, IntPtr s, ulong a, ulong b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s, ulong a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void CopyTextureToBuffer(IntPtr r, IntPtr s, IntPtr texture, ulong slice, ulong level,
        MTLOrigin origin, MTLSize size, IntPtr buffer, ulong offset, ulong bytesPerRow, ulong bytesPerImage);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern byte B(IntPtr r, IntPtr s, long a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern long L(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern ulong U(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern double D(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern float F(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern CGPoint Point(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern CGSize Size(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern CGPoint Point(IntPtr r, IntPtr s, CGPoint a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] static extern CGRect RectArm64(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] static extern CGRect RectArm64(IntPtr r, IntPtr s, CGRect a);
    [DllImport(Lib, EntryPoint = "objc_msgSend_stret")] static extern void RectX64(out CGRect result, IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend_stret")] static extern void RectX64(out CGRect result, IntPtr r, IntPtr s, CGRect a);
    // -[NSWindow initWithContentRect:styleMask:backing:defer:]
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr InitWindow(IntPtr r, IntPtr s, CGRect rect, ulong style, ulong backing, byte defer);
    // -[NSApplication nextEventMatchingMask:untilDate:inMode:dequeue:]
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr NextEvent(IntPtr r, IntPtr s, ulong mask, IntPtr date, IntPtr mode, byte dequeue);
    // -[NSAppleEventManager setEventHandler:andSelector:forEventClass:andEventID:], -[NSAppleEventDescriptor setParamDescriptor:forKeyword:]
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SetEventHandler(IntPtr r, IntPtr s, IntPtr handler, IntPtr selector, uint eventClass, uint eventId);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SetParam(IntPtr r, IntPtr s, IntPtr descriptor, uint keyword);
    // -[NSMenuItem initWithTitle:action:keyEquivalent:]
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr InitMenuItem(IntPtr r, IntPtr s, IntPtr title, IntPtr action, IntPtr key);

    static readonly bool s_x64 = RuntimeInformation.ProcessArchitecture == Architecture.X64;

    public static CGRect Rect(IntPtr r, IntPtr s)
    {
        if (!s_x64)
            return RectArm64(r, s);
        RectX64(out var result, r, s);
        return result;
    }

    public static CGRect Rect(IntPtr r, IntPtr s, CGRect a)
    {
        if (!s_x64)
            return RectArm64(r, s, a);
        RectX64(out var result, r, s, a);
        return result;
    }

    public static IntPtr Class(string name)
    {
        var cls = objc_getClass(name);
        if (cls == IntPtr.Zero)
            throw new InvalidOperationException($"Objective-C class {name} not found");
        return cls;
    }

    /// <summary>An autoreleased NSString. Allocates: for setup and title changes, not per frame.</summary>
    public static IntPtr NSString(string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text + "\0");
        fixed (byte* p = bytes)
            return P(Class("NSString"), Sel.StringWithUTF8String, p);
    }

    public static string? ToManagedString(IntPtr nsString)
        => nsString == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(P(nsString, Sel.UTF8String));

    /// <summary>Length of an NSString in UTF-16 code units.</summary>
    public static long Length(IntPtr nsString) => nsString == IntPtr.Zero ? 0 : L(nsString, Sel.Length);

    /// <summary>One UTF-16 code unit of an NSString, without allocating.</summary>
    public static char CharacterAt(IntPtr nsString, long index) => (char)(ushort)U2(nsString, Sel.CharacterAtIndex, index);

    [DllImport(Lib, EntryPoint = "objc_msgSend")] static extern ulong U2(IntPtr r, IntPtr s, long a);
}

/// <summary>Selectors, registered once.</summary>
internal static class Sel
{
    static IntPtr R(string name) => ObjC.sel_registerName(name);

    public static readonly IntPtr Alloc = R("alloc");
    public static readonly IntPtr Init = R("init");
    public static readonly IntPtr Release = R("release");
    public static readonly IntPtr Retain = R("retain");
    public static readonly IntPtr StringWithUTF8String = R("stringWithUTF8String:");
    public static readonly IntPtr UTF8String = R("UTF8String");
    public static readonly IntPtr Length = R("length");
    public static readonly IntPtr CharacterAtIndex = R("characterAtIndex:");
    public static readonly IntPtr Name = R("name");

    // NSApplication
    public static readonly IntPtr SharedApplication = R("sharedApplication");
    public static readonly IntPtr SetActivationPolicy = R("setActivationPolicy:");
    public static readonly IntPtr FinishLaunching = R("finishLaunching");
    public static readonly IntPtr SetMainMenu = R("setMainMenu:");
    public static readonly IntPtr MainMenu = R("mainMenu");
    public static readonly IntPtr NextEventMatchingMask = R("nextEventMatchingMask:untilDate:inMode:dequeue:");
    public static readonly IntPtr SendEvent = R("sendEvent:");
    public static readonly IntPtr UpdateWindows = R("updateWindows");
    public static readonly IntPtr ActivateIgnoringOtherApps = R("activateIgnoringOtherApps:");
    public static readonly IntPtr Terminate = R("terminate:");
    public static readonly IntPtr DistantPast = R("distantPast");

    // NSMenu
    public static readonly IntPtr AddItem = R("addItem:");
    public static readonly IntPtr SetSubmenu = R("setSubmenu:");
    public static readonly IntPtr InitWithTitleActionKeyEquivalent = R("initWithTitle:action:keyEquivalent:");
    public static readonly IntPtr SetKeyEquivalentModifierMask = R("setKeyEquivalentModifierMask:");
    public static readonly IntPtr ToggleFullScreen = R("toggleFullScreen:");

    // NSWindow
    public static readonly IntPtr InitWithContentRect = R("initWithContentRect:styleMask:backing:defer:");
    public static readonly IntPtr SetTitle = R("setTitle:");
    public static readonly IntPtr SetReleasedWhenClosed = R("setReleasedWhenClosed:");
    public static readonly IntPtr SetAcceptsMouseMovedEvents = R("setAcceptsMouseMovedEvents:");
    public static readonly IntPtr Center = R("center");
    public static readonly IntPtr ContentView = R("contentView");
    public static readonly IntPtr SetContentView = R("setContentView:");
    public static readonly IntPtr MakeKeyAndOrderFront = R("makeKeyAndOrderFront:");
    public static readonly IntPtr MakeFirstResponder = R("makeFirstResponder:");
    public static readonly IntPtr OrderOut = R("orderOut:");
    public static readonly IntPtr Close = R("close");
    public static readonly IntPtr PerformClose = R("performClose:");
    public static readonly IntPtr IsVisible = R("isVisible");
    public static readonly IntPtr IsHidden = R("isHidden");
    public static readonly IntPtr IsMiniaturized = R("isMiniaturized");
    public static readonly IntPtr IsKeyWindow = R("isKeyWindow");
    public static readonly IntPtr BackingScaleFactor = R("backingScaleFactor");
    public static readonly IntPtr Frame = R("frame");
    public static readonly IntPtr SetFrameDisplay = R("setFrame:display:");
    public static readonly IntPtr ContentRectForFrameRect = R("contentRectForFrameRect:");
    public static readonly IntPtr FrameRectForContentRect = R("frameRectForContentRect:");
    public static readonly IntPtr StyleMask = R("styleMask");
    public static readonly IntPtr Level = R("level");
    public static readonly IntPtr SetLevel = R("setLevel:");
    public static readonly IntPtr MouseLocationOutsideOfEventStream = R("mouseLocationOutsideOfEventStream");
    public static readonly IntPtr Window = R("window");
    public static readonly IntPtr Screen = R("screen");
    public static readonly IntPtr IsActive = R("isActive");
    public static readonly IntPtr IsRunning = R("isRunning");
    public static readonly IntPtr MaximumFramesPerSecond = R("maximumFramesPerSecond");
    public static readonly IntPtr RespondsToSelector = R("respondsToSelector:");
    public static readonly IntPtr Screens = R("screens");
    public static readonly IntPtr Count = R("count");
    public static readonly IntPtr ObjectAtIndex = R("objectAtIndex:");
    public static readonly IntPtr SetCollectionBehavior = R("setCollectionBehavior:");
    public static readonly IntPtr SetTabbingMode = R("setTabbingMode:");

    // NSView
    public static readonly IntPtr Bounds = R("bounds");
    public static readonly IntPtr SetLayer = R("setLayer:");
    public static readonly IntPtr SetWantsLayer = R("setWantsLayer:");

    // CAMetalLayer
    public static readonly IntPtr Layer = R("layer");
    public static readonly IntPtr SetDevice = R("setDevice:");
    public static readonly IntPtr SetPixelFormat = R("setPixelFormat:");
    public static readonly IntPtr SetFramebufferOnly = R("setFramebufferOnly:");
    public static readonly IntPtr SetDisplaySyncEnabled = R("setDisplaySyncEnabled:");
    public static readonly IntPtr SetContentsScale = R("setContentsScale:");
    public static readonly IntPtr SetDrawableSize = R("setDrawableSize:");
    public static readonly IntPtr SetMaximumDrawableCount = R("setMaximumDrawableCount:");
    public static readonly IntPtr SetAllowsNextDrawableTimeout = R("setAllowsNextDrawableTimeout:");
    public static readonly IntPtr NextDrawable = R("nextDrawable");
    public static readonly IntPtr Texture = R("texture");
    public static readonly IntPtr Width = R("width");
    public static readonly IntPtr Height = R("height");
    public static readonly IntPtr PresentedTime = R("presentedTime");

    // Metal
    public static readonly IntPtr NewCommandQueue = R("newCommandQueue");
    public static readonly IntPtr CommandBuffer = R("commandBuffer");
    public static readonly IntPtr PresentDrawable = R("presentDrawable:");
    public static readonly IntPtr Commit = R("commit");
    public static readonly IntPtr Texture2DDescriptor = R("texture2DDescriptorWithPixelFormat:width:height:mipmapped:");
    public static readonly IntPtr SetUsage = R("setUsage:");
    public static readonly IntPtr SetStorageMode = R("setStorageMode:");
    public static readonly IntPtr NewTextureWithDescriptor = R("newTextureWithDescriptor:");
    public static readonly IntPtr NewBufferWithLength = R("newBufferWithLength:options:");
    public static readonly IntPtr Contents = R("contents");
    public static readonly IntPtr BlitCommandEncoder = R("blitCommandEncoder");
    public static readonly IntPtr CopyFromTextureToBuffer = R("copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toBuffer:destinationOffset:destinationBytesPerRow:destinationBytesPerImage:");
    public static readonly IntPtr EndEncoding = R("endEncoding");
    public static readonly IntPtr Status = R("status");
    public static readonly IntPtr WaitUntilCompleted = R("waitUntilCompleted");
    public static readonly IntPtr WaitUntilScheduled = R("waitUntilScheduled");
    public static readonly IntPtr Present = R("present");
    public static readonly IntPtr SetPresentsWithTransaction = R("setPresentsWithTransaction:");
    public static readonly IntPtr GPUStartTime = R("GPUStartTime");
    public static readonly IntPtr GPUEndTime = R("GPUEndTime");
    public static readonly IntPtr SetLabel = R("setLabel:");

    // NSEvent
    public static readonly IntPtr Type = R("type");
    public static readonly IntPtr ModifierFlags = R("modifierFlags");
    public static readonly IntPtr LocationInWindow = R("locationInWindow");
    public static readonly IntPtr ButtonNumber = R("buttonNumber");
    public static readonly IntPtr ClickCount = R("clickCount");
    public static readonly IntPtr KeyCode = R("keyCode");
    public static readonly IntPtr Characters = R("characters");
    public static readonly IntPtr CharactersIgnoringModifiers = R("charactersIgnoringModifiers");
    public static readonly IntPtr IsARepeat = R("isARepeat");
    public static readonly IntPtr ScrollingDeltaX = R("scrollingDeltaX");
    public static readonly IntPtr ScrollingDeltaY = R("scrollingDeltaY");
    public static readonly IntPtr HasPreciseScrollingDeltas = R("hasPreciseScrollingDeltas");
    public static readonly IntPtr Phase = R("phase");
    public static readonly IntPtr MomentumPhase = R("momentumPhase");
    public static readonly IntPtr Magnification = R("magnification");
    public static readonly IntPtr Rotation = R("rotation");

    // NSCursor
    public static readonly IntPtr Hide = R("hide");
    public static readonly IntPtr Unhide = R("unhide");

    // NSResponder overrides of the content view
    public static readonly IntPtr AcceptsFirstResponder = R("acceptsFirstResponder");
    public static readonly IntPtr AcceptsFirstMouse = R("acceptsFirstMouse:");
    public static readonly IntPtr KeyDown = R("keyDown:");
    public static readonly IntPtr MouseDown = R("mouseDown:");
    public static readonly IntPtr RightMouseDown = R("rightMouseDown:");
    public static readonly IntPtr OtherMouseDown = R("otherMouseDown:");
    public static readonly IntPtr KeyUp = R("keyUp:");
    public static readonly IntPtr FlagsChanged = R("flagsChanged:");
    public static readonly IntPtr WindowShouldClose = R("windowShouldClose:");
    public static readonly IntPtr SetDelegate = R("setDelegate:");
    public static readonly IntPtr InitWithTitle = R("initWithTitle:");
    public static readonly IntPtr ApplicationShouldTerminate = R("applicationShouldTerminate:");
    // NSAppleEventManager, NSAppleEventDescriptor
    public static readonly IntPtr SharedAppleEventManager = R("sharedAppleEventManager");
    public static readonly IntPtr SetEventHandler = R("setEventHandler:andSelector:forEventClass:andEventID:");
    public static readonly IntPtr HandleQuitEvent = R("handleQuitEvent:withReplyEvent:");
    public static readonly IntPtr SuspendCurrentAppleEvent = R("suspendCurrentAppleEvent");
    public static readonly IntPtr ReplyAppleEventForSuspensionID = R("replyAppleEventForSuspensionID:");
    public static readonly IntPtr ResumeWithSuspensionID = R("resumeWithSuspensionID:");
    public static readonly IntPtr DescriptorWithInt32 = R("descriptorWithInt32:");
    public static readonly IntPtr SetParamDescriptor = R("setParamDescriptor:forKeyword:");
    public static readonly IntPtr OcclusionState = R("occlusionState");
    public static readonly IntPtr SetColorspace = R("setColorspace:");
    public static readonly IntPtr WindowNumber = R("windowNumber");
    public static readonly IntPtr SetFrameSize = R("setFrameSize:");
    public static readonly IntPtr InLiveResize = R("inLiveResize");
    public static readonly IntPtr MouseLocation = R("mouseLocation");
    public static readonly IntPtr PressedMouseButtons = R("pressedMouseButtons");
    public static readonly IntPtr WindowNumberAtPoint = R("windowNumberAtPoint:belowWindowWithWindowNumber:");
    public static readonly IntPtr ConvertPointFromScreen = R("convertPointFromScreen:");
    public static readonly IntPtr SetOpaque = R("setOpaque:");
    public static readonly IntPtr SetMinSize = R("setContentMinSize:");
}
