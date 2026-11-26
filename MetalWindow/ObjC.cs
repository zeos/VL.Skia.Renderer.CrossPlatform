using System.Runtime.InteropServices;

namespace MetalWindow;

[StructLayout(LayoutKind.Sequential)]
public struct CGPoint { public double X, Y; public CGPoint(double x, double y) { X = x; Y = y; } }

[StructLayout(LayoutKind.Sequential)]
public struct CGSize { public double Width, Height; public CGSize(double w, double h) { Width = w; Height = h; } }

[StructLayout(LayoutKind.Sequential)]
public struct CGRect { public CGPoint Origin; public CGSize Size; public CGRect(double x, double y, double w, double h) { Origin = new(x, y); Size = new(w, h); } }

/// <summary>
/// The Objective-C runtime, enough for AppKit, QuartzCore and Metal. arm64 only: there objc_msgSend returns structs of
/// up to four doubles in registers, so one entry point serves every signature (no objc_msgSend_stret).
/// </summary>
static class ObjC
{
    const string Lib = "/usr/lib/libobjc.A.dylib";

    [DllImport(Lib)] public static extern IntPtr objc_getClass(string name);
    [DllImport(Lib)] public static extern IntPtr sel_registerName(string name);
    [DllImport(Lib)] public static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(Lib)] public static extern void objc_autoreleasePoolPop(IntPtr pool);

    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr P(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr P(IntPtr r, IntPtr s, IntPtr a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr P(IntPtr r, IntPtr s, IntPtr a, IntPtr b, IntPtr c);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr P(IntPtr r, IntPtr s, long a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr P(IntPtr r, IntPtr s, [MarshalAs(UnmanagedType.LPUTF8Str)] string a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s, IntPtr a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s, long a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s, byte a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s, double a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void V(IntPtr r, IntPtr s, CGSize a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern byte B(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern byte B(IntPtr r, IntPtr s, long a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern ulong U(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern double D(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern CGRect Rect(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern CGPoint Point(IntPtr r, IntPtr s);
    // -[NSWindow initWithContentRect:styleMask:backing:defer:]
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr InitWindow(IntPtr r, IntPtr s, CGRect rect, ulong style, ulong backing, byte defer);
    // -[NSApplication nextEventMatchingMask:untilDate:inMode:dequeue:]
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr NextEvent(IntPtr r, IntPtr s, ulong mask, IntPtr date, IntPtr mode, byte dequeue);

    static readonly Dictionary<string, IntPtr> s_selectors = new();

    public static IntPtr Sel(string name)
    {
        if (!s_selectors.TryGetValue(name, out var sel))
            s_selectors[name] = sel = sel_registerName(name);
        return sel;
    }

    public static IntPtr Class(string name)
    {
        var cls = objc_getClass(name);
        if (cls == IntPtr.Zero)
            throw new InvalidOperationException($"Objective-C class {name} not found");
        return cls;
    }

    public static IntPtr NSString(string text) => P(Class("NSString"), Sel("stringWithUTF8String:"), text);

    public static string? ToString(IntPtr nsString)
        => nsString == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(P(nsString, Sel("UTF8String")));
}

static class Native
{
    [DllImport("/usr/lib/libSystem.B.dylib")] public static extern int pthread_main_np();
    [DllImport("/System/Library/Frameworks/Metal.framework/Metal")] public static extern IntPtr MTLCreateSystemDefaultDevice();

    /// <summary>Loads the frameworks, so their Objective-C classes exist.</summary>
    public static void LoadFrameworks()
    {
        foreach (var name in new[] { "Foundation", "AppKit", "QuartzCore", "Metal" })
            NativeLibrary.Load($"/System/Library/Frameworks/{name}.framework/{name}");
    }

    public static IntPtr FoundationConstant(string symbol)
        => Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation"), symbol));
}
