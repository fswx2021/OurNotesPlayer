using OurNotesPlayer.Core.Playback;

namespace OurNotesPlayer.Core.Devices;

public interface ITouchSink : IAsyncDisposable
{
    string Name { get; }
    Task ConnectAsync(CancellationToken cancellationToken);
    ValueTask SendBatchAsync(IReadOnlyList<TouchCommand> commands, CancellationToken cancellationToken);
    ValueTask ReleaseAllAsync(CancellationToken cancellationToken);
}
