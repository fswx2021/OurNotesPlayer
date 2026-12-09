using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using OurNotesPlayer.Core.Charts;
using OurNotesPlayer.Core.Catalog;

namespace OurNotesPlayer.Core.Importing;

public sealed record ChartImportProgress(int Completed, int Total, string Message);

public sealed record ChartSiteImportResult(
    int Listed,
    int Added,
    int Updated,
    int Unchanged,
    bool MetadataChanged,
    IReadOnlyList<string> Errors)
{
    public bool Changed => Added + Updated > 0 || MetadataChanged;
}

/// <summary>
/// A small, rate-conscious client for the public bdon.moe chart export.
/// Downloaded charts are converted to local SSMC files; playback has no
/// runtime dependency on the service.
/// </summary>
public static class ChartSiteImporter
{
    public const string SourceName = "Moenotes / bdon.moe";
    public const string SourcePage = "https://bdon.moe/zh-tw/tools/chart-data";
    public const string DefaultBaseUrl = "https://assets.bdon.moe/chart-site/";

    private static readonly string[] SupportedDifficulties = ["easy", "normal", "hard", "expert"];
    private static readonly JsonSerializerOptions StoredJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static async Task<ChartSiteImportResult> ScanAndImportAsync(
        string resourceRoot,
        (int MusicId, string Difficulty)? selection = null,
        IProgress<ChartImportProgress>? progress = null,
        CancellationToken cancellationToken = default,
        HttpClient? client = null,
        string baseUrl = DefaultBaseUrl)
    {
        resourceRoot = Path.GetFullPath(resourceRoot);
        var ownsClient = client is null;
        client ??= new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.TryParseAdd("OurNotesPlayer/1.0 (+personal-use; cached; serial-requests)");

        try
        {
            var baseUri = NormalizeBaseUri(baseUrl);
            progress?.Report(new ChartImportProgress(0, 1, "正在读取谱面站索引"));
            var indexBytes = await DownloadAsync(client, Resolve(baseUri, "charts.json"), cancellationToken).ConfigureAwait(false);
            var entries = ParseIndex(indexBytes);
            var metadataChanged = await SaveMetadataAsync(resourceRoot, entries, cancellationToken).ConfigureAwait(false);
            if (selection is not { } selected)
            {
                return new ChartSiteImportResult(entries.Length, 0, 0, 0, metadataChanged, []);
            }

            var work = entries.Where(entry => entry.MusicId == selected.MusicId &&
                entry.Difficulty.Equals(selected.Difficulty, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (work.Length == 0)
            {
                return new ChartSiteImportResult(entries.Length, 0, 0, 0, metadataChanged, ["谱面站没有这个曲目或难度。"]);
            }

            var statePath = Path.Combine(resourceRoot, "imports", "chart-site-state.json");
            var state = await LoadStateAsync(statePath, cancellationToken).ConfigureAwait(false);
            var added = 0;
            var updated = 0;
            var unchanged = 0;
            var errors = new List<string>();

            for (var index = 0; index < work.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = work[index];
                var target = ChartIndex.GetTargetPath(resourceRoot, entry.SongId, entry.Difficulty);
                var rawTarget = GetRawChartPath(resourceRoot, entry.MusicId, entry.Difficulty);
                var existed = File.Exists(target);
                try
                {
                    progress?.Report(new ChartImportProgress(index, Math.Max(work.Length, 1), $"谱面站：{entry.Title} / {entry.Difficulty.ToUpperInvariant()}"));
                    var manifestBytes = await DownloadAsync(client, Resolve(baseUri, entry.ManifestPath), cancellationToken).ConfigureAwait(false);
                    using var manifest = JsonDocument.Parse(manifestBytes);
                    var revision = manifest.RootElement.TryGetProperty("inputs", out var revisionNode)
                        ? revisionNode.GetString() ?? Sha256Hex(manifestBytes)
                        : Sha256Hex(manifestBytes);
                    if (existed && File.Exists(rawTarget) && state.Sources.TryGetValue(entry.Key, out var priorRevision) &&
                        string.Equals(priorRevision, revision, StringComparison.OrdinalIgnoreCase))
                    {
                        unchanged++;
                        progress?.Report(new ChartImportProgress(index + 1, Math.Max(work.Length, 1), $"谱面站：{entry.Title} 无需更新"));
                        continue;
                    }

                    var liveScore = await DownloadLiveScoreAsync(client, baseUri, manifest.RootElement, cancellationToken).ConfigureAwait(false);
                    var converted = LiveScoreConverter.Convert(liveScore);
                    _ = SsmcReader.Read(converted.SsmcBytes);
                    await WriteAtomicAsync(target, converted.SsmcBytes, cancellationToken).ConfigureAwait(false);
                    await WriteAtomicAsync(rawTarget, liveScore, cancellationToken).ConfigureAwait(false);
                    state.Sources[entry.Key] = revision;
                    if (existed) updated++; else added++;
                    progress?.Report(new ChartImportProgress(index + 1, Math.Max(work.Length, 1),
                        $"谱面站：已本地化 {entry.Title} / {entry.Difficulty.ToUpperInvariant()}"));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception exception)
                {
                    errors.Add($"{entry.Title} / {entry.Difficulty.ToUpperInvariant()}：{exception.Message}");
                }
            }

            state.LastScanUtc = DateTimeOffset.UtcNow;
            await SaveStateAsync(statePath, state, cancellationToken).ConfigureAwait(false);
            progress?.Report(new ChartImportProgress(1, 1, "谱面站检查完成"));
            return new ChartSiteImportResult(entries.Length, added, updated, unchanged, metadataChanged, errors);
        }
        finally
        {
            if (ownsClient) client.Dispose();
        }
    }

    private static ChartSiteEntry[] ParseIndex(ReadOnlySpan<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes.ToArray());
        var root = document.RootElement;
        if (!root.TryGetProperty("format", out var formatNode) || formatNode.GetInt32() != 2)
            throw new InvalidDataException("The chart site returned an unsupported index format.");
        if (!root.TryGetProperty("charts", out var chartsNode) || chartsNode.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The chart site index has no charts array.");

        var entries = new List<ChartSiteEntry>();
        foreach (var item in chartsNode.EnumerateArray())
        {
            var musicId = item.GetProperty("musicId").GetInt32();
            var songId = ToLocalSongId(musicId);
            var difficulty = item.GetProperty("difficulty").GetString()?.ToLowerInvariant() ?? string.Empty;
            if (!SupportedDifficulties.Contains(difficulty, StringComparer.OrdinalIgnoreCase)) continue;
            var title = item.TryGetProperty("title", out var titleNode) ? titleNode.GetString() ?? $"Song {songId}" : $"Song {songId}";
            var artist = item.TryGetProperty("bands", out var bandsNode) && bandsNode.ValueKind == JsonValueKind.Array
                ? string.Join(" / ", bandsNode.EnumerateArray().Select(value => value.GetString()).Where(value => !string.IsNullOrWhiteSpace(value)))
                : string.Empty;
            var level = item.TryGetProperty("displayLevel", out var displayLevelNode) && displayLevelNode.TryGetDouble(out var displayLevel)
                ? displayLevel
                : item.TryGetProperty("level", out var levelNode) && levelNode.TryGetDouble(out var basicLevel) ? basicLevel : 0d;
            var manifest = item.GetProperty("manifest").GetString() ?? throw new InvalidDataException("A chart index entry has no manifest path.");
            entries.Add(new ChartSiteEntry(musicId, songId, difficulty, title, artist, level, manifest));
        }
        return entries.GroupBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase).Select(group => group.First())
            .OrderBy(entry => entry.SongId).ThenBy(entry => Array.IndexOf(SupportedDifficulties, entry.Difficulty)).ToArray();
    }

    private static int ToLocalSongId(int musicId)
    {
        var id = musicId >= 100_000 ? musicId % 100_000 : musicId;
        if (id <= 0 || id > 9_999) throw new InvalidDataException($"Cannot map musicId {musicId} to a local song folder.");
        return id;
    }

    public static string GetRawChartPath(string resourceRoot, int musicId, string difficulty) =>
        Path.Combine(Path.GetFullPath(resourceRoot), "live-score", $"{musicId}_{difficulty.ToLowerInvariant()}.json");

    private static async Task<bool> SaveMetadataAsync(string resourceRoot, IReadOnlyList<ChartSiteEntry> entries, CancellationToken cancellationToken)
    {
        var songs = entries.GroupBy(entry => entry.SongId).Select(group =>
        {
            var first = group.First();
            return new StoredSong(
                first.SongId,
                first.MusicId,
                first.Title,
                first.Artist,
                group.ToDictionary(entry => entry.Difficulty, entry => entry.Level, StringComparer.OrdinalIgnoreCase));
        }).OrderBy(song => song.Id).ToArray();
        var catalog = new StoredCatalog(1, SourceName, SourcePage, DateTimeOffset.UtcNow, songs);
        var path = Path.Combine(resourceRoot, "imports", "chart-site-songs.json");

        // Ignore the scan timestamp when deciding whether the user-visible
        // catalog changed, so startup scans do not rewrite a file every time.
        if (File.Exists(path))
        {
            try
            {
                using var existing = JsonDocument.Parse(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));
                if (existing.RootElement.TryGetProperty("songs", out var existingSongsNode))
                {
                    var newSongs = JsonSerializer.Serialize(songs, StoredJsonOptions);
                    if (JsonEquivalent(existingSongsNode.GetRawText(), newSongs)) return false;
                }
            }
            catch (JsonException)
            {
                // Replace malformed metadata with a validated catalog.
            }
        }

        await WriteAtomicAsync(path, JsonSerializer.SerializeToUtf8Bytes(catalog, StoredJsonOptions), cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static bool JsonEquivalent(string left, string right)
    {
        return JsonNode.DeepEquals(JsonNode.Parse(left), JsonNode.Parse(right));
    }

    private static async Task<byte[]> DownloadLiveScoreAsync(
        HttpClient client,
        Uri baseUri,
        JsonElement manifest,
        CancellationToken cancellationToken)
    {
        if (!manifest.TryGetProperty("format", out var formatNode) || formatNode.GetInt32() != 2)
            throw new InvalidDataException("The chart manifest has an unsupported format.");
        if (!manifest.TryGetProperty("files", out var filesNode))
            throw new InvalidDataException("The chart manifest has no files map.");
        JsonProperty? scoreProperty = null;
        foreach (var property in filesNode.EnumerateObject())
        {
            if (property.Name.StartsWith("score/", StringComparison.Ordinal) &&
                property.Name.EndsWith(".notes.json", StringComparison.Ordinal))
            {
                scoreProperty = property;
                break;
            }
        }
        if (scoreProperty is null) throw new InvalidDataException("The chart manifest has no notes JSON file.");
        var entry = scoreProperty.Value.Value;

        if (entry.TryGetProperty("asset", out var assetNode))
            return await DownloadAssetAsync(client, baseUri, assetNode.GetString()!, expectedSize: null, cancellationToken).ConfigureAwait(false);

        if (!entry.TryGetProperty("parts", out var partsNode) || partsNode.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The notes JSON entry has neither an asset nor parts.");

        await using var stream = new MemoryStream();
        await using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var part in partsNode.EnumerateArray())
            {
                var values = part.EnumerateArray().ToArray();
                if (values.Length != 3) throw new InvalidDataException("A split JSON part is malformed.");
                var name = values[0].GetString() ?? throw new InvalidDataException("A split JSON part has no key.");
                var asset = values[1].GetString() ?? throw new InvalidDataException("A split JSON part has no asset path.");
                var expectedSize = values[2].GetInt32();
                var raw = await DownloadAssetAsync(client, baseUri, asset, expectedSize, cancellationToken).ConfigureAwait(false);
                writer.WritePropertyName(name);
                writer.WriteRawValue(raw, skipInputValidation: false);
            }
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static async Task<byte[]> DownloadAssetAsync(
        HttpClient client,
        Uri baseUri,
        string relativePath,
        int? expectedSize,
        CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(relativePath);
        var dot = fileName.IndexOf('.');
        var expectedHash = dot > 0 ? fileName[..dot] : fileName;
        if (expectedHash.Length != 64 || expectedHash.Any(character => !Uri.IsHexDigit(character)))
            throw new InvalidDataException($"Asset path is not content-addressed: {relativePath}");
        var bytes = await DownloadAsync(client, Resolve(baseUri, relativePath), cancellationToken).ConfigureAwait(false);
        if (expectedSize is not null && bytes.Length != expectedSize.Value)
            throw new InvalidDataException($"Asset {fileName} has size {bytes.Length}, expected {expectedSize.Value}.");
        var actualHash = Sha256Hex(bytes);
        if (!actualHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA-256 verification failed for {fileName}.");
        return bytes;
    }

    private static async Task<byte[]> DownloadAsync(HttpClient client, Uri uri, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var declared = response.Content.Headers.ContentLength;
        if (declared > 16 * 1024 * 1024) throw new InvalidDataException($"Remote JSON is unexpectedly large ({declared} bytes).");
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (bytes.Length > 16 * 1024 * 1024) throw new InvalidDataException("Remote JSON exceeded the 16 MiB safety limit.");
        return bytes;
    }

    private static Uri NormalizeBaseUri(string value)
    {
        if (!Uri.TryCreate(value.EndsWith('/') ? value : value + '/', UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("The chart site base URL must be an absolute HTTPS URL.", nameof(value));
        return uri;
    }

    private static Uri Resolve(Uri baseUri, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || relativePath.Contains("..", StringComparison.Ordinal) ||
            !Uri.TryCreate(baseUri, relativePath, out var resolved) ||
            !string.Equals(resolved.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(resolved.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unsafe chart-site path: {relativePath}");
        return resolved;
    }

    private static string Sha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static async Task<ImportState> LoadStateAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(path)) return new ImportState();
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<ImportState>(stream, StoredJsonOptions, cancellationToken).ConfigureAwait(false)
                   ?? new ImportState();
        }
        catch (JsonException)
        {
            return new ImportState();
        }
    }

    private static async Task SaveStateAsync(string path, ImportState state, CancellationToken cancellationToken) =>
        await WriteAtomicAsync(path, JsonSerializer.SerializeToUtf8Bytes(state, StoredJsonOptions), cancellationToken).ConfigureAwait(false);

    private sealed record ChartSiteEntry(
        int MusicId,
        int SongId,
        string Difficulty,
        string Title,
        string Artist,
        double Level,
        string ManifestPath)
    {
        public string Key => $"{MusicId}:{Difficulty}";
    }

    private sealed record StoredSong(int Id, int MusicId, string Title, string Artist, IReadOnlyDictionary<string, double> Difficulties);
    private sealed record StoredCatalog(int Version, string Source, string SourcePage, DateTimeOffset ScannedAtUtc, IReadOnlyList<StoredSong> Songs);

    private sealed class ImportState
    {
        public int Version { get; set; } = 1;
        public DateTimeOffset LastScanUtc { get; set; }
        public Dictionary<string, string> Sources { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
