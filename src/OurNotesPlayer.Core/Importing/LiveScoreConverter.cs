using System.Text.Json;
using OurNotesPlayer.Core.Charts;

namespace OurNotesPlayer.Core.Importing;

/// <summary>
/// Converts the public nnnotes.live-score/1 interchange format to the local
/// SSMC representation used by the bundled playback engine.
/// </summary>
public static class LiveScoreConverter
{
    private const string SupportedFormat = "nnnotes.live-score/1";
    private const double UnitsAcrossPlayfield = 24d;
    private const double TicksPerBeat = 480d;
    private const double MaximumSlideStepSeconds = 0.075;
    private const int MaximumSlideIntervalsPerSegment = 77;

    public static ScoreConversionResult Convert(ReadOnlySpan<byte> json)
    {
        using var document = JsonDocument.Parse(json.ToArray());
        var root = document.RootElement;
        var format = root.TryGetProperty("format", out var formatNode) ? formatNode.GetString() : null;
        if (!string.Equals(format, SupportedFormat, StringComparison.Ordinal))
            throw new InvalidDataException($"Unsupported live-score format '{format}'.");

        if (!root.TryGetProperty("notes", out var notesNode) || notesNode.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The live-score document has no notes array.");
        if (!root.TryGetProperty("tickSegments", out var segmentsNode) ||
            !segmentsNode.TryGetProperty("bpm", out var bpmNode))
            throw new InvalidDataException("The live-score document has no BPM timeline.");

        var clock = TickClock.Parse(bpmNode);
        var sources = notesNode.EnumerateArray()
            .Select(note => SourceNote.Parse(note, clock))
            .ToDictionary(note => note.Id);
        var claimedByLine = new HashSet<int>();
        var lines = new List<SourceLine>();
        if (root.TryGetProperty("lines", out var linesNode) && linesNode.ValueKind == JsonValueKind.Array)
        {
            foreach (var lineNode in linesNode.EnumerateArray())
            {
                var line = SourceLine.Parse(lineNode);
                lines.Add(line);
                claimedByLine.UnionWith(line.NodeIds);
                claimedByLine.UnionWith(line.ComboIds);
            }
        }

        var output = new List<SsmcNote>();
        var warnings = new List<string>();
        var playableObjects = 0;

        foreach (var source in sources.Values
                     .Where(note => note.Judgement && !claimedByLine.Contains(note.Id))
                     .OrderBy(note => note.TimeSeconds).ThenBy(note => note.Id))
        {
            AddSingle(output, source);
            playableObjects++;
        }

        var ignoredDecorativeLines = 0;
        foreach (var line in lines.OrderBy(line => line.Id))
        {
            if (!line.Type.Equals("long", StringComparison.OrdinalIgnoreCase) &&
                !line.Type.Equals("guide", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"Skipped unsupported line type '{line.Type}'.");
                continue;
            }

            var path = line.NodeIds.Where(sources.ContainsKey).Select(id => sources[id])
                .OrderBy(note => note.TimeSeconds).ThenBy(note => note.Id).ToArray();
            if (path.Length < 2)
            {
                warnings.Add($"Skipped line {line.Id} because it has fewer than two path nodes.");
                continue;
            }
            var hasJudgement = path.Any(note => note.Judgement) ||
                               line.ComboIds.Where(sources.ContainsKey).Any(id => sources[id].Judgement);
            if (!hasJudgement)
            {
                ignoredDecorativeLines++;
                continue;
            }
            if (AddLong(output, path, warnings)) playableObjects++;
        }

        if (ignoredDecorativeLines > 0)
            warnings.Add($"Ignored {ignoredDecorativeLines} decorative lines with no judgement points.");
        var mismatchCount = sources.Values.Count(note => note.UsedRawTime);
        if (mismatchCount > 0)
            warnings.Add($"Used source timeMs for {mismatchCount} notes whose tick-derived time differed by more than 1.5 ms.");

        return new ScoreConversionResult(SsmcWriter.Write(output), playableObjects, warnings.Distinct().ToArray());
    }

    private static void AddSingle(List<SsmcNote> output, SourceNote source)
    {
        var index = output.Count;
        var flick = IsFlick(source);
        output.Add(new SsmcNote(
            index,
            source.TimeSeconds,
            source.Center / UnitsAcrossPlayfield,
            source.Width / UnitsAcrossPlayfield,
            flick ? DirectionRadians(source.Direction) : double.NaN,
            flick ? (int)SsmcNoteKind.Flick : (int)SsmcNoteKind.Tap,
            -1,
            -1,
            -1));
    }

    private static bool AddLong(List<SsmcNote> output, SourceNote[] path, IList<string> warnings)
    {
        var samples = new List<SlideSample>();
        for (var segment = 0; segment < path.Length - 1; segment++)
        {
            var from = path[segment];
            var to = path[segment + 1];
            var duration = to.TimeSeconds - from.TimeSeconds;
            if (duration < 0) throw new InvalidDataException("Long-note nodes are not in chronological order.");
            var intervals = Math.Clamp(
                (int)Math.Round(duration / MaximumSlideStepSeconds, MidpointRounding.AwayFromZero),
                1,
                MaximumSlideIntervalsPerSegment);
            for (var step = segment == 0 ? 0 : 1; step <= intervals; step++)
            {
                var amount = step / (double)intervals;
                var left = Lerp(from.Left, to.Left, ApplyEase(amount, from.LeftEase));
                var right = Lerp(from.Right, to.Right, ApplyEase(amount, from.RightEase));
                samples.Add(new SlideSample(
                    from.TimeSeconds + duration * amount,
                    (left + right) / 2d / UnitsAcrossPlayfield,
                    (right - left) / UnitsAcrossPlayfield));
            }
        }

        if (samples.Count < 2) return false;
        var headFlick = path[0].Judgement && IsFlick(path[0]);
        var tailFlick = path[^1].Judgement && IsFlick(path[^1]);
        if (!path[0].Judgement)
            warnings.Add($"Line beginning at note {path[0].Id} has an unjudged head; SSMC starts holding at the path origin.");

        var startIndex = output.Count;
        for (var offset = 0; offset < samples.Count; offset++)
        {
            var first = offset == 0;
            var last = offset == samples.Count - 1;
            var kind = first
                ? headFlick ? (int)SsmcNoteKind.DirectionalSlideStart : (int)SsmcNoteKind.SlideStart
                : last
                    ? tailFlick ? (int)SsmcNoteKind.DirectionalSlideEnd : (int)SsmcNoteKind.SlideEnd
                    : (int)SsmcNoteKind.SlidePoint;
            var index = startIndex + offset;
            var direction = first && headFlick
                ? DirectionRadians(path[0].Direction)
                : last && tailFlick ? DirectionRadians(path[^1].Direction) : double.NaN;
            output.Add(new SsmcNote(
                index,
                samples[offset].TimeSeconds,
                samples[offset].Position,
                samples[offset].Width,
                direction,
                kind,
                first ? -1 : index - 1,
                last ? -1 : index + 1,
                first ? -1 : startIndex));
        }
        return true;
    }

    private static bool IsFlick(SourceNote note) =>
        note.Flick || note.Operation.Contains("Flick", StringComparison.OrdinalIgnoreCase);

    private static double DirectionRadians(string? direction) => direction?.ToLowerInvariant() switch
    {
        "right" => 0d,
        "left" => Math.PI,
        "down" => -Math.PI / 2d,
        _ => Math.PI / 2d,
    };

    private static double ApplyEase(double value, string? ease) => ease?.ToLowerInvariant() switch
    {
        // These names follow the game's convention, which is opposite to
        // several common easing libraries.
        "easein" => 1d - (1d - value) * (1d - value),
        "easeout" => value * value,
        _ => value,
    };

    private static double Lerp(double from, double to, double amount) => from + (to - from) * amount;

    private sealed record SlideSample(double TimeSeconds, double Position, double Width);

    private sealed record SourceLine(int Id, string Type, int[] NodeIds, int[] ComboIds)
    {
        public static SourceLine Parse(JsonElement source)
        {
            var id = source.TryGetProperty("lineId", out var idNode) ? idNode.GetInt32() : 0;
            var type = source.TryGetProperty("type", out var typeNode) ? typeNode.GetString() ?? "long" : "long";
            return new SourceLine(id, type, ReadIds(source, "noteIds"), ReadIds(source, "comboIds"));
        }

        private static int[] ReadIds(JsonElement source, string name) =>
            source.TryGetProperty(name, out var node) && node.ValueKind == JsonValueKind.Array
                ? node.EnumerateArray().Select(value => value.GetInt32()).ToArray()
                : [];
    }

    private sealed record SourceNote(
        int Id,
        double TimeSeconds,
        double Left,
        double Right,
        bool Judgement,
        bool Flick,
        string Operation,
        string? Direction,
        string? LeftEase,
        string? RightEase,
        bool UsedRawTime)
    {
        public double Center => (Left + Right) / 2d;
        public double Width => Right - Left;

        public static SourceNote Parse(JsonElement source, TickClock clock)
        {
            var id = source.GetProperty("id").GetInt32();
            var left = ReadNumber(source, "laneStartFloat", "laneStart");
            var right = ReadNumber(source, "laneEndFloat", "laneEnd") + 1d;
            if (right <= left) throw new InvalidDataException($"Note {id} has an invalid horizontal span.");

            var tick = 0d;
            var rawMilliseconds = 0d;
            var hasTick = source.TryGetProperty("tick", out var tickNode) && tickNode.TryGetDouble(out tick);
            var hasRaw = source.TryGetProperty("timeMs", out var timeNode) && timeNode.TryGetDouble(out rawMilliseconds);
            if (!hasTick && !hasRaw) throw new InvalidDataException($"Note {id} has no timestamp.");
            var calculatedMilliseconds = hasTick ? clock.ToMilliseconds(tick) : rawMilliseconds;
            var useRaw = hasTick && hasRaw && Math.Abs(calculatedMilliseconds - rawMilliseconds) > 1.5d;
            var milliseconds = useRaw ? rawMilliseconds : calculatedMilliseconds;

            return new SourceNote(
                id,
                milliseconds / 1000d,
                left,
                right,
                source.TryGetProperty("judgement", out var judgementNode) && judgementNode.ValueKind == JsonValueKind.True,
                source.TryGetProperty("flick", out var flickNode) && flickNode.ValueKind == JsonValueKind.True,
                source.TryGetProperty("opName", out var operationNode) ? operationNode.GetString() ?? string.Empty : string.Empty,
                source.TryGetProperty("direction", out var directionNode) ? directionNode.GetString() : null,
                source.TryGetProperty("lineEase", out var leftEaseNode) ? leftEaseNode.GetString() : null,
                source.TryGetProperty("lineEaseR", out var rightEaseNode) ? rightEaseNode.GetString() : null,
                useRaw);
        }

        private static double ReadNumber(JsonElement source, string preferred, string fallback)
        {
            if (source.TryGetProperty(preferred, out var node) && node.TryGetDouble(out var value)) return value;
            if (source.TryGetProperty(fallback, out node) && node.TryGetDouble(out value)) return value;
            throw new InvalidDataException($"Note {source.GetProperty("id").GetInt32()} has no horizontal position.");
        }
    }

    private sealed class TickClock(IReadOnlyList<BpmSegment> segments)
    {
        public static TickClock Parse(JsonElement source)
        {
            var raw = source.EnumerateArray()
                .Select(item => new
                {
                    Tick = item.GetProperty("startTick").GetDouble(),
                    Bpm = item.GetProperty("bpm").GetDouble(),
                    StartMilliseconds = item.TryGetProperty("startTimeMs", out var startNode) && startNode.TryGetDouble(out var value)
                        ? value
                        : 0d,
                })
                .OrderBy(item => item.Tick)
                .ToArray();
            if (raw.Length == 0 || raw.Any(item => item.Bpm <= 0d))
                throw new InvalidDataException("The live-score BPM timeline is empty or invalid.");

            var result = new List<BpmSegment>(raw.Length);
            var accumulated = raw[0].StartMilliseconds;
            for (var index = 0; index < raw.Length; index++)
            {
                if (index > 0)
                {
                    var prior = raw[index - 1];
                    accumulated += (raw[index].Tick - prior.Tick) * 60_000d / (prior.Bpm * TicksPerBeat);
                }
                result.Add(new BpmSegment(raw[index].Tick, accumulated, raw[index].Bpm));
            }
            return new TickClock(result);
        }

        public double ToMilliseconds(double tick)
        {
            var segment = segments[0];
            for (var index = 1; index < segments.Count && segments[index].StartTick <= tick; index++)
                segment = segments[index];
            return segment.StartMilliseconds +
                   (tick - segment.StartTick) * 60_000d / (segment.Bpm * TicksPerBeat);
        }
    }

    private sealed record BpmSegment(double StartTick, double StartMilliseconds, double Bpm);
}
