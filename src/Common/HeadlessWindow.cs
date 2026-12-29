using Microsoft.Extensions.Logging;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Skia;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// Renderer (Cross-Platform) with no window, for a host that checks patches where no display is, or where none should show,
/// as betty check: when the environment variable VL_SKIA_HEADLESS names a folder as the renderer is made, it opens no
/// window and draws each frame off screen, as Renderer (OffScreen Cross-Platform) does (on the GPU, or on the CPU without
/// one), at the size of its Bounds (600 x 400 when empty). The frames VL_SKIA_HEADLESS_FRAMES names, as "1,60,300" (the
/// default), are saved into the folder as PNGs named window-&lt;n&gt;_f&lt;frame&gt;.png, frame counted from 1 by the renderer's
/// own updates and n counting the renderers made for that folder, from 1. Nothing is read back in the other frames.
/// </summary>
internal sealed class HeadlessWindow : IDisposable
{
    static readonly Dictionary<string, int> s_made = new(StringComparer.Ordinal);

    /// <summary>The folder VL_SKIA_HEADLESS names, or null: the renderer opens its window.</summary>
    public static string? Folder => Environment.GetEnvironmentVariable("VL_SKIA_HEADLESS") is { Length: > 0 } f ? f : null;

    readonly OffscreenRendererNode _offscreen;
    readonly ILogger _logger;
    readonly string _name;
    readonly HashSet<int> _saved;
    readonly Int2 _size;
    int _frame;

    public HeadlessWindow(NodeContext nodeContext, string folder, RectangleF bounds, ILogger logger)
    {
        _logger = logger;
        _offscreen = new OffscreenRendererNode(nodeContext);
        int n;
        lock (s_made) s_made[folder] = n = s_made.GetValueOrDefault(folder) + 1;
        Directory.CreateDirectory(folder);
        _name = Path.Combine(folder, $"window-{n}");
        _saved = Frames(Environment.GetEnvironmentVariable("VL_SKIA_HEADLESS_FRAMES"));
        _size = bounds.Width >= 1 && bounds.Height >= 1 ? new Int2((int)MathF.Round(bounds.Width), (int)MathF.Round(bounds.Height)) : new Int2(600, 400);
    }

    /// <summary>The frames to save, from "1,60,300"; the default when empty or unreadable.</summary>
    internal static HashSet<int> Frames(string? list)
    {
        var frames = new HashSet<int>();
        foreach (var part in (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (int.TryParse(part, out var f) && f > 0)
                frames.Add(f);
        return frames.Count > 0 ? frames : [1, 60, 300];
    }

    /// <summary>The description of what it draws on, as Renderer (OffScreen Cross-Platform) gives it.</summary>
    public string Backend => _offscreen.Backend;

    /// <summary>The size of its frames in pixels.</summary>
    public Int2 Size => _size;

    public void Update(ILayer? input, Color4 color, bool clear, CommonSpace space, bool enabled, out float renderTime)
    {
        _frame++;
        bool save = _saved.Contains(_frame);
        _offscreen.Update(input, _size.X, _size.Y, color, clear, space, null, null, enabled,
            save ? OffScreenReadback.Sync : OffScreenReadback.Off, default, default, out var raster, out renderTime);
        if (!save || raster == null)
            return;
        var file = $"{_name}_f{_frame:000}.png";
        try
        {
            // A window shows no transparency: the frame is laid on black, as the screen shows it.
            using var opaque = new SKBitmap(new SKImageInfo(raster.Width, raster.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(opaque))
            {
                canvas.Clear(SKColors.Black);
                canvas.DrawImage(raster, 0, 0);
            }
            using var png = opaque.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(file, png.ToArray());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Renderer (Cross-Platform) could not save {File}: {Reason}", file, e.Message);
        }
    }

    public void Dispose() => _offscreen.Dispose();
}
