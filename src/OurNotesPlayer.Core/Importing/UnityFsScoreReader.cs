using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace OurNotesPlayer.Core.Importing;

public static class UnityFsScoreReader
{
    private const uint CompressionMask = 0x3f;
    private const uint BlocksInfoAtEnd = 0x80;
    private const uint BlockInfoNeedsPadding = 0x200;

    public static byte[] ExtractScoreJson(ReadOnlySpan<byte> bundle)
    {
        var reader = new BigEndianSpanReader(bundle);
        if (reader.ReadCString() != "UnityFS") throw new InvalidDataException("Only UnityFS bundles are supported.");
        var format = reader.ReadUInt32();
        _ = reader.ReadCString();
        _ = reader.ReadCString();
        var bundleSize = reader.ReadUInt64();
        var compressedInfoSize = checked((int)reader.ReadUInt32());
        var uncompressedInfoSize = checked((int)reader.ReadUInt32());
        var flags = reader.ReadUInt32();
        if (bundleSize > (ulong)bundle.Length) throw new InvalidDataException("UnityFS bundle is truncated.");
        if (format >= 7) reader.Align(16);

        var dataStart = reader.Offset;
        ReadOnlySpan<byte> compressedInfo;
        if ((flags & BlocksInfoAtEnd) != 0)
        {
            compressedInfo = bundle.Slice(checked(bundle.Length - compressedInfoSize), compressedInfoSize);
        }
        else
        {
            compressedInfo = reader.ReadBytes(compressedInfoSize);
            dataStart = reader.Offset;
        }

        if ((flags & BlockInfoNeedsPadding) != 0)
        {
            dataStart = Align(dataStart, 16);
        }
        var info = Decompress(compressedInfo, uncompressedInfoSize, flags);
        var infoReader = new BigEndianSpanReader(info);
        _ = infoReader.ReadBytes(16);
        var blockCount = infoReader.ReadInt32();
        if (blockCount is < 0 or > 100_000) throw new InvalidDataException($"Invalid UnityFS block count: {blockCount}.");
        var blocks = new Block[blockCount];
        for (var index = 0; index < blocks.Length; index++)
        {
            blocks[index] = new Block(
                checked((int)infoReader.ReadUInt32()),
                checked((int)infoReader.ReadUInt32()),
                infoReader.ReadUInt16());
        }

        var dataAt = dataStart;
        using var uncompressed = new MemoryStream(blocks.Sum(block => block.UncompressedSize));
        foreach (var block in blocks)
        {
            if (dataAt < 0 || dataAt > bundle.Length - block.CompressedSize)
                throw new InvalidDataException("UnityFS data block is truncated.");
            var decoded = Decompress(bundle.Slice(dataAt, block.CompressedSize), block.UncompressedSize, block.Flags);
            uncompressed.Write(decoded);
            dataAt += block.CompressedSize;
        }

        return FindGzipJson(uncompressed.GetBuffer().AsSpan(0, checked((int)uncompressed.Length)));
    }

    private static byte[] FindGzipJson(ReadOnlySpan<byte> data)
    {
        for (var offset = 0; offset <= data.Length - 3; offset++)
        {
            if (data[offset] != 0x1f || data[offset + 1] != 0x8b || data[offset + 2] != 0x08) continue;
            try
            {
                using var source = new MemoryStream(data[offset..].ToArray(), writable: false);
                using var gzip = new GZipStream(source, CompressionMode.Decompress);
                using var output = new MemoryStream();
                gzip.CopyTo(output);
                var json = output.ToArray();
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.TryGetProperty("score", out _)) return json;
            }
            catch (InvalidDataException) { }
            catch (JsonException) { }
        }
        throw new InvalidDataException("No gzip-compressed score JSON was found in the UnityFS bundle.");
    }

    private static byte[] Decompress(ReadOnlySpan<byte> input, int expectedLength, uint flags) => (flags & CompressionMask) switch
    {
        0 when input.Length == expectedLength => input.ToArray(),
        2 or 3 => Lz4BlockDecoder.Decode(input, expectedLength),
        1 => throw new NotSupportedException("LZMA-compressed UnityFS bundles are not supported."),
        var compression => throw new InvalidDataException($"Unsupported UnityFS compression type: {compression}."),
    };

    private static int Align(int value, int alignment) => checked((value + alignment - 1) / alignment * alignment);

    private readonly record struct Block(int UncompressedSize, int CompressedSize, ushort Flags);

    private ref struct BigEndianSpanReader(ReadOnlySpan<byte> bytes)
    {
        private readonly ReadOnlySpan<byte> _bytes = bytes;
        public int Offset { get; private set; }

        public ReadOnlySpan<byte> ReadBytes(int count)
        {
            if (count < 0 || Offset > _bytes.Length - count) throw new InvalidDataException("UnityFS data is truncated.");
            var value = _bytes.Slice(Offset, count);
            Offset += count;
            return value;
        }

        public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16BigEndian(ReadBytes(2));
        public uint ReadUInt32() => BinaryPrimitives.ReadUInt32BigEndian(ReadBytes(4));
        public int ReadInt32() => BinaryPrimitives.ReadInt32BigEndian(ReadBytes(4));
        public ulong ReadUInt64() => BinaryPrimitives.ReadUInt64BigEndian(ReadBytes(8));

        public string ReadCString()
        {
            var remainder = _bytes[Offset..];
            var length = remainder.IndexOf((byte)0);
            if (length < 0) throw new InvalidDataException("UnityFS string is not terminated.");
            var value = Encoding.UTF8.GetString(remainder[..length]);
            Offset += length + 1;
            return value;
        }

        public void Align(int alignment) => Offset = UnityFsScoreReader.Align(Offset, alignment);
    }
}
