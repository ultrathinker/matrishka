using System.Buffers.Binary;
using System.Security.Cryptography;
using Matrishka.Core;

namespace Matrishka.Tests;

public class AesCtrTests
{
    private static byte[] Hex(string s) => Convert.FromHexString(s.Replace(" ", "").Replace("\n", ""));

    [Fact]
    public void NistSp80038A_F55_Aes256Ctr_ProducesExpectedCiphertext()
    {
        byte[] key = Hex("603deb1015ca71be2b73aef0857d7781 1f352c073b6108d72d9810a30914dff4");
        byte[] initCounter = Hex("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff");

        byte[] nonce = initCounter[..12];
        uint startCounter = BinaryPrimitives.ReadUInt32BigEndian(initCounter.AsSpan(12, 4));

        byte[] plaintext = Hex(
            "6bc1bee22e409f96e93d7e117393172a" +
            "ae2d8a571e03ac9c9eb76fac45af8e51" +
            "30c81c46a35ce411e5fbc1191a0a52ef" +
            "f69f2445df4f9b17ad2b417be66c3710");
        byte[] expectedCipher = Hex(
            "601ec313775789a5b7a7f504bbf3d228" +
            "f443e3ca4d62b59aca84e990cacaf5c5" +
            "2b0930daa23de94ce87017ba2d84988d" +
            "dfc9c58db67aada613c2dd08457941a6");

        long startOffset = (long)startCounter * 16L;

        byte[] output = new byte[plaintext.Length];
        using var ctr = new AesCtrTransform(key, nonce);
        ctr.Process(startOffset, plaintext, output);

        Assert.Equal(expectedCipher, output);
    }

    [Fact]
    public void Process_IsSymmetric_EncryptThenDecryptRoundtrip()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] plaintext = RandomNumberGenerator.GetBytes(1024);
        byte[] cipher = new byte[1024];
        byte[] roundtrip = new byte[1024];

        using (var enc = new AesCtrTransform(key, nonce))
            enc.Process(0, plaintext, cipher);
        using (var dec = new AesCtrTransform(key, nonce))
            dec.Process(0, cipher, roundtrip);

        Assert.Equal(plaintext, roundtrip);
    }

    [Fact]
    public void Process_RandomAccess_AtMidBlockOffset_MatchesFullStream()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] plaintext = RandomNumberGenerator.GetBytes(4096);
        byte[] fullCipher = new byte[4096];

        using (var enc = new AesCtrTransform(key, nonce))
            enc.Process(0, plaintext, fullCipher);

        const int start = 37;
        const int len = 1923;
        byte[] partialCipher = new byte[len];
        using (var enc2 = new AesCtrTransform(key, nonce))
            enc2.Process(start, plaintext.AsSpan(start, len), partialCipher);

        Assert.Equal(fullCipher.AsSpan(start, len).ToArray(), partialCipher);
    }

    [Fact]
    public void Process_CrossBlockBoundary_Decrypts()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] plaintext = RandomNumberGenerator.GetBytes(48);
        byte[] cipher = new byte[48];

        using (var enc = new AesCtrTransform(key, nonce))
            enc.Process(0, plaintext, cipher);

        byte[] middle = new byte[20];
        using (var dec = new AesCtrTransform(key, nonce))
            dec.Process(14, cipher.AsSpan(14, 20), middle);

        Assert.Equal(plaintext.AsSpan(14, 20).ToArray(), middle);
    }

    [Fact]
    public void Process_RejectsCounterOverflow()
    {
        byte[] key = new byte[32];
        byte[] nonce = new byte[12];
        byte[] data = new byte[16];

        using var ctr = new AesCtrTransform(key, nonce);
        long maxValidOffset = ((1L << 32) - 1) * 16;
        Assert.Throws<InvalidOperationException>(() =>
            ctr.Process(maxValidOffset + 16, data, new byte[16]));
    }
}
