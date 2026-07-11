using System.Buffers.Binary;

namespace Matrishka.Core.Containers;

/// <summary>
/// ISO BMFF (MP4 family) cover strategy. Wraps the hidden payload in a trailing extended-size
/// <c>free</c> box — always emits the 16-byte extended-size header (size=1 marker + 64-bit
/// largesize), even for small payloads, so the wrapper length is constant across all files.
/// Supports .mp4, .mov, .m4v, .3gp, .3g2 — all share the same box format.
/// </summary>
public sealed class Mp4ContainerStrategy : IContainerStrategy
{
    /// <summary>MP4 free-box header: 4 B size=1 marker + 'free' + 8 B 64-bit largesize.</summary>
    private const int FreeBoxHeaderSize = 16;
    private static ReadOnlySpan<byte> FreeBoxType => "free"u8;

    public string Name => "MP4";
    public IReadOnlyList<string> Extensions { get; } = [".mp4", ".mov", ".m4v", ".3gp", ".3g2"];
    public int WrapperHeaderSize => FreeBoxHeaderSize;

    private Mp4Box _lastBoxCached;

    public bool MatchesFirstBytes(ReadOnlySpan<byte> firstBytes) =>
        firstBytes.Length >= 8 &&
        firstBytes[4] == (byte)'f' &&
        firstBytes[5] == (byte)'t' &&
        firstBytes[6] == (byte)'y' &&
        firstBytes[7] == (byte)'p';

    public long ValidateCover(FileStream coverFs)
    {
        long fileSize = coverFs.Length;
        int boxCount = 0;
        foreach (var _ in Mp4BoxWalker.Walk(coverFs, fileSize)) boxCount++;
        if (boxCount == 0) throw new InvalidDataException("Cover is not a valid MP4 (no top-level boxes)");
        coverFs.Position = 0;
        _lastBoxCached = Mp4BoxWalker.FindLastTopLevelBox(coverFs, fileSize);
        return fileSize;
    }

    public void ApplyFixUp(FileStream outFs, long coverSize)
    {
        if (!_lastBoxCached.SizeWasZero) return;
        long savedPos = outFs.Position;
        Mp4BoxWalker.FixUpZeroSizedLastBox(outFs, _lastBoxCached);
        outFs.Position = savedPos;
    }

    /// <summary>Write the 16-byte extended-size free-box header wrapping
    /// <paramref name="hiddenContentSize"/> bytes of payload (which follows immediately).</summary>
    public void WriteWrapperHeader(Stream outFs, long hiddenContentSize)
    {
        if (hiddenContentSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(hiddenContentSize));
        long totalBoxSize = FreeBoxHeaderSize + hiddenContentSize;

        Span<byte> header = stackalloc byte[FreeBoxHeaderSize];
        BinaryPrimitives.WriteUInt32BigEndian(header[..4], 1u);     // size=1 → use 64-bit largesize
        FreeBoxType.CopyTo(header.Slice(4, 4));
        BinaryPrimitives.WriteUInt64BigEndian(header.Slice(8, 8), (ulong)totalBoxSize);
        outFs.Write(header);
    }

    public bool CouldBeMatrishka(FileStream stream, long fileSize)
    {
        try
        {
            var last = Mp4BoxWalker.FindLastTopLevelBox(stream, fileSize);
            return last.Type == "free" && last.ExtendedSize && last.Size >= (ulong)FreeBoxHeaderSize;
        }
        catch { return false; }
    }
}
