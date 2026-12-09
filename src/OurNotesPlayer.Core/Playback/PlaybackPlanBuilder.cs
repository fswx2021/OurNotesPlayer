using OurNotesPlayer.Core.Charts;

namespace OurNotesPlayer.Core.Playback;

public static class PlaybackPlanBuilder
{
    private sealed record Gesture(double Start, double End, List<UnassignedCommand> Commands, bool HasReleaseTail = false);
    private sealed record UnassignedCommand(double Time, TouchCommandType Type, int X, int Y);

    public static PlaybackPlan Build(
        SsmcChart chart,
        PlaybackPlanOptions options,
        IReadOnlyDictionary<int, NoteAdjustment>? adjustments = null,
        IEnumerable<string>? initialWarnings = null)
    {
        options.Validate();
        adjustments ??= new Dictionary<int, NoteAdjustment>();
        var warnings = initialWarnings?.ToList() ?? [];
        var gestures = new List<Gesture>();
        var consumed = new HashSet<int>();
        var jitter = new PositionJitter(options);

        foreach (var note in chart.Notes.Where(note => note.IsTap))
        {
            var offset = jitter.NextOffset();
            var point = jitter.ApplyToAnchor(Map(note, options, adjustments), offset);
            var start = Time(note, options, adjustments);
            var end = start + options.TapDurationMilliseconds / 1000d;
            gestures.Add(new Gesture(start, end,
            [
                new(start, TouchCommandType.Down, point.X, point.Y),
                new(end, TouchCommandType.Up, point.X, point.Y),
            ]));
            consumed.Add(note.Index);
        }

        foreach (var note in chart.Notes.Where(note => note.IsFlick))
        {
            gestures.Add(BuildFlick(note, options, adjustments, jitter));
            consumed.Add(note.Index);
        }

        foreach (var startNote in chart.Notes.Where(note => note.IsSlideStart && note.PreviousIndex == -1))
        {
            var chain = FollowChain(chart, startNote, warnings);
            if (chain.Count < 2) continue;
            foreach (var note in chain) consumed.Add(note.Index);
            gestures.Add(BuildSlide(chain, options, adjustments, warnings, jitter));
        }

        foreach (var note in chart.Notes.Where(note => !consumed.Contains(note.Index)))
        {
            if (note.Kind != (int)SsmcNoteKind.SlidePoint && !Enum.IsDefined(typeof(SsmcNoteKind), note.Kind))
            {
                warnings.Add($"Unsupported SSMC note kind {note.Kind} at record {note.Index}.");
            }
        }

        ApplyHandoverReleases(gestures, options);

        var commands = AssignPointers(gestures, options.MaxPointers, options.FingerGapMilliseconds / 1000d, warnings)
            .OrderBy(command => command.TimeSeconds)
            .ToArray();
        return new PlaybackPlan(commands, warnings.Distinct().ToArray());
    }

    private static Gesture BuildFlick(
        SsmcNote note,
        PlaybackPlanOptions options,
        IReadOnlyDictionary<int, NoteAdjustment> adjustments,
        PositionJitter jitter)
    {
        var start = Time(note, options, adjustments);
        var offset = jitter.NextOffset();
        var from = jitter.ApplyToAnchor(Map(note, options, adjustments), offset);
        adjustments.TryGetValue(note.Index, out var adjustment);
        var duration = adjustment?.FlickDurationSeconds ?? options.FlickDurationMilliseconds / 1000d;
        var to = adjustment?.FlickTargetPosition is double targetPosition
            ? jitter.ApplyToScreenPoint(MapPosition(targetPosition, options), offset)
            : FlickTarget(note, from, options);
        var commands = new List<UnassignedCommand>
        {
            new(start, TouchCommandType.Down, from.X, from.Y),
        };
        for (var step = 1; step <= options.FlickSteps; step++)
        {
            var amount = step / (double)options.FlickSteps;
            commands.Add(new UnassignedCommand(
                start + duration * amount,
                TouchCommandType.Move,
                (int)Math.Round(from.X + (to.X - from.X) * amount),
                (int)Math.Round(from.Y + (to.Y - from.Y) * amount)));
        }
        commands.Add(new UnassignedCommand(start + duration, TouchCommandType.Up, to.X, to.Y));
        return new Gesture(start, start + duration, commands);
    }

    private static Gesture BuildSlide(
        IReadOnlyList<SsmcNote> chain,
        PlaybackPlanOptions options,
        IReadOnlyDictionary<int, NoteAdjustment> adjustments,
        IList<string> warnings,
        PositionJitter jitter)
    {
        var first = chain[0];
        var last = chain[^1];
        var start = Time(first, options, adjustments);
        var end = Time(last, options, adjustments);
        var offset = jitter.NextOffset();
        var firstPoint = jitter.ApplyToAnchor(Map(first, options, adjustments), offset);
        var commands = new List<UnassignedCommand>
        {
            new(start, TouchCommandType.Down, firstPoint.X, firstPoint.Y),
        };

        var latestPointBeforeEnd = chain.Count > 1
            ? chain.Take(chain.Count - 1).Max(note => Time(note, options, adjustments))
            : start;
        var normalRelease = last.Kind == (int)SsmcNoteKind.SlideEnd
            ? Math.Max(Math.Max(start + 0.001, latestPointBeforeEnd), end - options.SlideReleaseLeadMilliseconds / 1000d)
            : end;

        var pathTimes = new SortedSet<double>(chain.Select(note => Time(note, options, adjustments)))
        {
            start,
            end,
        };
        var sampleStep = options.SlideSampleMilliseconds / 1000d;
        for (var sample = start + sampleStep; sample < end; sample += sampleStep) pathTimes.Add(sample);

        var timedNodes = chain
            .Select(note => new TimedPosition(Time(note, options, adjustments), Position(note, adjustments)))
            .OrderBy(node => node.Time)
            .ToArray();
        foreach (var time in pathTimes.Where(time => time > start + 0.000_001))
        {
            var moveTime = time >= end - 0.000_001 && last.Kind == (int)SsmcNoteKind.SlideEnd ? normalRelease : time;
            var point = jitter.ApplyToAnchor(MapPosition(PositionAt(timedNodes, time), options), offset);
            commands.Add(new UnassignedCommand(moveTime, TouchCommandType.Move, point.X, point.Y));
        }

        if (first.Kind == (int)SsmcNoteKind.DirectionalSlideStart)
        {
            adjustments.TryGetValue(first.Index, out var adjustment);
            var duration = adjustment?.FlickDurationSeconds ?? options.FlickDurationMilliseconds / 1000d;
            var target = adjustment?.FlickTargetPosition is double targetPosition
                ? jitter.ApplyToScreenPoint(MapPosition(targetPosition, options), offset)
                : FlickTarget(first, firstPoint, options);
            var flickEnd = start + duration;
            var pathAtFlickEnd = jitter.ApplyToAnchor(MapPosition(PositionAt(timedNodes, flickEnd), options), offset);
            commands.RemoveAll(command => command.Type == TouchCommandType.Move && command.Time <= flickEnd + 0.000_001);
            for (var step = 1; step <= options.FlickSteps; step++)
            {
                var amount = step / (double)options.FlickSteps;
                commands.Add(new UnassignedCommand(
                    start + duration * amount,
                    TouchCommandType.Move,
                    (int)Math.Round(firstPoint.X + (target.X - firstPoint.X) * amount),
                    (int)Math.Round(firstPoint.Y + (target.Y - firstPoint.Y) * amount)));
            }
            var returnSeconds = options.HeadFlickReturnMilliseconds / 1000d;
            for (var commandIndex = 0; commandIndex < commands.Count; commandIndex++)
            {
                var command = commands[commandIndex];
                if (command.Type != TouchCommandType.Move || command.Time <= flickEnd) continue;
                var remaining = returnSeconds <= 0 ? 0d : Math.Max(0d, 1d - (command.Time - flickEnd) / returnSeconds);
                if (remaining <= 0) continue;
                commands[commandIndex] = command with
                {
                    X = (int)Math.Round(command.X + (target.X - pathAtFlickEnd.X) * remaining),
                    Y = (int)Math.Round(command.Y + (target.Y - pathAtFlickEnd.Y) * remaining),
                };
            }
            commands.Sort((left, right) => left.Time.CompareTo(right.Time));
        }

        var lastPoint = jitter.ApplyToAnchor(Map(last, options, adjustments), offset);
        if (last.Kind == (int)SsmcNoteKind.DirectionalSlideEnd)
        {
            adjustments.TryGetValue(last.Index, out var adjustment);
            var duration = adjustment?.FlickDurationSeconds ?? options.FlickDurationMilliseconds / 1000d;
            var target = adjustment?.FlickTargetPosition is double targetPosition
                ? jitter.ApplyToScreenPoint(MapPosition(targetPosition, options), offset)
                : FlickTarget(last, lastPoint, options);
            var flickStart = end;
            for (var step = 1; step <= options.FlickSteps; step++)
            {
                var amount = step / (double)options.FlickSteps;
                commands.Add(new UnassignedCommand(
                    flickStart + duration * amount,
                    TouchCommandType.Move,
                    (int)Math.Round(lastPoint.X + (target.X - lastPoint.X) * amount),
                    (int)Math.Round(lastPoint.Y + (target.Y - lastPoint.Y) * amount)));
            }
            end += duration;
            commands.Add(new UnassignedCommand(end, TouchCommandType.Up, target.X, target.Y));
        }
        else
        {
            commands.Add(new UnassignedCommand(normalRelease, TouchCommandType.Up, lastPoint.X, lastPoint.Y));
        }

        return new Gesture(
            start,
            commands.Max(command => command.Time),
            commands,
            last.Kind == (int)SsmcNoteKind.SlideEnd);
    }

    private static void ApplyHandoverReleases(List<Gesture> gestures, PlaybackPlanOptions options)
    {
        if (options.HandoverReleaseMilliseconds <= 0) return;
        var starts = gestures.Select(gesture => gesture.Start).OrderBy(value => value).ToArray();
        for (var index = 0; index < gestures.Count; index++)
        {
            var gesture = gestures[index];
            if (!gesture.HasReleaseTail || !HasNear(starts, gesture.End, 0.001)) continue;
            var cut = gesture.End - options.HandoverReleaseMilliseconds / 1000d;
            if (cut <= gesture.Start + 0.001) continue;
            var up = gesture.Commands.Last(command => command.Type == TouchCommandType.Up);
            var moveAt = Math.Max(gesture.Start + 0.001, cut - 0.004);
            var commands = gesture.Commands
                .Where(command => command.Time < moveAt && command.Type != TouchCommandType.Up)
                .ToList();
            commands.Add(new UnassignedCommand(moveAt, TouchCommandType.Move, up.X, up.Y));
            commands.Add(new UnassignedCommand(cut, TouchCommandType.Up, up.X, up.Y));
            gestures[index] = gesture with { End = cut, Commands = commands };
        }
    }

    private static bool HasNear(IReadOnlyList<double> sorted, double value, double tolerance)
    {
        var index = Array.BinarySearch(sorted.ToArray(), value - tolerance);
        if (index < 0) index = ~index;
        return index < sorted.Count && sorted[index] <= value + tolerance;
    }

    private static double PositionAt(IReadOnlyList<TimedPosition> nodes, double time)
    {
        if (time <= nodes[0].Time) return nodes[0].Position;
        if (time >= nodes[^1].Time) return nodes[^1].Position;
        var right = 1;
        while (right < nodes.Count && nodes[right].Time < time) right++;
        var left = nodes[right - 1];
        var next = nodes[right];
        var duration = next.Time - left.Time;
        var amount = duration <= 0 ? 1d : (time - left.Time) / duration;
        return left.Position + (next.Position - left.Position) * amount;
    }

    private static List<SsmcNote> FollowChain(SsmcChart chart, SsmcNote start, IList<string> warnings)
    {
        var result = new List<SsmcNote> { start };
        var seen = new HashSet<int> { start.Index };
        var current = start;
        while (current.NextIndex >= 0)
        {
            if (!seen.Add(current.NextIndex))
            {
                warnings.Add($"Cycle detected in slide chain beginning at record {start.Index}.");
                break;
            }

            current = chart.Notes[current.NextIndex];
            result.Add(current);
        }

        return result;
    }

    private static IEnumerable<TouchCommand> AssignPointers(
        IReadOnlyList<Gesture> gestures,
        int maxPointers,
        double fingerGapSeconds,
        IList<string> warnings)
    {
        var pointerEnd = Enumerable.Repeat(double.NegativeInfinity, maxPointers).ToArray();
        foreach (var gesture in gestures.OrderBy(gesture => gesture.Start).ThenBy(gesture => gesture.End))
        {
            var pointer = Array.FindIndex(pointerEnd, end => end + fingerGapSeconds <= gesture.Start + 0.000_001);
            if (pointer < 0)
            {
                warnings.Add($"More than {maxPointers} overlapping/recent gestures at {gesture.Start:F3}s; the gesture was dropped.");
                continue;
            }

            pointerEnd[pointer] = gesture.End;
            foreach (var command in gesture.Commands)
            {
                yield return new TouchCommand(command.Time, command.Type, pointer, command.X, command.Y);
            }
        }
    }

    private sealed record TimedPosition(double Time, double Position);

    private static (int X, int Y) Map(SsmcNote note, PlaybackPlanOptions options, IReadOnlyDictionary<int, NoteAdjustment> adjustments)
    {
        return MapPosition(Position(note, adjustments), options);
    }

    private static double Position(SsmcNote note, IReadOnlyDictionary<int, NoteAdjustment> adjustments) =>
        adjustments.TryGetValue(note.Index, out var adjustment) && adjustment.Position is double value
            ? value
            : note.Position;

    private static (int X, int Y) MapPosition(double position, PlaybackPlanOptions options)
    {
        var x = options.LaneLeftX + Math.Clamp(position, 0, 1) * (options.LaneRightX - options.LaneLeftX);
        return ((int)Math.Round(x), (int)Math.Round(options.JudgmentY));
    }

    private static (int X, int Y) FlickTarget(SsmcNote note, (int X, int Y) from, PlaybackPlanOptions options)
    {
        var angle = note.HasDirection ? note.DirectionRadians : Math.PI / 2;
        var x = from.X + Math.Cos(angle) * options.FlickDistancePixels;
        var y = from.Y - Math.Sin(angle) * options.FlickDistancePixels;
        return (
            (int)Math.Round(Math.Clamp(x, 0, options.ScreenWidth - 1)),
            (int)Math.Round(Math.Clamp(y, 0, options.ScreenHeight - 1)));
    }

    private static double Time(SsmcNote note, PlaybackPlanOptions options, IReadOnlyDictionary<int, NoteAdjustment> adjustments)
    {
        var adjustment = adjustments.TryGetValue(note.Index, out var value) ? value.TimeOffsetSeconds : 0;
        return Math.Max(0, note.TimeSeconds + options.TimingOffsetMilliseconds / 1000d + adjustment);
    }
}
