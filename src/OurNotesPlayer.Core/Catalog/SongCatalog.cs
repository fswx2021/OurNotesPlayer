using System.Text.Json;

namespace OurNotesPlayer.Core.Catalog;

public static class SongCatalog
{
    public static IReadOnlyList<Song> Load(string resourceRoot)
    {
        var path = Path.Combine(resourceRoot, "all.5.json");
        if (!File.Exists(path)) return [];

        using var document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });

        var songs = new List<Song>();
        foreach (var property in document.RootElement.EnumerateObject())
        {
            var item = property.Value;
            var id = int.Parse(property.Name, System.Globalization.CultureInfo.InvariantCulture);
            var musicId = item.TryGetProperty("musicId", out var musicIdNode) ? musicIdNode.GetInt32() : id;
            var artist = item.TryGetProperty("artist", out var artistNode) ? artistNode.GetString() ?? string.Empty : string.Empty;
            var chartFolder = item.TryGetProperty("chartFolder", out var folderNode)
                ? folderNode.GetString() ?? id.ToString("D4")
                : id.ToString("D4");

            var titles = item.TryGetProperty("musicTitle", out var titleNode)
                ? titleNode.EnumerateArray().Select(value => value.GetString() ?? string.Empty).Where(value => value.Length > 0).Distinct().ToArray()
                : [$"Song {id}"];

            var difficulties = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (item.TryGetProperty("difficulty", out var difficultyNode))
            {
                string[] names = ["easy", "normal", "hard", "expert", "special"];
                foreach (var difficulty in difficultyNode.EnumerateObject())
                {
                    if (!int.TryParse(difficulty.Name, out var numeric) || numeric < 0 || numeric >= names.Length)
                    {
                        continue;
                    }

                    var level = difficulty.Value.TryGetProperty("playLevel", out var levelNode) ? levelNode.GetDouble() : 0;
                    difficulties[names[numeric]] = level;
                }
            }

            songs.Add(new Song(id, musicId, artist, chartFolder, titles, difficulties));
        }

        return songs.OrderBy(song => song.Id).ToArray();
    }
}
