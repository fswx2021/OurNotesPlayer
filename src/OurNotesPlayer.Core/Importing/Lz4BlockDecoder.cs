namespace OurNotesPlayer.Core.Importing;

internal static class Lz4BlockDecoder
{
    public static byte[] Decode(ReadOnlySpan<byte> source, int expectedLength)
    {
        if (expectedLength < 0) throw new ArgumentOutOfRangeException(nameof(expectedLength));
        var output = new byte[expectedLength];
        var inputAt = 0;
        var outputAt = 0;

        while (inputAt < source.Length)
        {
            var token = source[inputAt++];
            var literalLength = token >> 4;
            if (literalLength == 15) literalLength += ReadExtendedLength(source, ref inputAt);
            EnsureAvailable(source.Length, inputAt, literalLength, "literal");
            EnsureAvailable(output.Length, outputAt, literalLength, "output literal");
            source.Slice(inputAt, literalLength).CopyTo(output.AsSpan(outputAt));
            inputAt += literalLength;
            outputAt += literalLength;
            if (inputAt == source.Length) break;

            EnsureAvailable(source.Length, inputAt, 2, "match offset");
            var matchOffset = source[inputAt] | source[inputAt + 1] << 8;
            inputAt += 2;
            if (matchOffset <= 0 || matchOffset > outputAt) throw new InvalidDataException("Invalid LZ4 match offset.");

            var matchLength = token & 0x0f;
            if (matchLength == 15) matchLength += ReadExtendedLength(source, ref inputAt);
            matchLength += 4;
            EnsureAvailable(output.Length, outputAt, matchLength, "output match");
            var matchAt = outputAt - matchOffset;
            for (var index = 0; index < matchLength; index++)
            {
                output[outputAt++] = output[matchAt + index];
            }
        }

        if (outputAt != expectedLength)
        {
            throw new InvalidDataException($"LZ4 size mismatch: expected {expectedLength}, decoded {outputAt}.");
        }
        return output;
    }

    private static int ReadExtendedLength(ReadOnlySpan<byte> source, ref int offset)
    {
        var result = 0;
        byte value;
        do
        {
            EnsureAvailable(source.Length, offset, 1, "extended length");
            value = source[offset++];
            result = checked(result + value);
        } while (value == byte.MaxValue);
        return result;
    }

    private static void EnsureAvailable(int length, int offset, int count, string field)
    {
        if (count < 0 || offset < 0 || offset > length - count)
            throw new InvalidDataException($"Truncated or invalid LZ4 {field}.");
    }
}
