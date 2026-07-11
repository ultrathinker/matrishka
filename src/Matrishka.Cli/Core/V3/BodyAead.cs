using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Matrishka.Core.V3;

/// <summary>
/// Body-region AEAD: chunked AES-256-CTR + HMAC-SHA256, with keys + nonce bound to the slot
/// index so two secrets that accidentally share <c>body_master</c> still get distinct keystreams.
/// </summary>
public static class BodyAead
{
    public static (byte[] EncKey, byte[] MacKey, byte[] Nonce) DeriveKeys(byte[] bodyMaster, int slotIndex)
    {
        Span<byte> binding = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(binding, (ushort)slotIndex);
        byte[] encKey = KeyDerivationV3.HkdfExpand(bodyMaster, KeyDerivationV3.LabelBodyEnc,   binding, 32);
        byte[] macKey = KeyDerivationV3.HkdfExpand(bodyMaster, KeyDerivationV3.LabelBodyMac,   binding, 32);
        byte[] nonce  = KeyDerivationV3.HkdfExpand(bodyMaster, KeyDerivationV3.LabelBodyNonce, binding, 12);
        return (encKey, macKey, nonce);
    }

    public static async Task<long> EncryptStreamAsync(
        Stream src, Stream dst,
        byte[] encKey, byte[] macKey, byte[] nonce,
        long secretSize,
        IProgress<double>? progress, CancellationToken ct)
    {
        long encodedRegionSize = ChunkedAead.EncodeRegionSize(secretSize);
        using var aes = new AesCtrTransform(encKey, nonce);
        using var hmac = new HMACSHA256(macKey);

        byte[] plainBuf = new byte[ChunkedAead.ChunkSize];
        byte[] cipherBuf = new byte[ChunkedAead.ChunkSize];
        byte[] macBuf = new byte[ChunkedAead.MacSize];

        long chunkCount = ChunkedAead.ChunkCount(secretSize);
        try
        {
            for (long i = 0; i < chunkCount; i++)
            {
                int chunkSize = ChunkedAead.PlaintextChunkSize(i, secretSize);
                int read = 0;
                while (read < chunkSize)
                {
                    int n = await src.ReadAsync(plainBuf.AsMemory(read, chunkSize - read), ct);
                    if (n <= 0) throw new InvalidOperationException(
                        $"Secret stream shrank mid-pack at chunk {i} ({read}/{chunkSize})");
                    read += n;
                }
                ChunkedAead.EncryptAndSign(aes, hmac, i,
                    plainBuf.AsSpan(0, chunkSize), cipherBuf.AsSpan(0, chunkSize), macBuf);
                await dst.WriteAsync(cipherBuf.AsMemory(0, chunkSize), ct);
                await dst.WriteAsync(macBuf.AsMemory(0, ChunkedAead.MacSize), ct);
                progress?.Report((double)(ChunkedAead.PlaintextOffsetForChunk(i) + chunkSize) / secretSize);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBuf);
            CryptographicOperations.ZeroMemory(cipherBuf);
            CryptographicOperations.ZeroMemory(macBuf);
        }
        return encodedRegionSize;
    }

    public static async Task DecryptStreamAsync(
        Stream src, long encryptedStart, Stream dst,
        byte[] encKey, byte[] macKey, byte[] nonce,
        long secretSize,
        IProgress<double>? progress, CancellationToken ct)
    {
        using var aes = new AesCtrTransform(encKey, nonce);
        using var hmac = new HMACSHA256(macKey);

        byte[] cipherBuf = new byte[ChunkedAead.ChunkSize];
        byte[] plainBuf = new byte[ChunkedAead.ChunkSize];
        byte[] macBuf = new byte[ChunkedAead.MacSize];

        long chunkCount = ChunkedAead.ChunkCount(secretSize);
        try
        {
            for (long i = 0; i < chunkCount; i++)
            {
                int chunkSize = ChunkedAead.PlaintextChunkSize(i, secretSize);
                long chunkFileOffset = ChunkedAead.ChunkFileOffset(i, encryptedStart);
                src.Position = chunkFileOffset;
                await ReadExactAsync(src, cipherBuf.AsMemory(0, chunkSize), ct);
                await ReadExactAsync(src, macBuf.AsMemory(0, ChunkedAead.MacSize), ct);
                ChunkedAead.VerifyAndDecrypt(aes, hmac, i,
                    cipherBuf.AsSpan(0, chunkSize), macBuf.AsSpan(0, ChunkedAead.MacSize),
                    plainBuf.AsSpan(0, chunkSize));
                await dst.WriteAsync(plainBuf.AsMemory(0, chunkSize), ct);
                progress?.Report((double)(ChunkedAead.PlaintextOffsetForChunk(i) + chunkSize) / secretSize);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(cipherBuf);
            CryptographicOperations.ZeroMemory(plainBuf);
            CryptographicOperations.ZeroMemory(macBuf);
        }
    }

    private static async Task ReadExactAsync(Stream s, Memory<byte> buf, CancellationToken ct)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await s.ReadAsync(buf[read..], ct);
            if (n <= 0) throw new EndOfStreamException($"Unexpected EOF (needed {buf.Length}, got {read})");
            read += n;
        }
    }
}
