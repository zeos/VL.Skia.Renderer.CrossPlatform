using Stride.Core.Mathematics;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// Save Bounds as VL.Skia's Renderer has it: in the editor, the window's bounds go into the node's Bounds pin in the
/// document once they stayed the same for a second after a move or resize (not in full screen). Checked once per
/// frame; allocates nothing until it saves.
/// </summary>
internal sealed class BoundsSaver(Action<RectangleF> save, double quietSeconds = 1)
{
    RectangleF _last, _pending, _saved;
    double _changedAt;
    bool _started, _dirty;

    /// <param name="bounds">The window's client bounds now.</param>
    /// <param name="fullScreen">Full screen bounds are not saved (the window goes back to its own bounds).</param>
    /// <param name="now">Seconds of a monotonic clock.</param>
    public void Update(RectangleF bounds, bool fullScreen, double now)
    {
        if (!_started)
        {
            (_started, _last, _saved) = (true, bounds, bounds); // where the window opened: nothing to save
            return;
        }
        if (bounds != _last)
        {
            _last = bounds;
            (_pending, _changedAt, _dirty) = (bounds, now, !fullScreen && bounds.Width > 0 && bounds.Height > 0);
            return;
        }
        if (_dirty && now - _changedAt >= quietSeconds)
        {
            _dirty = false;
            if (_pending != _saved) // back where it was (e.g. after full screen): already in the document
                save(_saved = _pending);
        }
    }
}
