using OurNotesPlayer.Core.Catalog;
using OurNotesPlayer.Core.Charts;
using OurNotesPlayer.Core.Devices;
using OurNotesPlayer.Core.Importing;
using OurNotesPlayer.Core.Playback;
using System.Security.Cryptography;
using System.Text;

try
{
    if (args.Length > 2 || args.FirstOrDefault()?.StartsWith("--", StringComparison.Ordinal) == true ||
        (args.Length == 2 && !args[1].Equals("--probe-mumu", StringComparison.OrdinalIgnoreCase)))
    {
        Console.Error.WriteLine("Usage: OurNotesPlayer.SelfTest [<local-resource-directory> [--probe-mumu]]");
        return 2;
    }

    ValidateCorruptInputIsRejected();
    ValidatePositionJitter();
    ValidateReferencePlaybackPlanning();
    ValidateTouchCoordinateMapping();
    ValidateGameScoreConversion();
    ValidateLiveScoreConversion();
    await ValidateSelectedChartImportAsync();
    ValidateTrajectoryFit1920();
    Console.WriteLine("PASS: synthetic self-tests.");

    if (args.Length > 0)
    {
        var resourceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[0]));
        ValidateBundledResources(resourceRoot);
        if (args.Length == 2) await ProbeMuMuAsync(resourceRoot);
    }
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine("SELF-TEST FAILED");
    Console.Error.WriteLine(exception);
    return 1;
}

static void ValidateBundledResources(string resourceRoot)
{
    Console.WriteLine($"Resource root: {resourceRoot}");
    ValidateResourceManifest(resourceRoot);

    var songs = SongCatalog.Load(resourceRoot);
    Assert(songs.Count == 86, $"Expected 86 catalog songs, got {songs.Count}.");
    var chartIndex = ChartIndex.Build(resourceRoot);
    Assert(chartIndex.SongIds.Count == 87 && chartIndex.SongIds.Contains(112),
        "Expected the 86 catalog songs plus automatically imported song 112.");
    var overrides = ChartOverrides.Load(resourceRoot);
    var options = new PlaybackPlanOptions();

    var chartCount = 0;
    var recordCount = 0;
    var commandCount = 0;
    var kindCounts = new Dictionary<int, int>();
    var warningCounts = new Dictionary<string, int>();

    foreach (var songId in chartIndex.SongIds)
    {
        foreach (var difficulty in chartIndex.GetDifficulties(songId))
        {
            var chart = SsmcReader.Read(chartIndex.GetPath(songId, difficulty));
            var warnings = new List<string>();
            var adjustments = overrides.Resolve(songId, difficulty, chart, warnings);
            var plan = PlaybackPlanBuilder.Build(chart, options, adjustments, warnings);
            ValidatePlan(plan, $"song={songId}, difficulty={difficulty}");

            chartCount++;
            recordCount += chart.Notes.Count;
            commandCount += plan.Commands.Count;
            foreach (var note in chart.Notes) kindCounts[note.Kind] = kindCounts.GetValueOrDefault(note.Kind) + 1;
            foreach (var warning in plan.Warnings)
            {
                var key = warning.Split(" at record", StringSplitOptions.None)[0];
                warningCounts[key] = warningCounts.GetValueOrDefault(key) + 1;
            }
        }
    }

    Assert(chartCount == 348, $"Expected 348 charts, got {chartCount}.");
    Assert(recordCount >= 300_000, $"The bundled chart set is unexpectedly small ({recordCount} records).");
    Assert(kindCounts.Keys.All(kind => Enum.IsDefined(typeof(SsmcNoteKind), kind)), "Unknown note kinds were found.");

    Console.WriteLine($"PASS: {songs.Count} songs, {chartCount} charts, {recordCount} records, {commandCount} touch commands.");
    Console.WriteLine("Kinds: " + string.Join(", ", kindCounts.OrderBy(item => item.Key).Select(item => $"{item.Key}={item.Value}")));
    if (warningCounts.Count > 0)
    {
        Console.WriteLine("Planner warnings: " + string.Join(" | ", warningCounts.Select(item => $"{item.Key} ({item.Value})")));
    }
}

static void ValidatePlan(PlaybackPlan plan, string context)
{
    var active = new HashSet<int>();
    var history = new Queue<string>();
    var lastTime = double.NegativeInfinity;
    foreach (var command in plan.Commands)
    {
        var description = $"{command.TimeSeconds:F6} {command.Type} p{command.PointerId} ({command.X},{command.Y})";
        history.Enqueue(description);
        while (history.Count > 12) history.Dequeue();
        var trace = string.Join(" <- ", history);
        Assert(command.TimeSeconds + 0.000_001 >= lastTime, $"Commands are not time sorted ({context}).");
        Assert(command.X is >= 0 and < 1920, $"X is out of range: {command.X} ({context}).");
        Assert(command.Y is >= 0 and < 1080, $"Y is out of range: {command.Y} ({context}).");
        switch (command.Type)
        {
            case TouchCommandType.Down:
                Assert(active.Add(command.PointerId), $"Pointer {command.PointerId} went down twice at {command.TimeSeconds:F6}s ({context}). Trace: {trace}");
                break;
            case TouchCommandType.Move:
                Assert(active.Contains(command.PointerId), $"Pointer {command.PointerId} moved while up at {command.TimeSeconds:F6}s ({context}). Trace: {trace}");
                break;
            case TouchCommandType.Up:
                Assert(active.Remove(command.PointerId), $"Pointer {command.PointerId} went up while inactive at {command.TimeSeconds:F6}s ({context}). Trace: {trace}");
                break;
        }
        lastTime = command.TimeSeconds;
    }
    if (plan.Commands.Count > 0)
    {
        Assert(Math.Abs(plan.FirstCommandSeconds - plan.Commands.Min(command => command.TimeSeconds)) < 0.000_001,
            $"First command timestamp is incorrect ({context}).");
    }
    Assert(active.Count == 0, $"Plan finished with active pointers ({context}).");
}

static void ValidateCorruptInputIsRejected()
{
    var invalid = new byte[16];
    var rejected = false;
    try { SsmcReader.Read(invalid); }
    catch (InvalidDataException) { rejected = true; }
    Assert(rejected, "Corrupt SSMC input was accepted.");
}

static void ValidateReferencePlaybackPlanning()
{
    var chart = new SsmcChart(1,
    [
        new SsmcNote(0, 1.000, 0.20, 0.20, double.NaN, (int)SsmcNoteKind.Tap, -1, -1, -1),
        new SsmcNote(1, 1.040, 0.80, 0.20, double.NaN, (int)SsmcNoteKind.Tap, -1, -1, -1),
        new SsmcNote(2, 2.000, 0.30, 0.20, Math.PI / 2, (int)SsmcNoteKind.Flick, -1, -1, -1),
        new SsmcNote(3, 3.000, 0.20, 0.20, double.NaN, (int)SsmcNoteKind.SlideStart, -1, 4, 0),
        new SsmcNote(4, 4.000, 0.80, 0.20, double.NaN, (int)SsmcNoteKind.SlideEnd, 3, -1, 0),
        new SsmcNote(5, 4.000, 0.50, 0.20, double.NaN, (int)SsmcNoteKind.Tap, -1, -1, -1),
    ]);
    var plan = PlaybackPlanBuilder.Build(chart, new PlaybackPlanOptions());
    var tapDown = plan.Commands.Single(command => command.Type == TouchCommandType.Down && Math.Abs(command.TimeSeconds - 1.000) < 0.000_001);
    var tapUp = plan.Commands.Single(command => command.Type == TouchCommandType.Up && command.PointerId == tapDown.PointerId && command.TimeSeconds < 1.1);
    Assert(Math.Abs((tapUp.TimeSeconds - tapDown.TimeSeconds) * 1000 - 35) < 0.001,
        "Reference tap hold is not 35 ms.");
    var secondTap = plan.Commands.Single(command => command.Type == TouchCommandType.Down && Math.Abs(command.TimeSeconds - 1.040) < 0.000_001);
    Assert(secondTap.PointerId != tapDown.PointerId, "The 20 ms finger reuse gap was not enforced.");
    Assert(plan.Commands.Count(command => command.Type == TouchCommandType.Move && command.TimeSeconds > 2 && command.TimeSeconds <= 2.03) == 3,
        "Reference flick was not split into three movement steps.");
    var slideMoves = plan.Commands
        .Where(command => command.Type == TouchCommandType.Move && command.TimeSeconds >= 3 && command.TimeSeconds < 3.97)
        .OrderBy(command => command.TimeSeconds)
        .ToArray();
    Assert(slideMoves.Length > 100, "Long slide was not sampled at the reference cadence.");
    Assert(slideMoves.Zip(slideMoves.Skip(1), (left, right) => right.TimeSeconds - left.TimeSeconds).Max() <= 0.008_01,
        "Long slide contains a movement gap larger than 8 ms.");
    Assert(plan.Commands.Any(command => command.Type == TouchCommandType.Up && Math.Abs(command.TimeSeconds - 3.980) < 0.000_001),
        "Slide handover was not released 20 ms before the simultaneous next press.");
    Console.WriteLine("Reference playback planning: 35 ms taps, stepped flicks, 8 ms slides, handover and finger gap verified.");
}

static void ValidatePositionJitter()
{
    var chart = new SsmcChart(1,
    [
        new SsmcNote(0, 1.0, 0.50, 0, double.NaN, (int)SsmcNoteKind.Tap, -1, -1, -1),
        new SsmcNote(1, 2.0, 0.40, 0, Math.PI / 2, (int)SsmcNoteKind.Flick, -1, -1, -1),
        new SsmcNote(2, 3.0, 0.30, 0, double.NaN, (int)SsmcNoteKind.SlideStart, -1, 3, 0),
        new SsmcNote(3, 3.5, 0.50, 0, double.NaN, (int)SsmcNoteKind.SlidePoint, 2, 4, 0),
        new SsmcNote(4, 4.0, 0.70, 0, double.NaN, (int)SsmcNoteKind.SlideEnd, 3, -1, 0),
    ]);

    var baseline = PlaybackPlanBuilder.Build(chart, new PlaybackPlanOptions());
    var disabled = PlaybackPlanBuilder.Build(chart, new PlaybackPlanOptions
    {
        PositionJitterEnabled = false,
        PositionJitterPixels = 10_000,
        PositionJitterSeed = 12345,
    });
    Assert(baseline.Commands.SequenceEqual(disabled.Commands), "Disabled position jitter changed the playback plan.");

    var jitterOptions = new PlaybackPlanOptions
    {
        PositionJitterEnabled = true,
        PositionJitterPixels = 10_000, // Deliberately exceeds the public hard limit.
        PositionJitterSeed = 12345,
    };
    var jittered = PlaybackPlanBuilder.Build(chart, jitterOptions);
    var repeated = PlaybackPlanBuilder.Build(chart, jitterOptions);
    var unseeded = PlaybackPlanBuilder.Build(chart, jitterOptions with { PositionJitterSeed = null });
    Assert(jittered.Commands.SequenceEqual(repeated.Commands), "A fixed jitter seed was not reproducible.");
    Assert(unseeded.Commands.Count == baseline.Commands.Count, "Unseeded position jitter failed to build a complete plan.");
    Assert(jittered.Commands.Count == baseline.Commands.Count, "Position jitter changed the command count.");

    var activeOffsets = new Dictionary<int, (int X, int Y)>();
    for (var index = 0; index < baseline.Commands.Count; index++)
    {
        var original = baseline.Commands[index];
        var changed = jittered.Commands[index];
        Assert(changed.TimeSeconds == original.TimeSeconds && changed.Type == original.Type && changed.PointerId == original.PointerId,
            "Position jitter changed command timing, type, or pointer assignment.");

        var offset = (changed.X - original.X, changed.Y - original.Y);
        Assert(Math.Abs(offset.Item1) <= PlaybackPlanOptions.MaxPositionJitterPixels,
            $"Horizontal jitter exceeded the hard limit: {offset.Item1}px.");
        Assert(Math.Abs(offset.Item2) <= PlaybackPlanOptions.MaxVerticalPositionJitterPixels,
            $"Vertical jitter exceeded the hard limit: {offset.Item2}px.");

        if (changed.Type == TouchCommandType.Down)
        {
            activeOffsets[changed.PointerId] = offset;
        }
        else
        {
            Assert(activeOffsets.TryGetValue(changed.PointerId, out var gestureOffset) && gestureOffset == offset,
                "Commands within one gesture did not share a continuous offset.");
            if (changed.Type == TouchCommandType.Up) activeOffsets.Remove(changed.PointerId);
        }
    }
    Assert(activeOffsets.Count == 0, "Jitter continuity test finished with active gestures.");
    Console.WriteLine("Position jitter: disabled mode, deterministic seed, continuity, and hard limits verified.");
}

static void ValidateTouchCoordinateMapping()
{
    const int displayWidth = 1920;
    const int displayHeight = 1080;
    const int rawMaxX = 1079;
    const int rawMaxY = 1919;

    Assert(TouchCoordinateMapper.Map(0, 0, displayWidth, displayHeight, rawMaxX, rawMaxY, 1) == (rawMaxX, 0),
        "Rotation 90 did not map the logical top-left corner correctly.");
    Assert(TouchCoordinateMapper.Map(displayWidth - 1, 0, displayWidth, displayHeight, rawMaxX, rawMaxY, 1) == (rawMaxX, rawMaxY),
        "Rotation 90 did not map the logical top-right corner correctly.");
    Assert(TouchCoordinateMapper.Map(0, displayHeight - 1, displayWidth, displayHeight, rawMaxX, rawMaxY, 1) == (0, 0),
        "Rotation 90 did not map the logical bottom-left corner correctly.");
    Assert(TouchCoordinateMapper.Map(displayWidth - 1, displayHeight - 1, displayWidth, displayHeight, rawMaxX, rawMaxY, 1) == (0, rawMaxY),
        "Rotation 90 did not map the logical bottom-right corner correctly.");

    Assert(TouchCoordinateMapper.Map(0, 0, displayWidth, displayHeight, 1919, 1079, 0) == (0, 0),
        "Rotation 0 changed the logical top-left corner.");
    Assert(TouchCoordinateMapper.Map(displayWidth - 1, displayHeight - 1, displayWidth, displayHeight, 1919, 1079, 0) == (1919, 1079),
        "Rotation 0 did not cover the complete raw touch range.");
    Console.WriteLine("Touch mapping: native and MuMu 90-degree rotations cover all four display corners.");
}

static void ValidateGameScoreConversion()
{
    const string json = """
        {
          "score": {
            "events": { "bpm": [ { "t": 0, "bpm": 120 }, { "t": 480, "bpm": 60 } ] },
            "notes": [
              { "type": "tap", "t": 0, "pos": 0, "size": 6 },
              { "type": "flick", "t": 480, "pos": 12, "size": 6, "dir": "left" },
              { "type": "long", "node": [
                { "t": 960, "pos": 3, "size": 6 },
                { "t": 1200, "pos": "auto", "visible": false },
                { "t": 1440, "pos": 15, "size": 6, "type": "flick", "dir": "up", "ease": "out" }
              ] },
              { "type": "guide", "node": [ { "t": 0, "pos": 0, "size": 6 }, { "t": 480, "pos": 6, "size": 6 } ] }
            ]
          }
        }
        """;

    var converted = GameScoreConverter.Convert(Encoding.UTF8.GetBytes(json));
    var chart = SsmcReader.Read(converted.SsmcBytes);
    Assert(converted.PlayableObjects == 3, "Game-score converter did not filter guide objects correctly.");
    Assert(chart.Notes.Count == 17, $"Unexpected converted SSMC record count: {chart.Notes.Count}.");
    Assert(chart.Notes[0].Kind == (int)SsmcNoteKind.Tap && chart.Notes[0].TimeSeconds == 0,
        "Converted tap is incorrect.");
    Assert(chart.Notes[1].Kind == (int)SsmcNoteKind.Flick && Math.Abs(chart.Notes[1].TimeSeconds - 0.5) < 0.000_001,
        "Converted flick or BPM timing is incorrect.");
    var firstSlide = chart.Notes[2];
    var lastSlide = chart.Notes[^1];
    Assert(firstSlide.Kind == (int)SsmcNoteKind.SlideStart && Math.Abs(firstSlide.TimeSeconds - 1.5) < 0.000_001,
        "Converted slide start is incorrect.");
    Assert(lastSlide.Kind == (int)SsmcNoteKind.DirectionalSlideEnd && Math.Abs(lastSlide.TimeSeconds - 2.5) < 0.000_001,
        "Converted directional slide end is incorrect.");
    Assert(Math.Abs(lastSlide.DirectionRadians - Math.PI / 2) < 0.000_001,
        "Converted slide direction is incorrect.");

    var target = ChartIndex.GetTargetPath(Path.GetTempPath(), 112, "expert");
    Assert(target.EndsWith(Path.Combine("musicscore120", "112", "112_expert.ssmc"), StringComparison.OrdinalIgnoreCase),
        "Imported chart target grouping is incorrect.");
    Console.WriteLine("Game score conversion: BPM changes, automatic nodes, easing, guides, graph links, and target layout verified.");
}

static void ValidateLiveScoreConversion()
{
    const string json = """
        {
          "format": "nnnotes.live-score/1",
          "judgementNoteCount": 4,
          "tickSegments": { "bpm": [ { "startTick": 0, "startTimeMs": 0, "bpm": 120 } ] },
          "notes": [
            { "id": 1, "tick": 0, "timeMs": 0, "laneStartFloat": 0, "laneEndFloat": 5, "judgement": true, "opName": "Normal", "direction": "Normal" },
            { "id": 2, "tick": 480, "timeMs": 500, "laneStartFloat": 6, "laneEndFloat": 11, "judgement": true, "opName": "Flick", "flick": true, "direction": "Normal" },
            { "id": 3, "tick": 960, "timeMs": 1000, "laneStartFloat": 0, "laneEndFloat": 5, "judgement": true, "opName": "SlideBegin", "lineEase": "EaseIn", "lineEaseR": "EaseOut" },
            { "id": 4, "tick": 1440, "timeMs": 1500, "laneStartFloat": 12, "laneEndFloat": 17, "judgement": true, "opName": "SlideEndFlick", "flick": true, "direction": "Left" },
            { "id": 5, "tick": 0, "timeMs": 0, "laneStartFloat": 0, "laneEndFloat": 5, "judgement": true, "opName": "GuideBegin" },
            { "id": 6, "tick": 480, "timeMs": 500, "laneStartFloat": 6, "laneEndFloat": 11, "judgement": false, "opName": "GuideEnd" }
          ],
          "lines": [
            { "lineId": 1, "type": "long", "noteIds": [3, 4], "comboIds": [] },
            { "lineId": 2, "type": "guide", "noteIds": [5, 6], "comboIds": [] }
          ]
        }
        """;

    var converted = LiveScoreConverter.Convert(Encoding.UTF8.GetBytes(json));
    var chart = SsmcReader.Read(converted.SsmcBytes);
    Assert(converted.PlayableObjects == 4, "Live-score converter did not retain point notes, a long note, and a judged guide.");
    Assert(chart.Notes.Count == 18, $"Unexpected live-score SSMC record count: {chart.Notes.Count}.");
    Assert(chart.Notes[1].Kind == (int)SsmcNoteKind.Flick &&
           Math.Abs(chart.Notes[1].DirectionRadians - Math.PI / 2) < 0.000_001,
        "A Normal-direction site flick did not default to an upward gesture.");
    var directionalEnd = chart.Notes.Single(note => note.Kind == (int)SsmcNoteKind.DirectionalSlideEnd);
    Assert(Math.Abs(directionalEnd.DirectionRadians - Math.PI) < 0.000_001,
        "The directional end of a site long note was not preserved.");
    Assert(chart.Notes.Count(note => note.Kind == (int)SsmcNoteKind.SlideStart) == 2,
        "A judged guide line was not converted to a held local path.");
    Console.WriteLine("Chart-site live-score conversion: point notes, flick directions, long paths, and judged guides verified.");
}

static async Task ValidateSelectedChartImportAsync()
{
    const string score = """
        {
          "format":"nnnotes.live-score/1",
          "tickSegments":{"bpm":[{"startTick":0,"startTimeMs":0,"bpm":120}]},
          "notes":[{"id":1,"tick":480,"timeMs":500,"laneStartFloat":0,"laneEndFloat":5,
                    "judgement":true,"opName":"Normal","direction":"Normal"}],
          "lines":[]
        }
        """;
    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(score))).ToLowerInvariant();
    var assetPath = $"assets/{hash}.json";
    var endpoint = "https://chart-test.example/";
    var responses = new Dictionary<string, string>
    {
        ["charts.json"] = """
            {"format":2,"charts":[
              {"musicId":100001,"difficulty":"easy","title":"Example One","manifest":"selected.json"},
              {"musicId":100002,"difficulty":"hard","title":"Example Two","manifest":"unselected.json"}
            ]}
            """,
        ["selected.json"] = $$"""
            {
              "format":2,"inputs":"v1",
              "files":{
                "score/sample.notes.json":{"asset":"{{assetPath}}"}
              }
            }
            """,
        [assetPath] = score,
    };
    using var handler = new ChartSiteTestHandler(responses);
    using var client = new HttpClient(handler);
    var root = Directory.CreateTempSubdirectory("ournotes-chart-test-");
    try
    {
        Assert(SongCatalog.Load(root.FullName).Count == 0, "A clean checkout should start with an empty catalog.");
        var metadata = await ChartSiteImporter.ScanAndImportAsync(root.FullName, client: client, baseUrl: endpoint);
        Assert(metadata.Listed == 2 && handler.Requests.SequenceEqual(new[] { "charts.json" }),
            "Refreshing the catalog must not fetch chart manifests or assets.");
        Assert(ImportedSongCatalog.Load(root.FullName).Count == 2 && ChartIndex.Build(root.FullName).SongIds.Count == 0,
            "Refreshing the catalog must make songs selectable without creating charts.");

        handler.Requests.Clear();
        var selection = (100001, "easy");
        var result = await ChartSiteImporter.ScanAndImportAsync(root.FullName, selection, client: client, baseUrl: endpoint);
        Assert(result.Added == 1 && result.Errors.Count == 0, "The selected chart should download successfully.");
        Assert(handler.Requests.SequenceEqual(new[] { "charts.json", "selected.json", assetPath }),
            "Downloading one chart must not fetch other charts.");
        var index = ChartIndex.Build(root.FullName);
        Assert(index.SongIds.SequenceEqual(new[] { 1 }) && SsmcReader.Read(index.GetPath(1, "easy")).Notes.Count == 1,
            "The downloaded chart should be immediately available for preview.");
        Assert(File.Exists(ChartSiteImporter.GetRawChartPath(root.FullName, selection.Item1, selection.Item2)),
            "The downloaded original score should be available for automatic playback.");

        handler.Requests.Clear();
        var unchanged = await ChartSiteImporter.ScanAndImportAsync(root.FullName, selection, client: client, baseUrl: endpoint);
        Assert(unchanged.Unchanged == 1 && handler.Requests.SequenceEqual(new[] { "charts.json", "selected.json" }),
            "An unchanged local chart must not download its asset again.");
        Console.WriteLine("Chart-site import: metadata-only refresh, selected chart, and revision cache verified.");
    }
    finally
    {
        root.Delete(recursive: true);
    }
}

static void ValidateTrajectoryFit1920()
{
    var chart = new SsmcChart(1,
    [
        new SsmcNote(0, 1.25, 0.5, 0.25, double.NaN, (int)SsmcNoteKind.Tap, -1, -1, -1),
    ]);
    var tracker = new TrajectorySynchronizer(chart, TrajectorySyncSettings.ReferenceProfile(1920, 1080));
    var tracking = tracker.TrackingRectangle;
    Assert(Math.Abs(tracker.FirstNoteSeconds - 1.25) < 0.000_001,
        "1920x1080 tracker selected the wrong first note timestamp.");
    Assert(tracking.X >= 0 && tracking.Y >= 0 && tracking.Width > 0 && tracking.Height > 20 &&
           tracking.X + tracking.Width <= 1920 && tracking.Y + tracking.Height < 856.1,
        $"1920x1080 tracking rectangle is invalid: {tracking}.");

    const double judgmentY = 895.5;
    const double horizonY = -0.0526 * 1080;
    const double tau = 0.835;
    const double arrival = 12.345;
    var samples = new List<(double TimeSeconds, double Y)>();
    for (var frame = 0; frame < 80; frame++)
    {
        var time = arrival - 1.45 + frame / 60d + Math.Sin(frame * 0.71) * 0.001;
        if (time >= arrival - 0.12) break;
        var y = horizonY + (judgmentY - horizonY) * Math.Exp(-(arrival - time) / tau) + Math.Sin(frame * 0.37) * 0.18;
        samples.Add((time, y));
    }

    var fit = TrajectorySynchronizer.FitArrival(samples, judgmentY, horizonY, tau, 0.03);
    Assert(Math.Abs(fit.ArrivalSeconds - arrival) < 0.003,
        $"1920x1080 trajectory arrival error was {(fit.ArrivalSeconds - arrival) * 1000:F2} ms.");
    Assert(Math.Abs(fit.TauSeconds / tau - 1) < 0.02,
        $"1920x1080 trajectory tau was {fit.TauSeconds:F4}s instead of {tau:F4}s.");
    Assert(fit.RmsMilliseconds < 3,
        $"1920x1080 trajectory fit RMS was unexpectedly high: {fit.RmsMilliseconds:F2} ms.");
    Console.WriteLine($"Trajectory fit at 1920x1080: arrival error {(fit.ArrivalSeconds - arrival) * 1000:+0.00;-0.00;0.00} ms, tau {fit.TauSeconds:F3}s, RMS {fit.RmsMilliseconds:F2} ms.");
}

static async Task ProbeMuMuAsync(string resourceRoot)
{
    var managerPath = MuMuManagerClient.FindRunningInstallation();
    Assert(managerPath is not null, "A running MuMuManager installation was not found.");
    var manager = new MuMuManagerClient(managerPath!);
    var instance = (await manager.GetInstancesAsync()).FirstOrDefault(value => value.IsRunning);
    Assert(instance is not null, "No fully started MuMu instance was reported by MuMuManager.");

    var adbPath = Path.Combine(resourceRoot, "adb", "adb.exe");
    var adb = new AdbClient(adbPath);
    var connectResult = await adb.ConnectAsync(instance!.Serial);
    Assert(!connectResult.Contains("failed", StringComparison.OrdinalIgnoreCase), $"ADB failed to connect: {connectResult}");
    var devices = await adb.ListDevicesAsync();
    Assert(devices.Any(device => device.Serial.Equals(instance.Serial, StringComparison.OrdinalIgnoreCase) && device.State == "device"),
        $"Connected MuMu device {instance.Serial} was not online in adb devices.");

    var deviceAdb = new AdbClient(adbPath, instance.Serial);
    var screen = (await deviceAdb.GetScreenSizeAsync()).AsLandscape();
    await using var touch = new MinitouchTouchSink(deviceAdb, resourceRoot, screen.Width, screen.Height);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
    await touch.ConnectAsync(timeout.Token);
    using var renderer = MuMuRendererClient.Connect(managerPath!, instance.Index, MuMuManagerClient.GamePackage);
    var firstFrame = renderer.Capture().ToArray();
    await Task.Delay(40, timeout.Token);
    var secondFrame = renderer.Capture().ToArray();
    var changedSamples = 0;
    for (var offset = 0; offset < secondFrame.Length; offset += 32)
        if (secondFrame[offset] != firstFrame[offset]) changedSamples++;
    Console.WriteLine($"MuMu probe: instance {instance.Index}, Android {instance.AndroidVersion}, {instance.Serial}, " +
                      $"ADB {screen.Width}x{screen.Height}, renderer {renderer.Width}x{renderer.Height}, " +
                      $"sample changes {changedSamples}, minitouch OK.");
}

static void ValidateResourceManifest(string resourceRoot)
{
    var manifestPath = Path.Combine(resourceRoot, "manifest.sha256");
    Assert(File.Exists(manifestPath), "Bundled resource manifest is missing.");
    var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var line in File.ReadLines(manifestPath).Where(line => !string.IsNullOrWhiteSpace(line)))
    {
        Assert(line.Length > 66 && line[64] == ' ' && line[65] == ' ', $"Invalid manifest line: {line}");
        var expectedHash = line[..64];
        var relative = line[66..].Replace('/', Path.DirectorySeparatorChar);
        var path = Path.GetFullPath(Path.Combine(resourceRoot, relative));
        Assert(path.StartsWith(Path.GetFullPath(resourceRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), $"Manifest path escapes resource root: {relative}");
        Assert(File.Exists(path), $"Manifest resource is missing: {relative}");
        var actualHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        Assert(actualHash == expectedHash, $"Resource hash mismatch: {relative}");
        expected.Add(Path.GetFullPath(path));
    }

    var actual = Directory.EnumerateFiles(resourceRoot, "*", SearchOption.AllDirectories)
        .Select(Path.GetFullPath)
        .Where(path => !path.Equals(Path.GetFullPath(manifestPath), StringComparison.OrdinalIgnoreCase))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    Assert(expected.SetEquals(actual), "Resource manifest does not exactly cover the bundled resource tree.");
    Console.WriteLine($"Manifest: {expected.Count} bundled files verified by SHA-256.");
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class ChartSiteTestHandler(IReadOnlyDictionary<string, string> responses) : HttpMessageHandler
{
    public List<string> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath.TrimStart('/');
        Requests.Add(path);
        var response = responses.TryGetValue(path, out var body)
            ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) }
            : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        return Task.FromResult(response);
    }
}
