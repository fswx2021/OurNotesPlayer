using System.Text.Json;
using OurNotesPlayer.Core.Charts;

namespace OurNotesPlayer.Core.Importing;

public sealed record ScoreConversionResult(byte[] SsmcBytes, int PlayableObjects, IReadOnlyList<string> Warnings);

public static class GameScoreConverter
{
    private const double TicksPerBeat = 480d;
    private const double PlayfieldUnits = 24d;
    private const double MaximumSlideStepSeconds = 0.075;
    // The original exporter limits one source segment to 77 movement intervals.
    // Matching that cap preserves both its touch density and its SSMC record layout.
    private const int MaximumSlideIntervalsPerSegment = 77;

    public static ScoreConversionResult Convert(ReadOnlySpan<byte> json)
    {
        using var document = JsonDocument.Parse(json.ToArray());
        var score = document.RootElement.GetProperty("score");
        var timeline = BpmTimeline.Parse(score.GetProperty("events").GetProperty("bpm"));
        var notes = new List<SsmcNote>();
        var warnings = new List<string>();
        var playableObjects = 0;

        foreach (var source in score.GetProperty("notes").EnumerateArray())
        {
            var type = source.TryGetProperty("type", out var typeNode) ? typeNode.GetString() ?? "tap" : "tap";
            switch (type)
            {
                case "tap":
                    AddSingle(notes, source, timeline, (int)SsmcNoteKind.Tap);
                    playableObjects++;
                    break;
                case "flick":
                    AddSingle(notes, source, timeline, (int)SsmcNoteKind.Flick);
                    playableObjects++;
                    break;
                case "long":
                    if (AddLong(notes, source, timeline, warnings)) playableObjects++;
                    break;
                case "guide":
                    break;
                default:
                    warnings.Add($"Skipped unsupported score object type '{type}'.");
                    break;
            }
        }

        return new ScoreConversionResult(SsmcWriter.Write(notes), playableObjects, warnings.Distinct().ToArray());
    }

    private static void AddSingle(List<SsmcNote> output, JsonElement source, BpmTimeline timeline, int kind)
    {
        var index = output.Count;
        output.Add(new SsmcNote(
            index,
            timeline.ToSeconds(ReadTick(source)),
            ReadPosition(source),
            ReadWidth(source),
            kind == (int)SsmcNoteKind.Flick ? ReadDirection(source) : double.NaN,
            kind,
            -1,
            -1,
            -1));
    }

    private static bool AddLong(List<SsmcNote> output, JsonElement source, BpmTimeline timeline, IList<string> warnings)
    {
        if (!source.TryGetProperty("node", out var nodesNode)) return false;
        var raw = nodesNode.EnumerateArray().Select(ReadRawNode).ToArray();
        if (raw.Length < 2)
        {
            warnings.Add("Skipped a long note with fewer than two nodes.");
            return false;
        }
        ResolveAutomaticNodes(raw);

        var samples = new List<SlideSample>();
        for (var segment = 0; segment < raw.Length - 1; segment++)
        {
            var from = raw[segment];
            var to = raw[segment + 1];
            var fromSeconds = timeline.ToSeconds(from.Tick);
            var toSeconds = timeline.ToSeconds(to.Tick);
            if (toSeconds < fromSeconds) throw new InvalidDataException("Long-note nodes are not in chronological order.");
            var intervals = Math.Clamp((int)Math.Round(
                (toSeconds - fromSeconds) / MaximumSlideStepSeconds,
                MidpointRounding.AwayFromZero), 1, MaximumSlideIntervalsPerSegment);
            for (var step = segment == 0 ? 0 : 1; step <= intervals; step++)
            {
                var amount = step / (double)intervals;
                var curved = ApplyEase(amount, to.Ease ?? from.Ease);
                samples.Add(new SlideSample(
                    fromSeconds + (toSeconds - fromSeconds) * amount,
                    Lerp(from.Position!.Value, to.Position!.Value, curved),
                    Lerp(from.Width!.Value, to.Width!.Value, curved)));
            }
        }

        if (samples.Count < 2) return false;
        var startIndex = output.Count;
        for (var offset = 0; offset < samples.Count; offset++)
        {
            var first = offset == 0;
            var last = offset == samples.Count - 1;
            var kind = first
                ? (IsFlick(raw[0]) ? (int)SsmcNoteKind.DirectionalSlideStart : (int)SsmcNoteKind.SlideStart)
                : last
                    ? (IsFlick(raw[^1]) ? (int)SsmcNoteKind.DirectionalSlideEnd : (int)SsmcNoteKind.SlideEnd)
                    : (int)SsmcNoteKind.SlidePoint;
            var index = startIndex + offset;
            output.Add(new SsmcNote(
                index,
                samples[offset].TimeSeconds,
                samples[offset].Position,
                samples[offset].Width,
                first && IsFlick(raw[0]) ? raw[0].Direction : last && IsFlick(raw[^1]) ? raw[^1].Direction : double.NaN,
                kind,
                first ? -1 : index - 1,
                last ? -1 : index + 1,
                first ? -1 : startIndex));
        }
        return true;
    }

    private static RawNode ReadRawNode(JsonElement source)
    {
        var tick = ReadTick(source);
        double? position = null;
        if (source.TryGetProperty("pos", out var positionNode) && positionNode.ValueKind == JsonValueKind.Number)
        {
            var size = source.TryGetProperty("size", out var sizeNode) && sizeNode.TryGetDouble(out var parsedSize) ? parsedSize : 6d;
            position = (positionNode.GetDouble() + size / 2d) / PlayfieldUnits;
        }
        double? width = source.TryGetProperty("size", out var widthNode) && widthNode.TryGetDouble(out var parsedWidth)
            ? parsedWidth / PlayfieldUnits
            : null;
        return new RawNode(
            tick,
            position,
            width,
            source.TryGetProperty("type", out var typeNode) ? typeNode.GetString() : null,
            ReadDirection(source),
            source.TryGetProperty("ease", out var easeNode) ? easeNode.GetString() : null);
    }

    private static void ResolveAutomaticNodes(RawNode[] nodes)
    {
        for (var index = 0; index < nodes.Length; index++)
        {
            if (nodes[index].Position is not null && nodes[index].Width is not null) continue;
            var previous = Enumerable.Range(0, index).Reverse().FirstOrDefault(candidate => nodes[candidate].Position is not null, -1);
            var next = Enumerable.Range(index + 1, nodes.Length - index - 1).FirstOrDefault(candidate => nodes[candidate].Position is not null, -1);
            if (previous < 0 && next < 0) throw new InvalidDataException("A long note contains only automatic positions.");
            if (previous < 0) previous = next;
            if (next < 0) next = previous;
            var span = nodes[next].Tick - nodes[previous].Tick;
            var amount = span == 0 ? 0 : (nodes[index].Tick - nodes[previous].Tick) / (double)span;
            nodes[index] = nodes[index] with
            {
                Position = Lerp(nodes[previous].Position!.Value, nodes[next].Position!.Value, amount),
                Width = Lerp(nodes[previous].Width ?? 0.25, nodes[next].Width ?? 0.25, amount),
            };
        }
    }

    private static long ReadTick(JsonElement source) => source.GetProperty("t").GetInt64();
    private static double ReadPosition(JsonElement source) =>
        (source.GetProperty("pos").GetDouble() + source.GetProperty("size").GetDouble() / 2d) / PlayfieldUnits;
    private static double ReadWidth(JsonElement source) => source.GetProperty("size").GetDouble() / PlayfieldUnits;

    private static double ReadDirection(JsonElement source)
    {
        if (!source.TryGetProperty("dir", out var directionNode)) return double.NaN;
        return directionNode.GetString()?.ToLowerInvariant() switch
        {
            "right" => 0,
            "up" => Math.PI / 2,
            "left" => Math.PI,
            "down" => -Math.PI / 2,
            _ => double.NaN,
        };
    }

    private static bool IsFlick(RawNode node) => node.Type?.Equals("flick", StringComparison.OrdinalIgnoreCase) == true;
    private static double Lerp(double from, double to, double amount) => from + (to - from) * amount;
    private static double ApplyEase(double value, string? ease) => ease?.ToLowerInvariant() switch
    {
        "in" => value * value,
        "out" => 1 - (1 - value) * (1 - value),
        "inout" or "in_out" => value < 0.5 ? 2 * value * value : 1 - Math.Pow(-2 * value + 2, 2) / 2,
        _ => value,
    };

    private sealed record RawNode(long Tick, double? Position, double? Width, string? Type, double Direction, string? Ease);
    private sealed record SlideSample(double TimeSeconds, double Position, double Width);

    private sealed class BpmTimeline(IReadOnlyList<BpmPoint> points)
    {
        public static BpmTimeline Parse(JsonElement source)
        {
            var points = source.EnumerateArray()
                .Select(item => new BpmPoint(item.GetProperty("t").GetInt64(), item.GetProperty("bpm").GetDouble()))
                .OrderBy(point => point.Tick)
                .ToArray();
            if (points.Length == 0 || points[0].Tick != 0 || points.Any(point => point.Bpm <= 0))
                throw new InvalidDataException("The score has no valid BPM at tick zero.");
            return new BpmTimeline(points);
        }

        public double ToSeconds(long tick)
        {
            if (tick < 0) throw new InvalidDataException($"Negative score tick: {tick}.");
            var seconds = 0d;
            var at = 0L;
            var bpm = points[0].Bpm;
            for (var index = 1; index < points.Count && points[index].Tick <= tick; index++)
            {
                seconds += SecondsBetween(at, points[index].Tick, bpm);
                at = points[index].Tick;
                bpm = points[index].Bpm;
            }
            return seconds + SecondsBetween(at, tick, bpm);
        }

        private static double SecondsBetween(long from, long to, double bpm) =>
            (to - from) / TicksPerBeat * (60d / bpm);
    }

    private sealed record BpmPoint(long Tick, double Bpm);
}
