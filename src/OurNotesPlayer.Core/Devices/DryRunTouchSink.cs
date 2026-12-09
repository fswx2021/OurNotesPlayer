using OurNotesPlayer.Core.Playback;

namespace OurNotesPlayer.Core.Devices;

public sealed class DryRunTouchSink(Action<string>? log = null) : ITouchSink
{
    public string Name => "Dry run";

    public Task ConnectAsync(CancellationToken cancellationToken)
    {
        log?.Invoke("Dry-run touch sink ready; no device input will be sent.");
        return Task.CompletedTask;
    }

    public ValueTask SendBatchAsync(IReadOnlyList<TouchCommand> commands, CancellationToken cancellationToken)
    {
        if (commands.Count > 0)
        {
            log?.Invoke($"{commands[0].TimeSeconds,8:F3}s  {string.Join(" | ", commands.Select(Format))}");
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask ReleaseAllAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string Format(TouchCommand command) => $"{command.Type} p{command.PointerId} ({command.X},{command.Y})";
}
