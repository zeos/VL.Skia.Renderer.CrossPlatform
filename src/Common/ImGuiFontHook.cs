using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// A soft call into VL.ImGui.CrossPlatform's font swap, <c>VL.ImGui.CrossPlatform.ImGuiFontSwap.Check(ILayer root)</c>:
/// on macOS and Linux it gives VL.ImGui's layers a DIP-scaled system font in place of ImGui's 13 px ProggyClean. Both
/// renderers call <see cref="AfterRender"/> with their input layer after each rendered frame. No package dependency:
/// the type is looked up by name in the loaded assemblies (vvvv loads packages into load contexts of its own, and the
/// package may load after the first frame), only again after an assembly was loaded and at most once a second, and the
/// method is bound once to an <see cref="Action{T}"/>. Nothing happens while the package is not loaded. A call that
/// throws is logged once and the hook stays off for the process. VL_SKIA_IMGUI_FONTS=0 turns it off.
/// <para>Main thread only (where the renderers run). No allocation per frame.</para>
/// </summary>
internal static class ImGuiFontHook
{
    internal const string AssemblyName = "VL.ImGui.CrossPlatform";
    internal const string TypeName = "VL.ImGui.CrossPlatform.ImGuiFontSwap";
    internal const string MethodName = "Check";

    static readonly bool s_off = Environment.GetEnvironmentVariable("VL_SKIA_IMGUI_FONTS") == "0";
    static Action<ILayer>? s_check;
    static volatile bool s_assembliesChanged = true; // set by AssemblyLoad, from any thread
    static long s_nextLookup;
    static bool s_failed;

    /// <summary>Least time between two lookups, in Stopwatch ticks (tests set it to 0).</summary>
    internal static long LookupInterval = Stopwatch.Frequency;

    static ImGuiFontHook()
    {
        AppDomain.CurrentDomain.AssemblyLoad += (_, e) =>
        {
            if (e.LoadedAssembly.GetName().Name == AssemblyName)
                s_assembliesChanged = true;
        };
    }

    /// <summary>Whether the swap was found and is called.</summary>
    internal static bool IsBound => s_check != null;

    /// <summary>Calls VL.ImGui.CrossPlatform's font swap for <paramref name="layer"/> when that package is loaded.</summary>
    public static void AfterRender(ILayer? layer, ILogger? logger)
    {
        if (layer is null || s_off || s_failed)
            return;
        var check = s_check ?? Lookup(logger);
        if (check is null)
            return;
        try
        {
            check(layer);
        }
        catch (Exception e)
        {
            s_failed = true;
            s_check = null;
            logger?.LogWarning(e, "ImGui font swap of " + AssemblyName + " failed ({Reason}); it stays off", e.Message);
        }
    }

    static Action<ILayer>? Lookup(ILogger? logger)
    {
        if (!s_assembliesChanged)
            return null;
        var now = Stopwatch.GetTimestamp();
        if (now < s_nextLookup)
            return null;
        s_nextLookup = now + LookupInterval;
        s_assembliesChanged = false;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.GetName().Name != AssemblyName)
                continue;
            var check = Bind(assembly);
            if (check != null)
            {
                s_check = check;
                logger?.LogInformation("ImGui font swap of {Assembly} {Version} in use", AssemblyName, assembly.GetName().Version);
                return check;
            }
        }
        return null;
    }

    /// <summary>The public static Check(ILayer) of the assembly's swap type, or null (missing, another signature, or
    /// an ILayer from another load context).</summary>
    internal static Action<ILayer>? Bind(Assembly assembly)
    {
        try
        {
            var method = assembly.GetType(TypeName, throwOnError: false)
                ?.GetMethod(MethodName, BindingFlags.Public | BindingFlags.Static, [typeof(ILayer)]);
            if (method == null || method.ReturnType != typeof(void) || method.GetParameters()[0].ParameterType != typeof(ILayer))
                return null;
            return (Action<ILayer>?)Delegate.CreateDelegate(typeof(Action<ILayer>), method, throwOnBindFailure: false);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Tests: forget what was found and look again on the next call.</summary>
    internal static void ResetForTests()
    {
        s_check = null;
        s_failed = false;
        s_nextLookup = 0;
        s_assembliesChanged = true;
    }
}
