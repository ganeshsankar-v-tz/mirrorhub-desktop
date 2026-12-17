namespace MirrorHub.Streaming.Frames;

/// <summary>
/// Where a video frame sits inside the surface showing it, and how to turn a
/// point on that surface back into a coordinate the device understands.
///
/// Deliberately free of any UI framework: it is plain arithmetic on doubles,
/// it is the single most error-prone piece of the new renderer, and both halves
/// of it — the letterbox and the inverse mapping — have to agree exactly or
/// taps land somewhere other than where the user pressed. Keeping it here means
/// it can be tested without standing up a window, and it survives the UI
/// framework being swapped.
/// </summary>
public readonly record struct FrameLayout(double X, double Y, double Width, double Height)
{
    public static readonly FrameLayout Empty = new(0, 0, 0, 0);

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public double Right => X + Width;
    public double Bottom => Y + Height;

    /// <summary>
    /// Largest centred rectangle of the frame's aspect ratio that fits in the
    /// surface. Letterboxing rather than stretching, because a phone in a grid
    /// cell almost never matches the cell's aspect and a stretched mirror is
    /// both ugly and makes the inverse mapping non-uniform.
    /// </summary>
    public static FrameLayout Fit(double surfaceWidth, double surfaceHeight, int frameWidth, int frameHeight)
    {
        if (surfaceWidth <= 0 || surfaceHeight <= 0 || frameWidth <= 0 || frameHeight <= 0)
            return Empty;

        var scale = Math.Min(surfaceWidth / frameWidth, surfaceHeight / frameHeight);

        var width = frameWidth * scale;
        var height = frameHeight * scale;

        return new FrameLayout(
            (surfaceWidth - width) / 2,
            (surfaceHeight - height) / 2,
            width,
            height);
    }

    /// <summary>
    /// Maps a point on the surface to a pixel in the frame.
    /// </summary>
    /// <param name="clampToEdge">
    /// What to do when the point is outside the video. False for a press — a
    /// click on the letterbox bar is not a tap on the phone. True for move and
    /// release during a drag: a finger that slides off the edge should pin to
    /// the edge, because the alternative is a touch sequence with no matching
    /// release, which leaves the device believing a finger is still down.
    /// </param>
    public bool TryMapToFrame(
        double surfaceX,
        double surfaceY,
        int frameWidth,
        int frameHeight,
        out int frameX,
        out int frameY,
        bool clampToEdge = false)
    {
        frameX = 0;
        frameY = 0;

        if (IsEmpty || frameWidth <= 0 || frameHeight <= 0) return false;

        var relativeX = (surfaceX - X) / Width;
        var relativeY = (surfaceY - Y) / Height;

        // Tolerance, because the bounds are hit exactly in practice and the
        // arithmetic that produces them is not exact. A press on the last row
        // of pixels computes a relative coordinate of 1.0000000000000002, and
        // a bare `> 1` test throws that press away — the bottom and right edges
        // of every tile quietly stop responding.
        const double tolerance = 1e-9;

        if (!clampToEdge && (relativeX < -tolerance || relativeX > 1 + tolerance
                          || relativeY < -tolerance || relativeY > 1 + tolerance))
            return false;

        relativeX = Math.Clamp(relativeX, 0, 1);
        relativeY = Math.Clamp(relativeY, 0, 1);

        // The device treats these as pixel indices, so the last addressable
        // column is width-1. Rounding a relative 1.0 straight to `width` puts
        // the coordinate one pixel off the screen, which some Android builds
        // discard outright — the far edge of a swipe silently stops working.
        frameX = Math.Clamp((int)Math.Round(relativeX * frameWidth), 0, frameWidth - 1);
        frameY = Math.Clamp((int)Math.Round(relativeY * frameHeight), 0, frameHeight - 1);

        return true;
    }

    public bool Contains(double surfaceX, double surfaceY)
        => !IsEmpty
        && surfaceX >= X && surfaceX <= Right
        && surfaceY >= Y && surfaceY <= Bottom;
}
