using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace VL.Skia.Renderer.CrossPlatform.Tests;

/// <summary>The README packed for nuget.org (GenerateNuGetReadme in the csproj): nuget.org shows raw HTML as text, so
/// it must be plain Markdown, with absolute links and the hero pictures as Markdown images.</summary>
public class NuGetReadmeTests
{
    static string Repo([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    static readonly Lazy<string> s_readme = new(() =>
    {
        var output = Path.Combine(Path.GetTempPath(), "VL.Skia.Renderer.CrossPlatform.Tests-" + Guid.NewGuid().ToString("N") + ".md");
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { "msbuild", Path.Combine(Repo(), "src", "VL.Skia.Renderer.CrossPlatform.csproj"), "-t:GenerateNuGetReadme",
                "-p:NuGetReadme=" + output, "-nologo", "-v:q" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var log = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0 && File.Exists(output), log);
        try
        {
            return File.ReadAllText(output);
        }
        finally
        {
            File.Delete(output);
        }
    });

    /// <summary>The text outside code: fenced blocks and `code spans` may show tags such as &lt;PatchName&gt;.props.</summary>
    static string Prose(string markdown)
    {
        var noFences = Regex.Replace(markdown, @"^```.*?^```", "", RegexOptions.Singleline | RegexOptions.Multiline);
        return Regex.Replace(noFences, @"`[^`\n]*`", "");
    }

    [Fact]
    public void HasNoHtml()
    {
        var tags = Regex.Matches(Prose(s_readme.Value), @"</?[a-zA-Z][^>\n]*>|<!--").Select(m => m.Value).Distinct().ToList();
        Assert.True(tags.Count == 0, "HTML in the packed README: " + string.Join(", ", tags));
    }

    [Fact]
    public void TheHeroPicturesAreMarkdownImagesWithAbsoluteUrls()
    {
        foreach (var name in new[] { "hero-patch.png", "hero-windows.png", "hero-macos.png", "hero-linux.png" })
            Assert.Matches(@"!\[[^\]]+\]\(https://raw\.githubusercontent\.com/[^)]*docs/images/" + Regex.Escape(name) + @"\)", s_readme.Value);
    }

    [Fact]
    public void HasNoMermaidAndNoRelativeLinks()
    {
        Assert.DoesNotContain("```mermaid", s_readme.Value);
        Assert.DoesNotMatch(@"\]\((?!https?://|#|mailto:)[^)]+\)", s_readme.Value);
    }
}
