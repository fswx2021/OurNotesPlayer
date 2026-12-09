namespace OurNotesPlayer.Core.Devices;

public static class TouchCoordinateMapper
{
    /// <summary>
    /// Maps current logical display coordinates to the raw, physically-oriented touch
    /// device coordinates expected by minitouch.
    /// </summary>
    public static (int X, int Y) Map(
        int logicalX,
        int logicalY,
        int logicalWidth,
        int logicalHeight,
        int rawMaxX,
        int rawMaxY,
        int surfaceOrientation)
    {
        if (logicalWidth <= 1) throw new ArgumentOutOfRangeException(nameof(logicalWidth));
        if (logicalHeight <= 1) throw new ArgumentOutOfRangeException(nameof(logicalHeight));
        if (rawMaxX <= 0) throw new ArgumentOutOfRangeException(nameof(rawMaxX));
        if (rawMaxY <= 0) throw new ArgumentOutOfRangeException(nameof(rawMaxY));

        return surfaceOrientation switch
        {
            0 => (
                Scale(logicalX, logicalWidth, rawMaxX),
                Scale(logicalY, logicalHeight, rawMaxY)),
            1 => (
                rawMaxX - Scale(logicalY, logicalHeight, rawMaxX),
                Scale(logicalX, logicalWidth, rawMaxY)),
            2 => (
                rawMaxX - Scale(logicalX, logicalWidth, rawMaxX),
                rawMaxY - Scale(logicalY, logicalHeight, rawMaxY)),
            3 => (
                Scale(logicalY, logicalHeight, rawMaxX),
                rawMaxY - Scale(logicalX, logicalWidth, rawMaxY)),
            _ => throw new ArgumentOutOfRangeException(nameof(surfaceOrientation), "Surface orientation must be 0, 1, 2, or 3."),
        };
    }

    private static int Scale(int value, int sourceSize, int targetMax) =>
        (int)Math.Round(Math.Clamp(value, 0, sourceSize - 1) * targetMax / (sourceSize - 1d));
}
