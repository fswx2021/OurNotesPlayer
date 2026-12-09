namespace OurNotesPlayer.Core.Catalog;

public sealed class ChartIndex
{
    private readonly Dictionary<(int SongId, string Difficulty), string> _paths;

    private ChartIndex(Dictionary<(int SongId, string Difficulty), string> paths)
    {
        _paths = paths;
    }

    public static ChartIndex Build(string resourceRoot)
    {
        var chartRoot = Path.Combine(resourceRoot, "assets", "star", "forassetbundle", "startapp", "musicscore");
        var paths = new Dictionary<(int, string), string>();
        if (!Directory.Exists(chartRoot)) return new ChartIndex(paths);
        foreach (var path in Directory.EnumerateFiles(chartRoot, "*.ssmc", SearchOption.AllDirectories))
        {
            var parts = Path.GetFileNameWithoutExtension(path).Split('_', 2);
            if (parts.Length != 2 || !int.TryParse(parts[0], out var songId))
            {
                continue;
            }

            paths[(songId, parts[1].ToLowerInvariant())] = path;
        }

        return new ChartIndex(paths);
    }

    public static string GetTargetPath(string resourceRoot, int songId, string difficulty)
    {
        var group = checked((songId + 9) / 10 * 10);
        var id = songId.ToString("D3");
        return Path.Combine(
            Path.GetFullPath(resourceRoot),
            "assets", "star", "forassetbundle", "startapp", "musicscore",
            $"musicscore{group}", id, $"{id}_{difficulty}.ssmc");
    }

    public string GetPath(int songId, string difficulty)
    {
        if (_paths.TryGetValue((songId, difficulty.ToLowerInvariant()), out var path))
        {
            return path;
        }

        throw new FileNotFoundException($"No {difficulty} chart is available for song {songId}.");
    }

    public IReadOnlyList<int> SongIds => _paths.Keys
        .Select(key => key.SongId)
        .Distinct()
        .OrderBy(id => id)
        .ToArray();

    public IReadOnlyList<string> GetDifficulties(int songId) => _paths.Keys
        .Where(key => key.SongId == songId)
        .Select(key => key.Difficulty)
        .OrderBy(DifficultyOrder)
        .ToArray();

    private static int DifficultyOrder(string difficulty) => difficulty switch
    {
        "easy" => 0,
        "normal" => 1,
        "hard" => 2,
        "expert" => 3,
        "special" => 4,
        _ => 99,
    };
}
