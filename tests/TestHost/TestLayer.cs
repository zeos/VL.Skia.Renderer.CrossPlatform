using System.Diagnostics;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Skia;

namespace TestHost;

/// <summary>
/// The test scene, drawn in the renderer's space (Normalized by default: height -1..1, origin in the center): a grid,
/// a square to drag with the left mouse (right drag rotates, wheel scales), a circle at the mouse, and text with the
/// GPU, frame rate, size and the last notifications. Records every notification for the self test.
/// </summary>
sealed class TestLayer(string gpuName) : ILayer
{
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly List<string> _log = new();
    public readonly List<INotification> Received = new();
    public string Typed = "";
    public double Fps;
    public bool Empty; // draw nothing: for the allocation check of the renderer itself

    Vector2 _squarePos = new(0.5f, 0);
    float _squareScale = 1, _rotation;
    Vector2 _mouse, _dragStart, _posAtDragStart;
    float _rotationAtDragStart;
    MouseButtons _dragging;
    SKPoint _mousePixels;

    public RectangleF? Bounds => null;

    readonly SKPaint _grid = new() { Color = new SKColor(255, 255, 255, 30), StrokeWidth = 0, IsStroke = true, IsAntialias = true };
    readonly SKPaint _square = new() { Color = new SKColor(0xFF, 0x80, 0x30), IsAntialias = true };
    readonly SKPaint _cursor = new() { Color = new SKColor(0x40, 0xC0, 0xFF), IsAntialias = true };
    readonly SKPaint _text = new() { Color = SKColors.White, IsAntialias = true };
    readonly SKFont _font = new(SKTypeface.Default, 16);

    public void Render(CallerInfo caller)
    {
        if (Empty)
            return;
        var canvas = caller.Canvas;
        var t = (float)_clock.Elapsed.TotalSeconds;

        // Grid in layer space: 0.25 units
        for (float x = -4; x <= 4; x += 0.25f)
            canvas.DrawLine(x, -1, x, 1, _grid);
        for (float y = -1; y <= 1; y += 0.25f)
            canvas.DrawLine(-4, y, 4, y, _grid);

        canvas.Save();
        canvas.Translate(_squarePos.X, _squarePos.Y);
        canvas.RotateDegrees(_rotation + 10 * MathF.Sin(t));
        canvas.Scale(_squareScale);
        canvas.DrawRoundRect(-0.25f, -0.25f, 0.5f, 0.5f, 0.04f, 0.04f, _square);
        canvas.Restore();

        canvas.DrawCircle(_mouse.X, _mouse.Y, 0.04f, _cursor);

        // Text in pixels (DIP-sized), top left
        canvas.Save();
        canvas.ResetMatrix();
        var s = caller.Scaling;
        _font.Size = 15 * s;
        var y0 = 28 * s;
        void Line(string text) { canvas.DrawText(text, 16 * s, y0, _font, _text); y0 += 21 * s; }
        Line("Renderer (Cross-Platform): Skia through Metal, VL ConsoleAppHost");
        Line($"GPU {gpuName}, {Fps:F0} fps, viewport {caller.ViewportBounds.Width}x{caller.ViewportBounds.Height} px, scaling {s}");
        Line($"mouse {_mousePixels.X:F0}, {_mousePixels.Y:F0} px  /  {_mouse.X:F2}, {_mouse.Y:F2} in space");
        Line($"typed: {Typed}");
        lock (_log)
            foreach (var l in _log)
                Line(l);
        canvas.Restore();
    }

    public bool Notify(INotification notification, CallerInfo caller)
    {
        Received.Add(notification);
        if (notification is NotificationWithPosition p)
        {
            caller.Transformation.TryInvert(out var inv);
            var world = inv.MapPoint(p.Position.X, p.Position.Y);
            var w = new Vector2(world.X, world.Y);
            _mousePixels = new SKPoint(p.Position.X, p.Position.Y);
            switch (notification)
            {
                case MouseDownNotification d:
                    _dragging = d.Buttons;
                    (_dragStart, _posAtDragStart, _rotationAtDragStart) = (w, _squarePos, _rotation);
                    break;
                case MouseUpNotification:
                    _dragging = MouseButtons.None;
                    break;
                case MouseMoveNotification:
                    _mouse = w;
                    if (_dragging == MouseButtons.Left)
                        _squarePos = _posAtDragStart + (w - _dragStart);
                    else if (_dragging == MouseButtons.Right)
                        _rotation = _rotationAtDragStart + (w.X - _dragStart.X) * 180;
                    break;
                case MouseWheelNotification wh:
                    _squareScale = Math.Clamp(_squareScale * MathF.Pow(1.1f, wh.WheelDelta / 120f), 0.1f, 10f);
                    break;
            }
        }
        if (notification is KeyPressNotification kp)
            Typed = (Typed + kp.KeyChar)[Math.Max(0, Typed.Length + 1 - 40)..];
        if (notification is not MouseMoveNotification)
            AddLog(Describe(notification));
        return false;
    }

    void AddLog(string line)
    {
        lock (_log)
        {
            _log.Add(line);
            if (_log.Count > 10)
                _log.RemoveAt(0);
        }
        Out.Log("notification: " + line);
    }

    public static string Describe(INotification n) => n switch
    {
        MouseDownNotification d => $"MouseDown {d.Buttons} at {d.Position} mods {d.ModifierKeys}",
        MouseUpNotification u => $"MouseUp {u.Buttons} at {u.Position}",
        MouseClickNotification c => $"MouseClick {c.Buttons} x{c.ClickCount}",
        MouseWheelNotification w => $"MouseWheel {w.WheelDelta} at {w.Position} mods {w.ModifierKeys}",
        MouseHorizontalWheelNotification h => $"MouseHorizontalWheel {h.WheelDelta}",
        MouseMoveNotification m => $"MouseMove {m.Position}",
        KeyDownNotification k => $"KeyDown {k.KeyCode} mods {k.ModifierKeys}",
        KeyUpNotification k => $"KeyUp {k.KeyCode} mods {k.ModifierKeys}",
        KeyPressNotification k => $"KeyPress '{k.KeyChar}'",
        GestureNotification g => $"{g.Kind} args {g.Arguments} flags {g.Flags} seq {g.SequenceId} at {g.Position}",
        NotificationWithClientArea a => $"ClientArea {a.ClientArea}",
        GotFocusNotification => "GotFocus",
        LostFocusNotification => "LostFocus",
        _ => n.GetType().Name,
    };
}
