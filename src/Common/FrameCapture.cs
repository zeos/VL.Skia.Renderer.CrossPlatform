using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// The screenshot of the next frame, the same on every system, in the editor and in exports, as VL.Skia's Renderer:
/// Ctrl+2 (macOS: Cmd+2) copies it to the clipboard as a PNG, Shift+Ctrl+2 (macOS: Shift+Cmd+2) saves it as a PNG
/// in the user's Pictures folder (the home folder without one), named "&lt;window title&gt; yyyy-MM-dd HH-mm-ss.png"
/// (" (2)" and so on when that file exists). The readback runs on the main thread (the GPU context is current
/// there), the PNG is encoded on the thread pool; a file is written there too, the clipboard is written on the main
/// thread at the next <see cref="Tick"/> (the system's clipboard wants the window's thread). Either is logged.
/// A request no frame takes within <see cref="RequestTimeout"/> (window closed, minimized, Enabled off) is dropped
/// with a log line. Nothing happens per frame unless a screenshot was asked for.
/// </summary>
internal sealed class FrameCapture
{
    /// <summary>How long a request waits for a frame.</summary>
    internal TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(2);

    long _requestedAt; // Stopwatch timestamp, 0: none
    bool _toFile;
    byte[]? _forClipboard; // a PNG encoded on the thread pool, for the next Tick

    /// <summary>Takes the next frame: into a file, else onto the clipboard (logged when no frame comes).</summary>
    public void Request(bool toFile)
    {
        _toFile = toFile;
        _requestedAt = Stopwatch.GetTimestamp();
    }

    /// <summary>The system's clipboard: puts a PNG on it, on the main thread; null on success, else why not. Null: no
    /// clipboard (the request is logged as such).</summary>
    internal Func<byte[], string?>? Clipboard { get; set; }

    /// <summary>Whether a screenshot waits for the next frame.</summary>
    public bool Requested => _requestedAt != 0;

    /// <summary>Another folder than Pictures (for tests).</summary>
    internal string? FolderOverride { get; set; }

    /// <summary>The last save on the thread pool (for tests and dispose).</summary>
    internal Task LastSave { get; private set; } = Task.CompletedTask;

    /// <summary>Call once per frame of the window, also when nothing was drawn: drops a request no frame took in time.</summary>
    public void Tick(ILogger logger)
    {
        if (_forClipboard != null)
            Copy(logger);
        if (_requestedAt == 0 || Stopwatch.GetElapsedTime(_requestedAt) < RequestTimeout)
            return;
        _requestedAt = 0;
        Log(logger, LogLevel.Warning, null, "Screenshot not taken: no frame was drawn (window closed, minimized or not enabled)");
    }

    /// <summary>Call after the layer drew into <paramref name="surface"/>, before it is presented.</summary>
    public void AfterRender(SKSurface surface, string title, ILogger logger)
    {
        if (_requestedAt == 0)
            return;
        _requestedAt = 0;
        Save(surface, title, _toFile, logger);
    }

    void Copy(ILogger logger)
    {
        var png = Interlocked.Exchange(ref _forClipboard, null);
        if (png == null)
            return;
        string? error;
        try
        {
            error = Clipboard == null ? "this system has no clipboard here" : Clipboard(png);
        }
        catch (Exception e)
        {
            error = e.Message;
        }
        Log(logger, error == null ? LogLevel.Information : LogLevel.Warning, null,
            error == null ? "Screenshot copied to the clipboard" : "Screenshot not copied to the clipboard: " + error);
    }

    // Apart from AfterRender: the save's lambda captures the parameters, and C# allocates that closure when the method
    // starts, so a frame without a request allocated 48 bytes
    void Save(SKSurface surface, string title, bool toFile, ILogger logger)
    {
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
            Log(logger, LogLevel.Warning, e, "Screenshot failed: " + e.Message);
            return;
        }
        if (raster == null)
        {
            Log(logger, LogLevel.Warning, null, "Screenshot failed: the frame could not be read back");
            return;
        }
        if (!toFile)
        {
            LastSave = Task.Run(() =>
            {
                try
                {
                    Volatile.Write(ref _forClipboard, Png(raster));
                }
                catch (Exception e)
                {
                    Log(logger, LogLevel.Warning, e, "Screenshot not copied to the clipboard: " + e.Message);
                }
            });
            return;
        }
        var folder = FolderOverride ?? Folder();
        var name = FileName(title, DateTime.Now);
        LastSave = Task.Run(() =>
        {
            string? path = null;
            try
            {
                var png = Png(raster);
                Directory.CreateDirectory(folder);
                using (var file = CreateNew(folder, name, out path))
                    file.Write(png);
                Log(logger, LogLevel.Information, null, "Screenshot saved: " + path);
            }
            catch (Exception e)
            {
                Log(logger, LogLevel.Warning, e, $"Screenshot not saved to {path ?? Path.Combine(folder, name)}: {e.Message}");
            }
        });
    }

    /// <summary>The PNG of <paramref name="raster"/> in sRGB; disposes the raster.</summary>
    static byte[] Png(SKImage raster)
    {
        using (raster)
        using (var srgb = ToSrgb(raster))
        using (var data = (srgb ?? raster).Encode(SKEncodedImageFormat.Png, 100))
            return data.ToArray();
    }

    /// <summary>
    /// The image converted to sRGB when it is in another color space (Windows with VL.Skia's linear color space: the
    /// drawable is linear sRGB, and 8-bit linear data in a PNG looks dark in viewers that ignore its ICC profile);
    /// null when it is sRGB already.
    /// </summary>
    internal static SKImage? ToSrgb(SKImage image)
    {
        if (image.ColorSpace == null || image.ColorSpace.IsSrgb)
            return null;
        var info = new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        using var bitmap = new SKBitmap(info);
        if (!image.ReadPixels(info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0))
            return null;
        bitmap.SetImmutable();
        return SKImage.FromBitmap(bitmap);
    }

    /// <summary>Waits (a bounded time) for a save in progress, so an app that ends right after Shift+Ctrl+2 still writes it.</summary>
    public void WaitForSave(TimeSpan timeout)
    {
        try
        {
            LastSave.Wait(timeout);
        }
        catch (Exception)
        {
            // logged in the save itself
        }
    }

    /// <summary>A new file: <paramref name="name"/>, or "name (2).png" and so on when it exists (two screenshots in
    /// one second).</summary>
    internal static FileStream CreateNew(string folder, string name, out string path)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (int i = 1; ; i++)
        {
            path = Path.Combine(folder, i == 1 ? name : $"{stem} ({i}){extension}");
            try
            {
                return new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            }
            catch (IOException) when (File.Exists(path) && i < 1000)
            {
                // taken: the next number
            }
        }
    }

    static void Log(ILogger logger, LogLevel level, Exception? e, string message)
    {
        try
        {
            logger.Log(level, e, "{Message}", message);
        }
        catch (Exception)
        {
            // a logger that throws (shutting down) must not end the thread pool thread or the frame
        }
    }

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
