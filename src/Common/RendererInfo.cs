using System.Reflection;
using System.Text;
using SkiaSharp;
using Stride.Core.Mathematics;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// What Renderer (Cross-Platform) runs on: platform, windowing, graphics backend and GPU, sizes, color format, VSync,
/// display refresh rate and Skia version. Immutable; the renderer makes a new one only when something changes
/// (resize, another screen, scale, VSync). ToString gives a readable multi-line summary, e.g. for a Text layer.
/// </summary>
/// <param name="OperatingSystem">Operating system and version, e.g. "macOS 15.1", "Windows 11".</param>
/// <param name="Windowing">The window system: AppKit, Win32, or SDL with its video driver (X11, Wayland, KMS/DRM).</param>
/// <param name="Graphics">The GPU API Skia draws with: Metal, OpenGL ES on ANGLE (Direct3D 11), OpenGL (ES) on EGL.</param>
/// <param name="Device">The GPU, e.g. "Apple M1", or the GL renderer string.</param>
/// <param name="SizeInPixels">The drawable in pixels.</param>
/// <param name="WindowSize">The client area in DIP (points on macOS).</param>
/// <param name="Scaling">Pixels per DIP (2 on Retina screens).</param>
/// <param name="ColorType">Pixel format of the drawable, e.g. "BGRA 8 bit".</param>
/// <param name="ColorSpace">Color space of the drawable, e.g. "sRGB".</param>
/// <param name="VSync">Whether presenting waits for the display.</param>
/// <param name="RefreshRate">Maximum refresh rate of the window's screen in Hz, 0 when unknown.</param>
/// <param name="Skia">SkiaSharp and native Skia (libSkiaSharp) versions.</param>
public sealed record RendererInfo(
    string OperatingSystem,
    string Windowing,
    string Graphics,
    string Device,
    Int2 SizeInPixels,
    Vector2 WindowSize,
    float Scaling,
    string ColorType,
    string ColorSpace,
    bool VSync,
    float RefreshRate,
    string Skia)
{
    /// <summary>No window yet (before the first frame), or no renderer on this system.</summary>
    public static RendererInfo None { get; } = new(OperatingSystemName(), "none", "none", "", default, default, 0, "", "", false, 0, SkiaVersions());

    /// <summary>A multi-line summary.</summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append("OS: ").Append(OperatingSystem).AppendLine();
        sb.Append("Windowing: ").Append(Windowing).AppendLine();
        sb.Append("Graphics: ").Append(Graphics);
        if (Device.Length > 0)
            sb.Append(" on ").Append(Device);
        sb.AppendLine();
        sb.Append("Drawable: ").Append(SizeInPixels.X).Append(" x ").Append(SizeInPixels.Y).Append(" px, window ")
            .Append(WindowSize.X.ToString("0.#")).Append(" x ").Append(WindowSize.Y.ToString("0.#"))
            .Append(" pt, scale ").Append(Scaling.ToString("0.##")).AppendLine();
        sb.Append("Color: ").Append(ColorType).Append(", ").Append(ColorSpace).AppendLine();
        sb.Append("VSync: ").Append(VSync ? "on" : "off").Append(", display ")
            .Append(RefreshRate > 0 ? RefreshRate.ToString("0.#") + " Hz" : "unknown Hz").AppendLine();
        sb.Append("Skia: ").Append(Skia);
        return sb.ToString();
    }

    internal static string OperatingSystemName()
    {
        var v = Environment.OSVersion.Version;
        if (System.OperatingSystem.IsMacOS())
            return $"macOS {v.Major}.{v.Minor}" + (v.Build > 0 ? $".{v.Build}" : "");
        if (System.OperatingSystem.IsWindows())
            return $"Windows {v}";
        return System.Runtime.InteropServices.RuntimeInformation.OSDescription;
    }

    internal static string SkiaVersions()
    {
        // The informational version is the package version (2.88.8); the assembly version stays 2.88.0.0
        var assembly = typeof(SKSurface).Assembly;
        var managed = assembly.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetCustomAttribute<System.Reflection.AssemblyFileVersionAttribute>()?.Version
            ?? assembly.GetName().Version?.ToString(3) ?? "?";
        var plus = managed.IndexOf('+');
        if (plus > 0)
            managed = managed[..plus];
        string native;
        try
        {
            native = SkiaSharpVersion.Native.ToString();
        }
        catch (Exception)
        {
            native = "?";
        }
        return $"SkiaSharp {managed}, native {native}";
    }
}
