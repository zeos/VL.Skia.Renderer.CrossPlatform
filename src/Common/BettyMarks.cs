using VL.Core;
using VL.Core.Import;

namespace VL.Skia.Renderer.CrossPlatform;

// betty's two marks. betty reads them by name only (no reference to betty), so these two small classes are all it takes.
// Hidden in VL's node browser (Internal): they are marks for betty, not nodes.

/// <summary>Read by betty by name: the node is a single window and never spreads.</summary>
[Smell(SymbolSmell.Internal)]
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = false)]
public sealed class SingleAttribute : Attribute
{
}

/// <summary>Read by betty by name: the node draws on the app's one GPU context, so it runs on the frame thread, never across cores or in an Async.</summary>
[Smell(SymbolSmell.Internal)]
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = false)]
public sealed class SerialAttribute : Attribute
{
}
