using SkiaSharp;
using static VL.Skia.Renderer.CrossPlatform.Windows.Win32;

namespace VL.Skia.Renderer.CrossPlatform.Windows;

/// <summary>The Windows clipboard: a PNG as the registered "PNG" format (with alpha: Office, browsers, Paint.NET,
/// chat apps) and the same image as CF_DIB (32-bit, bottom-up: Paint and every older app). Main thread.</summary>
internal static unsafe class WindowsClipboard
{
    const uint CF_DIB = 8, GMEM_MOVEABLE = 0x0002;
    static uint s_png;

    /// <summary>Puts <paramref name="png"/> on the clipboard, owned by <paramref name="hwnd"/>; null, else why not.</summary>
    public static string? SetPng(IntPtr hwnd, byte[] png)
    {
        if (s_png == 0)
            fixed (char* name = "PNG")
                s_png = RegisterClipboardFormatW(name);
        var dib = Dib(png);
        if (dib == null)
            return "the image could not be decoded";
        bool open = false;
        for (int i = 0; i < 10 && !(open = OpenClipboard(hwnd) != 0); i++)
            Thread.Sleep(10); // another app holds the clipboard for a moment
        if (!open)
            return "another app holds the clipboard";
        try
        {
            EmptyClipboard();
            var pngSet = s_png != 0 && Put(s_png, png);
            var dibSet = Put(CF_DIB, dib);
            return pngSet || dibSet ? null : "the clipboard refused the image";
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>Global memory with <paramref name="bytes"/>, handed to the clipboard (which then owns it).</summary>
    static bool Put(uint format, byte[] bytes)
    {
        var memory = GlobalAlloc(GMEM_MOVEABLE, (nuint)bytes.Length);
        if (memory == IntPtr.Zero)
            return false;
        var p = GlobalLock(memory);
        if (p == IntPtr.Zero)
        {
            GlobalFree(memory);
            return false;
        }
        bytes.CopyTo(new Span<byte>((void*)p, bytes.Length));
        GlobalUnlock(memory);
        if (SetClipboardData(format, memory) != IntPtr.Zero)
            return true;
        GlobalFree(memory);
        return false;
    }

    /// <summary>A packed DIB: a BITMAPINFOHEADER, then BGRA rows from the bottom up; null when the PNG does not decode.</summary>
    internal static byte[]? Dib(byte[] png)
    {
        var bounds = SKBitmap.DecodeBounds(png);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return null;
        int w = bounds.Width, h = bounds.Height, row = w * 4;
        using var bgra = SKBitmap.Decode(png, new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        if (bgra == null)
            return null;
        var dib = new byte[40 + row * h];
        fixed (byte* d = dib)
        {
            var header = (int*)d;
            header[0] = 40;          // biSize
            header[1] = w;           // biWidth
            header[2] = h;           // biHeight: positive, bottom-up
            *(short*)(d + 12) = 1;   // biPlanes
            *(short*)(d + 14) = 32;  // biBitCount; biCompression BI_RGB (0), the rest 0
            var pixels = (byte*)bgra.GetPixels();
            for (int y = 0; y < h; y++)
                new Span<byte>(pixels + y * bgra.RowBytes, row).CopyTo(new Span<byte>(d + 40 + (h - 1 - y) * row, row));
        }
        return dib;
    }
}
