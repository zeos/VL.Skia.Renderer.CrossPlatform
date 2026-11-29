using Microsoft.Extensions.Logging;

namespace VL.Skia.Renderer.CrossPlatform;

/// <summary>
/// A frame that cannot start (device removed, driver reset, no window surface, the context cannot be made current) is
/// tried again every frame but logged once: again only when the reason changes, and once when frames start again.
/// Nothing is thrown out of the node. Allocates nothing while nothing changes.
/// </summary>
internal sealed class FrameErrorLog(ILogger logger, string what)
{
    string? _last;

    /// <summary>Whether the last reported frame failed.</summary>
    public bool Failing => _last != null;

    /// <param name="error">Why this frame could not start; null: it started.</param>
    public void Report(Exception? error)
    {
        if (error == null)
        {
            if (_last != null)
                logger.LogInformation("{What} draws again", what);
            _last = null;
            return;
        }
        if (error.Message == _last)
            return;
        _last = error.Message;
        logger.LogWarning(error, "{What} cannot draw (tried again each frame): {Message}", what, error.Message);
    }
}
