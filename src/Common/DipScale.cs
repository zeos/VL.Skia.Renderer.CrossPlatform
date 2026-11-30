using System.Reflection;
using Microsoft.Extensions.Logging;
using VL.Core;
using VL.Core.CompilerServices;
using VL.Skia.Renderer.CrossPlatform.Mac;
using static VL.Skia.Renderer.CrossPlatform.Mac.ObjC;

[assembly: AssemblyInitializer(typeof(VL.Skia.Renderer.CrossPlatform.Initialization))]

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>At app start: <see cref="DipScale.Apply"/>, before any node of the app exists.</summary>
public sealed class Initialization : AssemblyInitializer<Initialization>
{
    public override void Configure(AppHost appHost)
    {
        base.Configure(appHost);
        DipScale.Apply(appHost);
    }
}

/// <summary>
/// VL's DIP factor (VL.UI.Core.DIPHelpers.DIPFactor) on macOS and Linux. VL computes it once per process from the
/// primary display's DPI on Windows and makes it 1 everywhere else. VL.ImGui's Skia layer takes its font and UI scale
/// (and the size of its units) from it rather than from the renderer's CallerInfo.Scaling, so with Scaling 2 (Retina,
/// Wayland at 200%) and a DIP factor of 1 ImGui lays out on twice the window and draws twice as large. Set here, before
/// the first use, to the scale of the primary display as the windows report it in CallerInfo.Scaling: macOS the
/// backing scale factor of the primary screen; Linux on Wayland the primary display's pixel density (the windows'
/// Scaling) or its content scale if larger, else 1 (X11 and KMS/DRM windows have a pixel density of 1; SDL is started
/// here only when Wayland can be the driver, so headless and X11-only apps do not start it early). Windows keeps VL's
/// own value; a DPI-unaware process (a console export) is made per-monitor DPI aware first, so that value is right
/// (<see cref="ApplyWindows"/>).
/// <para>As on Windows: a window on a display whose scale differs from the primary's gets ImGui at the primary's scale.</para>
/// <para>VL_SKIA_DIP_SCALE=0 turns it off. Runs once; a failure (VL changed the private field) is logged and ignored.</para>
/// </summary>
internal static class DipScale
{
    const string Field = "FDIPFactor";
    static bool s_done;

    /// <summary>The value set, or null (Windows, off, not needed, failed).</summary>
    public static float? Applied { get; private set; }

    public static void Apply(AppHost appHost)
    {
        if (s_done)
            return;
        s_done = true;
        if (Environment.GetEnvironmentVariable("VL_SKIA_DIP_SCALE") == "0")
            return;
        ILogger? logger = null;
        try
        {
            logger = Logging.ConsoleMirrorLogger.Create<Initialization>(appHost);
        }
        catch (Exception)
        {
        }
        if (OperatingSystem.IsWindows())
        {
            ApplyWindows(logger);
            return;
        }
        float scale;
        string source;
        try
        {
            (scale, source) = PrimaryDisplayScale();
        }
        catch (Exception e)
        {
            logger?.LogWarning(e, "DIP factor: the primary display's scale is unknown ({Reason}); ImGui stays at scale 1", e.Message);
            return;
        }
        if (!(scale > 1f) || scale > 8f)
        {
            logger?.LogInformation("DIP factor stays 1 for VL.ImGui ({Source})", source);
            return; // 1 is VL's own value here
        }
        if (!TrySet(typeof(VL.UI.Core.DIPHelpers), scale, out var reason))
        {
            logger?.LogWarning("DIP factor not set to {Scale} ({Reason}); ImGui draws at scale 1 on this display", scale, reason);
            return;
        }
        Applied = scale;
        UpdateImGuiConversion(scale, logger);
        logger?.LogInformation("DIP factor {Scale} for VL.ImGui ({Source})", scale, source);
    }

    /// <summary>
    /// Windows: VL computes the factor itself (the screen's DPI / 96, once), but in a DPI-unaware process, which a
    /// console export is (no DPI setting in its manifest; the editor sets per-monitor awareness itself), the screen
    /// reports 96 DPI, so the factor is 1, while our windows run per-monitor aware at the real scale: on a 200% screen
    /// ImGui came out half size. A DPI-unaware process is made per-monitor aware (v2) here, as the editor is, before
    /// VL computes the factor; VL.Skia's own windows in such an export then also get the real scale, as in the editor.
    /// An aware process (editor, an export with its own DPI setting) is left as it is.
    /// </summary>
    static void ApplyWindows(ILogger? logger)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134)) // GetDpiAwarenessContextForProcess: Windows 10 1803
            return;
        var outcome = MakeProcessDpiAware(Windows.Win32.ProcessDpiAwareness,
            () => Windows.Win32.SetProcessDpiAwarenessContext(Windows.Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) != 0);
        switch (outcome)
        {
            case DpiAwarenessOutcome.MadeAware:
                var computed = ComputedFactor(typeof(VL.UI.Core.DIPHelpers));
                if (computed is float f)
                    logger?.LogWarning("Process made per-monitor DPI aware, but VL computed its DIP factor before ({Factor}); ImGui may not match the window's scale", f);
                else
                    logger?.LogInformation("Process made per-monitor DPI aware (v2), so VL's DIP factor for VL.ImGui is the screen's scale");
                break;
            case DpiAwarenessOutcome.Failed:
                logger?.LogWarning("Process could not be made DPI aware (error {Error}); ImGui may draw at scale 1", System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
                break;
        }
    }

    internal enum DpiAwarenessOutcome { AlreadyAware, MadeAware, Failed }

    /// <summary>Makes the process per-monitor DPI aware with <paramref name="setPerMonitorV2"/> only when
    /// <paramref name="processAwareness"/> says it is unaware (DPI_AWARENESS 0).</summary>
    internal static DpiAwarenessOutcome MakeProcessDpiAware(Func<int> processAwareness, Func<bool> setPerMonitorV2)
    {
        if (processAwareness() != 0)
            return DpiAwarenessOutcome.AlreadyAware;
        return setPerMonitorV2() ? DpiAwarenessOutcome.MadeAware : DpiAwarenessOutcome.Failed;
    }

    /// <summary>The factor VL has computed already, or null while it has not (-1) or the field is missing.</summary>
    internal static float? ComputedFactor(Type dipHelpers)
    {
        var field = dipHelpers.GetField(Field, BindingFlags.NonPublic | BindingFlags.Static);
        if (field == null || field.FieldType != typeof(float))
            return null;
        var value = (float)field.GetValue(null)!;
        return value == -1f ? null : value;
    }

    /// <summary>
    /// Sets the private static DIP factor of <paramref name="dipHelpers"/> to <paramref name="scale"/>, only while VL
    /// has not computed it (-1). False with the reason: the field is missing (VL changed), or already computed.
    /// </summary>
    internal static bool TrySet(Type dipHelpers, float scale, out string? reason)
    {
        reason = null;
        var field = dipHelpers.GetField(Field, BindingFlags.NonPublic | BindingFlags.Static);
        if (field == null || field.FieldType != typeof(float) || field.IsInitOnly)
        {
            reason = $"{dipHelpers.FullName}.{Field} not found";
            return false;
        }
        var current = (float)field.GetValue(null)!;
        if (current != -1f)
        {
            reason = "already computed: " + current.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return false;
        }
        field.SetValue(null, scale);
        return true;
    }

    /// <summary>VL.ImGui keeps its own copy of the factor (ImGuiConversion, made when the type first runs): set it too
    /// when VL.ImGui is loaded already. Reading the field runs the type's initializer first, with our factor.</summary>
    static void UpdateImGuiConversion(float scale, ILogger? logger)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.GetName().Name != "VL.ImGui")
                continue;
            try
            {
                var type = assembly.GetType("VL.ImGui.ImGuiConversion");
                type?.GetField("ToImGuiScaling", BindingFlags.Public | BindingFlags.Static)?.SetValue(null, scale * 100f);
                type?.GetField("FromImGuiScaling", BindingFlags.Public | BindingFlags.Static)?.SetValue(null, 1f / (scale * 100f));
            }
            catch (Exception e)
            {
                logger?.LogWarning(e, "DIP factor: VL.ImGui's ImGuiConversion not updated ({Reason})", e.Message);
            }
        }
    }

    static unsafe (float Scale, string Source) PrimaryDisplayScale()
    {
        if (OperatingSystem.IsMacOS())
        {
            Mac.MacApplication.LoadFrameworks();
            var pool = objc_autoreleasePoolPush();
            try
            {
                var screens = P(Class("NSScreen"), Sel.Screens);
                if (screens == IntPtr.Zero || U(screens, Sel.Count) == 0)
                    return (1f, "no screen");
                var backing = (float)D(P(screens, Sel.ObjectAtIndex, 0L), Sel.BackingScaleFactor);
                return (backing, $"the primary screen's backing scale factor {backing}");
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }
        if (OperatingSystem.IsLinux())
        {
            // Only where Wayland can be the driver: X11 and KMS/DRM windows have a pixel density of 1, and starting SDL
            // here would open the display (or the DRM device) in every app that loads the package, headless ones too
            if (!WaylandPossible(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
                    Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER"), Environment.GetEnvironmentVariable("SDL_VIDEODRIVER")))
                return (1f, "no Wayland display or another video driver chosen: windows have a pixel density of 1");
            // The same SDL as the windows: same driver decision (LinuxApplication), started once; throws without a display
            Linux.LinuxApplication.EnsureStarted();
            var driver = Linux.LinuxApplication.VideoDriver;
            if (!Linux.LinuxApplication.IsWayland)
                return (1f, $"SDL {driver}: windows have a pixel density of 1");
            var display = Linux.Sdl.SDL_GetPrimaryDisplay();
            float content = 0, density = 0;
            if (display != 0)
            {
                content = Linux.Sdl.SDL_GetDisplayContentScale(display);
                var mode = Linux.Sdl.SDL_GetCurrentDisplayMode(display);
                if (mode != null)
                    density = *(float*)(mode + Linux.Sdl.DisplayModePixelDensity);
            }
            return (WaylandScale(content, density),
                $"SDL wayland, primary display: pixel density {Format(density)}, content scale {Format(content)}");
        }
        return (1f, "");
    }

    /// <summary>
    /// The DIP factor on Wayland: the primary display's pixel density, which is what the windows get as their Scaling
    /// (SDL_WINDOW_HIGH_PIXEL_DENSITY), or its content scale when that is larger; 1 when SDL knows neither. WSLg reports
    /// a pixel density of 2 and a content scale of 1, so the content scale alone left ImGui at 1 in windows of scale 2.
    /// </summary>
    internal static float WaylandScale(float contentScale, float pixelDensity)
    {
        var scale = MathF.Max(float.IsFinite(contentScale) ? contentScale : 0, float.IsFinite(pixelDensity) ? pixelDensity : 0);
        return scale > 0 ? scale : 1f;
    }

    /// <summary>Whether SDL may pick Wayland: a Wayland display, and no driver chosen or Wayland among the chosen.</summary>
    internal static bool WaylandPossible(string? waylandDisplay, string? driver, string? legacyDriver)
    {
        if (string.IsNullOrEmpty(waylandDisplay))
            return false;
        var chosen = !string.IsNullOrEmpty(driver) ? driver : legacyDriver;
        return string.IsNullOrEmpty(chosen) || chosen.Contains("wayland", StringComparison.OrdinalIgnoreCase);
    }

    static string Format(float v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
