using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// The Ctrl+2 screenshot (macOS: Cmd+2) where the editor's screenshot service is not there (macOS, Linux, exports): the
/// next frame, read back after the layer drew, as a PNG in the user's Pictures folder (the home folder without one),
/// named "&lt;window title&gt; yyyy-MM-dd HH-mm-ss.png". The readback runs on the main thread (the GPU context is
/// current there), the PNG is encoded and written on the thread pool; the path is logged. Nothing happens per frame
/// unless a screenshot was asked for.
/// </summary>
internal sealed class FrameCapture
{
    bool _requested;

    /// <summary>Saves the next frame.</summary>
    public void Request() => _requested = true;

    /// <summary>Whether a screenshot waits for the next frame.</summary>
    public bool Requested => _requested;

    /// <summary>Another folder than Pictures (for tests).</summary>
    internal string? FolderOverride { get; set; }

    /// <summary>The last save on the thread pool (for tests).</summary>
    internal Task LastSave { get; private set; } = Task.CompletedTask;

    /// <summary>Call after the layer drew into <paramref name="surface"/>, before it is presented.</summary>
    public void AfterRender(SKSurface surface, string title, ILogger logger)
    {
        if (!_requested)
            return;
        _requested = false;
        SKImage? raster;
        try
        {
            var image = surface.Snapshot();
            raster = image.ToRasterImage(ensurePixelData: true);
            if (!ReferenceEquals(raster, image))
                image.Dispose(); // a raster surface's snapshot is its own raster image: that one is kept
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Screenshot failed: {Reason}", e.Message);
            return;
        }
        if (raster == null)
        {
            logger.LogWarning("Screenshot failed: the frame could not be read back");
            return;
        }
        var path = Path.Combine(FolderOverride ?? Folder(), FileName(title, DateTime.Now));
        LastSave = Task.Run(() =>
        {
            try
            {
                using (raster)
                using (var data = raster.Encode(SKEncodedImageFormat.Png, 100))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var file = File.Create(path);
                    data.SaveTo(file);
                }
                logger.LogInformation("Screenshot saved: {Path}", path);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Screenshot not saved to {Path}: {Reason}", path, e.Message);
            }
        });
    }

    /// <summary>The file for a screenshot of a window with this title at this time.</summary>
    internal static string PathFor(string title, DateTime time) =>
        Path.Combine(Folder(), FileName(title, time));

    /// <summary>"&lt;title&gt; yyyy-MM-dd HH-mm-ss.png", without characters a file name cannot have on any system.</summary>
    internal static string FileName(string title, DateTime time)
    {
        var chars = (string.IsNullOrWhiteSpace(title) ? "Skia" : title.Trim()).ToCharArray();
        var invalid = Path.GetInvalidFileNameChars();
        for (int i = 0; i < chars.Length; i++)
            if (Array.IndexOf(invalid, chars[i]) >= 0 || chars[i] is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || char.IsControl(chars[i]))
                chars[i] = '_';
        var name = new string(chars);
        if (name.Length > 100)
            name = name[..100];
        return $"{name} {time:yyyy-MM-dd HH-mm-ss}.png";
    }

    /// <summary>The user's Pictures folder, else the home folder.</summary>
    internal static string Folder()
    {
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (!string.IsNullOrEmpty(pictures))
            return pictures;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(home) ? Environment.CurrentDirectory : home;
    }
}
