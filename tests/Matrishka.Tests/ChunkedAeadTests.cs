using System.Security.Cryptography;
using Matrishka.Core;

namespace Matrishka.Tests;

public class ChunkedAeadTests
{
    [Fact]
    public void EncodeDecode_RegionSize_RoundtripsAcrossSizes()
    {
        long[] sizes =
        [
            1,
            ChunkedAead.ChunkSize - 1,
            ChunkedAead.ChunkSize,
            ChunkedAead.ChunkSize + 1,
            ChunkedAead.ChunkSize * 3,
            ChunkedAead.ChunkSize * 3 + 7,
            ChunkedAead.ChunkSize * 100,
        ];

        foreach (var secretSize in sizes)
        {
            long encoded = ChunkedAead.EncodeRegionSize(secretSize);
            (long decoded, long chunkCount) = ChunkedAead.DecodeRegionSize(encoded);
            Assert.Equal(secretSize, decoded);
            Assert.Equal(ChunkedAead.ChunkCount(secretSize), chunkCount);
        }
    }

    [Fact]
    public void EncryptDecrypt_Roundtrip_AcrossChunkBoundaries()
    {
        byte[] encKey = RandomNumberGenerator.GetBytes(32);
        byte[] macKey = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);

        long secretSize = ChunkedAead.ChunkSize * 2 + 12345;
        byte[] plaintext = RandomNumberGenerator.GetBytes((int)secretSize);
        long chunkCount = ChunkedAead.ChunkCount(secretSize);

        using var aes = new AesCtrTransform(encKey, nonce);
        using var hmac = new HMACSHA256(macKey);

        byte[] ciphertext = new byte[secretSize];
        byte[][] macs = new byte[chunkCount][];

        for (long i = 0; i < chunkCount; i++)
        {
            int cs = ChunkedAead.PlaintextChunkSize(i, secretSize);
            long off = ChunkedAead.PlaintextOffsetForChunk(i);
            macs[i] = new byte[ChunkedAead.MacSize];
            ChunkedAead.EncryptAndSign(aes, hmac, i,
                plaintext.AsSpan((int)off, cs),
                ciphertext.AsSpan((int)off, cs),
                macs[i]);
        }

        byte[] recovered = new byte[secretSize];
        for (long i = 0; i < chunkCount; i++)
        {
            int cs = ChunkedAead.PlaintextChunkSize(i, secretSize);
            long off = ChunkedAead.PlaintextOffsetForChunk(i);
            ChunkedAead.VerifyAndDecrypt(aes, hmac, i,
                ciphertext.AsSpan((int)off, cs),
                macs[i],
                recovered.AsSpan((int)off, cs));
        }

        Assert.Equal(plaintext, recovered);
    }

    [Fact]
    public void BitFlipInCiphertext_IsDetected()
    {
        byte[] encKey = RandomNumberGenerator.GetBytes(32);
        byte[] macKey = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);

        byte[] plaintext = RandomNumberGenerator.GetBytes(2048);
        byte[] ciphertext = new byte[2048];
        byte[] mac = new byte[ChunkedAead.MacSize];

        using var aes = new AesCtrTransform(encKey, nonce);
        using var hmac = new HMACSHA256(macKey);

        ChunkedAead.EncryptAndSign(aes, hmac, 0, plaintext, ciphertext, mac);

        // Flip one bit
        ciphertext[100] ^= 0x01;

        var ex = Assert.Throws<CryptographicException>(() =>
            ChunkedAead.VerifyAndDecrypt(aes, hmac, 0, ciphertext, mac, new byte[2048]));
        Assert.Contains("HMAC verification failed", ex.Message);
    }

    [Fact]
    public void BitFlipInMac_IsDetected()
    {
        byte[] encKey = RandomNumberGenerator.GetBytes(32);
        byte[] macKey = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);

        byte[] plaintext = RandomNumberGenerator.GetBytes(500);
        byte[] ciphertext = new byte[500];
        byte[] mac = new byte[ChunkedAead.MacSize];

        using var aes = new AesCtrTransform(encKey, nonce);
        using var hmac = new HMACSHA256(macKey);

        ChunkedAead.EncryptAndSign(aes, hmac, 0, plaintext, ciphertext, mac);
        mac[0] ^= 0xFF;

        Assert.Throws<CryptographicException>(() =>
            ChunkedAead.VerifyAndDecrypt(aes, hmac, 0, ciphertext, mac, new byte[500]));
    }

    [Fact]
    public void WrongChunkIndex_IsDetected()
    {
        // Reordering attack: swap two chunks' ciphertexts. Each verifies fine in isolation if we
        // don't bind to index, but with chunk_index in the HMAC input, verification with the
        // wrong index fails.
        byte[] encKey = RandomNumberGenerator.GetBytes(32);
        byte[] macKey = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);

        byte[] plain = RandomNumberGenerator.GetBytes(1000);
        byte[] cipher = new byte[1000];
        byte[] mac = new byte[ChunkedAead.MacSize];

        using var aes = new AesCtrTransform(encKey, nonce);
        using var hmac = new HMACSHA256(macKey);

        ChunkedAead.EncryptAndSign(aes, hmac, chunkIndex: 0, plain, cipher, mac);

        Assert.Throws<CryptographicException>(() =>
            ChunkedAead.VerifyAndDecrypt(aes, hmac, chunkIndex: 5, cipher, mac, new byte[1000]));
    }

    [Fact]
    public void DecodeRegionSize_RejectsTruncatedLastChunk()
    {
        // 1 full chunk (ChunkSize + 32B MAC) + 20 trailing bytes = remainder 20 ≤ MacSize → invalid
        long truncated = (ChunkedAead.ChunkSize + ChunkedAead.MacSize) + 20;
        Assert.Throws<InvalidDataException>(() => ChunkedAead.DecodeRegionSize(truncated));
    }
}
