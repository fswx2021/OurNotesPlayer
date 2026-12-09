using System.Runtime.InteropServices;
using System.Text;

namespace OurNotesPlayer.Core.Devices;

/// <summary>
/// Minimal dynamic binding for MuMu's documented external renderer IPC.
/// It is used only as a low-latency frame source; touch output remains behind
/// the existing ITouchSink abstraction.
/// </summary>
public sealed class MuMuRendererClient : IDisposable
{
    private static readonly string[] DllSubpaths =
    [
        @"nx_main\sdk\external_renderer_ipc.dll",
        @"nx_device\15.0\shell\sdk\external_renderer_ipc.dll",
        @"nx_device\12.0\shell\sdk\external_renderer_ipc.dll",
        @"shell\sdk\external_renderer_ipc.dll",
    ];

    private readonly nint _library;
    private readonly NemuDisconnect _disconnect;
    private readonly NemuCaptureDisplay _capture;
    private int _handle;
    private byte[] _pixels = [];
    private GCHandle _pixelHandle;
    private bool _disposed;

    private MuMuRendererClient(
        nint library,
        NemuDisconnect disconnect,
        NemuCaptureDisplay capture,
        int handle,
        uint displayId)
    {
        _library = library;
        _disconnect = disconnect;
        _capture = capture;
        _handle = handle;
        DisplayId = displayId;
    }

    public int Width { get; private set; }
    public int Height { get; private set; }
    public uint DisplayId { get; }
    public ReadOnlyMemory<byte> Pixels => _pixels;

    public static MuMuRendererClient Connect(string managerExecutable, int instanceIndex, string packageName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(managerExecutable);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageName);
        var managerDirectory = Path.GetDirectoryName(Path.GetFullPath(managerExecutable))!;
        var installRoot = Directory.GetParent(managerDirectory)?.FullName ?? managerDirectory;
        var dllPath = DllSubpaths.Select(relative => Path.Combine(installRoot, relative)).FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("MuMu external_renderer_ipc.dll was not found under the running installation.");

        nint library = 0;
        NemuDisconnect? disconnect = null;
        var handle = 0;
        try
        {
            library = NativeLibrary.Load(dllPath);
            var connect = Load<NemuConnect>(library, "nemu_connect");
            disconnect = Load<NemuDisconnect>(library, "nemu_disconnect");
            var getDisplayId = Load<NemuGetDisplayId>(library, "nemu_get_display_id");
            var capture = Load<NemuCaptureDisplay>(library, "nemu_capture_display");
            handle = connect(installRoot, instanceIndex);
            if (handle <= 0) throw new InvalidOperationException($"MuMu renderer IPC connection failed with result {handle}.");

            var display = GetDisplayId(getDisplayId, handle, packageName);
            if (display < 0) display = GetDisplayId(getDisplayId, handle, "default");
            var client = new MuMuRendererClient(library, disconnect, capture, handle, (uint)Math.Max(display, 0));
            client.InitializeBuffer();
            return client;
        }
        catch
        {
            if (handle > 0 && disconnect is not null)
            {
                try { disconnect(handle); } catch { }
            }
            if (library != 0) NativeLibrary.Free(library);
            throw;
        }
    }

    /// <summary>Captures RGBA pixels in MuMu's native bottom-up row order.</summary>
    public ReadOnlyMemory<byte> Capture()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var width = 0;
        var height = 0;
        var result = _capture(_handle, DisplayId, _pixels.Length, ref width, ref height, _pixelHandle.AddrOfPinnedObject());
        if (result != 0) throw new InvalidOperationException($"MuMu frame capture failed with result {result}.");
        if (width != Width || height != Height)
            throw new InvalidOperationException($"MuMu capture size changed from {Width}×{Height} to {width}×{height}; reconnect the emulator.");
        return _pixels;
    }

    private void InitializeBuffer()
    {
        var width = 0;
        var height = 0;
        var result = _capture(_handle, DisplayId, 0, ref width, ref height, 0);
        if (result != 0 || width <= 0 || height <= 0)
            throw new InvalidOperationException($"MuMu capture-size query failed with result {result} ({width}×{height}).");
        Width = width;
        Height = height;
        _pixels = new byte[checked(width * height * 4)];
        _pixelHandle = GCHandle.Alloc(_pixels, GCHandleType.Pinned);
    }

    private static int GetDisplayId(NemuGetDisplayId function, int handle, string name)
    {
        var utf8 = Encoding.UTF8.GetBytes(name + '\0');
        var pinned = GCHandle.Alloc(utf8, GCHandleType.Pinned);
        try { return function(handle, pinned.AddrOfPinnedObject(), 0); }
        finally { pinned.Free(); }
    }

    private static T Load<T>(nint library, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_pixelHandle.IsAllocated) _pixelHandle.Free();
        try
        {
            if (_handle > 0) _disconnect(_handle);
        }
        finally
        {
            _handle = 0;
            if (_library != 0) NativeLibrary.Free(_library);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private delegate int NemuConnect([MarshalAs(UnmanagedType.LPWStr)] string installRoot, int instanceIndex);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void NemuDisconnect(int handle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NemuGetDisplayId(int handle, nint packageNameUtf8, int appIndex);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NemuCaptureDisplay(
        int handle,
        uint displayId,
        int bufferLength,
        ref int width,
        ref int height,
        nint buffer);
}
