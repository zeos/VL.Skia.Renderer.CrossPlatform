using System.ComponentModel;
using System.Reflection;
using Stride.Core.Mathematics;
using VL.Core.Import;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

public class BackgroundPacerTests
{
    // 1000 ticks per second: 1 tick = 1 ms
    static BackgroundPacer Pacer() => new(1000);

    [Fact]
    public void ForegroundNeverWaits()
    {
        var p = Pacer();
        for (int f = 0; f < 5; f++)
            Assert.Equal(0, p.Report(f, f * 16, foreground: true, backgroundFps: 10));
    }

    [Fact]
    public void MinusOneIsTheForegroundRate()
    {
        var p = Pacer();
        for (int f = 0; f < 5; f++)
            Assert.Equal(0, p.Report(f, f * 16, foreground: false, backgroundFps: -1));
    }

    [Fact]
    public void BackgroundWaitsForTheIntervalFromTheLastFrameStart()
    {
        var p = Pacer();
        Assert.Equal(0, p.Report(0, 1000, false, 10)); // first frame: nothing to compare with
        Assert.Equal(1100, p.Report(1, 1016, false, 10)); // 10 fps: 100 ms after the frame before started
        Assert.Equal(1200, p.Report(2, 1110, false, 10)); // counted from 1100, where the waited frame started
    }

    [Fact]
    public void NoWaitWhenTheFrameTookLongerThanTheInterval()
    {
        var p = Pacer();
        p.Report(0, 0, false, 10);
        Assert.Equal(0, p.Report(1, 150, false, 10));
        Assert.Equal(250, p.Report(2, 160, false, 10)); // the next interval starts where frame 1 really started
    }

    [Fact]
    public void AFrameWaitsOnceWhateverTheNumberOfRenderers()
    {
        var p = Pacer();
        p.Report(0, 0, false, 10);
        p.Report(0, 1, false, 10);
        Assert.Equal(100, p.Report(1, 20, false, 10));
        Assert.Equal(0, p.Report(1, 100, false, 10)); // second renderer, same frame
    }

    [Fact]
    public void OneRendererInTheForegroundKeepsTheAppInTheForeground()
    {
        var p = Pacer();
        p.Report(0, 0, false, 10);
        p.Report(0, 0, true, 10);
        Assert.Equal(0, p.Report(1, 20, false, 10));
    }

    [Fact]
    public void TheHighestBackgroundRateWins()
    {
        var p = Pacer();
        p.Report(0, 0, false, 10);
        p.Report(0, 0, false, 50);
        Assert.Equal(20, p.Report(1, 5, false, 10)); // 50 fps: 20 ms
    }

    [Fact]
    public void BackToForegroundStopsWaiting()
    {
        var p = Pacer();
        p.Report(0, 0, false, 10);
        Assert.Equal(100, p.Report(1, 10, true, 10)); // decided from frame 0, still background
        Assert.Equal(0, p.Report(2, 120, true, 10));
    }

    [Fact]
    public void Interval() => Assert.Equal(16_667, new BackgroundPacer(1_000_000).IntervalTicks(60));

    [Fact]
    public void WaitUntilZeroOrPastReturnsAtOnce()
    {
        BackgroundPacer.WaitUntil(0);
        BackgroundPacer.WaitUntil(1);
    }
}

public class RendererPinTests
{
    static ParameterInfo Parameter(string name)
        => typeof(RendererNode).GetMethod(nameof(RendererNode.Update))!.GetParameters().Single(p => p.Name == name);

    [Fact]
    public void ColorHasADefaultValueAttribute()
    {
        // Without the attribute VL takes its own default for RGBA (white): the window was white. Stride's Color4 has
        // no TypeConverter, so the attribute's Value is null and VL compiles default(Color4), transparent black, which
        // the opaque Metal layer shows as black. Should Color4 get a converter, the string gives opaque black, as
        // VL.Skia's Renderer has it.
        var data = Parameter("color").GetCustomAttributesData().Single(a => a.AttributeType == typeof(DefaultValueAttribute));
        Assert.Equal(typeof(Color4), data.ConstructorArguments[0].Value);
        Assert.Equal("R:0 G:0 B:0 A:1", data.ConstructorArguments[1].Value);
        var value = Parameter("color").GetCustomAttribute<DefaultValueAttribute>()!.Value;
        Assert.True(value is null || (Color4)value == new Color4(0, 0, 0, 1));
    }

    [Fact]
    public void BackgroundFpsIsAnOptionalPinDefaultingToMinusOne()
    {
        var p = Parameter("backgroundFps");
        Assert.Equal(-1f, p.GetCustomAttribute<DefaultValueAttribute>()!.Value);
        var pin = p.GetCustomAttribute<PinAttribute>()!;
        Assert.Equal("Background FPS", pin.Name);
        Assert.Equal(VL.Model.PinVisibility.Optional, pin.Visibility);
    }

    [Fact]
    public void InfoSummary()
    {
        var info = new RendererInfo("macOS 15.1", "AppKit", "Metal", "Apple M1", new Int2(1600, 1200), new Vector2(800, 600), 2,
            "BGRA 8 bit", "sRGB", true, 60, "SkiaSharp 2.88.8, native 88.1");
        var text = info.ToString();
        Assert.Contains("Graphics: Metal on Apple M1", text);
        Assert.Contains("Drawable: 1600 x 1200 px, window 800 x 600 pt, scale 2", text);
        Assert.Contains("VSync: on, display 60 Hz", text);
        Assert.Equal(info, info with { }); // value equality: the renderer compares before making a new one
    }
}
