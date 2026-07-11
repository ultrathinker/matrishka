using System.Buffers.Binary;
using System.Text;

namespace Matrishka.Core.Containers;

/// <summary>
/// AVI (RIFF) cover strategy. Wraps the hidden payload in a trailing <c>JUNK</c> RIFF chunk
/// — designed by spec for padding, ignored by every AVI parser.
///
/// <para>Wrapper header is always 8 bytes: <c>'JUNK'</c> + 4-byte LE chunk size. The chunk
/// size is uint32 → effective cap of 4 GiB per matrishka payload (cover + body + tail can
/// still be larger; the cap applies only to the appended JUNK).</para>
/// </summary>
public sealed class AviContainerStrategy : IContainerStrategy
{
    private const int JunkHeaderSize = 8;
    private static ReadOnlySpan<byte> JunkType => "JUNK"u8;

    public string Name => "AVI";
    public IReadOnlyList<string> Extensions { get; } = [".avi"];
    public int WrapperHeaderSize => JunkHeaderSize;

    public bool MatchesFirstBytes(ReadOnlySpan<byte> firstBytes) =>
        firstBytes.Length >= 12 &&
        firstBytes[0] == (byte)'R' && firstBytes[1] == (byte)'I' &&
        firstBytes[2] == (byte)'F' && firstBytes[3] == (byte)'F' &&
        firstBytes[8] == (byte)'A' && firstBytes[9] == (byte)'V' &&
        firstBytes[10] == (byte)'I' && firstBytes[11] == (byte)' ';

    public long ValidateCover(FileStream coverFs)
    {
        long fileSize = coverFs.Length;
        if (fileSize < 12) throw new InvalidDataException("Cover too small to be AVI");
        coverFs.Position = 0;
        Span<byte> header = stackalloc byte[12];
        int read = coverFs.Read(header);
        if (read != 12) throw new InvalidDataException("AVI: failed to read RIFF header");
        if (Encoding.ASCII.GetString(header[..4]) != "RIFF" ||
            Encoding.ASCII.GetString(header.Slice(8, 4)) != "AVI ")
            throw new InvalidDataException("Cover is not a valid RIFF/AVI file");
        return fileSize;
    }

    public void ApplyFixUp(FileStream outFs, long coverSize) { /* no-op */ }

    public void WriteWrapperHeader(Stream outFs, long hiddenContentSize)
    {
        if (hiddenContentSize < 0) throw new ArgumentOutOfRangeException(nameof(hiddenContentSize));
        if (hiddenContentSize > uint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(hiddenContentSize),
                $"AVI JUNK chunk size is 32-bit (max 4 GiB); got {hiddenContentSize}. Use MP4 or MKV for larger payloads.");

        Span<byte> header = stackalloc byte[JunkHeaderSize];
        JunkType.CopyTo(header[..4]);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(4, 4), (uint)hiddenContentSize);
        outFs.Write(header);
    }

    public bool CouldBeMatrishka(FileStream stream, long fileSize) => true;
}
