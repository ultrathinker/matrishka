using System.Buffers.Binary;
using Konscious.Security.Cryptography;

namespace Matrishka.Core.V3;

/// <summary>
/// Crypto helpers for v0.3: Argon2id master derivation and HKDF-Expand with length-prefixed
/// info strings (so binary salts can never collide with label bytes). Domain-separation labels
/// all carry the <c>-v3</c> suffix — these are byte-stable and must not change.
/// </summary>
public static class KeyDerivationV3
{
    public static async Task<byte[]> DeriveMasterAsync(
        ReadOnlyMemory<byte> password,
        ReadOnlyMemory<byte> salt,
        KdfParams kdf,
        CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            using var argon = new Argon2id(password.ToArray());
            argon.Salt = salt.ToArray();
            argon.Iterations = kdf.IterationsT;
            argon.MemorySize = kdf.MemoryKb;
            argon.DegreeOfParallelism = kdf.Parallelism;
            ct.ThrowIfCancellationRequested();
            return argon.GetBytes(32);
        }, ct);
    }

    /// <summary>HKDF-Expand with length-prefixed info: <c>[label_len(2 BE)][label][binding_len(2 BE)][binding]</c>.</summary>
    public static byte[] HkdfExpand(
        ReadOnlySpan<byte> prk,
        ReadOnlySpan<byte> label,
        ReadOnlySpan<byte> binding,
        int length)
    {
        byte[] info = BuildInfo(label, binding);
        byte[] output = new byte[length];
        System.Security.Cryptography.HKDF.Expand(
            System.Security.Cryptography.HashAlgorithmName.SHA256, prk, output, info);
        return output;
    }

    public static byte[] HkdfExpand(ReadOnlySpan<byte> prk, ReadOnlySpan<byte> label, int length)
        => HkdfExpand(prk, label, ReadOnlySpan<byte>.Empty, length);

    private static byte[] BuildInfo(ReadOnlySpan<byte> label, ReadOnlySpan<byte> binding)
    {
        if (label.Length > ushort.MaxValue || binding.Length > ushort.MaxValue)
            throw new ArgumentException("Label/binding too long for length-prefix encoding");
        byte[] info = new byte[2 + label.Length + 2 + binding.Length];
        BinaryPrimitives.WriteUInt16BigEndian(info.AsSpan(0, 2), (ushort)label.Length);
        label.CopyTo(info.AsSpan(2, label.Length));
        BinaryPrimitives.WriteUInt16BigEndian(info.AsSpan(2 + label.Length, 2), (ushort)binding.Length);
        binding.CopyTo(info.AsSpan(2 + label.Length + 2, binding.Length));
        return info;
    }

    // === Domain-separation labels (byte-stable forever). ===
    public static readonly byte[] LabelTocEnc      = "matrishka-toc-enc-v3"u8.ToArray();
    public static readonly byte[] LabelTocMac      = "matrishka-toc-mac-v3"u8.ToArray();
    public static readonly byte[] LabelSlotTest    = "matrishka-slot-test-v3"u8.ToArray();
    public static readonly byte[] LabelSlotEnc     = "matrishka-slot-enc-v3"u8.ToArray();
    public static readonly byte[] LabelSlotMask    = "matrishka-slot-payload-mask-v3"u8.ToArray();
    public static readonly byte[] LabelBodyEnc     = "matrishka-body-enc-v3"u8.ToArray();
    public static readonly byte[] LabelBodyMac     = "matrishka-body-mac-v3"u8.ToArray();
    public static readonly byte[] LabelBodyNonce   = "matrishka-body-nonce-v3"u8.ToArray();
    public static readonly byte[] LabelTailMac     = "matrishka-tail-mac-v3"u8.ToArray();
}
