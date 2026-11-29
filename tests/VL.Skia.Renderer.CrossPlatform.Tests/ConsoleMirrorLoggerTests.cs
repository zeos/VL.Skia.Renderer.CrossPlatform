using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using VL.Skia.Renderer.CrossPlatform.Logging;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class ConsoleMirrorLoggerTests
{
    [Fact]
    public void LogToConsoleIsPerRenderer()
    {
        var first = new StringWriter();
        var second = new StringWriter();
        var a = new ConsoleMirrorLogger(NullLogger.Instance, first);
        var b = new ConsoleMirrorLogger(NullLogger.Instance, second);
        b.Enabled = false; // the second renderer's Log To Console off
        a.LogInformation("from a");
        b.LogInformation("from b");
        Assert.Equal("VL.Skia.Renderer.CrossPlatform information: from a" + Environment.NewLine, first.ToString());
        Assert.Empty(second.ToString());
        a.LogDebug("below information");
        Assert.DoesNotContain("below", first.ToString());
    }
}
