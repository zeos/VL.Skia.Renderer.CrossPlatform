namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// The title of a Renderer (Cross-Platform) window whose Title pin is left at its default ("Skia", VL.Skia's default,
/// or empty): "Skia.CrossPlatform (OS / accelerator / windowing)", e.g. "Skia.CrossPlatform (macOS / Metal / AppKit)",
/// "Skia.CrossPlatform (Linux / OpenGL ES / Wayland)", "Skia.CrossPlatform (Windows / ANGLE D3D11 / Win32)". A software
/// GPU (llvmpipe, WARP) says so. Any other title is shown as typed. Made once per window and backend, not per frame.
/// </summary>
internal static class WindowTitle
{
    /// <summary>VL.Skia's default title, also the pin's default here.</summary>
    public const string PinDefault = "Skia";

    /// <summary>The Title pin asks for the descriptive title: left at "Skia", or empty.</summary>
    public static bool IsDefault(string? title) => string.IsNullOrEmpty(title) || title == PinDefault;

    /// <summary>The title to show: <paramref name="descriptive"/> for a default pin, else the pin as typed.</summary>
    public static string Choose(string? title, string descriptive) => IsDefault(title) ? descriptive : title!;

    public static string Compose(string operatingSystem, string accelerator, string windowing)
        => $"Skia.CrossPlatform ({operatingSystem} / {accelerator} / {windowing})";

    /// <summary>A GL renderer string of a software rasterizer (Mesa's llvmpipe or softpipe, SwiftShader, Windows' WARP).</summary>
    public static bool IsSoftware(string? glRenderer)
        => glRenderer != null && (glRenderer.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase)
            || glRenderer.Contains("softpipe", StringComparison.OrdinalIgnoreCase)
            || glRenderer.Contains("SwiftShader", StringComparison.OrdinalIgnoreCase)
            || glRenderer.Contains("Basic Render Driver", StringComparison.OrdinalIgnoreCase)
            || glRenderer.Contains("WARP", StringComparison.Ordinal));

    public static string ForMac() => Compose("macOS", "Metal", "AppKit");

    /// <param name="angleRenderer">ANGLE's GL renderer string ("" before the first frame).</param>
    public static string ForWindows(string? angleRenderer)
        => Compose("Windows", IsSoftware(angleRenderer) ? "ANGLE D3D11 software (WARP)" : "ANGLE D3D11", "Win32");

    /// <param name="api">"OpenGL ES" or "OpenGL".</param>
    /// <param name="glRenderer">The GL renderer string.</param>
    /// <param name="videoDriver">SDL's video driver: "x11" (also XWayland), "wayland", "kmsdrm".</param>
    public static string ForLinux(string api, string? glRenderer, string videoDriver)
        => Compose("Linux", IsSoftware(glRenderer) ? api + " software (llvmpipe)" : api, videoDriver switch
        {
            "x11" => "X11",
            "wayland" => "Wayland",
            "kmsdrm" => "KMS/DRM",
            "" => "SDL",
            _ => videoDriver,
        });
}
