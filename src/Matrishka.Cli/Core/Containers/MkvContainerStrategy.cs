using System.Buffers.Binary;

namespace Matrishka.Core.Containers;

/// <summary>
/// Matroska / WebM (EBML) cover strategy. Wraps the hidden payload in a trailing EBML
/// <see href="https://matroska.org/technical/elements.html">Void</see> element
/// (ID <c>0xEC</c>) — defined by the spec as "ignored padding", so most parsers walk past it
/// silently instead of flagging trailing data outside the EBML root.
///
/// <para>Wrapper header is always 9 bytes: 1-byte ID (<c>0xEC</c>) + 8-byte VINT length
/// (<c>0x01</c> marker + 7 length bytes = up to 56-bit payload size, ~72 PB).</para>
/// </summary>
public sealed class MkvContainerStrategy : IContainerStrategy
{
    public static ReadOnlySpan<byte> EbmlMagic => [0x1A, 0x45, 0xDF, 0xA3];

    /// <summary>EBML Void element: 1 B ID (<c>0xEC</c>) + 8 B VINT length (always 8-byte form).</summary>
    private const int VoidHeaderSize = 9;
    private const byte VoidId = 0xEC;

    public string Name => "MKV";
    public IReadOnlyList<string> Extensions { get; } = [".mkv", ".webm"];
    public int WrapperHeaderSize => VoidHeaderSize;

    public bool MatchesFirstBytes(ReadOnlySpan<byte> firstBytes) =>
        firstBytes.Length >= 4 && firstBytes[..4].SequenceEqual(EbmlMagic);

    public long ValidateCover(FileStream coverFs)
    {
        long fileSize = coverFs.Length;
        if (fileSize < 4) throw new InvalidDataException("Cover too small to be EBML");
        coverFs.Position = 0;
        Span<byte> magic = stackalloc byte[4];
        int read = coverFs.Read(magic);
        if (read != 4 || !magic.SequenceEqual(EbmlMagic))
            throw new InvalidDataException("Cover is not a valid EBML / MKV / WebM file");
        return fileSize;
    }

    public void ApplyFixUp(FileStream outFs, long coverSize) { /* no-op */ }

    /// <summary>Write the 9-byte Void element header. Payload (body + tail) follows.</summary>
    public void WriteWrapperHeader(Stream outFs, long hiddenContentSize)
    {
        if (hiddenContentSize < 0) throw new ArgumentOutOfRangeException(nameof(hiddenContentSize));
        // 8-byte VINT: [0x01] [7 bytes of size BE]. Max representable: (1L << 56) - 2 ≈ 72 PB.
        if (hiddenContentSize >= (1L << 56) - 1)
            throw new ArgumentOutOfRangeException(nameof(hiddenContentSize),
                $"EBML Void can hold up to ~72 PB; got {hiddenContentSize}");

        Span<byte> header = stackalloc byte[VoidHeaderSize];
        header[0] = VoidId;
        header[1] = 0x01;                                       // VINT length marker for 8-byte form
        // Write 7 bytes of size big-endian into header[2..9]
        long v = hiddenContentSize;
        for (int i = 8; i >= 2; i--) { header[i] = (byte)(v & 0xFF); v >>= 8; }
        outFs.Write(header);
    }

    public bool CouldBeMatrishka(FileStream stream, long fileSize)
    {
        // No cheap structural sniff — Argon2id always runs.
        return true;
    }
}
