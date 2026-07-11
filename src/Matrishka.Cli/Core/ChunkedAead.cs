using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Matrishka.Core;

/// <summary>
/// Chunked Authenticated Encryption with Associated Data for the matrishka v2 format.
/// Each plaintext is split into fixed-size chunks; each chunk is AES-256-CTR encrypted then
/// signed with HMAC-SHA256 over <c>chunk_index_be64 || ciphertext</c>. The chunk index in the
/// MAC input prevents reordering / swapping attacks.
/// </summary>
/// <remarks>
/// Wire layout of the encrypted region (between the outer free-box header and the footer):
/// <code>
///   [chunk 0 ciphertext (ChunkSize)] [HMAC₀ (MacSize=32)]
///   [chunk 1 ciphertext (ChunkSize)] [HMAC₁ (MacSize=32)]
///   ...
///   [chunk N-1 ciphertext (≤ChunkSize)] [HMAC_{N-1} (MacSize=32)]
/// </code>
/// </remarks>
public static class ChunkedAead
{
    /// <summary>Plaintext bytes per chunk (1 MiB). Last chunk may be shorter.</summary>
    public const int ChunkSize = 1 << 20;

    /// <summary>HMAC-SHA256 output size in bytes.</summary>
    public const int MacSize = 32;

    /// <summary>Per-chunk on-disk overhead (the appended MAC).</summary>
    public const int ChunkOverhead = MacSize;

    /// <summary>
    /// Decodes the plaintext secret size and chunk count from the on-disk encrypted region size.
    /// </summary>
    public static (long SecretSize, long ChunkCount) DecodeRegionSize(long encryptedRegionSize)
    {
        if (encryptedRegionSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(encryptedRegionSize));

        long perFullChunk = ChunkSize + MacSize;
        long fullChunks = encryptedRegionSize / perFullChunk;
        long remainder = encryptedRegionSize % perFullChunk;

        if (remainder == 0)
        {
            if (fullChunks == 0)
                throw new InvalidDataException("Encrypted region too small");
            return (fullChunks * ChunkSize, fullChunks);
        }

        if (remainder <= MacSize)
            throw new InvalidDataException(
                $"Encrypted region is truncated: trailing {remainder} bytes cannot hold a chunk+MAC");

        int lastChunkPlaintextSize = (int)(remainder - MacSize);
        long secretSize = fullChunks * ChunkSize + lastChunkPlaintextSize;
        return (secretSize, fullChunks + 1);
    }

    /// <summary>Encrypted-region size on disk for a given plaintext secret size.</summary>
    public static long EncodeRegionSize(long secretSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(secretSize);
        long fullChunks = secretSize / ChunkSize;
        int lastPlaintext = (int)(secretSize % ChunkSize);
        return lastPlaintext == 0
            ? fullChunks * (ChunkSize + MacSize)
            : fullChunks * (ChunkSize + MacSize) + lastPlaintext + MacSize;
    }

    /// <summary>Number of chunks for a given plaintext size.</summary>
    public static long ChunkCount(long secretSize) => (secretSize + ChunkSize - 1) / ChunkSize;

    /// <summary>Plaintext size of a specific chunk (last one may be shorter).</summary>
    public static int PlaintextChunkSize(long chunkIndex, long secretSize)
    {
        long totalChunks = ChunkCount(secretSize);
        if (chunkIndex < 0 || chunkIndex >= totalChunks)
            throw new ArgumentOutOfRangeException(nameof(chunkIndex));
        if (chunkIndex == totalChunks - 1)
        {
            int last = (int)(secretSize - chunkIndex * ChunkSize);
            return last == 0 ? ChunkSize : last;
        }
        return ChunkSize;
    }

    /// <summary>File offset (within the cover file) of the chunk's ciphertext start.</summary>
    public static long ChunkFileOffset(long chunkIndex, long encryptedRegionStart) =>
        encryptedRegionStart + chunkIndex * (long)(ChunkSize + MacSize);

    /// <summary>Plaintext offset where this chunk's first byte lives in the logical secret.</summary>
    public static long PlaintextOffsetForChunk(long chunkIndex) => chunkIndex * (long)ChunkSize;

    /// <summary>
    /// Encrypts <paramref name="plaintext"/> in place using <paramref name="aes"/> at the proper
    /// plaintext offset for <paramref name="chunkIndex"/>, then computes and writes the HMAC into
    /// <paramref name="macOut"/>.
    /// </summary>
    public static void EncryptAndSign(
        AesCtrTransform aes,
        HMACSHA256 hmac,
        long chunkIndex,
        ReadOnlySpan<byte> plaintext,
        Span<byte> ciphertextOut,
        Span<byte> macOut)
    {
        if (ciphertextOut.Length != plaintext.Length)
            throw new ArgumentException("ciphertextOut must match plaintext length");
        if (macOut.Length != MacSize)
            throw new ArgumentException($"macOut must be {MacSize} bytes");

        long plaintextOffset = PlaintextOffsetForChunk(chunkIndex);
        aes.Process(plaintextOffset, plaintext, ciphertextOut);

        ComputeChunkMac(hmac, chunkIndex, ciphertextOut, macOut);
    }

    /// <summary>
    /// Verifies the HMAC and decrypts the ciphertext for the given chunk. Throws
    /// <see cref="CryptographicException"/> if the MAC does not match (constant-time compare).
    /// </summary>
    public static void VerifyAndDecrypt(
        AesCtrTransform aes,
        HMACSHA256 hmac,
        long chunkIndex,
        ReadOnlySpan<byte> ciphertext,
        ReadOnlySpan<byte> expectedMac,
        Span<byte> plaintextOut)
    {
        if (plaintextOut.Length != ciphertext.Length)
            throw new ArgumentException("plaintextOut must match ciphertext length");
        if (expectedMac.Length != MacSize)
            throw new ArgumentException($"expectedMac must be {MacSize} bytes");

        Span<byte> actualMac = stackalloc byte[MacSize];
        ComputeChunkMac(hmac, chunkIndex, ciphertext, actualMac);

        if (!CryptographicOperations.FixedTimeEquals(actualMac, expectedMac))
        {
            throw new CryptographicException(
                $"Chunk {chunkIndex}: HMAC verification failed (file tampered or corrupted)");
        }

        long plaintextOffset = PlaintextOffsetForChunk(chunkIndex);
        aes.Process(plaintextOffset, ciphertext, plaintextOut);
    }

    /// <summary>HMAC-SHA256(chunk_index_be64 || ciphertext). The HMAC instance is reused by Reset.</summary>
    private static void ComputeChunkMac(
        HMACSHA256 hmac, long chunkIndex, ReadOnlySpan<byte> ciphertext, Span<byte> macOut)
    {
        Span<byte> idxBuf = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(idxBuf, (ulong)chunkIndex);

        // HMACSHA256 has no incremental update on byte arrays for hash reuse without ICryptoTransform,
        // but we can use TransformBlock/TransformFinalBlock for streaming. To keep things simple and
        // allocate-free in the hot path, concat into a pooled buffer.
        var pool = ArrayPool<byte>.Shared;
        int macInputSize = 8 + ciphertext.Length;
        byte[] macInput = pool.Rent(macInputSize);
        try
        {
            idxBuf.CopyTo(macInput.AsSpan(0, 8));
            ciphertext.CopyTo(macInput.AsSpan(8, ciphertext.Length));
            if (!hmac.TryComputeHash(macInput.AsSpan(0, macInputSize), macOut, out int written) || written != MacSize)
            {
                throw new CryptographicException("HMAC computation failed");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(macInput.AsSpan(0, macInputSize));
            pool.Return(macInput);
        }
    }
}
