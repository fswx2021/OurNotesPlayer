using System.Buffers.Binary;

namespace OurNotesPlayer.Core.Charts;

public static class SsmcWriter
{
    public static byte[] Write(IReadOnlyList<SsmcNote> notes)
    {
        ArgumentNullException.ThrowIfNull(notes);
        var bytes = new byte[checked(SsmcReader.HeaderSize + notes.Count * SsmcReader.RecordSize)];
        "SSMC"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4, 2), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(6, 8), (ulong)notes.Count);

        for (var index = 0; index < notes.Count; index++)
        {
            var note = notes[index];
            if (note.Index != index)
            {
                throw new InvalidDataException($"SSMC record index mismatch: expected {index}, got {note.Index}.");
            }

            var record = bytes.AsSpan(SsmcReader.HeaderSize + index * SsmcReader.RecordSize, SsmcReader.RecordSize);
            WriteDouble(record, 0, note.TimeSeconds);
            WriteDouble(record, 8, note.Position);
            WriteDouble(record, 16, note.Width);
            WriteDouble(record, 24, note.DirectionRadians);
            BinaryPrimitives.WriteInt32LittleEndian(record.Slice(32, 4), note.Kind);
            BinaryPrimitives.WriteInt32LittleEndian(record.Slice(36, 4), note.PreviousIndex);
            BinaryPrimitives.WriteInt32LittleEndian(record.Slice(40, 4), note.NextIndex);
            BinaryPrimitives.WriteInt32LittleEndian(record.Slice(44, 4), note.ChainIndex);
        }

        _ = SsmcReader.Read(bytes);
        return bytes;
    }

    private static void WriteDouble(Span<byte> bytes, int offset, double value) =>
        BinaryPrimitives.WriteInt64LittleEndian(bytes.Slice(offset, sizeof(long)), BitConverter.DoubleToInt64Bits(value));
}
