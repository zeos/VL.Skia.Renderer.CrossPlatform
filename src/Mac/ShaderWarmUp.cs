using System.Diagnostics;
using SkiaSharp;

namespace VL.Skia.Renderer.CrossPlatform.Mac;

/// <summary>
/// Draws typical primitives once into a small off-screen surface of the window's pixel format, so Skia builds its Metal
/// pipelines (shader compile) before the first visible frame instead of during it: a primitive drawn for the first time
/// later in a patch otherwise stalls that frame (82 ms seen in the HowTo_Skia3D export). Once per GRContext, a few ms
/// with warm Metal caches. VL_SKIA_WARMUP=0 turns it off.
/// </summary>
internal static class ShaderWarmUp
{
    public static readonly bool Enabled = Environment.GetEnvironmentVariable("VL_SKIA_WARMUP") != "0";

    const int Size = 256;

    /// <summary>Draws the set and waits for the GPU. Returns the time taken in ms, or NaN when it could not run.</summary>
    public static double Run(GRContext context)
    {
        var watch = Stopwatch.StartNew();
        using var surface = SKSurface.Create(context, true, new SKImageInfo(Size, Size, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface == null)
            return double.NaN;
        Draw(surface.Canvas);
        surface.Flush();
        context.Submit(synchronous: true);
        return watch.Elapsed.TotalMilliseconds;
    }

    /// <summary>The set: each primitive with and without anti-aliasing, filled and stroked, under an affine and a
    /// perspective matrix (3D layers), plus text, images, gradients, vertices, clips and a layer with opacity.</summary>
    internal static void Draw(SKCanvas canvas)
    {
        canvas.Clear(SKColors.Black);
        using var paint = new SKPaint { Color = new SKColor(200, 120, 60, 200) };
        using var font = new SKFont(SKTypeface.Default, 14);
        using var bigFont = new SKFont(SKTypeface.Default, 300); // above the glyph atlas size: drawn as paths
        using var star = Star();
        using var bitmap = new SKBitmap(new SKImageInfo(16, 16, SKColorType.Rgba8888, SKAlphaType.Premul));
        bitmap.Erase(SKColors.CadetBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var linear = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(64, 64), [SKColors.Red, SKColors.Blue], SKShaderTileMode.Clamp);
        using var radial = SKShader.CreateRadialGradient(new SKPoint(32, 32), 32, [SKColors.White, SKColors.Transparent, SKColors.Green], SKShaderTileMode.Clamp);
        using var imageShader = image.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);

        var perspective = SKMatrix.CreateIdentity();
        perspective.Persp0 = 0.0015f;
        perspective.Persp1 = 0.001f;
        SKMatrix[] matrices = [SKMatrix.CreateIdentity(), SKMatrix.CreateScale(1.3f, 0.8f).PostConcat(SKMatrix.CreateRotationDegrees(17)), perspective];

        foreach (var m in matrices)
        {
            canvas.Save();
            canvas.SetMatrix(m);
            foreach (var aa in new[] { true, false })
            {
                paint.IsAntialias = aa;
                foreach (var stroke in new[] { false, true })
                {
                    paint.IsStroke = stroke;
                    paint.StrokeWidth = stroke ? 3 : 0;
                    paint.Shader = null;
                    canvas.DrawRect(4, 4, 40, 30, paint);
                    canvas.DrawRoundRect(50, 4, 40, 30, 6, 6, paint);
                    canvas.DrawCircle(120, 20, 15, paint);
                    canvas.DrawOval(new SKRect(140, 4, 200, 34), paint);
                    canvas.DrawPath(star, paint);
                    paint.Shader = linear;
                    canvas.DrawRect(4, 40, 60, 60, paint);
                    paint.Shader = radial;
                    canvas.DrawCircle(100, 70, 30, paint);
                }
                paint.IsStroke = true;
                paint.Shader = null;
                paint.StrokeWidth = 0; // hairline
                canvas.DrawLine(0, 110, 250, 130, paint);
                paint.StrokeWidth = 4;
                foreach (var cap in new[] { SKStrokeCap.Butt, SKStrokeCap.Round })
                {
                    paint.StrokeCap = cap;
                    canvas.DrawLine(0, 140, 250, 150, paint);
                }
                paint.StrokeCap = SKStrokeCap.Butt;
                paint.IsStroke = false;
                canvas.DrawPoints(SKPointMode.Points, [new SKPoint(10, 160), new SKPoint(20, 165)], paint);
#if SKIA4
                canvas.DrawText("Warm up 123", 4, 190, SKTextAlign.Left, font, paint);
#else
                canvas.DrawText("Warm up 123", 4, 190, font, paint);
#endif
            }
            paint.IsAntialias = true;
#if SKIA4
            canvas.DrawText("W", 0, 250, SKTextAlign.Left, bigFont, paint);
#else
            canvas.DrawText("W", 0, 250, bigFont, paint);
#endif
#if SKIA4
            // SkiaSharp 4 samples by SKSamplingOptions: nearest, linear, linear with mipmaps (2.88's None, Low, Medium)
            foreach (var (sampling, x) in new[] { (new SKSamplingOptions(SKFilterMode.Nearest), 150), (new SKSamplingOptions(SKFilterMode.Linear), 200),
                (new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), 100) })
                canvas.DrawImage(image, new SKRect(x, 150, x + 50, 200), sampling, paint);
#else
            foreach (var (quality, x) in new[] { (SKFilterQuality.None, 150), (SKFilterQuality.Low, 200), (SKFilterQuality.Medium, 100) })
            {
                paint.FilterQuality = quality;
                canvas.DrawImage(image, new SKRect(x, 150, x + 50, 200), paint);
            }
            paint.FilterQuality = SKFilterQuality.None;
#endif
            paint.Shader = imageShader;
            canvas.DrawRect(150, 200, 50, 50, paint);
            paint.Shader = null;
            canvas.DrawVertices(SKVertexMode.Triangles, [new SKPoint(0, 200), new SKPoint(60, 200), new SKPoint(30, 250)], null,
                [SKColors.Red, SKColors.Green, SKColors.Blue], paint);
            canvas.Restore();
        }

        // Clips (anti-aliased rect and path: analytic and stencil) and a layer with opacity (a group's Alpha)
        canvas.Save();
        canvas.ClipRoundRect(new SKRoundRect(new SKRect(10, 10, 200, 200), 20), antialias: true);
        canvas.ClipPath(star, antialias: true);
        using (var layerPaint = new SKPaint { Color = SKColors.White.WithAlpha(128) })
        {
            canvas.SaveLayer(layerPaint);
            paint.BlendMode = SKBlendMode.Plus;
            canvas.DrawRect(0, 0, Size, Size, paint);
            paint.BlendMode = SKBlendMode.SrcOver;
            canvas.Restore();
        }
        canvas.Restore();
    }

    static SKPath Star()
    {
#if SKIA4
        using var path = new SKPathBuilder(); // SkiaSharp 4 builds paths with SKPathBuilder
#else
        var path = new SKPath();
#endif
        for (int i = 0; i < 5; i++)
        {
            var a = i * 4 * MathF.PI / 5;
            var p = new SKPoint(230 + 22 * MathF.Sin(a), 60 - 22 * MathF.Cos(a));
            if (i == 0)
                path.MoveTo(p);
            else
                path.LineTo(p);
        }
        path.Close();
#if SKIA4
        return path.Detach();
#else
        return path;
#endif
    }
}
