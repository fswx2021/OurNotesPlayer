using System.Text.Json;
using OurNotesPlayer.Core.Charts;

namespace OurNotesPlayer.Core.Playback;

public sealed record NoteAdjustment(double? Position, double TimeOffsetSeconds, double? FlickDurationSeconds, double? FlickTargetPosition);

public sealed class ChartOverrides
{
    private readonly JsonDocument? _press;
    private readonly JsonDocument? _flick;

    private ChartOverrides(JsonDocument? press, JsonDocument? flick)
    {
        _press = press;
        _flick = flick;
    }

    public static ChartOverrides Load(string resourceRoot)
    {
        return new ChartOverrides(
            LoadDocument(Path.Combine(resourceRoot, "_press_override.json")),
            LoadDocument(Path.Combine(resourceRoot, "_flick_shift.json")));
    }

    public IReadOnlyDictionary<int, NoteAdjustment> Resolve(int songId, string difficulty, SsmcChart chart, IList<string> warnings)
    {
        var result = new Dictionary<int, NoteAdjustment>();
        ApplyPress(songId, difficulty, chart, result, warnings);
        ApplyFlick(songId, difficulty, chart, result, warnings);
        return result;
    }

    private void ApplyPress(int songId, string difficulty, SsmcChart chart, Dictionary<int, NoteAdjustment> result, IList<string> warnings)
    {
        if (_press is null || !_press.RootElement.TryGetProperty(songId.ToString(), out var songNode)) return;

        JsonElement rows;
        if (songNode.ValueKind == JsonValueKind.Array)
        {
            rows = songNode;
        }
        else if (songNode.ValueKind == JsonValueKind.Object && songNode.TryGetProperty(difficulty, out var difficultyNode))
        {
            rows = difficultyNode;
        }
        else
        {
            return;
        }

        foreach (var row in rows.EnumerateArray())
        {
            var values = row.EnumerateArray().ToArray();
            if (values.Length < 2 || !values[0].TryGetInt32(out var milliseconds)) continue;

            string? category = null;
            var timeOffset = 0d;
            if (values.Length >= 3)
            {
                if (values[2].ValueKind == JsonValueKind.Number) timeOffset = values[2].GetDouble() / 1000d;
                if (values[2].ValueKind == JsonValueKind.String) category = values[2].GetString();
            }

            var candidates = chart.Notes
                .Where(note => Math.Abs(note.TimeSeconds - milliseconds / 1000d) <= 0.003)
                .Where(note => CategoryMatches(note, category))
                .ToArray();
            if (candidates.Length == 0)
            {
                warnings.Add($"No note matched press override at {milliseconds} ms.");
                continue;
            }

            var note = candidates[0];
            double? position = values[1].ValueKind switch
            {
                JsonValueKind.Number => values[1].GetDouble(),
                JsonValueKind.Object when values[1].TryGetProperty("outer", out var outer) => note.Position < 0.5 ? outer.GetDouble() : 1d - outer.GetDouble(),
                _ => null,
            };

            result.TryGetValue(note.Index, out var current);
            result[note.Index] = new NoteAdjustment(position, timeOffset, current?.FlickDurationSeconds, current?.FlickTargetPosition);
        }
    }

    private void ApplyFlick(int songId, string difficulty, SsmcChart chart, Dictionary<int, NoteAdjustment> result, IList<string> warnings)
    {
        if (_flick is null ||
            !_flick.RootElement.TryGetProperty(songId.ToString(), out var songNode) ||
            !songNode.TryGetProperty(difficulty, out var difficultyNode)) return;

        foreach (var property in difficultyNode.EnumerateObject())
        {
            if (!int.TryParse(property.Name, out var milliseconds)) continue;
            var note = chart.Notes
                .Where(item => item.Kind is (int)SsmcNoteKind.Flick or (int)SsmcNoteKind.DirectionalSlideEnd)
                .OrderBy(item => Math.Abs(item.TimeSeconds - milliseconds / 1000d))
                .FirstOrDefault();
            if (note is null || Math.Abs(note.TimeSeconds - milliseconds / 1000d) > 0.003)
            {
                warnings.Add($"No flick matched flick override at {milliseconds} ms.");
                continue;
            }

            var node = property.Value;
            var duration = node.TryGetProperty("hold", out var hold) ? hold.GetDouble() / 1000d : (double?)null;
            var target = node.TryGetProperty("to", out var to) ? to.GetDouble() : (double?)null;
            result.TryGetValue(note.Index, out var current);
            result[note.Index] = new NoteAdjustment(current?.Position, current?.TimeOffsetSeconds ?? 0, duration, target);
        }
    }

    private static bool CategoryMatches(SsmcNote note, string? category) => category?.ToLowerInvariant() switch
    {
        null => true,
        "tap" => note.IsTap,
        "flick" => note.IsFlick || note.Kind == (int)SsmcNoteKind.DirectionalSlideEnd,
        "slide" or "drag" => note.IsSlideStart || note.IsSlidePoint || note.IsSlideEnd,
        _ => true,
    };

    private static JsonDocument? LoadDocument(string path)
    {
        if (!File.Exists(path)) return null;
        return JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
    }
}
