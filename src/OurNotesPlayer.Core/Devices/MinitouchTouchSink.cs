using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OurNotesPlayer.Core.Playback;

namespace OurNotesPlayer.Core.Devices;

public sealed class MinitouchTouchSink : ITouchSink
{
    private readonly AdbClient _adb;
    private readonly string _resourceRoot;
    private readonly int _screenWidth;
    private readonly int _screenHeight;
    private readonly Action<string>? _log;
    private readonly HashSet<int> _activePointers = [];
    private Process? _remoteProcess;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private int _maxX;
    private int _maxY;
    private int _maxPressure;
    private int _port;
    private int _surfaceOrientation;

    public MinitouchTouchSink(AdbClient adb, string resourceRoot, int screenWidth, int screenHeight, Action<string>? log = null)
    {
        _adb = adb;
        _resourceRoot = resourceRoot;
        _screenWidth = screenWidth;
        _screenHeight = screenHeight;
        _log = log;
    }

    public string Name => "ADB minitouch";

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (_stream is not null) return;

        var state = await _adb.RunForDeviceAsync(["get-state"], cancellationToken).ConfigureAwait(false);
        if (!state.Equals("device", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Device is not online: {state}");
        }

        var abi = (await _adb.RunForDeviceAsync(["shell", "getprop", "ro.product.cpu.abi"], cancellationToken).ConfigureAwait(false)).Trim();
        _surfaceOrientation = await _adb.GetSurfaceOrientationAsync(cancellationToken).ConfigureAwait(false);
        var binary = ResolveBinary(abi);
        const string remote = "/data/local/tmp/ournotes-minitouch";
        _log?.Invoke($"Preparing minitouch for {abi}...");
        await _adb.RunForDeviceAsync(["push", binary, remote], cancellationToken).ConfigureAwait(false);
        await _adb.RunForDeviceAsync(["shell", "chmod", "755", remote], cancellationToken).ConfigureAwait(false);

        _remoteProcess = _adb.StartForDevice(["shell", remote]);
        _port = GetFreeTcpPort();
        await _adb.RunForDeviceAsync(["forward", $"tcp:{_port}", "localabstract:minitouch"], cancellationToken).ConfigureAwait(false);
        var connection = await ConnectAndReadBannerAsync(_remoteProcess, _port, cancellationToken).ConfigureAwait(false);
        _client = connection.Client;
        _stream = connection.Stream;
        (_maxX, _maxY, _maxPressure) = connection.Banner;
        _log?.Invoke($"Minitouch connected: raw={_maxX + 1}x{_maxY + 1}, display={_screenWidth}x{_screenHeight}, rotation={_surfaceOrientation}, pressure={_maxPressure}, port={_port}.");
    }

    public async ValueTask SendBatchAsync(IReadOnlyList<TouchCommand> commands, CancellationToken cancellationToken)
    {
        if (_stream is null) throw new InvalidOperationException("Minitouch is not connected.");
        var builder = new StringBuilder();
        foreach (var command in commands)
        {
            var (x, y) = TouchCoordinateMapper.Map(
                command.X,
                command.Y,
                _screenWidth,
                _screenHeight,
                _maxX,
                _maxY,
                _surfaceOrientation);
            var pressure = Math.Clamp(command.Pressure, 1, Math.Max(1, _maxPressure));
            switch (command.Type)
            {
                case TouchCommandType.Down:
                    builder.Append("d ").Append(command.PointerId).Append(' ').Append(x).Append(' ').Append(y).Append(' ').Append(pressure).Append('\n');
                    _activePointers.Add(command.PointerId);
                    break;
                case TouchCommandType.Move:
                    builder.Append("m ").Append(command.PointerId).Append(' ').Append(x).Append(' ').Append(y).Append(' ').Append(pressure).Append('\n');
                    break;
                case TouchCommandType.Up:
                    builder.Append("u ").Append(command.PointerId).Append('\n');
                    _activePointers.Remove(command.PointerId);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(commands));
            }
        }
        builder.Append("c\n");
        var bytes = Encoding.ASCII.GetBytes(builder.ToString());
        await _stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask ReleaseAllAsync(CancellationToken cancellationToken)
    {
        if (_stream is null || _activePointers.Count == 0) return;
        var commands = _activePointers.Select(pointer => new TouchCommand(0, TouchCommandType.Up, pointer, 0, 0)).ToArray();
        await SendBatchAsync(commands, cancellationToken).ConfigureAwait(false);
        _activePointers.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        try { await ReleaseAllAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
        _stream?.Dispose();
        _client?.Dispose();
        if (_port != 0)
        {
            try { await _adb.RunForDeviceAsync(["forward", "--remove", $"tcp:{_port}"], CancellationToken.None).ConfigureAwait(false); } catch { }
        }
        if (_remoteProcess is { HasExited: false })
        {
            try { _remoteProcess.Kill(entireProcessTree: true); } catch { }
        }
        _remoteProcess?.Dispose();
    }

    private string ResolveBinary(string abi)
    {
        var normalized = abi switch
        {
            "arm64-v8a" => "arm64-v8a",
            "armeabi-v7a" or "armeabi" => "armeabi-v7a",
            "x86_64" => "x86_64",
            "x86" => "x86",
            "riscv64" => "riscv64",
            _ => throw new NotSupportedException($"No bundled minitouch binary for ABI '{abi}'."),
        };
        var path = Path.Combine(_resourceRoot, "assets", "minitouch", normalized, "minitouch");
        if (!File.Exists(path)) throw new FileNotFoundException("External minitouch resource was not found.", path);
        return path;
    }

    private static async Task<(TcpClient Client, NetworkStream Stream, (int MaxX, int MaxY, int MaxPressure) Banner)> ConnectAndReadBannerAsync(
        Process process,
        int port,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        Exception? lastError = null;
        while (!timeout.IsCancellationRequested)
        {
            if (process.HasExited)
            {
                var error = await process.StandardError.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
                throw new InvalidOperationException($"minitouch exited before publishing its banner: {error.Trim()}");
            }

            TcpClient? client = null;
            try
            {
                client = new TcpClient { NoDelay = true };
                await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token).ConfigureAwait(false);
                var stream = client.GetStream();
                var banner = await ReadBannerAsync(stream, timeout.Token).ConfigureAwait(false);
                return (client, stream, banner);
            }
            catch (Exception exception) when (exception is SocketException or IOException or InvalidDataException)
            {
                lastError = exception;
                client?.Dispose();
                await Task.Delay(100, timeout.Token).ConfigureAwait(false);
            }
        }

        throw new TimeoutException($"Timed out connecting to the minitouch socket. Last error: {lastError?.Message}");
    }

    private static async Task<(int MaxX, int MaxY, int MaxPressure)> ReadBannerAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        for (var lineNumber = 0; lineNumber < 8; lineNumber++)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null) throw new IOException("minitouch socket closed before publishing its banner.");
            if (!line.StartsWith("^ ", StringComparison.Ordinal)) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5) throw new InvalidDataException($"Invalid minitouch banner: {line}");
            return (
                int.Parse(parts[2], CultureInfo.InvariantCulture),
                int.Parse(parts[3], CultureInfo.InvariantCulture),
                int.Parse(parts[4], CultureInfo.InvariantCulture));
        }
        throw new InvalidDataException("minitouch did not publish a capability banner.");
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
