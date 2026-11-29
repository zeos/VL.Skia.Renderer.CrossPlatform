using System.Reactive.Subjects;
using Stride.Core.Mathematics;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// The window of Renderer (Cross-Platform) moved, was resized or changed its scale (another screen, display
/// settings). The counterpart of VL.Skia's FormBoundsNotification on every system, with our Window in place of the
/// WinForms Form.
/// </summary>
/// <param name="ClientBounds">The client area in DIP, from the top left of the primary screen (Wayland: position 0, 0,
/// the system places windows).</param>
/// <param name="SizeInPixels">The client area in pixels.</param>
/// <param name="Scaling">Pixels per DIP (2 on Retina screens).</param>
/// <param name="Window">The window.</param>
public sealed record WindowBoundsNotification(RectangleF ClientBounds, Int2 SizeInPixels, float Scaling, SkiaWindow Window);

/// <summary>
/// Renderer (Cross-Platform)'s Bounds Notifications: once per frame the window's bounds, pixel size and scale are
/// compared with the last ones; only a change makes (and sends) a notification, so an unchanged frame allocates
/// nothing. A new subscriber gets the latest one at once (as VL.Skia's, a BehaviorSubject). Main thread only.
/// </summary>
internal sealed class BoundsNotifier : IDisposable
{
    readonly ReplaySubject<WindowBoundsNotification> _subject = new(1);
    SkiaWindow? _window;
    RectangleF _bounds;
    Int2 _pixels;
    float _scaling;

    public IObservable<WindowBoundsNotification> Notifications => _subject;

    /// <summary>The last notification sent (null before the first).</summary>
    public WindowBoundsNotification? Last { get; private set; }

    public void Update(SkiaWindow window)
    {
        var bounds = window.ClientBounds;
        var pixels = window.SizeInPixels;
        var scaling = window.Scaling;
        if (ReferenceEquals(window, _window) && bounds == _bounds && pixels == _pixels && scaling == _scaling)
            return;
        (_window, _bounds, _pixels, _scaling) = (window, bounds, pixels, scaling);
        Last = new WindowBoundsNotification(bounds, pixels, scaling, window);
        _subject.OnNext(Last);
    }

    public void Dispose()
    {
        _subject.OnCompleted();
        _subject.Dispose();
    }
}
