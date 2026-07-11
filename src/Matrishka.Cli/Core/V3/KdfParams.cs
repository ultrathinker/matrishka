namespace Matrishka.Core.V3;

/// <summary>
/// Argon2id parameters, serialised as the 4 plaintext bytes at the very end of every v0.3 file:
/// <c>[version(1) | argon2_t(1) | argon2_m_log2_MB(1) | argon2_p(1)]</c>. The version byte gates
/// the entire format — bumping it is a one-time breaking change.
/// </summary>
public readonly record struct KdfParams(int IterationsT, int MemoryLog2MB, int Parallelism)
{
    public int MemoryKb => 1024 << MemoryLog2MB;

    public static KdfParams Fast     => new(2, 5, 2);   // ~0.5 s
    public static KdfParams Normal   => new(3, 6, 2);   // ~1 s
    public static KdfParams Paranoid => new(4, 8, 4);   // ~4 s

    public static bool TryParseStrength(string name, out KdfParams result)
    {
        result = name?.ToLowerInvariant() switch
        {
            "fast"     => Fast,
            "normal"   => Normal,
            "paranoid" => Paranoid,
            _          => default,
        };
        return name?.ToLowerInvariant() is "fast" or "normal" or "paranoid";
    }

    public byte[] Serialize()
    {
        byte[] buf = new byte[MatrishkaFormatV3.KdfParamsSize];
        buf[0] = MatrishkaFormatV3.FormatVersion;
        buf[1] = checked((byte)IterationsT);
        buf[2] = checked((byte)MemoryLog2MB);
        buf[3] = checked((byte)Parallelism);
        return buf;
    }

    public static KdfParams Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != MatrishkaFormatV3.KdfParamsSize)
            throw new ArgumentException($"Expected {MatrishkaFormatV3.KdfParamsSize} bytes, got {bytes.Length}");
        if (bytes[0] != MatrishkaFormatV3.FormatVersion)
            throw new InvalidDataException(
                $"Unsupported Matrishka format version: {bytes[0]} (expected {MatrishkaFormatV3.FormatVersion}). " +
                "This binary speaks v0.3 only.");

        int t = bytes[1]; int m = bytes[2]; int p = bytes[3];
        if (t < 1) throw new InvalidDataException($"Invalid Argon2 t={t}");
        if (m < 4 || m > 20) throw new InvalidDataException($"Invalid Argon2 m_log2={m}");
        if (p < 1) throw new InvalidDataException($"Invalid Argon2 p={p}");
        return new KdfParams(t, m, p);
    }
}
