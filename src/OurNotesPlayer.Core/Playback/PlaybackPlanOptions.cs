namespace OurNotesPlayer.Core.Playback;

public sealed record PlaybackPlanOptions
{
    public const int MaxPositionJitterPixels = 12;
    public const int MaxVerticalPositionJitterPixels = 6;

    public int ScreenWidth { get; init; } = 1920;
    public int ScreenHeight { get; init; } = 1080;
    public double LaneLeftX { get; init; } = 155.1;
    public double LaneRightX { get; init; } = 1764.6;
    public double JudgmentY { get; init; } = 895.5;
    public double TimingOffsetMilliseconds { get; init; }
    public double TapDurationMilliseconds { get; init; } = 35;
    public double FlickDurationMilliseconds { get; init; } = 30;
    public double FlickDistancePixels { get; init; } = 108;
    public int FlickSteps { get; init; } = 3;
    public double HeadFlickReturnMilliseconds { get; init; } = 80;
    public double SlideSampleMilliseconds { get; init; } = 8;
    public double SlideReleaseLeadMilliseconds { get; init; }
    public double HandoverReleaseMilliseconds { get; init; } = 20;
    public double FingerGapMilliseconds { get; init; } = 20;
    public int MaxPointers { get; init; } = 10;
    public bool PositionJitterEnabled { get; init; }
    public double PositionJitterPixels { get; init; } = 6;
    public int? PositionJitterSeed { get; init; }

    public void Validate()
    {
        if (ScreenWidth <= 0 || ScreenHeight <= 0) throw new ArgumentOutOfRangeException(nameof(ScreenWidth));
        if (LaneRightX <= LaneLeftX) throw new ArgumentException("LaneRightX must be greater than LaneLeftX.");
        if (TapDurationMilliseconds <= 0 || FlickDurationMilliseconds <= 0) throw new ArgumentOutOfRangeException(nameof(TapDurationMilliseconds));
        if (FlickSteps < 1) throw new ArgumentOutOfRangeException(nameof(FlickSteps));
        if (SlideSampleMilliseconds <= 0) throw new ArgumentOutOfRangeException(nameof(SlideSampleMilliseconds));
        if (HeadFlickReturnMilliseconds < 0 || HandoverReleaseMilliseconds < 0 || FingerGapMilliseconds < 0)
            throw new ArgumentOutOfRangeException(nameof(HandoverReleaseMilliseconds));
        if (MaxPointers is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(MaxPointers));
        if (PositionJitterPixels < 0) throw new ArgumentOutOfRangeException(nameof(PositionJitterPixels));
    }
}
