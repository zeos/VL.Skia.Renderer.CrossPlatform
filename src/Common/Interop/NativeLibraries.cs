using System.Reflection;
using System.Runtime.InteropServices;

namespace VL.Skia.Renderer.CrossPlatform.Interop;

/// <summary>
/// The one DllImport resolver of this assembly (.NET allows one per assembly):
/// <list type="bullet">
/// <item>"libGLESv2" on Windows: the ANGLE libGLESv2.dll VL.Core.Skia already loaded, never a second copy (its GL calls
/// would go to another ANGLE than VL.Skia's: black images, crashes). On Linux: the system's libGLESv2.so.2.</item>
/// <item>"SDL3" on Linux: the package's own libSDL3.so (runtimes/&lt;rid&gt;/native next to lib/, or next to the app in
/// an export), otherwise one the system has.</item>
/// </list>
/// </summary>
internal static class NativeLibraries
{
    public const string GLESv2 = "libGLESv2";
    public const string SDL3 = "SDL3";

    static int s_registered;

    /// <summary>Registers the resolver; call before the first call into one of these libraries.</summary>
    public static void Register()
    {
        if (Interlocked.Exchange(ref s_registered, 1) == 0)
            NativeLibrary.SetDllImportResolver(typeof(NativeLibraries).Assembly, Resolve);
    }

    internal static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name == GLESv2)
        {
            if (OperatingSystem.IsWindows())
            {
                var loaded = GetModuleHandleW("libGLESv2.dll");
                return loaded != IntPtr.Zero ? loaded
                    : throw new DllNotFoundException("libGLESv2.dll is not loaded: VL.Skia's render context must exist before the first GL call");
            }
            if (OperatingSystem.IsLinux())
                return NativeLibrary.TryLoad("libGLESv2.so.2", out var gles) ? gles : IntPtr.Zero;
        }
        if (name == SDL3 && OperatingSystem.IsLinux())
        {
            foreach (var candidate in SdlCandidates(assembly))
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var sdl))
                    return sdl;
            foreach (var soname in new[] { "libSDL3.so.0", "libSDL3.so" })
                if (NativeLibrary.TryLoad(soname, out var sdl))
                    return sdl;
        }
        return IntPtr.Zero;
    }

    /// <summary>Where the package's libSDL3.so can be: package layout, export layout, next to the assembly.</summary>
    internal static IEnumerable<string> SdlCandidates(Assembly assembly)
    {
        var rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";
        var dir = Path.GetDirectoryName(assembly.Location);
        if (!string.IsNullOrEmpty(dir))
        {
            yield return Path.Combine(dir, "..", "..", "runtimes", rid, "native", "libSDL3.so"); // package: lib/net10.0
            yield return Path.Combine(dir, "runtimes", rid, "native", "libSDL3.so");
            yield return Path.Combine(dir, "libSDL3.so");
        }
        var app = AppContext.BaseDirectory;
        yield return Path.Combine(app, "runtimes", rid, "native", "libSDL3.so");
        yield return Path.Combine(app, "libSDL3.so");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string name);
}
