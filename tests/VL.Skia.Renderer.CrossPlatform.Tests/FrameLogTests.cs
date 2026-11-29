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

    [Fact]
    public void PumpAndPacingAreTheLastColumns()
    {
        var file = Path.Combine(Path.GetTempPath(), $"framelog-{Guid.NewGuid():N}.csv");
        try
        {
            var log = new FrameLog(file);
            log.BeginUpdate();
            log.BeginStep();
            Thread.Sleep(5);
            log.EndPump();
            log.BeginStep();
            log.EndPacing();
            log.EndUpdate();
            log.Write(60);
            var lines = File.ReadAllLines(file);
            var names = lines[1].Split(',');
            var values = lines[2].Split(',');
            Assert.Equal(["pump", "pacing"], names[^2..]);
            Assert.Equal(names.Length, values.Length);
            var pump = double.Parse(values[^2], System.Globalization.CultureInfo.InvariantCulture);
            var pacing = double.Parse(values[^1], System.Globalization.CultureInfo.InvariantCulture);
            var update = double.Parse(values[Array.IndexOf(names, "update")], System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(pump, 4, update);
            Assert.InRange(pacing, 0, 4);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
