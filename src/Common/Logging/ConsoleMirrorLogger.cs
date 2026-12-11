using Microsoft.Extensions.Logging;
using VL.Core;

namespace VL.Skia.Renderer.CrossPlatform.Logging;

/// <summary>
/// Forwards to the logger of the AppHost and, while <see cref="Enabled"/> (the Log To Console pin of the Renderer (Cross-Platform)
/// that owns this logger; per node, not for the whole app), also writes
/// Information and above to the console: an exported app has no log window, and its LoggerFactory prints nothing, so
/// the log of an export (stdout) shows window, GPU and screen changes and errors. Taken from VL.WebRenderer.
/// One line "VL.Skia.Renderer.CrossPlatform &lt;level&gt;: &lt;message&gt;", each further line of the message indented below it,
/// the exception on the lines after it. Logging is rare, off the hot path.
/// </summary>
internal sealed class ConsoleMirrorLogger : ILogger
{
    /// <summary>Console mirroring of this logger (the node's and what it hands it to): its Log To Console pin.</summary>
    internal volatile bool Enabled = true;

    // The process's stdout itself, not Console.Out: in an exported app Console.Out may be replaced by a writer that
    // drops the line break of WriteLine, so on macOS every message ran into the next one in <App>.log
    static readonly Lazy<TextWriter> s_stdout = new(() =>
        TextWriter.Synchronized(new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true }));

    /// <summary>The process's stdout (not Console.Out); write whole lines with the line break in them.</summary>
    internal static TextWriter Stdout => s_stdout.Value;

    readonly ILogger _inner;
    readonly TextWriter? _console;

    internal ConsoleMirrorLogger(ILogger inner, TextWriter? console = null)
    {
        _inner = inner;
        _console = console;
    }

    /// <summary>The logger for <typeparamref name="T"/> from the AppHost, mirrored to the console while <see cref="Enabled"/>.</summary>
    internal static ConsoleMirrorLogger Create<T>(AppHost appHost)
        => new ConsoleMirrorLogger(appHost.LoggerFactory.CreateLogger<T>());

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => _inner.BeginScope(state);

    public bool IsEnabled(LogLevel logLevel) => Mirrors(logLevel) || _inner.IsEnabled(logLevel);

    bool Mirrors(LogLevel logLevel) => Enabled && logLevel >= LogLevel.Information && logLevel != LogLevel.None;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (_inner.IsEnabled(logLevel))
            _inner.Log(logLevel, eventId, state, exception, formatter);
        if (!Mirrors(logLevel))
            return;
        try
        {
            // A message of several lines, as a window's facts when it opens, gives its first line after the prefix and each
            // further one on a line of its own, indented, so no line runs long
            var message = formatter(state, exception).ReplaceLineEndings(Environment.NewLine + "  ");
            var line = $"VL.Skia.Renderer.CrossPlatform {LevelName(logLevel)}: {message}";
            if (exception != null)
                line += Environment.NewLine + exception;
            // One Write with the line break in it, so lines of different threads do not interleave (the writer is synchronized)
            var console = _console ?? s_stdout.Value;
            console.Write(line + Environment.NewLine);
            console.Flush();
        }
        catch
        {
            // A closed or broken stdout must not break the caller
        }
    }

    static string LevelName(LogLevel logLevel) => logLevel switch
    {
        LogLevel.Information => "information",
        LogLevel.Warning => "warning",
        LogLevel.Error => "error",
        LogLevel.Critical => "critical",
        _ => logLevel.ToString().ToLowerInvariant(),
    };
}
