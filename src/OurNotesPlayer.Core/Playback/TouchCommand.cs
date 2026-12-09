namespace OurNotesPlayer.Core.Playback;

public enum TouchCommandType
{
    Down,
    Move,
    Up,
}

public sealed record TouchCommand(
    double TimeSeconds,
    TouchCommandType Type,
    int PointerId,
    int X,
    int Y,
    int Pressure = 50);

public sealed record PlaybackPlan(
    IReadOnlyList<TouchCommand> Commands,
    IReadOnlyList<string> Warnings)
{
    public double FirstCommandSeconds => Commands.Count == 0 ? 0 : Commands.Min(command => command.TimeSeconds);
    public double DurationSeconds => Commands.Count == 0 ? 0 : Commands.Max(command => command.TimeSeconds);
}
