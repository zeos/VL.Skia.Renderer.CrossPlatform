using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

/// <summary>Setting VL's DIP factor by reflection (macOS and Linux at app start), on stand-ins for VL's DIPHelpers.</summary>
public class DipScaleTests
{
    static class NotComputed { static float FDIPFactor = -1f; public static float Value => FDIPFactor; }
    static class Computed { static float FDIPFactor = 1.5f; public static float Value => FDIPFactor; }
    static class Missing { }
    static class Renamed { static float DipFactorCache = -1f; public static float Value => DipFactorCache; }

    [Fact]
    public void SetsTheFactorWhileVLHasNotComputedIt()
    {
        Assert.True(DipScale.TrySet(typeof(NotComputed), 2f, out var reason), reason);
        Assert.Equal(2f, NotComputed.Value);
        Assert.False(DipScale.TrySet(typeof(NotComputed), 3f, out reason)); // once
        Assert.Contains("already computed", reason);
        Assert.Equal(2f, NotComputed.Value);
    }

    [Fact]
    public void LeavesAComputedFactorAlone()
    {
        Assert.False(DipScale.TrySet(typeof(Computed), 2f, out var reason));
        Assert.Contains("already computed: 1.5", reason);
        Assert.Equal(1.5f, Computed.Value);
    }

    [Fact]
    public void AMissingFieldIsReportedNotThrown()
    {
        Assert.False(DipScale.TrySet(typeof(Missing), 2f, out var reason));
        Assert.Contains("not found", reason);
        Assert.False(DipScale.TrySet(typeof(Renamed), 2f, out reason));
        Assert.Equal(-1f, Renamed.Value);
    }

    [Fact]
    public void VLsDIPHelpersHasTheField()
    {
        // The vvvv version this package builds against: the private static float the fix sets (not set here)
        var field = typeof(VL.UI.Core.DIPHelpers).GetField("FDIPFactor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(field);
        Assert.Equal(typeof(float), field!.FieldType);
        Assert.False(field.IsInitOnly);
    }
}
