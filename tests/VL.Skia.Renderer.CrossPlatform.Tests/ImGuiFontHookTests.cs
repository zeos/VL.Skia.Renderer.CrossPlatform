using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Extensions.Logging;
using Stride.Core.Mathematics;
using VL.Lib.IO.Notifications;
using VL.Skia;
using VL.Skia.Renderer.CrossPlatform;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

[CollectionDefinition(nameof(ImGuiFontHookTests), DisableParallelization = true)]
public sealed class ImGuiFontHookCollection;

/// <summary>The soft call into VL.ImGui.CrossPlatform's font swap, against a stand-in assembly made here with the same
/// name, type and signature.</summary>
[Collection(nameof(ImGuiFontHookTests))]
public sealed class ImGuiFontHookTests : IDisposable
{
    /// <summary>What the stand-in's Check calls.</summary>
    public static class Sink
    {
        public static ILayer? Last;
        public static int Calls;
        public static bool Throw;

        public static void Record(ILayer layer)
        {
            if (Throw)
                throw new InvalidOperationException("swap failed");
            Last = layer;
            Calls++;
        }
    }

    sealed class TestLayer : ILayer
    {
        public RectangleF? Bounds => null;
        public void Render(CallerInfo caller) { }
        public bool Notify(INotification notification, CallerInfo caller) => false;
    }

    sealed class CountingLogger : ILogger
    {
        public int Warnings, Infos;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings++;
            if (logLevel == LogLevel.Information) Infos++;
        }
    }

    static readonly Lazy<Assembly> s_fake = new(() => MakeAssembly(typeof(ILayer)));

    /// <summary>An assembly named VL.ImGui.CrossPlatform with public static void ImGuiFontSwap.Check(parameter), which
    /// calls <see cref="Sink.Record"/> (with ILayer).</summary>
    static Assembly MakeAssembly(Type parameter)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(ImGuiFontHook.AssemblyName), AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule(ImGuiFontHook.AssemblyName);
        var type = module.DefineType(ImGuiFontHook.TypeName, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        var method = type.DefineMethod(ImGuiFontHook.MethodName, MethodAttributes.Public | MethodAttributes.Static, typeof(void), [parameter]);
        var il = method.GetILGenerator();
        if (parameter == typeof(ILayer))
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, typeof(Sink).GetMethod(nameof(Sink.Record))!);
        }
        il.Emit(OpCodes.Ret);
        type.CreateType();
        return assembly;
    }

    public ImGuiFontHookTests()
    {
        ImGuiFontHook.ResetForTests();
        ImGuiFontHook.LookupInterval = 0;
        Sink.Last = null;
        Sink.Calls = 0;
        Sink.Throw = false;
    }

    public void Dispose()
    {
        Sink.Throw = false;
        ImGuiFontHook.ResetForTests();
        ImGuiFontHook.LookupInterval = System.Diagnostics.Stopwatch.Frequency;
    }

    [Fact]
    public void Calls_the_swap_with_the_layer_once_the_assembly_is_loaded()
    {
        _ = s_fake.Value;
        var layer = new TestLayer();
        var logger = new CountingLogger();
        ImGuiFontHook.AfterRender(layer, logger);
        Assert.True(ImGuiFontHook.IsBound);
        Assert.Same(layer, Sink.Last);
        Assert.Equal(1, Sink.Calls);
        Assert.Equal(1, logger.Infos); // "in use", once
        ImGuiFontHook.AfterRender(layer, logger);
        Assert.Equal(2, Sink.Calls);
        Assert.Equal(1, logger.Infos);
    }

    [Fact]
    public void No_layer_no_call()
    {
        _ = s_fake.Value;
        ImGuiFontHook.AfterRender(null, null);
        Assert.Equal(0, Sink.Calls);
    }

    [Fact]
    public void A_swap_that_throws_is_logged_once_and_stays_off()
    {
        _ = s_fake.Value;
        var layer = new TestLayer();
        var logger = new CountingLogger();
        Sink.Throw = true;
        ImGuiFontHook.AfterRender(layer, logger);
        Assert.Equal(1, logger.Warnings);
        Assert.False(ImGuiFontHook.IsBound);
        Sink.Throw = false;
        ImGuiFontHook.AfterRender(layer, logger);
        ImGuiFontHook.AfterRender(layer, logger);
        Assert.Equal(0, Sink.Calls);
        Assert.Equal(1, logger.Warnings);
    }

    [Fact]
    public void No_allocation_per_frame()
    {
        _ = s_fake.Value;
        var layer = new TestLayer();
        ImGuiFontHook.AfterRender(layer, null);
        Assert.True(ImGuiFontHook.IsBound);
        for (var i = 0; i < 100; i++)
            ImGuiFontHook.AfterRender(layer, null);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10_000; i++)
            ImGuiFontHook.AfterRender(layer, null);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Lookups_are_throttled_while_nothing_is_found()
    {
        // Nothing found yet (as before VL.ImGui.CrossPlatform loads): no lookup again until an assembly loads and the
        // interval has passed, so frames do not allocate
        ImGuiFontHook.LookupInterval = long.MaxValue / 2;
        var layer = new TestLayer();
        ImGuiFontHook.AfterRender(layer, null); // looks once (finds the stand-in if another test made it already)
        if (ImGuiFontHook.IsBound)
            return;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            ImGuiFontHook.AfterRender(layer, null);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.False(ImGuiFontHook.IsBound);
    }

    [Fact]
    public void Binds_only_the_exact_signature()
    {
        Assert.NotNull(ImGuiFontHook.Bind(s_fake.Value));
        Assert.Null(ImGuiFontHook.Bind(typeof(object).Assembly));
        Assert.Null(ImGuiFontHook.Bind(MakeAssembly(typeof(object)))); // Check(object), not Check(ILayer)
    }
}
