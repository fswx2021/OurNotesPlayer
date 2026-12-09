using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace OurNotesPlayer.Core.Devices;

public sealed record MuMuInstance(
    int Index,
    string Name,
    string AdbHost,
    int AdbPort,
    string AndroidVersion,
    bool IsRunning)
{
    public string Serial => $"{AdbHost}:{AdbPort}";
}

public sealed class MuMuManagerClient(string executablePath)
{
    public const string GamePackage = "com.bilibili.sirius.official";

    public string ExecutablePath { get; } = Path.GetFullPath(executablePath);

    public static string? FindRunningInstallation()
    {
        foreach (var processName in new[] { "MuMuNxMain", "MuMuPlayer", "NemuPlayer" })
        {
            foreach (var process in Process.GetProcessesByName(processName))
            {
                using (process)
                {
                    try
                    {
                        var executable = process.MainModule?.FileName;
                        if (string.IsNullOrWhiteSpace(executable)) continue;
                        var directory = Path.GetDirectoryName(executable)!;
                        foreach (var candidate in CandidatePaths(directory))
                        {
                            if (File.Exists(candidate)) return candidate;
                        }
                    }
                    catch
                    {
                        // Some process paths are protected. Continue with other instances.
                    }
                }
            }
        }

        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        }.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            foreach (var relative in new[]
            {
                @"Netease\MuMuPlayer-12.0\nx_main\MuMuManager.exe",
                @"MuMuPlayer-12.0\nx_main\MuMuManager.exe",
                @"Nemu\MuMuPlayer-12.0\nx_main\MuMuManager.exe",
            })
            {
                var candidate = Path.Combine(root, relative);
                if (File.Exists(candidate)) return candidate;
            }
        }

        return null;
    }

    public async Task<IReadOnlyList<MuMuInstance>> GetInstancesAsync(CancellationToken cancellationToken = default)
    {
        var output = await RunAsync(["info", "--vmindex", "all"], cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(output);
        var instances = new List<MuMuInstance>();
        foreach (var property in document.RootElement.EnumerateObject())
        {
            var value = property.Value;
            var index = value.TryGetProperty("index", out var indexElement) && int.TryParse(indexElement.GetString(), out var parsed)
                ? parsed
                : int.TryParse(property.Name, out parsed) ? parsed : -1;
            var host = GetString(value, "adb_host_ip");
            var port = value.TryGetProperty("adb_port", out var portElement) ? portElement.GetInt32() : 0;
            var processStarted = value.TryGetProperty("is_process_started", out var processElement) && processElement.GetBoolean();
            var androidStarted = value.TryGetProperty("is_android_started", out var androidElement) && androidElement.GetBoolean();
            instances.Add(new MuMuInstance(
                index,
                GetString(value, "name"),
                host,
                port,
                GetString(value, "android_version"),
                processStarted && androidStarted && host.Length > 0 && port > 0));
        }
        return instances.OrderBy(instance => instance.Index).ToArray();
    }

    private static IEnumerable<string> CandidatePaths(string executableDirectory)
    {
        yield return Path.Combine(executableDirectory, "MuMuManager.exe");
        var parent = Directory.GetParent(executableDirectory)?.FullName;
        if (parent is not null) yield return Path.Combine(parent, "nx_main", "MuMuManager.exe");
    }

    private async Task<string> RunAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        if (!File.Exists(ExecutablePath)) throw new FileNotFoundException("MuMuManager.exe was not found.", ExecutablePath);
        var startInfo = new ProcessStartInfo
        {
            FileName = ExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start MuMuManager.exe.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        if (process.ExitCode != 0) throw new InvalidOperationException($"MuMuManager exited with code {process.ExitCode}: {stderr.Trim()}");
        return stdout.Trim();
    }

    private static string GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) ? value.GetString() ?? string.Empty : string.Empty;
}
