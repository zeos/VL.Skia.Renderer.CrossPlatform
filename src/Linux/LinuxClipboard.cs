using System.Runtime.InteropServices;

namespace VL.Skia.Renderer.CrossPlatform.Linux;

/// <summary>SDL's clipboard (X11 and Wayland): a PNG offered as "image/png". The image stays in native memory until
/// SDL drops it (the next copy, or SDL's end): other apps read it from this process when they paste. Main thread.</summary>
internal static unsafe class LinuxClipboard
{
    static readonly byte[] s_mime = "image/png\0"u8.ToArray();

    /// <summary>Puts <paramref name="png"/> on the clipboard; null, else why not.</summary>
    public static string? SetPng(byte[] png)
    {
        // one block: its length, then the bytes; freed by Cleanup
        var block = (byte*)NativeMemory.Alloc((nuint)(sizeof(nuint) + png.Length));
        *(nuint*)block = (nuint)png.Length;
        png.CopyTo(new Span<byte>(block + sizeof(nuint), png.Length));
        fixed (byte* mime = s_mime)
        {
            var mimes = stackalloc byte*[1];
            mimes[0] = mime;
            if (Sdl.SDL_SetClipboardData(&Data, &Cleanup, (IntPtr)block, mimes, 1))
                return null;
        }
        NativeMemory.Free(block);
        var error = Sdl.SDL_GetError();
        return error == null || *error == 0 ? "SDL refused the image" : Marshal.PtrToStringUTF8((IntPtr)error);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    static IntPtr Data(IntPtr userdata, byte* mimeType, nuint* size)
    {
        var block = (byte*)userdata;
        *size = *(nuint*)block;
        return (IntPtr)(block + sizeof(nuint));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    static void Cleanup(IntPtr userdata) => NativeMemory.Free((void*)userdata);
}
