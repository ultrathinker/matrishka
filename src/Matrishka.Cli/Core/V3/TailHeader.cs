using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Matrishka.Core.V3;

/// <summary>
/// In-memory representation of the fixed 74-byte tail header. Read/written from
/// the last <c>(74 + slots_padded × 108)</c> bytes of a v0.3 file.
///
/// <para>The MAC covers <see cref="GetMacInput"/>: every other field of the header concatenated
/// in deterministic order (NOT the slot area — that has its own per-slot MACs).</para>
/// </summary>
public sealed class TailHeader
{
    public byte[] SlotArea { get; }            // length = slots_padded × 108
    public byte[] GlobalSalt { get; }          // 16
    public byte[] TailMac { get; }             // 32
    public long TocOffset { get; }
    public int TocSize { get; }
    public int SlotsPadded { get; }
    public byte Flags { get; }
    public long CoverSize { get; }             // 56-bit
    public KdfParams Kdf { get; }

    public bool HasMasterToc => (Flags & MatrishkaFormatV3.FlagHasMasterToc) != 0;

    /// <summary>Total tail size on disk.</summary>
    public long TailSizeOnDisk => MatrishkaFormatV3.TailFixedSize + (long)SlotsPadded * MatrishkaFormatV3.SlotSize;

    public TailHeader(
        byte[] slotArea, byte[] globalSalt, byte[] tailMac,
        long tocOffset, int tocSize, int slotsPadded, byte flags,
        long coverSize, KdfParams kdf)
    {
        SlotArea = slotArea; GlobalSalt = globalSalt; TailMac = tailMac;
        TocOffset = tocOffset; TocSize = tocSize; SlotsPadded = slotsPadded;
        Flags = flags; CoverSize = coverSize; Kdf = kdf;
    }

    /// <summary>Build the byte buffer that the tail MAC is computed over: every authenticated
    /// field concatenated. Does NOT include SlotArea (slots authenticate themselves) or the
    /// MAC field itself.</summary>
    public byte[] GetMacInput()
    {
        var buf = new byte[
            MatrishkaFormatV3.GlobalSaltSize +
            MatrishkaFormatV3.TocOffsetSize +
            MatrishkaFormatV3.TocSizeSize +
            MatrishkaFormatV3.SlotsPaddedSize +
            MatrishkaFormatV3.FlagsSize +
            MatrishkaFormatV3.CoverSizeSize +
            MatrishkaFormatV3.KdfParamsSize];
        int o = 0;
        GlobalSalt.CopyTo(buf.AsSpan(o, 16)); o += 16;
        BinaryPrimitives.WriteInt64BigEndian(buf.AsSpan(o, 8), TocOffset); o += 8;
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(o, 4), (uint)TocSize); o += 4;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(o, 2), (ushort)SlotsPadded); o += 2;
        buf[o++] = Flags;
        Write56BitBE(buf.AsSpan(o, 7), CoverSize); o += 7;
        Kdf.Serialize().CopyTo(buf.AsSpan(o, 4));
        return buf;
    }

    /// <summary>Read the fixed tail header + slot area from EOF backward. Validates field ranges
    /// but does NOT verify the MAC (that needs a key derived from a candidate password).</summary>
    public static TailHeader Read(string filePath)
    {
        long fileSize = new FileInfo(filePath).Length;
        if (fileSize < MatrishkaFormatV3.TailFixedSize + MatrishkaFormatV3.MinSlotsPadded * MatrishkaFormatV3.SlotSize)
            throw new InvalidDataException("File too small to be matrishka v0.3");

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        // Read fixed 74 bytes from EOF-74 .. EOF
        byte[] fixedBuf = new byte[MatrishkaFormatV3.TailFixedSize];
        fs.Position = fileSize - MatrishkaFormatV3.TailFixedSize;
        fs.ReadExactly(fixedBuf, 0, fixedBuf.Length);

        // Parse, reading from the start of fixedBuf (= EOF - 74) forward.
        int o = 0;
        byte[] globalSalt = fixedBuf.AsSpan(o, 16).ToArray(); o += 16;
        byte[] tailMac    = fixedBuf.AsSpan(o, 32).ToArray(); o += 32;
        long tocOffset    = BinaryPrimitives.ReadInt64BigEndian(fixedBuf.AsSpan(o, 8)); o += 8;
        int tocSize       = (int)BinaryPrimitives.ReadUInt32BigEndian(fixedBuf.AsSpan(o, 4)); o += 4;
        int slotsPadded   = BinaryPrimitives.ReadUInt16BigEndian(fixedBuf.AsSpan(o, 2)); o += 2;
        byte flags        = fixedBuf[o++];
        long coverSize    = Read56BitBE(fixedBuf.AsSpan(o, 7)); o += 7;
        var kdf = KdfParams.Parse(fixedBuf.AsSpan(o, 4));

        // === Cheap defensive bounds before we trust slotsPadded × 108 ===
        if (!MatrishkaFormatV3.IsValidSlotsPadded(slotsPadded))
            throw new InvalidDataException(
                $"slots_padded={slotsPadded} is not a valid bucket (must be power of 2 in [{MatrishkaFormatV3.MinSlotsPadded}, {MatrishkaFormatV3.MaxSlotsPadded}])");
        if (tocSize < 0 || tocSize > MatrishkaFormatV3.TocMaxSize)
            throw new InvalidDataException($"toc_size={tocSize} out of range");
        if (tocOffset < 0)
            throw new InvalidDataException($"toc_offset={tocOffset} negative");
        if (coverSize <= 0 || coverSize >= fileSize)
            throw new InvalidDataException($"cover_size={coverSize} out of file");

        long slotAreaSize = (long)slotsPadded * MatrishkaFormatV3.SlotSize;
        long minFile = slotAreaSize + MatrishkaFormatV3.TailFixedSize;
        if (fileSize < minFile)
            throw new InvalidDataException($"File too small for slots_padded={slotsPadded}");

        // Read slot_area (the (slots_padded × 108) bytes just before the fixed tail).
        byte[] slotArea = new byte[slotAreaSize];
        fs.Position = fileSize - MatrishkaFormatV3.TailFixedSize - slotAreaSize;
        fs.ReadExactly(slotArea, 0, slotArea.Length);

        return new TailHeader(slotArea, globalSalt, tailMac, tocOffset, tocSize, slotsPadded, flags, coverSize, kdf);
    }

    /// <summary>Serialise the fixed 74-byte tail header (NOT including slot_area).</summary>
    public byte[] SerializeFixed()
    {
        var buf = new byte[MatrishkaFormatV3.TailFixedSize];
        int o = 0;
        GlobalSalt.CopyTo(buf.AsSpan(o, 16)); o += 16;
        TailMac.CopyTo(buf.AsSpan(o, 32)); o += 32;
        BinaryPrimitives.WriteInt64BigEndian(buf.AsSpan(o, 8), TocOffset); o += 8;
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(o, 4), (uint)TocSize); o += 4;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(o, 2), (ushort)SlotsPadded); o += 2;
        buf[o++] = Flags;
        Write56BitBE(buf.AsSpan(o, 7), CoverSize); o += 7;
        Kdf.Serialize().CopyTo(buf.AsSpan(o, 4));
        return buf;
    }

    /// <summary>Derive the tail-MAC key from the master master. Only meaningful when the file
    /// was packed WITH a master (and only verified by the master open path). For files packed
    /// without a master, the tail_mac field is just random bytes — slot internals authenticate
    /// themselves via their per-slot HMAC anyway.</summary>
    public byte[] DeriveTailMacKey(byte[] masterMaster) =>
        KeyDerivationV3.HkdfExpand(masterMaster, KeyDerivationV3.LabelTailMac, GlobalSalt, 32);

    /// <summary>Compute the expected tail MAC under the given key.</summary>
    public byte[] ComputeTailMac(byte[] key)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(GetMacInput());
    }

    /// <summary>Constant-time verify the stored MAC against the expected one for the given key.</summary>
    public bool VerifyMac(byte[] key)
    {
        byte[] expected = ComputeTailMac(key);
        try { return CryptographicOperations.FixedTimeEquals(expected, TailMac); }
        finally { CryptographicOperations.ZeroMemory(expected); }
    }

    private static void Write56BitBE(Span<byte> dst, long v)
    {
        if (v < 0 || v >= (1L << 56))
            throw new ArgumentOutOfRangeException(nameof(v), $"cover_size {v} out of 56-bit range");
        for (int i = 6; i >= 0; i--) { dst[i] = (byte)(v & 0xFF); v >>= 8; }
    }

    private static long Read56BitBE(ReadOnlySpan<byte> src)
    {
        long v = 0;
        for (int i = 0; i < 7; i++) v = (v << 8) | src[i];
        return v;
    }
}
