namespace OurNotesPlayer.Core.Catalog;

public sealed record Song(
    int Id,
    int MusicId,
    string Artist,
    string ChartFolder,
    IReadOnlyList<string> Titles,
    IReadOnlyDictionary<string, double> Difficulties)
{
    public string DisplayTitle => Titles.FirstOrDefault(title => !string.IsNullOrWhiteSpace(title)) ?? $"Song {Id}";
    public override string ToString() => string.IsNullOrWhiteSpace(Artist) ? DisplayTitle : $"{DisplayTitle} — {Artist}";
}
