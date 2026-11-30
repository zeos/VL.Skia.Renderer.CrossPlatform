using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

/// <summary>The macOS export step in build/VL.Skia.Renderer.CrossPlatform.targets: its templates and that the package
/// carries them next to the targets (the step itself is checked with a vvvvc osx-arm64 export, docs/development.md).</summary>
public class MacExportFilesTests
{
    static string Repo([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    [Theory]
    [InlineData("VL.Skia.Renderer.CrossPlatform.setup.sh")]
    [InlineData("VL.Skia.Renderer.CrossPlatform.Start.command")]
    public void TemplatesAreBashScriptsForTheApp(string name)
    {
        var text = File.ReadAllText(Path.Combine(Repo(), "build", name));
        Assert.StartsWith("#!/bin/bash", text);
        Assert.Contains("@APP@", text);
        Assert.Contains("xattr -dr com.apple.quarantine", text);
    }

    [Fact]
    public void TheTargetsWriteBothAndTheZip()
    {
        var targets = XDocument.Load(Path.Combine(Repo(), "build", "VL.Skia.Renderer.CrossPlatform.targets"));
        var target = targets.Root!.Elements("Target").Single(t => (string?)t.Attribute("Name") == "VLSkiaRendererCrossPlatformMacStart");
        Assert.Equal("Publish", (string?)target.Attribute("AfterTargets"));
        Assert.Contains("VLSkiaRendererCrossPlatformMacStart)' != 'false'", (string?)target.Attribute("Condition"));
        var task = target.Element("VLSkiaRendererCrossPlatformMacPackage")!;
        Assert.EndsWith("VL.Skia.Renderer.CrossPlatform.Start.command", (string?)task.Attribute("StartTemplate"));
        Assert.EndsWith("VL.Skia.Renderer.CrossPlatform.setup.sh", (string?)task.Attribute("SetupTemplate"));
    }

    [Fact]
    public void ThePackageCarriesTheTemplatesNextToTheTargets()
    {
        var project = XDocument.Load(Path.Combine(Repo(), "src", "VL.Skia.Renderer.CrossPlatform.csproj"));
        var packed = project.Descendants("None").Where(n => (string?)n.Attribute("Pack") == "true").ToList();
        foreach (var name in new[] { "VL.Skia.Renderer.CrossPlatform.targets", "VL.Skia.Renderer.CrossPlatform.Start.command", "VL.Skia.Renderer.CrossPlatform.setup.sh" })
        {
            var item = packed.Single(n => ((string?)n.Attribute("Include") ?? "").Contains(name));
            Assert.Equal(@"build\;buildTransitive\", (string?)item.Attribute("PackagePath"));
        }
    }
}
