using System.Diagnostics;
using System.Globalization;

namespace OurNotesPlayer.App;

internal static class ReferencePlaybackEngine
{
    public static async Task PlayAsync(
        string resourceRoot,
        string managerExecutable,
        int instanceIndex,
        string adbPath,
        string adbSerial,
        int musicId,
        string difficulty,
        string title,
        double offsetMilliseconds,
        double timingJitterMilliseconds,
        double positionJitter,
        double greatRatio,
        double tapHoldMilliseconds,
        double flickDurationMilliseconds,
        Action<string> log,
        Action ready,
        CancellationToken cancellationToken)
    {
        var coreRoot = Path.Combine(resourceRoot, "reference-core");
        var bundledPython = Path.Combine(coreRoot, "python", "python.exe");
        var configuredPython = Environment.GetEnvironmentVariable("OURNOTES_PYTHON");
        var python = !string.IsNullOrWhiteSpace(configuredPython) ? configuredPython
            : File.Exists(bundledPython) ? bundledPython : "python";
        var worker = Path.Combine(coreRoot, "worker.py");
        var chart = Path.Combine(resourceRoot, "live-score", $"{musicId}_{difficulty.ToLowerInvariant()}.json");
        if (!File.Exists(worker)) throw new FileNotFoundException("内置参考核心启动器缺失。", worker);
        if (!File.Exists(Path.Combine(coreRoot, "ournotes_auto", "__init__.py")))
            throw new DirectoryNotFoundException("请按 README 将 OurNotes-Auto v0.1.3 的 ournotes_auto 源码放入 resources/reference-core。");
        if (!File.Exists(chart))
            throw new FileNotFoundException("该谱面缺少原始 live-score JSON；请点击“下载选中谱面”后重试。", chart);

        var managerDirectory = Path.GetDirectoryName(Path.GetFullPath(managerExecutable))!;
        var mumuRoot = Directory.GetParent(managerDirectory)?.FullName ?? managerDirectory;
        var start = new ProcessStartInfo
        {
            FileName = python,
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        start.Environment["PYTHONUTF8"] = "1";
        start.Environment["PYTHONUNBUFFERED"] = "1";
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        Add(start, worker, "--chart", chart, "--music-id", musicId.ToString(CultureInfo.InvariantCulture),
            "--difficulty", difficulty, "--title", title, "--mumu-path", mumuRoot,
            "--instance", instanceIndex.ToString(CultureInfo.InvariantCulture), "--adb-path", adbPath,
            "--adb-serial", adbSerial, "--offset-ms", offsetMilliseconds.ToString(CultureInfo.InvariantCulture),
            "--jitter-ms", timingJitterMilliseconds.ToString(CultureInfo.InvariantCulture),
            "--position-jitter", positionJitter.ToString(CultureInfo.InvariantCulture),
            "--great-ratio", greatRatio.ToString(CultureInfo.InvariantCulture),
            "--tap-hold-ms", tapHoldMilliseconds.ToString(CultureInfo.InvariantCulture),
            "--flick-duration-ms", flickDurationMilliseconds.ToString(CultureInfo.InvariantCulture));

        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动内置参考核心。");
        using var cancellationRegistration = cancellationToken.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { }
        });

        var errors = new Queue<string>();
        var stdout = ReadLinesAsync(process.StandardOutput, line =>
        {
            if (line.StartsWith("REFERENCE_READY", StringComparison.Ordinal)) ready();
            log(Translate(line));
        });
        var stderr = ReadLinesAsync(process.StandardError, line =>
        {
            lock (errors)
            {
                errors.Enqueue(line);
                while (errors.Count > 12) errors.Dequeue();
            }
            log($"参考核心：{line}");
        });

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            string detail;
            lock (errors) detail = string.Join(" | ", errors.Where(line => !string.IsNullOrWhiteSpace(line)).TakeLast(4));
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail)
                ? $"参考核心退出（{process.ExitCode}）。"
                : $"参考核心退出（{process.ExitCode}）：{detail}");
        }
    }

    private static void Add(ProcessStartInfo start, params string[] arguments)
    {
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
    }

    private static async Task ReadLinesAsync(StreamReader reader, Action<string> receive)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line)) receive(line.Trim());
        }
    }

    private static string Translate(string line)
    {
        if (line.StartsWith("REFERENCE_CHART", StringComparison.Ordinal)) return $"参考核心已完整解析原始谱面：{line[16..].Trim()}";
        if (line.StartsWith("REFERENCE_READY", StringComparison.Ordinal)) return $"参考核心已就绪，现在可以切回游戏并正常开始歌曲。{line[15..].Trim()}";
        if (line.StartsWith("REFERENCE_DONE", StringComparison.Ordinal)) return $"参考核心演奏完成：{line[14..].Trim()}";
        return $"参考核心：{line}";
    }
}
