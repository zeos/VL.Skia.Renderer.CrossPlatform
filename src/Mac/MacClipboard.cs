using System.Runtime.InteropServices;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

namespace VL.Skia.Renderer.CrossPlatform.Mac;

/// <summary>The general pasteboard (Cmd+V everywhere): a PNG as "public.png", which Preview, Pages, Keynote,
/// browsers and chat apps paste. Main thread.</summary>
internal static unsafe class MacClipboard
{
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")] static extern byte B(IntPtr r, IntPtr s, IntPtr a, IntPtr b);

    /// <summary>Puts <paramref name="png"/> on the pasteboard; null, else why not.</summary>
    public static string? SetPng(byte[] png)
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            var board = P(Class("NSPasteboard"), sel_registerName("generalPasteboard"));
            if (board == IntPtr.Zero)
                return "no pasteboard";
            L(board, sel_registerName("clearContents"));
            IntPtr data;
            fixed (byte* p = png)
                data = P(Class("NSData"), sel_registerName("dataWithBytes:length:"), (IntPtr)p, (IntPtr)png.Length);
            return B(board, sel_registerName("setData:forType:"), data, NSString("public.png")) != 0
                ? null : "the pasteboard refused the image";
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }
}
