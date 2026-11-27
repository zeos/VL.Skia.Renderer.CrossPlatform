using SkiaSharp;
using static MetalWindow.ObjC;

namespace MetalWindow;

/// <summary>The test scene: gradient, text, a circle at the mouse, a rotating square, the last input event.</summary>
sealed class Scene(string gpuName)
{
    public SKPoint Mouse;
    public double Fps;
    string _lastEvent = "move the mouse, click, scroll, type (Esc closes)";
    int _clicks;
    float _scroll;

    public void OnEvent(IntPtr e, IntPtr window)
    {
        var type = U(e, Sel("type"));
        string? text = type switch
        {
            1 => $"left mouse down ({++_clicks})",
            3 => "right mouse down",
            22 => $"scroll {D(e, Sel("scrollingDeltaY")):F1}",
            10 => $"key down: '{ObjC.ToString(P(e, Sel("characters")))}' (key code {U(e, Sel("keyCode"))})",
            _ => null,
        };
        if (type == 22)
            _scroll += (float)D(e, Sel("scrollingDeltaY"));
        if (type == 10 && U(e, Sel("keyCode")) == 53) // Escape
            V(window, Sel("performClose:"), IntPtr.Zero);
        if (text != null)
        {
            _lastEvent = text;
            Log.Line("event: " + text);
        }
    }

    public void Draw(SKCanvas canvas, int width, int height, double scale, double time)
    {
        var s = (float)scale;
        using (var paint = new SKPaint())
        {
            var hue = (float)(time * 20 % 360);
            paint.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(width, height),
                [SKColor.FromHsv(hue, 60, 35), SKColor.FromHsv((hue + 120) % 360, 60, 20)], SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, width, height, paint);
        }

        using (var paint = new SKPaint { IsAntialias = true, Color = new SKColor(255, 255, 255, 40) })
        {
            canvas.Save();
            canvas.Translate(width * 0.75f, height * 0.5f);
            canvas.RotateDegrees((float)(time * 45));
            var r = 120 * s + _scroll * s;
            canvas.DrawRoundRect(-r, -r, 2 * r, 2 * r, 24 * s, 24 * s, paint);
            canvas.Restore();
        }

        using (var paint = new SKPaint { IsAntialias = true, Color = new SKColor(0x40, 0xC0, 0xFF), Style = SKPaintStyle.Fill })
            canvas.DrawCircle(Mouse, (30 + 10 * MathF.Sin((float)time * 4)) * s, paint);

        using var font = new SKFont(SKTypeface.Default, 22 * s);
        using var small = new SKFont(SKTypeface.Default, 16 * s);
        using var white = new SKPaint { IsAntialias = true, Color = SKColors.White };
        var y = 50 * s;
        canvas.DrawText("Skia through Metal, stock SkiaSharp 2.88.8", 30 * s, y, font, white);
        foreach (var line in new[]
        {
            $"GPU: {gpuName}",
            $"{Fps:F0} fps, {width}x{height} pixels, scale {scale}",
            $"main thread: {Native.pthread_main_np() == 1}",
            $"mouse: {Mouse.X:F0}, {Mouse.Y:F0}",
            $"last event: {_lastEvent}",
        })
        {
            y += 30 * s;
            canvas.DrawText(line, 30 * s, y, small, white);
        }
    }
}
