using System.Buffers.Binary;
using System.Text;

namespace Matrishka.Core;

/// <summary>
/// Strict ISO BMFF (MP4) top-level box parser. Validates that the sum of all box sizes equals
/// the file size and throws <see cref="InvalidDataException"/> on any inconsistency.
/// </summary>
public static class Mp4BoxWalker
{
    /// <summary>Enumerates top-level boxes from the start of <paramref name="stream"/> to <paramref name="fileSize"/>.</summary>
    public static IEnumerable<Mp4Box> Walk(Stream stream, long fileSize)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (fileSize < 8) yield break;

        stream.Position = 0;
        long position = 0;
        byte[] header = new byte[16];

        while (position < fileSize)
        {
            long remaining = fileSize - position;
            if (remaining < 8)
            {
                throw new InvalidDataException(
                    $"Corrupt MP4: trailing {remaining} bytes at offset {position} are not a valid box header");
            }

            stream.Position = position;
            ReadExact(stream, header.AsSpan(0, 8));

            uint size32 = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0, 4));
            string type = Encoding.ASCII.GetString(header, 4, 4);

            ulong size;
            bool extended = false;
            bool wasZero = false;

            if (size32 == 1)
            {
                if (remaining < 16)
                {
                    throw new InvalidDataException(
                        $"Corrupt MP4: box at {position} declares extended size but file truncated");
                }
                stream.Position = position + 8;
                ReadExact(stream, header.AsSpan(8, 8));
                size = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8, 8));
                extended = true;
                if (size < 16)
                {
                    throw new InvalidDataException(
                        $"Corrupt MP4: extended-size box at {position} has size {size} (< 16)");
                }
            }
            else if (size32 == 0)
            {
                size = (ulong)(fileSize - position);
                wasZero = true;
            }
            else
            {
                if (size32 < 8)
                {
                    throw new InvalidDataException(
                        $"Corrupt MP4: box at {position} has size {size32} (< 8)");
                }
                size = size32;
            }

            if ((long)size > remaining)
            {
                throw new InvalidDataException(
                    $"Corrupt MP4: box '{type}' at {position} declares size {size} but only {remaining} bytes left in file");
            }

            yield return new Mp4Box(position, size, type, extended, wasZero);
            position += (long)size;
        }

        if (position != fileSize)
        {
            throw new InvalidDataException(
                $"Corrupt MP4: walked to {position}, expected {fileSize}");
        }
    }

    /// <summary>Returns the last top-level box; throws if the file has no boxes.</summary>
    public static Mp4Box FindLastTopLevelBox(Stream stream, long fileSize)
    {
        Mp4Box? last = null;
        foreach (var box in Walk(stream, fileSize)) last = box;
        if (last is null)
        {
            throw new InvalidDataException("Empty or invalid MP4: no top-level boxes found");
        }
        return last.Value;
    }

    /// <summary>
    /// If <paramref name="lastBox"/> originally had <c>size=0</c> (extends-to-EOF), rewrites its
    /// 4-byte size header to the explicit size. No-op otherwise.
    /// </summary>
    public static void FixUpZeroSizedLastBox(Stream stream, Mp4Box lastBox)
    {
        if (!lastBox.SizeWasZero) return;
        if (lastBox.ExtendedSize)
        {
            throw new InvalidOperationException(
                "Internal error: extended-size box cannot have size==0 marker");
        }

        if (lastBox.Size > uint.MaxValue)
        {
            throw new NotSupportedException(
                $"Last box at {lastBox.Offset} extends past 4 GiB and used size=0; rewriting to extended size would shift offsets and break stco/co64 tables. Re-mux the cover with explicit sizes.");
        }

        Span<byte> sizeBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(sizeBytes, (uint)lastBox.Size);
        stream.Position = lastBox.Offset;
        stream.Write(sizeBytes);
    }

    private static void ReadExact(Stream stream, Span<byte> buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = stream.Read(buffer[read..]);
            if (n <= 0)
            {
                throw new EndOfStreamException(
                    $"Unexpected EOF: needed {buffer.Length}, got {read}");
            }
            read += n;
        }
    }
}
