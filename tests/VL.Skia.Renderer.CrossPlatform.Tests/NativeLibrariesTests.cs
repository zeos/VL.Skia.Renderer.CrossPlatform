using System.Runtime.InteropServices;
using VL.Skia.Renderer.CrossPlatform.Interop;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class NativeLibrariesTests
{
    [Fact]
    public void SdlIsLookedForInThePackageThenNextToTheAssemblyThenNextToTheApp()
    {
        var assembly = typeof(NativeLibraries).Assembly;
        var dir = Path.GetDirectoryName(assembly.Location)!;
        var rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";
        var app = AppContext.BaseDirectory;
        Assert.Equal(
        [
            Path.Combine(dir, "..", "..", "runtimes", rid, "native", "libSDL3.so"), // package: lib/net10.0 next to runtimes
            Path.Combine(dir, "runtimes", rid, "native", "libSDL3.so"),
            Path.Combine(dir, "libSDL3.so"),
            Path.Combine(app, "runtimes", rid, "native", "libSDL3.so"),             // export: next to the app
            Path.Combine(app, "libSDL3.so"),
        ], NativeLibraries.SdlCandidates(assembly).ToArray());
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);

    [Fact]
    public void OnWindowsGlesIsTheAngleVLSkiaLoadedNeverASecondCopy()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1))
            return;
        var assembly = typeof(NativeLibraries).Assembly;
        var loaded = GetModuleHandleW("libGLESv2.dll");
        if (loaded == IntPtr.Zero)
            Assert.Throws<DllNotFoundException>(() => NativeLibraries.Resolve(NativeLibraries.GLESv2, assembly, null));
        else
            Assert.Equal(loaded, NativeLibraries.Resolve(NativeLibraries.GLESv2, assembly, null));
        using (var device = VL.Skia.Egl.EglDevice.NewD3D11()) // VL.Skia's ANGLE is loaded now
            Assert.Equal(GetModuleHandleW("libGLESv2.dll"), NativeLibraries.Resolve(NativeLibraries.GLESv2, assembly, null));
        Assert.Equal(IntPtr.Zero, NativeLibraries.Resolve("other", assembly, null)); // anything else: .NET's own search
    }
}
