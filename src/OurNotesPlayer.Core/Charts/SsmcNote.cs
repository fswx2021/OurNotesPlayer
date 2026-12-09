namespace OurNotesPlayer.Core.Charts;

/// <summary>
/// One 48-byte SSMC v1 record. The last three integer fields form the note graph.
/// Unknown kind values are deliberately preserved instead of rejected.
/// </summary>
public sealed record SsmcNote(
    int Index,
    double TimeSeconds,
    double Position,
    double Width,
    double DirectionRadians,
    int Kind,
    int PreviousIndex,
    int NextIndex,
    int ChainIndex)
{
    public bool HasDirection => !double.IsNaN(DirectionRadians);

    public bool IsTap => Kind == (int)SsmcNoteKind.Tap;
    public bool IsSlideStart => Kind is (int)SsmcNoteKind.SlideStart or (int)SsmcNoteKind.DirectionalSlideStart;
    public bool IsSlidePoint => Kind == (int)SsmcNoteKind.SlidePoint;
    public bool IsSlideEnd => Kind is (int)SsmcNoteKind.SlideEnd or (int)SsmcNoteKind.DirectionalSlideEnd;
    public bool IsFlick => Kind == (int)SsmcNoteKind.Flick;
}

public enum SsmcNoteKind
{
    SlidePoint = 0,
    Tap = 1,
    SlideStart = 3,
    SlideEnd = 4,
    DirectionalSlideStart = 11,
    DirectionalSlideEnd = 12,
    Flick = 13,
}
