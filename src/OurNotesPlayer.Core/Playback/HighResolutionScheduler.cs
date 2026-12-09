using System.Diagnostics;
using System.Runtime.InteropServices;
using OurNotesPlayer.Core.Devices;

namespace OurNotesPlayer.Core.Playback;

public sealed record PlaybackProgress(double PositionSeconds, double DurationSeconds, int CommandsSent, int TotalCommands);
public sealed record PlaybackExecutionStats(int CommandsSent, int Batches, int SkippedMoves, double MeanLatenessMilliseconds, double MaximumLatenessMilliseconds);

public static class HighResolutionScheduler
{
    private const double BatchToleranceSeconds = 0.000_5;

    private const double StaleMoveMilliseconds = 12d;

    public static async Task<PlaybackExecutionStats> PlayAsync(
        PlaybackPlan plan,
        ITouchSink sink,
        TimeSpan startDelay,
        IProgress<PlaybackProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await sink.ConnectAsync(cancellationToken).ConfigureAwait(false);
        var startTimestamp = Stopwatch.GetTimestamp() + (long)(startDelay.TotalSeconds * Stopwatch.Frequency);
        return await PlayAtAsync(plan, sink, startTimestamp, null, progress, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<PlaybackExecutionStats> PlayAtAsync(
        PlaybackPlan plan,
        ITouchSink sink,
        long songZeroTimestamp,
        Func<double>? liveOffsetMilliseconds = null,
        IProgress<PlaybackProgress>? progress = null,
        CancellationToken cancellationToken = default,
        Action<string>? diagnostic = null)
    {
        await sink.ConnectAsync(cancellationToken).ConfigureAwait(false);
        var groups = GroupCommands(plan.Commands);
        var sent = 0;
        var batches = 0;
        var skippedMoves = 0;
        var lateness = new List<double>(groups.Count);
        var nextProgressTimestamp = 0L;
        var nextDiagnosticSeconds = 10d;
        var timerRaised = OperatingSystem.IsWindows() && TimeBeginPeriod(1) == 0;

        try
        {
            foreach (var group in groups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long Target() => songZeroTimestamp + (long)((group[0].TimeSeconds +
                    (liveOffsetMilliseconds?.Invoke() ?? 0d) / 1000d) * Stopwatch.Frequency);
                await WaitUntilAsync(Target, cancellationToken).ConfigureAwait(false);
                var target = Target();
                var lateMilliseconds = (Stopwatch.GetTimestamp() - target) * 1000d / Stopwatch.Frequency;
                var pending = lateMilliseconds > StaleMoveMilliseconds
                    ? group.Where(command => command.Type != TouchCommandType.Move).ToArray()
                    : group;
                skippedMoves += group.Count - pending.Count;
                var toSend = OrderForSend(pending);
                if (toSend.Count > 0)
                {
                    await sink.SendBatchAsync(toSend, cancellationToken).ConfigureAwait(false);
                    sent += toSend.Count;
                }
                batches++;
                lateness.Add(lateMilliseconds);
                var now = Stopwatch.GetTimestamp();
                if (progress is not null && (nextProgressTimestamp == 0 || now >= nextProgressTimestamp))
                {
                    progress.Report(new PlaybackProgress(group[0].TimeSeconds, plan.DurationSeconds, sent, plan.Commands.Count));
                    nextProgressTimestamp = now + Stopwatch.Frequency / 10;
                }
                if (diagnostic is not null && group[0].TimeSeconds >= nextDiagnosticSeconds)
                {
                    var recent = lateness.Skip(Math.Max(0, lateness.Count - 1000)).ToArray();
                    diagnostic($"调度实时：谱面 {group[0].TimeSeconds:F1}s，最近平均迟到 {recent.Average():F2}ms、最大 {recent.Max():F2}ms，跳过移动 {skippedMoves} 条。");
                    nextDiagnosticSeconds += 10d;
                }
            }
        }
        finally
        {
            try { await sink.ReleaseAllAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            if (timerRaised) _ = TimeEndPeriod(1);
        }
        return new PlaybackExecutionStats(
            sent,
            batches,
            skippedMoves,
            lateness.Count == 0 ? 0d : lateness.Average(),
            lateness.Count == 0 ? 0d : lateness.Max());
    }

    private static IReadOnlyList<TouchCommand> OrderForSend(IEnumerable<TouchCommand> commands)
    {
        var batch = commands.ToArray();
        if (batch.Length < 2) return batch;
        var downPointers = batch
            .Where(command => command.Type == TouchCommandType.Down)
            .Select(command => command.PointerId)
            .ToHashSet();
        // Match the reference executor: a new finger goes down before a different
        // finger is lifted in the same batch.  If one pointer has both operations,
        // stable ordering preserves that pointer's original sequence.
        return batch
            .OrderBy(command => command.Type == TouchCommandType.Up && !downPointers.Contains(command.PointerId) ? 1 : 0)
            .ToArray();
    }

    private static IReadOnlyList<IReadOnlyList<TouchCommand>> GroupCommands(IReadOnlyList<TouchCommand> commands)
    {
        var groups = new List<IReadOnlyList<TouchCommand>>();
        var current = new List<TouchCommand>();
        foreach (var command in commands.OrderBy(item => item.TimeSeconds))
        {
            if (current.Count > 0 && command.TimeSeconds - current[0].TimeSeconds > BatchToleranceSeconds)
            {
                groups.Add(current);
                current = [];
            }
            current.Add(command);
        }
        if (current.Count > 0) groups.Add(current);
        return groups;
    }

    private static async Task WaitUntilAsync(Func<long> targetTimestamp, CancellationToken cancellationToken)
    {
        nint boostedThread = 0;
        var previousPriority = 0;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remainingTicks = targetTimestamp() - Stopwatch.GetTimestamp();
                if (remainingTicks <= 0) return;
                var remainingMilliseconds = remainingTicks * 1000d / Stopwatch.Frequency;
                if (remainingMilliseconds > 3)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(100d, remainingMilliseconds - 1.5)), cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    if (boostedThread == 0 && OperatingSystem.IsWindows())
                    {
                        boostedThread = GetCurrentThread();
                        previousPriority = GetThreadPriority(boostedThread);
                        _ = SetThreadPriority(boostedThread, 2);
                    }
                    Thread.SpinWait(80);
                }
            }
        }
        finally
        {
            if (boostedThread != 0 && previousPriority != int.MaxValue)
                _ = SetThreadPriority(boostedThread, previousPriority);
        }
    }

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint periodMilliseconds);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint periodMilliseconds);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern int GetThreadPriority(nint thread);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadPriority(nint thread, int priority);
}
