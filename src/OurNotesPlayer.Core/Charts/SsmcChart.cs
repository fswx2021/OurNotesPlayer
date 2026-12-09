namespace OurNotesPlayer.Core.Charts;

public sealed record SsmcChart(ushort Version, IReadOnlyList<SsmcNote> Notes)
{
    public double DurationSeconds => Notes.Count == 0 ? 0 : Notes.Max(note => note.TimeSeconds);
}
