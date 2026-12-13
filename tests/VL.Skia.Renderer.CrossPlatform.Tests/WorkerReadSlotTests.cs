using VL.Skia.Renderer.CrossPlatform.Offscreen;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

/// <summary>A readback still in flight when its surface is disposed must not write into the caller's memory.</summary>
public class WorkerReadSlotTests
{
    sealed class Slot : WorkerReadSlot
    {
        public override bool Complete() => true;
    }

    [Fact]
    public void AnAbandonedSlotWritesNothing()
    {
        var slot = new Slot();
        var writes = 0;
        Assert.True(slot.WriteDestination(0, (_, _) => writes++));
        slot.Abandon();
        Assert.False(slot.WriteDestination(0, (_, _) => writes++));
        Assert.Equal(1, writes);
    }

    [Fact]
    public void AbandonWaitsForACopyInProgress()
    {
        var slot = new Slot();
        using var copying = new ManualResetEventSlim();
        var finished = false;
        var worker = Task.Run(() => slot.WriteDestination(0, (_, _) =>
        {
            copying.Set();
            Thread.Sleep(200); // a long copy
            finished = true;
        }));
        Assert.True(copying.Wait(5000));
        slot.Abandon();         // returns only after the copy left the caller's memory
        Assert.True(finished);
#pragma warning disable xUnit1031 // the worker has finished here (Abandon waited for it), so Result does not block
        Assert.True(worker.Result);
#pragma warning restore xUnit1031
        Assert.True(slot.IsAbandoned);
    }
}
