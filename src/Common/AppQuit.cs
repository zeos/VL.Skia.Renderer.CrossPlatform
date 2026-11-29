using System.Reflection;
using VL.Core;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// Quit the whole exported app (macOS: Cmd+Q, the app menu's or the Dock's Quit). An exported app runs while anything
/// holds its keep-alive (VL's AppHost.KeepAlive: our windows, but also e.g. VL.WebRenderer's server), so closing the
/// windows alone does not end it. Quit therefore also lets go of the keep-alives the host counts: the host's own loop
/// then ends after the frame, disposes the patch (nodes, servers) and returns, as when the last window closes. A
/// watchdog ends the process if that has not happened after <see cref="Timeout"/> (a node that hangs in Dispose, a
/// foreground thread). Never in the editor (vvvv keeps running; the windows close as before). VL has no public way to
/// do this: the keep-alive count is the private field refCount of VL.AppServices.AppHostBase, set by reflection; when it
/// is missing (another vvvv), only the watchdog quits.
/// </summary>
internal static class AppQuit
{
    /// <summary>How long the clean shutdown may take before the process is ended (VL_SKIA_QUIT_TIMEOUT in seconds, 0: never).</summary>
    public static TimeSpan Timeout { get; } = TimeSpan.FromSeconds(
        double.TryParse(Environment.GetEnvironmentVariable("VL_SKIA_QUIT_TIMEOUT"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var s) && s >= 0 ? s : 5);

    static int s_requested;

    /// <summary>Whether Quit was chosen (once per process).</summary>
    public static bool Requested => Volatile.Read(ref s_requested) != 0;

    /// <summary>Quits <paramref name="host"/> if it is an exported app; false in the editor or when asked before.</summary>
    public static bool Request(AppHost? host, Action<string>? log = null)
    {
        if (host == null || !host.IsExported || host.IsDisposed)
            return false;
        if (Interlocked.Exchange(ref s_requested, 1) != 0)
            return false;
        var released = ReleaseKeepAlives(host, out var reason);
        log?.Invoke(released
            ? "Quit: the app ends after this frame"
            : $"Quit: the app's keep-alives cannot be released ({reason}); it ends in {Timeout.TotalSeconds:0.#} s");
        if (Timeout > TimeSpan.Zero)
            StartWatchdog(Timeout);
        return true;
    }

    /// <summary>Sets the keep-alive count of <paramref name="host"/> (refCount of a base class) to 0. False with the
    /// reason when there is no such field.</summary>
    internal static bool ReleaseKeepAlives(object host, out string? reason)
    {
        for (var type = host.GetType(); type != null; type = type.BaseType)
        {
            var field = type.GetField("refCount", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (field == null)
                continue;
            if (field.FieldType != typeof(int) || field.IsInitOnly)
                break;
            field.SetValue(host, 0);
            reason = null;
            return true;
        }
        reason = $"no keep-alive count in {host.GetType().FullName}";
        return false;
    }

    static void StartWatchdog(TimeSpan timeout)
    {
        var thread = new Thread(() =>
        {
            Thread.Sleep(timeout);
            Console.Error.WriteLine($"VL.Skia.Renderer.CrossPlatform: Quit: the app did not end within {timeout.TotalSeconds:0.#} s, ending the process");
            Environment.Exit(0);
        })
        { IsBackground = true, Name = "VL.Skia.Renderer.CrossPlatform quit watchdog" };
        thread.Start();
    }

    /// <summary>Tests: forget an earlier request.</summary>
    internal static void Reset() => Volatile.Write(ref s_requested, 0);
}
