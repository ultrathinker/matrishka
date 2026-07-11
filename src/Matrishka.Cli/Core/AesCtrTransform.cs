using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Matrishka.Core;

/// <summary>
/// AES-256 Counter-mode transform with byte-granular random access. The 16-byte counter
/// block is <c>nonce(12) || counter_be32(4)</c>; encryption = decryption (CTR is symmetric).
/// </summary>
/// <remarks>
/// Instances are NOT thread-safe — create one per concurrent operation.
/// Counter overflow (≥2^32 blocks ≈ 64 GB) throws <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed class AesCtrTransform : IDisposable
{
    private const int AesKeySize = 32;     // AES-256
    private const int AesBlockSize = 16;
    private const int NonceSize = 12;

    private readonly Aes _aes;
    private readonly byte[] _nonce;
    private bool _disposed;

    /// <summary>Initializes the transform with a 32-byte AES-256 key and a 12-byte nonce.</summary>
    public AesCtrTransform(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce)
    {
        if (key.Length != AesKeySize)
        {
            throw new ArgumentException(
                $"Key must be {AesKeySize} bytes (got {key.Length})", nameof(key));
        }
        if (nonce.Length != NonceSize)
        {
            throw new ArgumentException(
                $"Nonce must be {NonceSize} bytes (got {nonce.Length})", nameof(nonce));
        }

        _aes = Aes.Create();
        _aes.Mode = CipherMode.ECB;
        _aes.Padding = PaddingMode.None;
        _aes.Key = key.ToArray();
        _nonce = nonce.ToArray();
    }

    /// <summary>
    /// XORs <paramref name="input"/> with the keystream starting at <paramref name="plaintextOffset"/>
    /// and writes the result to <paramref name="output"/>. Buffers must be the same length.
    /// </summary>
    public void Process(long plaintextOffset, ReadOnlySpan<byte> input, Span<byte> output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (input.Length != output.Length)
        {
            throw new ArgumentException("input and output must be the same length");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(plaintextOffset);
        if (input.IsEmpty) return;

        long blockIndexStart = plaintextOffset / AesBlockSize;
        int inBlockOffset = (int)(plaintextOffset % AesBlockSize);

        long endOffset = plaintextOffset + input.Length;
        long blockIndexEnd = (endOffset + AesBlockSize - 1) / AesBlockSize;
        long blockCount = blockIndexEnd - blockIndexStart;

        if (blockIndexEnd > 1L << 32)
        {
            throw new InvalidOperationException(
                $"AES-CTR counter overflow: required block index {blockIndexEnd} exceeds 2^32");
        }

        int totalBytes = checked((int)(blockCount * AesBlockSize));
        var pool = ArrayPool<byte>.Shared;
        byte[] counterBuf = pool.Rent(totalBytes);
        byte[] keystreamBuf = pool.Rent(totalBytes);
        try
        {
            for (long i = 0; i < blockCount; i++)
            {
                int blockOffset = (int)(i * AesBlockSize);
                Span<byte> blk = counterBuf.AsSpan(blockOffset, AesBlockSize);
                _nonce.CopyTo(blk[..NonceSize]);
                BinaryPrimitives.WriteUInt32BigEndian(
                    blk.Slice(NonceSize, 4),
                    (uint)(blockIndexStart + i));
            }

            int written = _aes.EncryptEcb(
                counterBuf.AsSpan(0, totalBytes),
                keystreamBuf.AsSpan(0, totalBytes),
                PaddingMode.None);
            if (written != totalBytes)
            {
                throw new CryptographicException(
                    $"AES-ECB produced {written} bytes, expected {totalBytes}");
            }

            ReadOnlySpan<byte> keystream = keystreamBuf.AsSpan(inBlockOffset, input.Length);
            for (int i = 0; i < input.Length; i++)
            {
                output[i] = (byte)(input[i] ^ keystream[i]);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(counterBuf.AsSpan(0, totalBytes));
            CryptographicOperations.ZeroMemory(keystreamBuf.AsSpan(0, totalBytes));
            pool.Return(counterBuf);
            pool.Return(keystreamBuf);
        }
    }

    /// <summary>Zeros the nonce and disposes the AES instance.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        CryptographicOperations.ZeroMemory(_nonce);
        _aes.Dispose();
        _disposed = true;
    }
}
