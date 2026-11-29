using Microsoft.Extensions.Logging;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class FrameErrorLogTests
{
    sealed class ListLogger : ILogger
    {
        public readonly List<(LogLevel Level, string Message)> Lines = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Lines.Add((logLevel, formatter(state, exception)));
    }

    [Fact]
    public void AFailingFrameIsLoggedOnceAgainOnlyWhenTheReasonChangesAndOnceWhenItDrawsAgain()
    {
        var logger = new ListLogger();
        var log = new FrameErrorLog(logger, "The window");
        log.Report(null);
        Assert.Empty(logger.Lines);
        var removed = new InvalidOperationException("device removed");
        for (int i = 0; i < 100; i++)
            log.Report(removed);
        Assert.Single(logger.Lines);
        Assert.Equal(LogLevel.Warning, logger.Lines[0].Level);
        Assert.Contains("device removed", logger.Lines[0].Message);
        Assert.True(log.Failing);
        log.Report(new InvalidOperationException("no window surface"));
        Assert.Equal(2, logger.Lines.Count);
        var noSurface = new InvalidOperationException("no window surface");
        log.Report(noSurface);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            log.Report(noSurface); // still failing: nothing logged, nothing allocated
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(2, logger.Lines.Count);
        logger.Lines.Clear();
        log.Report(null);
        log.Report(null);
        Assert.Single(logger.Lines);
        Assert.Equal(LogLevel.Information, logger.Lines[0].Level);
        Assert.False(log.Failing);
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            log.Report(null);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
