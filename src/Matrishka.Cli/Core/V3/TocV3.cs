using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Matrishka.Core.V3;

/// <summary>One key-value attribute attached to a TOC entry. See <see cref="TocAttrType"/>.</summary>
public readonly record struct TocAttr(ushort Type, byte[] Payload)
{
    public int SerializedSize => 2 + 4 + Payload.Length;

    public void WriteTo(Span<byte> dst, ref int offset)
    {
        BinaryPrimitives.WriteUInt16BigEndian(dst.Slice(offset, 2), Type); offset += 2;
        BinaryPrimitives.WriteUInt32BigEndian(dst.Slice(offset, 4), (uint)Payload.Length); offset += 4;
        Payload.CopyTo(dst.Slice(offset, Payload.Length)); offset += Payload.Length;
    }

    public static TocAttr ReadFrom(ReadOnlySpan<byte> src, ref int offset, int maxRemaining)
    {
        if (maxRemaining < 6) throw new InvalidDataException("TOC attr truncated header");
        ushort type = BinaryPrimitives.ReadUInt16BigEndian(src.Slice(offset, 2)); offset += 2;
        uint len = BinaryPrimitives.ReadUInt32BigEndian(src.Slice(offset, 4)); offset += 4;
        if (len > maxRemaining - 6)
            throw new InvalidDataException($"TOC attr length {len} exceeds remaining {maxRemaining - 6}");
        byte[] payload = src.Slice(offset, (int)len).ToArray(); offset += (int)len;
        return new TocAttr(type, payload);
    }

    // Convenience builders for the standard types.
    public static TocAttr Label(string s) => new(TocAttrType.Label, Encoding.UTF8.GetBytes(s ?? ""));
    public static TocAttr Mime(string mime) => new(TocAttrType.Mime, Encoding.UTF8.GetBytes(mime ?? ""));
    public static TocAttr MtimeMs(long ms) { byte[] b = new byte[8]; BinaryPrimitives.WriteInt64BigEndian(b, ms); return new(TocAttrType.MtimeMs, b); }
}

/// <summary>
/// One TOC entry: pointer to a body region plus a list of attributes (label, mime, mtime, …).
/// Wire layout: <c>slot_idx(1) | body_master(32) | body_offset(8 BE) | body_length(8 BE) |
/// attr_count(2 BE) | attrs...</c>.
/// </summary>
public sealed class TocEntry
{
    public byte SlotIndex { get; }
    public byte[] BodyMaster { get; }
    public long BodyOffset { get; }
    public long BodyLength { get; }
    public List<TocAttr> Attrs { get; }

    public TocEntry(byte slotIndex, byte[] bodyMaster, long bodyOffset, long bodyLength, IEnumerable<TocAttr>? attrs = null)
    {
        SlotIndex = slotIndex; BodyMaster = bodyMaster;
        BodyOffset = bodyOffset; BodyLength = bodyLength;
        Attrs = attrs?.ToList() ?? new List<TocAttr>();
    }

    public int SerializedSize => 1 + 32 + 8 + 8 + 2 + Attrs.Sum(a => a.SerializedSize);

    /// <summary>The UTF-8 Label attribute, or "" if absent. Files-mode treats this as the filename.</summary>
    public string Label
    {
        get
        {
            foreach (var a in Attrs)
                if (a.Type == TocAttrType.Label) return Encoding.UTF8.GetString(a.Payload);
            return "";
        }
    }

    public void WriteTo(Span<byte> dst, ref int offset)
    {
        dst[offset] = SlotIndex; offset += 1;
        BodyMaster.CopyTo(dst.Slice(offset, 32)); offset += 32;
        BinaryPrimitives.WriteInt64BigEndian(dst.Slice(offset, 8), BodyOffset); offset += 8;
        BinaryPrimitives.WriteInt64BigEndian(dst.Slice(offset, 8), BodyLength); offset += 8;
        BinaryPrimitives.WriteUInt16BigEndian(dst.Slice(offset, 2), (ushort)Attrs.Count); offset += 2;
        foreach (var a in Attrs) a.WriteTo(dst, ref offset);
    }

    public static TocEntry ReadFrom(ReadOnlySpan<byte> src, ref int offset, int totalSize)
    {
        if (offset + 1 + 32 + 8 + 8 + 2 > totalSize)
            throw new InvalidDataException("TOC entry truncated");
        byte slotIdx = src[offset]; offset += 1;
        byte[] master = src.Slice(offset, 32).ToArray(); offset += 32;
        long bodyOff = BinaryPrimitives.ReadInt64BigEndian(src.Slice(offset, 8)); offset += 8;
        long bodyLen = BinaryPrimitives.ReadInt64BigEndian(src.Slice(offset, 8)); offset += 8;
        ushort attrCount = BinaryPrimitives.ReadUInt16BigEndian(src.Slice(offset, 2)); offset += 2;

        var attrs = new List<TocAttr>(attrCount);
        for (int i = 0; i < attrCount; i++)
            attrs.Add(TocAttr.ReadFrom(src, ref offset, totalSize - offset));
        return new TocEntry(slotIdx, master, bodyOff, bodyLen, attrs);
    }
}

public sealed class TocContent
{
    public List<TocEntry> Entries { get; } = new();

    /// <summary>
    /// Serialise the TOC plaintext into a buffer of exactly <c>plaintextSize</c> bytes — entry
    /// data first, random padding to fill the rest. Throws if entries don't fit.
    /// </summary>
    public byte[] Serialize(int plaintextSize)
    {
        int used = 1 + 2 + Entries.Sum(e => e.SerializedSize);   // version + count + entries
        if (used > plaintextSize)
            throw new InvalidOperationException($"TOC overflow: {used} > {plaintextSize}");
        byte[] buf = new byte[plaintextSize];
        RandomNumberGenerator.Fill(buf);            // pre-fill with random for padding effect
        int off = 0;
        buf[off] = MatrishkaFormatV3.TocVersion; off += 1;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(off, 2), (ushort)Entries.Count); off += 2;
        foreach (var e in Entries) e.WriteTo(buf, ref off);
        return buf;
    }

    public static TocContent Deserialize(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 3) throw new InvalidDataException("TOC plaintext too short");
        int off = 0;
        byte ver = bytes[off]; off += 1;
        if (ver != MatrishkaFormatV3.TocVersion)
            throw new InvalidDataException($"TOC version {ver} != {MatrishkaFormatV3.TocVersion}");
        ushort count = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(off, 2)); off += 2;
        if (count > MatrishkaFormatV3.MaxSlotsPadded)
            throw new InvalidDataException($"TOC count {count} exceeds max {MatrishkaFormatV3.MaxSlotsPadded}");

        var toc = new TocContent();
        for (int i = 0; i < count; i++)
            toc.Entries.Add(TocEntry.ReadFrom(bytes, ref off, bytes.Length));
        return toc;
    }
}

/// <summary>
/// Encrypts/decrypts the variable-size TOC region.
/// On-disk: <c>nonce(12) || ciphertext(N) || mac(32)</c>, total length = N + 44.
/// </summary>
public static class TocCrypto
{
    /// <summary>Total on-disk region size given the plaintext (= ciphertext) length.</summary>
    public static int RegionSize(int plaintextSize) =>
        MatrishkaFormatV3.TocNonceSize + plaintextSize + MatrishkaFormatV3.TocMacSize;

    /// <summary>Plaintext size given the on-disk region size.</summary>
    public static int PlaintextSize(int regionSize) =>
        regionSize - MatrishkaFormatV3.TocNonceSize - MatrishkaFormatV3.TocMacSize;

    /// <summary>Encrypt+MAC <paramref name="content"/> into a region of exactly
    /// <paramref name="regionSize"/> bytes. The plaintext is padded with random bytes to fill.</summary>
    public static byte[] EncryptRegion(byte[] masterMaster, TocContent content, int regionSize)
    {
        int ptSize = PlaintextSize(regionSize);
        if (ptSize <= 0) throw new ArgumentException($"regionSize {regionSize} too small");

        byte[] encKey = KeyDerivationV3.HkdfExpand(masterMaster, KeyDerivationV3.LabelTocEnc, 32);
        byte[] macKey = KeyDerivationV3.HkdfExpand(masterMaster, KeyDerivationV3.LabelTocMac, 32);
        byte[] nonce  = RandomNumberGenerator.GetBytes(MatrishkaFormatV3.TocNonceSize);

        byte[] plain  = content.Serialize(ptSize);
        byte[] cipher = new byte[ptSize];
        using (var aes = new AesCtrTransform(encKey, nonce)) aes.Process(0, plain, cipher);

        byte[] mac = ComputeMac(macKey, nonce, cipher);

        byte[] region = new byte[regionSize];
        nonce.CopyTo(region.AsSpan(0, MatrishkaFormatV3.TocNonceSize));
        cipher.CopyTo(region.AsSpan(MatrishkaFormatV3.TocNonceSize, ptSize));
        mac.CopyTo(region.AsSpan(MatrishkaFormatV3.TocNonceSize + ptSize, MatrishkaFormatV3.TocMacSize));

        CryptographicOperations.ZeroMemory(encKey);
        CryptographicOperations.ZeroMemory(macKey);
        CryptographicOperations.ZeroMemory(plain);
        return region;
    }

    /// <summary>Try to decrypt + verify; returns null on MAC failure (wrong master / no master).</summary>
    public static TocContent? TryDecryptRegion(byte[] masterMaster, ReadOnlySpan<byte> region)
    {
        if (region.Length < MatrishkaFormatV3.TocNonceSize + MatrishkaFormatV3.TocMacSize + 3)
            return null;
        int ptSize = PlaintextSize(region.Length);

        byte[] macKey = KeyDerivationV3.HkdfExpand(masterMaster, KeyDerivationV3.LabelTocMac, 32);
        byte[] nonce  = region.Slice(0, MatrishkaFormatV3.TocNonceSize).ToArray();
        byte[] cipher = region.Slice(MatrishkaFormatV3.TocNonceSize, ptSize).ToArray();
        byte[] mac    = region.Slice(MatrishkaFormatV3.TocNonceSize + ptSize, MatrishkaFormatV3.TocMacSize).ToArray();

        byte[] expected = ComputeMac(macKey, nonce, cipher);
        bool ok = CryptographicOperations.FixedTimeEquals(expected, mac);
        CryptographicOperations.ZeroMemory(macKey);
        CryptographicOperations.ZeroMemory(expected);
        if (!ok) return null;

        byte[] encKey = KeyDerivationV3.HkdfExpand(masterMaster, KeyDerivationV3.LabelTocEnc, 32);
        byte[] plain = new byte[ptSize];
        using (var aes = new AesCtrTransform(encKey, nonce)) aes.Process(0, cipher, plain);
        CryptographicOperations.ZeroMemory(encKey);

        try { return TocContent.Deserialize(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>Generate a region of pure CSPRNG bytes — used when the user opts out of a master.</summary>
    public static byte[] RandomRegion(int regionSize)
    {
        byte[] r = new byte[regionSize];
        RandomNumberGenerator.Fill(r);
        return r;
    }

    private static byte[] ComputeMac(byte[] macKey, byte[] nonce, byte[] cipher)
    {
        using var hmac = new HMACSHA256(macKey);
        hmac.TransformBlock(nonce, 0, nonce.Length, null, 0);
        hmac.TransformFinalBlock(cipher, 0, cipher.Length);
        return hmac.Hash!;
    }
}
