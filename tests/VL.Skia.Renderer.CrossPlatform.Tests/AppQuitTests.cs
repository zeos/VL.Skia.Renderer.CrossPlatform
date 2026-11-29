using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

/// <summary>Quit in an export lets go of the host's keep-alives (VL's private count), on stand-ins for the host.</summary>
public class AppQuitTests
{
    class HostBase
    {
        int refCount = 3; // as VL.AppServices.AppHostBase
        public int Count => refCount;
    }
    sealed class Host : HostBase { }
    sealed class OtherHost { }

    [Fact]
    public void TheKeepAliveCountOfABaseClassGoesToZero()
    {
        var host = new Host();
        Assert.True(AppQuit.ReleaseKeepAlives(host, out var reason), reason);
        Assert.Equal(0, host.Count);
    }

    [Fact]
    public void AHostWithoutTheCountIsReported()
    {
        Assert.False(AppQuit.ReleaseKeepAlives(new OtherHost(), out var reason));
        Assert.Contains("no keep-alive count", reason);
    }

    [Fact]
    public void VLsAppHostBaseHasTheCount()
    {
        // The vvvv version this package builds against: the private int the export's loop checks (not changed here)
        var type = Type.GetType("VL.AppServices.AppHostBase, VL.AppServices");
        if (type == null)
            return; // VL.AppServices is not a test dependency on every system
        var field = type.GetField("refCount", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.NotNull(field);
        Assert.Equal(typeof(int), field!.FieldType);
    }

    [Fact]
    public void NotInTheEditorOrWithoutAHost()
    {
        AppQuit.Reset();
        Assert.False(AppQuit.Request(null));
        Assert.False(AppQuit.Requested);
    }
}
