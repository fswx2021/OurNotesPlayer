using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace OurNotesPlayer.Core.Devices;

public sealed record AdbDevice(string Serial, string State, string Description)
{
    public override string ToString() => string.IsNullOrWhiteSpace(Description) ? $"{Serial} ({State})" : $"{Description} — {Serial}";
}

public sealed record AndroidScreenSize(int Width, int Height)
{
    public AndroidScreenSize AsLandscape() => Width >= Height ? this : new AndroidScreenSize(Height, Width);
}

public sealed class AdbClient(string adbPath, string? serial = null)
{
    public string AdbPath { get; } = Path.GetFullPath(adbPath);
    public string? Serial { get; } = serial;

    public async Task<IReadOnlyList<AdbDevice>> ListDevicesAsync(CancellationToken cancellationToken = default)
    {
        var output = await RunAsync(["devices", "-l"], cancellationToken).ConfigureAwait(false);
        return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .SkipWhile(line => line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase))
            .Select(ParseDevice)
            .Where(device => device is not null)
            .Cast<AdbDevice>()
            .ToArray();
    }

    public Task<string> ConnectAsync(string serial, CancellationToken cancellationToken = default) =>
        RunAsync(["connect", serial], cancellationToken);

    public async Task<AndroidScreenSize> GetScreenSizeAsync(CancellationToken cancellationToken = default)
    {
        var output = await RunForDeviceAsync(["shell", "wm", "size"], cancellationToken).ConfigureAwait(false);
        var matches = Regex.Matches(output, @"(?<width>\d+)x(?<height>\d+)");
        if (matches.Count == 0) throw new InvalidDataException($"Unable to parse Android screen size: {output}");
        var match = matches[^1]; // wm size prints override after physical size when one is configured.
        return new AndroidScreenSize(
            int.Parse(match.Groups["width"].Value),
            int.Parse(match.Groups["height"].Value));
    }

    public async Task<int> GetSurfaceOrientationAsync(CancellationToken cancellationToken = default)
    {
        var output = await RunForDeviceAsync(["shell", "dumpsys", "input"], cancellationToken).ConfigureAwait(false);
        var match = Regex.Match(output, @"SurfaceOrientation:\s*(?<orientation>[0-3])", RegexOptions.IgnoreCase);
        if (!match.Success)
        {
            throw new InvalidDataException("Unable to read Android surface orientation from dumpsys input.");
        }
        return int.Parse(match.Groups["orientation"].Value);
    }

    public Task<string> RunForDeviceAsync(IEnumerable<string> arguments, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(Serial)) throw new InvalidOperationException("A device serial is required.");
        return RunAsync(["-s", Serial, .. arguments], cancellationToken);
    }

    public async Task PullFileAsync(string remotePath, string localPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        var fullLocalPath = Path.GetFullPath(localPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullLocalPath)!);
        _ = await RunForDeviceAsync(["pull", remotePath, fullLocalPath], cancellationToken).ConfigureAwait(false);
        if (!File.Exists(fullLocalPath) || new FileInfo(fullLocalPath).Length == 0)
        {
            throw new IOException($"adb pull did not create a usable local file: {Path.GetFileName(fullLocalPath)}");
        }
    }

    public async Task<byte[]> CaptureScreenshotPngAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(Serial)) throw new InvalidOperationException("A device serial is required.");

        using var process = Start(["-s", Serial, "exec-out", "screencap", "-p"]);
        using var registration = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Cancellation is best-effort; WaitForExitAsync reports the original token.
            }
        });
        await using var output = new MemoryStream();
        var copyTask = process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        await copyTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"adb screencap exited with code {process.ExitCode}: {stderr.Trim()}");
        }
        if (output.Length < 8)
        {
            throw new InvalidDataException("adb screencap returned an empty or truncated PNG.");
        }
        return output.ToArray();
    }

    public Process StartForDevice(IEnumerable<string> arguments)
    {
        if (string.IsNullOrWhiteSpace(Serial)) throw new InvalidOperationException("A device serial is required.");
        return Start(["-s", Serial, .. arguments]);
    }

    public async Task<string> RunAsync(IEnumerable<string> arguments, CancellationToken cancellationToken = default)
    {
        using var process = Start(arguments);
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"adb exited with code {process.ExitCode}: {stderr.Trim()}");
        }
        return stdout.Trim();
    }

    private Process Start(IEnumerable<string> arguments)
    {
        if (!File.Exists(AdbPath)) throw new FileNotFoundException("adb.exe was not found.", AdbPath);
        var startInfo = new ProcessStartInfo
        {
            FileName = AdbPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        return Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start adb.");
    }

    private static AdbDevice? ParseDevice(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        var description = parts.FirstOrDefault(part => part.StartsWith("model:", StringComparison.Ordinal))?[6..].Replace('_', ' ') ?? string.Empty;
        return new AdbDevice(parts[0], parts[1], description);
    }
}
