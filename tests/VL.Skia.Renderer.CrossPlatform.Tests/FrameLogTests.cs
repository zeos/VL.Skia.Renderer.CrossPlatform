using System.Runtime.CompilerServices;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class FrameLogTests
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference WriteALog(string file)
    {
        var log = new FrameLog(file);
        for (int i = 0; i < 3; i++)
        {
            log.BeginUpdate();
            log.EndUpdate();
        }
        log.Write(60);
        return new WeakReference(log);
    }

    [Fact]
    public void AWrittenLogIsNotKeptAliveByTheExitHandler()
    {
        var file = Path.Combine(Path.GetTempPath(), $"framelog-{Guid.NewGuid():N}.csv");
        try
        {
            var log = WriteALog(file);
            var lines = File.ReadAllLines(file);
            Assert.StartsWith("# refresh 60 Hz", lines[0]);
            Assert.Equal(2 + 3, lines.Length);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(log.IsAlive);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
