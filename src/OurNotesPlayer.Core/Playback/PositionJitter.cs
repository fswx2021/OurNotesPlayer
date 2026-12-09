using System.Security.Cryptography;

namespace OurNotesPlayer.Core.Playback;

internal readonly record struct GestureOffset(int X, int Y);

/// <summary>
/// Produces one bounded offset per gesture. A gesture shares the same offset for
/// Down/Move/Up so slides and flicks remain continuous.
/// </summary>
internal sealed class PositionJitter
{
    private readonly PlaybackPlanOptions _options;
    private readonly Random? _random;
    private readonly int _horizontalLimit;
    private readonly int _verticalLimit;

    public PositionJitter(PlaybackPlanOptions options)
    {
        _options = options;
        if (!options.PositionJitterEnabled) return;

        _horizontalLimit = (int)Math.Round(Math.Clamp(
            options.PositionJitterPixels,
            0,
            PlaybackPlanOptions.MaxPositionJitterPixels));
        _verticalLimit = Math.Min(
            PlaybackPlanOptions.MaxVerticalPositionJitterPixels,
            (int)Math.Ceiling(_horizontalLimit / 2d));

        if (_horizontalLimit > 0)
        {
            _random = options.PositionJitterSeed is int seed
                ? new Random(seed)
                : new Random(RandomNumberGenerator.GetInt32(int.MinValue, int.MaxValue));
        }
    }

    public GestureOffset NextOffset()
    {
        if (_random is null) return default;
        return new GestureOffset(
            SampleBoundedNormal(_horizontalLimit),
            SampleBoundedNormal(_verticalLimit));
    }

    public (int X, int Y) ApplyToAnchor((int X, int Y) point, GestureOffset offset)
    {
        var laneLeft = Math.Clamp((int)Math.Ceiling(_options.LaneLeftX), 0, _options.ScreenWidth - 1);
        var laneRight = Math.Clamp((int)Math.Floor(_options.LaneRightX), laneLeft, _options.ScreenWidth - 1);
        return (
            Math.Clamp(point.X + offset.X, laneLeft, laneRight),
            Math.Clamp(point.Y + offset.Y, 0, _options.ScreenHeight - 1));
    }

    public (int X, int Y) ApplyToScreenPoint((int X, int Y) point, GestureOffset offset) =>
        (
            Math.Clamp(point.X + offset.X, 0, _options.ScreenWidth - 1),
            Math.Clamp(point.Y + offset.Y, 0, _options.ScreenHeight - 1));

    private int SampleBoundedNormal(int limit)
    {
        if (limit <= 0 || _random is null) return 0;

        // Box-Muller normal distribution, truncated at the configured hard limit.
        // Sigma keeps most touches near the chart coordinate instead of near an edge.
        var u1 = 1d - _random.NextDouble();
        var u2 = 1d - _random.NextDouble();
        var standardNormal = Math.Sqrt(-2d * Math.Log(u1)) * Math.Cos(2d * Math.PI * u2);
        var value = (int)Math.Round(standardNormal * limit / 2.5d);
        return Math.Clamp(value, -limit, limit);
    }
}
