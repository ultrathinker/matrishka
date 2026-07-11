using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Matrishka.Core.V3;

/// <summary>
/// A single 108-byte slot, identical in wire format to v0.2 but with v3 HKDF labels.
/// Layout: <c>salt(16) | nonce(12) | enc_payload(48) | mac(32)</c>.
/// Decrypted plaintext: <c>body_master(32) | body_offset(8 BE) | body_length(8 BE)</c>.
/// </summary>
public readonly record struct SlotV3(byte[] Salt, byte[] Nonce, byte[] EncPayload, byte[] Mac)
{
    public static SlotV3 Read(ReadOnlySpan<byte> raw)
    {
        if (raw.Length != MatrishkaFormatV3.SlotSize)
            throw new ArgumentException($"slot must be {MatrishkaFormatV3.SlotSize} bytes");
        return new SlotV3(
            raw.Slice(0, 16).ToArray(),
            raw.Slice(16, 12).ToArray(),
            raw.Slice(28, 48).ToArray(),
            raw.Slice(76, 32).ToArray());
    }

    public void Write(Span<byte> dst)
    {
        if (dst.Length != MatrishkaFormatV3.SlotSize) throw new ArgumentException();
        Salt.CopyTo(dst.Slice(0, 16));
        Nonce.CopyTo(dst.Slice(16, 12));
        EncPayload.CopyTo(dst.Slice(28, 48));
        Mac.CopyTo(dst.Slice(76, 32));
    }

    /// <summary>Cryptographically-random decoy slot, indistinguishable from a real one.</summary>
    public static SlotV3 Random() => new(
        RandomNumberGenerator.GetBytes(16),
        RandomNumberGenerator.GetBytes(12),
        RandomNumberGenerator.GetBytes(48),
        RandomNumberGenerator.GetBytes(32));
}

public readonly record struct SlotPayload(byte[] BodyMaster, long BodyOffset, long BodyLength)
{
    public byte[] Serialize()
    {
        byte[] buf = new byte[48];
        BodyMaster.CopyTo(buf.AsSpan(0, 32));
        BinaryPrimitives.WriteInt64BigEndian(buf.AsSpan(32, 8), BodyOffset);
        BinaryPrimitives.WriteInt64BigEndian(buf.AsSpan(40, 8), BodyLength);
        return buf;
    }

    public static SlotPayload Deserialize(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 48) throw new ArgumentException();
        return new SlotPayload(
            bytes.Slice(0, 32).ToArray(),
            BinaryPrimitives.ReadInt64BigEndian(bytes.Slice(32, 8)),
            BinaryPrimitives.ReadInt64BigEndian(bytes.Slice(40, 8)));
    }
}

public static class SlotCrypto
{
    public static SlotV3 Build(byte[] ownMaster, SlotPayload payload)
    {
        byte[] salt  = RandomNumberGenerator.GetBytes(MatrishkaFormatV3.SlotSaltSize);
        byte[] nonce = RandomNumberGenerator.GetBytes(MatrishkaFormatV3.SlotNonceSize);

        byte[] testKey = KeyDerivationV3.HkdfExpand(ownMaster, KeyDerivationV3.LabelSlotTest, salt, 32);
        byte[] encKey  = KeyDerivationV3.HkdfExpand(ownMaster, KeyDerivationV3.LabelSlotEnc,  salt, 32);
        byte[] mask    = KeyDerivationV3.HkdfExpand(encKey,    KeyDerivationV3.LabelSlotMask,         48);

        byte[] plain  = payload.Serialize();
        byte[] masked = new byte[48];
        for (int i = 0; i < 48; i++) masked[i] = (byte)(plain[i] ^ mask[i]);

        byte[] encPayload = new byte[48];
        using (var aes = new AesCtrTransform(encKey, nonce)) aes.Process(0, masked, encPayload);

        byte[] mac = new byte[32];
        ComputeSlotMac(testKey, salt, nonce, encPayload, mac);

        CryptographicOperations.ZeroMemory(testKey);
        CryptographicOperations.ZeroMemory(encKey);
        CryptographicOperations.ZeroMemory(mask);
        CryptographicOperations.ZeroMemory(plain);
        CryptographicOperations.ZeroMemory(masked);
        return new SlotV3(salt, nonce, encPayload, mac);
    }

    public static bool Test(byte[] ownMaster, SlotV3 slot)
    {
        byte[] testKey = KeyDerivationV3.HkdfExpand(ownMaster, KeyDerivationV3.LabelSlotTest, slot.Salt, 32);
        byte[] expected = new byte[32];
        ComputeSlotMac(testKey, slot.Salt, slot.Nonce, slot.EncPayload, expected);
        bool ok = CryptographicOperations.FixedTimeEquals(expected, slot.Mac);
        CryptographicOperations.ZeroMemory(testKey);
        CryptographicOperations.ZeroMemory(expected);
        return ok;
    }

    public static SlotPayload Decrypt(byte[] ownMaster, SlotV3 slot)
    {
        byte[] encKey = KeyDerivationV3.HkdfExpand(ownMaster, KeyDerivationV3.LabelSlotEnc, slot.Salt, 32);
        byte[] mask   = KeyDerivationV3.HkdfExpand(encKey,    KeyDerivationV3.LabelSlotMask, 48);

        byte[] masked = new byte[48];
        using (var aes = new AesCtrTransform(encKey, slot.Nonce)) aes.Process(0, slot.EncPayload, masked);

        byte[] plain = new byte[48];
        for (int i = 0; i < 48; i++) plain[i] = (byte)(masked[i] ^ mask[i]);

        var payload = SlotPayload.Deserialize(plain);
        CryptographicOperations.ZeroMemory(encKey);
        CryptographicOperations.ZeroMemory(mask);
        CryptographicOperations.ZeroMemory(masked);
        CryptographicOperations.ZeroMemory(plain);
        return payload;
    }

    private static void ComputeSlotMac(byte[] testKey, byte[] salt, byte[] nonce, byte[] encPayload, byte[] dst)
    {
        using var hmac = new HMACSHA256(testKey);
        hmac.TransformBlock(salt, 0, salt.Length, null, 0);
        hmac.TransformBlock(nonce, 0, nonce.Length, null, 0);
        hmac.TransformFinalBlock(encPayload, 0, encPayload.Length);
        hmac.Hash!.CopyTo(dst.AsSpan());
    }
}
