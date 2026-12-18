using System.Reflection;
using VL.Core;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// Quit the whole exported app (macOS: Cmd+Q, the app menu's or the Dock's Quit, AppleScript's quit, logout). The
/// windows close (each window does that itself); an exported app then ends as when its last window closes: the host's
/// own loop ends after the frame, disposes the patch and returns. Never in the editor (vvvv keeps running; the windows
/// close as before).
/// <para>An exported app runs while anything holds its keep-alive (VL's AppHost.KeepAlive: our windows, but also e.g.
/// VL.WebRenderer's server), so closing the windows alone does not end it while something else holds on. gamma's export
/// host (VL.AppServices.AppHostBase) has no public way to end it: its keep-alive count is the private field refCount, set
/// to 0 here by reflection. As that ends the app against the other holders' will, a watchdog ends the process if it has
/// not ended after <see cref="Timeout"/> (a holder that hangs in Dispose, a foreground thread it started). Any other host
/// is left to end by its own count: nothing is forced, so there is no watchdog, as there is none for the close button.</para>
/// <para>Who asked may wait for an answer (an Apple event's reply): it is given once the process ends (ProcessExit), or
/// as a refusal when it has not ended after <see cref="Timeout"/> and nothing forces it.</para>
/// </summary>
internal static class AppQuit
{
    /// <summary>How long the app may take to end (VL_SKIA_QUIT_TIMEOUT in seconds, 0: wait for ever).</summary>
    public static TimeSpan Timeout { get; } = TimeSpan.FromSeconds(
        double.TryParse(Environment.GetEnvironmentVariable("VL_SKIA_QUIT_TIMEOUT"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var s) && s >= 0 ? s : 5);

    static readonly object s_lock = new();
    static readonly List<Action<bool>> s_answers = new();
    static bool? s_ended; // true: the process ends; false: it did not end in time
    static int s_requested;

    /// <summary>Whether Quit was chosen (once per process).</summary>
    public static bool Requested => Volatile.Read(ref s_requested) != 0;

    /// <summary>Quits <paramref name="host"/> if it is an exported app; false in the editor or when asked before.
    /// <paramref name="answer"/>, when given, is called once, on any thread: true when the process ends, false when it
    /// has not ended after <see cref="Timeout"/> and nothing forces it (also when Quit was asked before).</summary>
    public static bool Request(AppHost? host, Action<string>? log = null, Action<bool>? answer = null)
    {
        if (host == null || !host.IsExported || host.IsDisposed)
            return false;
        if (answer != null)
            AddAnswer(answer);
        if (Interlocked.Exchange(ref s_requested, 1) != 0)
            return false;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Answer(true);
        var forced = ReleaseKeepAlives(host);
        if (forced)
            log?.Invoke("Quit: the app ends after this frame");
        if (Timeout > TimeSpan.Zero)
            StartTimer(Timeout, forced);
        return true;
    }

    /// <summary>Sets the keep-alive count of <paramref name="host"/> (refCount of a base class, as gamma's
    /// AppHostBase) to 0. False when the host has no such field: it ends by its own count.</summary>
    internal static bool ReleaseKeepAlives(object host)
    {
        for (var type = host.GetType(); type != null; type = type.BaseType)
        {
            var field = type.GetField("refCount", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (field == null)
                continue;
            if (field.FieldType != typeof(int) || field.IsInitOnly)
                return false;
            field.SetValue(host, 0);
            return true;
        }
        return false;
    }

    static void AddAnswer(Action<bool> answer)
    {
        bool? ended;
        lock (s_lock)
        {
            ended = s_ended;
            if (ended == null)
                s_answers.Add(answer);
        }
        if (ended is { } e)
            Call(answer, e);
    }

    static void Answer(bool ended)
    {
        Action<bool>[] answers;
        lock (s_lock)
        {
            if (s_ended == true || s_ended == ended)
                return;
            s_ended = ended;
            answers = s_answers.ToArray();
            s_answers.Clear();
        }
        foreach (var answer in answers)
            Call(answer, ended);
    }

    static void Call(Action<bool> answer, bool ended)
    {
        try
        {
            answer(ended);
        }
        catch (Exception)
        {
            // an answer must not break the shutdown
        }
    }

    // forced: the keep-alives were taken from their holders, so the process is ended if one of them hangs. Otherwise
    // the app keeps running, as its holders want, and who waits is told no.
    static void StartTimer(TimeSpan timeout, bool forced)
    {
        var thread = new Thread(() =>
        {
            Thread.Sleep(timeout);
            if (forced)
            {
                Console.Error.WriteLine($"VL.Skia.Renderer.CrossPlatform: Quit: the app did not end within {timeout.TotalSeconds:0.#} s, ending the process");
                Environment.Exit(0); // ProcessExit answers
            }
            else
                Answer(false);
        })
        { IsBackground = true, Name = "VL.Skia.Renderer.CrossPlatform quit timer" };
        thread.Start();
    }

    /// <summary>Tests: forget an earlier request.</summary>
    internal static void Reset()
    {
        Volatile.Write(ref s_requested, 0);
        lock (s_lock)
        {
            s_ended = null;
            s_answers.Clear();
        }
    }
}
