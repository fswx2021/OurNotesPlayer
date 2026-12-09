using System.Buffers.Binary;

namespace OurNotesPlayer.Core.Charts;

public static class SsmcReader
{
    public const int HeaderSize = 16;
    public const int RecordSize = 48;
    private static ReadOnlySpan<byte> Magic => "SSMC"u8;

    public static SsmcChart Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Read(File.ReadAllBytes(path));
    }

    public static SsmcChart Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderSize || !bytes[..4].SequenceEqual(Magic))
        {
            throw new InvalidDataException("Not an SSMC chart (missing SSMC magic).");
        }

        var version = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(4, 2));
        if (version != 1)
        {
            throw new NotSupportedException($"Unsupported SSMC version: {version}.");
        }

        var count64 = BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(6, 8));
        if (count64 > 10_000_000)
        {
            throw new InvalidDataException($"Unreasonable SSMC record count: {count64}.");
        }

        var count = checked((int)count64);
        var expectedLength = checked(HeaderSize + count * RecordSize);
        if (bytes.Length != expectedLength)
        {
            throw new InvalidDataException($"SSMC size mismatch: expected {expectedLength}, got {bytes.Length}.");
        }

        var notes = new SsmcNote[count];
        for (var index = 0; index < count; index++)
        {
            var record = bytes.Slice(HeaderSize + index * RecordSize, RecordSize);
            notes[index] = new SsmcNote(
                index,
                ReadDouble(record, 0),
                ReadDouble(record, 8),
                ReadDouble(record, 16),
                ReadDouble(record, 24),
                BinaryPrimitives.ReadInt32LittleEndian(record.Slice(32, 4)),
                BinaryPrimitives.ReadInt32LittleEndian(record.Slice(36, 4)),
                BinaryPrimitives.ReadInt32LittleEndian(record.Slice(40, 4)),
                BinaryPrimitives.ReadInt32LittleEndian(record.Slice(44, 4)));
        }

        ValidateGraph(notes);
        return new SsmcChart(version, notes);
    }

    private static double ReadDouble(ReadOnlySpan<byte> bytes, int offset)
    {
        var bits = BinaryPrimitives.ReadInt64LittleEndian(bytes.Slice(offset, sizeof(long)));
        return BitConverter.Int64BitsToDouble(bits);
    }

    private static void ValidateGraph(IReadOnlyList<SsmcNote> notes)
    {
        foreach (var note in notes)
        {
            ValidateReference(note.PreviousIndex, notes.Count, note.Index, nameof(note.PreviousIndex));
            ValidateReference(note.NextIndex, notes.Count, note.Index, nameof(note.NextIndex));
            ValidateReference(note.ChainIndex, notes.Count, note.Index, nameof(note.ChainIndex));

            if (!double.IsFinite(note.TimeSeconds) || note.TimeSeconds < 0)
            {
                throw new InvalidDataException($"Invalid timestamp at record {note.Index}: {note.TimeSeconds}.");
            }
        }
    }

    private static void ValidateReference(int value, int count, int index, string field)
    {
        if (value < -1 || value >= count)
        {
            throw new InvalidDataException($"Record {index} has invalid {field}={value}.");
        }
    }
}
