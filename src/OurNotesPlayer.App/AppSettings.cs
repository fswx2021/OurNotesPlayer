using System.Text.Json;
using System.Text.Json.Serialization;

namespace OurNotesPlayer.App;

internal sealed record AppSettings
{
    public int SettingsVersion { get; init; } = 8;
    public int ScreenWidth { get; init; } = 1920;
    public int ScreenHeight { get; init; } = 1080;
    public decimal LaneLeft { get; init; } = 155.1m;
    public decimal LaneRight { get; init; } = 1764.6m;
    public decimal JudgmentY { get; init; } = 895.5m;
    public decimal TimingOffsetMilliseconds { get; init; }
    public decimal TrajectoryTimingOffsetMilliseconds { get; init; }
    public decimal StartDelayMilliseconds { get; init; } = 3000;
    public bool AutomaticStartEnabled { get; init; } = true;
    public decimal TapDurationMilliseconds { get; init; } = 35;
    public decimal FlickDurationMilliseconds { get; init; } = 30;
    public bool NaturalizationEnabled { get; init; }
    public decimal TimingJitterMilliseconds { get; init; } = 6;
    public decimal PositionJitterPercent { get; init; } = 10;
    public decimal GreatRatioPercent { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PositionJitterEnabled { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public decimal PositionJitterPixels { get; init; }
    public bool DryRun { get; init; } = true;

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OurNotesPlayer-OpenSource",
        "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var settings = File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllBytes(SettingsPath)) ?? new AppSettings()
                : new AppSettings();
            // Version 4 adds an explicit automatic-mode timing calibration. A positive
            // value delays playback, matching the manual-mode timing offset convention.
            // Old experimental visual-tuning properties are intentionally ignored.
            if (settings.SettingsVersion < 7)
            {
                settings = settings with
                {
                    TapDurationMilliseconds = 35,
                    FlickDurationMilliseconds = 30,
                };
            }
            return settings.SettingsVersion < 8
                ? settings with
                {
                    SettingsVersion = 8,
                    NaturalizationEnabled = settings.PositionJitterEnabled,
                    TimingJitterMilliseconds = 6,
                    PositionJitterPercent = Math.Clamp(settings.PositionJitterPixels / 0.64m, 0m, 25m),
                    GreatRatioPercent = 0,
                    PositionJitterEnabled = false,
                    PositionJitterPixels = 0,
                }
                : settings;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        var directory = Path.GetDirectoryName(SettingsPath)!;
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(SettingsPath, JsonSerializer.SerializeToUtf8Bytes(
            this with { SettingsVersion = 8, PositionJitterEnabled = false, PositionJitterPixels = 0 },
            new JsonSerializerOptions { WriteIndented = true }));
    }
}
