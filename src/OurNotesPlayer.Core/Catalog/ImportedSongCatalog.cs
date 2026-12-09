using System.Text.Json;

namespace OurNotesPlayer.Core.Catalog;

/// <summary>
/// Metadata saved by optional chart importers. Playback never needs the
/// original network service once a chart and this small catalog are local.
/// </summary>
public static class ImportedSongCatalog
{
    public const string RelativePath = "imports/chart-site-songs.json";

    public static IReadOnlyList<Song> Load(string resourceRoot)
    {
        var path = Path.Combine(Path.GetFullPath(resourceRoot), RelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) return [];

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            if (!document.RootElement.TryGetProperty("songs", out var songsNode) ||
                songsNode.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var songs = new List<Song>();
            foreach (var item in songsNode.EnumerateArray())
            {
                var id = item.GetProperty("id").GetInt32();
                var musicId = item.GetProperty("musicId").GetInt32();
                var title = item.TryGetProperty("title", out var titleNode)
                    ? titleNode.GetString() ?? $"Song {id}"
                    : $"Song {id}";
                var artist = item.TryGetProperty("artist", out var artistNode)
                    ? artistNode.GetString() ?? string.Empty
                    : string.Empty;
                var difficulties = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                if (item.TryGetProperty("difficulties", out var difficultiesNode))
                {
                    foreach (var property in difficultiesNode.EnumerateObject())
                    {
                        if (property.Value.TryGetDouble(out var level)) difficulties[property.Name] = level;
                    }
                }

                songs.Add(new Song(id, musicId, artist, id.ToString("D4"), [title], difficulties));
            }
            return songs.OrderBy(song => song.Id).ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static IReadOnlyList<Song> Merge(string resourceRoot, IEnumerable<Song> builtIn)
    {
        var merged = builtIn.ToDictionary(song => song.Id);
        foreach (var imported in Load(resourceRoot))
        {
            if (!merged.TryGetValue(imported.Id, out var existing))
            {
                merged[imported.Id] = imported;
                continue;
            }

            var titles = imported.Titles.Concat(existing.Titles)
                .Where(title => !string.IsNullOrWhiteSpace(title))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var difficulties = new Dictionary<string, double>(existing.Difficulties, StringComparer.OrdinalIgnoreCase);
            foreach (var difficulty in imported.Difficulties) difficulties[difficulty.Key] = difficulty.Value;
            merged[imported.Id] = existing with
            {
                MusicId = imported.MusicId,
                Artist = string.IsNullOrWhiteSpace(imported.Artist) ? existing.Artist : imported.Artist,
                Titles = titles,
                Difficulties = difficulties,
            };
        }
        return merged.Values.OrderBy(song => song.Id).ToArray();
    }
}
