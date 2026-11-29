using System.Runtime.InteropServices;

namespace VL.Skia.Renderer.CrossPlatform.Gl;

/// <summary>
/// The few OpenGL ES 3 calls of the GL off-screen targets (textures for the ring, pixel buffers for the async readback).
/// Windows: from ANGLE's libGLESv2.dll, the one VL.Core.Skia already loaded for its EGL context. Linux: the system's
/// libGLESv2.so.2. All GL work stays on the thread of its context (the VL main thread). All blittable: a call
/// allocates nothing.
/// </summary>
internal static unsafe class Gles
{
    const string Lib = Interop.NativeLibraries.GLESv2;

    public const uint TEXTURE_2D = 0x0DE1;
    public const uint BGRA8_EXT = 0x93A1;
    public const uint BGRA_EXT = 0x80E1;
    public const uint UNSIGNED_BYTE = 0x1401;
    public const uint FRAMEBUFFER = 0x8D40;
    public const uint COLOR_ATTACHMENT0 = 0x8CE0;
    public const uint FRAMEBUFFER_COMPLETE = 0x8CD5;
    public const uint PIXEL_PACK_BUFFER = 0x88EB;
    public const uint STREAM_READ = 0x88E1;
    public const uint PACK_ROW_LENGTH = 0x0D02;
    public const uint PACK_ALIGNMENT = 0x0D05;
    public const uint MAP_READ_BIT = 0x0001;
    public const uint SYNC_GPU_COMMANDS_COMPLETE = 0x9117;
    public const uint ALREADY_SIGNALED = 0x911A;
    public const uint CONDITION_SATISFIED = 0x911C;
    public const uint WAIT_FAILED = 0x911D;
    public const uint RENDERER = 0x1F01;
    public const uint NO_ERROR = 0;
    public const uint MAX_TEXTURE_SIZE = 0x0D33;
    public const uint READ_FRAMEBUFFER = 0x8CA8, DRAW_FRAMEBUFFER = 0x8CA9;
    public const uint COLOR_BUFFER_BIT = 0x4000, NEAREST = 0x2600;

    static Gles() => Interop.NativeLibraries.Register();

    /// <summary>Runs the static constructor (the resolver) before the first GL call.</summary>
    public static void Init() { }

    [DllImport(Lib)] public static extern uint glGetError();
    [DllImport(Lib)] public static extern byte* glGetString(uint name);
    [DllImport(Lib)] public static extern void glFlush();
    [DllImport(Lib)] public static extern void glGetIntegerv(uint name, int* data);

    [DllImport(Lib)] public static extern void glGenTextures(int n, uint* textures);
    [DllImport(Lib)] public static extern void glDeleteTextures(int n, uint* textures);
    [DllImport(Lib)] public static extern void glBindTexture(uint target, uint texture);
    [DllImport(Lib)] public static extern void glTexStorage2D(uint target, int levels, uint internalFormat, int width, int height);

    [DllImport(Lib)] public static extern void glGenFramebuffers(int n, uint* framebuffers);
    [DllImport(Lib)] public static extern void glDeleteFramebuffers(int n, uint* framebuffers);
    [DllImport(Lib)] public static extern void glBindFramebuffer(uint target, uint framebuffer);
    [DllImport(Lib)] public static extern void glFramebufferTexture2D(uint target, uint attachment, uint textarget, uint texture, int level);
    [DllImport(Lib)] public static extern uint glCheckFramebufferStatus(uint target);

    [DllImport(Lib)] public static extern void glGenBuffers(int n, uint* buffers);
    [DllImport(Lib)] public static extern void glDeleteBuffers(int n, uint* buffers);
    [DllImport(Lib)] public static extern void glBindBuffer(uint target, uint buffer);
    [DllImport(Lib)] public static extern void glBufferData(uint target, nint size, void* data, uint usage);
    [DllImport(Lib)] public static extern void* glMapBufferRange(uint target, nint offset, nint length, uint access);
    [DllImport(Lib)] public static extern byte glUnmapBuffer(uint target);

    [DllImport(Lib)] public static extern void glPixelStorei(uint name, int value);
    [DllImport(Lib)] public static extern void glReadPixels(int x, int y, int width, int height, uint format, uint type, void* pixels);

    [DllImport(Lib)] public static extern IntPtr glFenceSync(uint condition, uint flags);
    [DllImport(Lib)] public static extern uint glClientWaitSync(IntPtr sync, uint flags, ulong timeout);
    [DllImport(Lib)] public static extern void glDeleteSync(IntPtr sync);

    [DllImport(Lib)] public static extern void glBlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, uint mask, uint filter);
    /// <summary>OES_EGL_image (ANGLE exports it): a texture on an EGLImage (Windows: a D3D11 texture).</summary>
    [DllImport(Lib)] public static extern void glEGLImageTargetTexture2DOES(uint target, IntPtr image);
}
