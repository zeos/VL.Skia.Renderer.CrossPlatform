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
/// backing scale factor of the primary screen; Linux on Wayland the primary display's content scale, else 1 (X11
/// and KMS/DRM windows have a pixel density of 1). Windows is never touched (VL's own value there).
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
        if (OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("VL_SKIA_DIP_SCALE") == "0")
            return;
        ILogger? logger = null;
        try
        {
            logger = Logging.ConsoleMirrorLogger.Create<Initialization>(appHost);
        }
        catch (Exception)
        {
        }
        float scale;
        try
        {
            scale = PrimaryDisplayScale();
        }
        catch (Exception e)
        {
            logger?.LogWarning(e, "DIP factor: the primary display's scale is unknown ({Reason}); ImGui stays at scale 1", e.Message);
            return;
        }
        if (!(scale > 1f) || scale > 8f)
            return; // 1 is VL's own value here
        if (!TrySet(typeof(VL.UI.Core.DIPHelpers), scale, out var reason))
        {
            logger?.LogWarning("DIP factor not set to {Scale} ({Reason}); ImGui draws at scale 1 on this display", scale, reason);
            return;
        }
        Applied = scale;
        UpdateImGuiConversion(scale, logger);
        logger?.LogInformation("DIP factor {Scale} (the primary display's scale) for VL.ImGui", scale);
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

    static float PrimaryDisplayScale()
    {
        if (OperatingSystem.IsMacOS())
        {
            Mac.MacApplication.LoadFrameworks();
            var pool = objc_autoreleasePoolPush();
            try
            {
                var screens = P(Class("NSScreen"), Sel.Screens);
                if (screens == IntPtr.Zero || U(screens, Sel.Count) == 0)
                    return 1f;
                return (float)D(P(screens, Sel.ObjectAtIndex, 0L), Sel.BackingScaleFactor);
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }
        if (OperatingSystem.IsLinux())
        {
            Linux.LinuxApplication.EnsureStarted(); // SDL with the renderers' own settings; throws without a display
            if (!Linux.LinuxApplication.IsWayland)
                return 1f; // X11 and KMS/DRM windows report a pixel density of 1
            var display = Linux.Sdl.SDL_GetPrimaryDisplay();
            var scale = display != 0 ? Linux.Sdl.SDL_GetDisplayContentScale(display) : 0f;
            return scale > 0 ? scale : 1f;
        }
        return 1f;
    }
}
