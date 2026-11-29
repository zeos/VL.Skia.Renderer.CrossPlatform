using Stride.Core.Mathematics;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// A native window that shows a Skia layer: the Window output of Renderer (Cross-Platform). Bounds are in DIP (points
/// on macOS) from the top left of the primary screen, as VL.Skia's Renderer has them on Windows.
/// </summary>
public abstract class SkiaWindow : IDisposable
{
    /// <summary>The window's title.</summary>
    public abstract string Title { get; set; }

    /// <summary>The client area (without title bar) in DIP, from the top left of the primary screen.</summary>
    public abstract RectangleF ClientBounds { get; }

    /// <summary>Moves and resizes the window so its client area gets these bounds (DIP).</summary>
    public abstract void SetClientBounds(RectangleF bounds);

    /// <summary>Size of the client area in pixels.</summary>
    public abstract Int2 SizeInPixels { get; }

    /// <summary>Pixels per DIP (2 on Retina screens).</summary>
    public abstract float Scaling { get; }

    /// <summary>Whether the window is open (not closed by the user or <see cref="Close"/>).</summary>
    public abstract bool IsOpen { get; }

    /// <summary>Whether the window has keyboard focus.</summary>
    public abstract bool IsFocused { get; }

    /// <summary>Full screen on or off.</summary>
    public abstract bool FullScreen { get; set; }

    /// <summary>Above all other windows (that are not on top themselves). Ctrl+T toggles it.</summary>
    public abstract bool AlwaysOnTop { get; set; }

    /// <summary>The mouse, in pixels of the client area.</summary>
    public abstract Mouse Mouse { get; }

    /// <summary>The keyboard while the window has focus.</summary>
    public abstract Keyboard Keyboard { get; }

    /// <summary>All notifications of the window: mouse, keys, focus, client area.</summary>
    public abstract IObservable<INotification> Notifications { get; }

    /// <summary>Brings the window to the front and gives it focus; shows it again after it was closed.</summary>
    public abstract void Show();

    /// <summary>Closes (hides) the window.</summary>
    public abstract void Close();

    /// <summary>Called when the user closes the window (close button, Alt+F4); true keeps it open. Windows and
    /// Linux (the editor runs on Windows).</summary>
    public Func<bool>? CloseRequested { get; set; }

    public abstract void Dispose();
}
