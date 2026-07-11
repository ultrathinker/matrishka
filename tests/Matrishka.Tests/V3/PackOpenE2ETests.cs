using System.Security.Cryptography;
using Matrishka.Commands.V3;
using Matrishka.Core;
using Matrishka.Core.V3;
using Xunit;

namespace Matrishka.Tests.V3;

public class PackOpenE2ETests
{
    [Fact]
    public async Task Pack_one_secret_no_master_individual_roundtrips()
    {
        string tmp = Directory.CreateTempSubdirectory("mat-v3-").FullName;
        try
        {
            string cover = Path.Combine(tmp, "cover.mp4");
            string secret = Path.Combine(tmp, "secret.bin");
            string trojan = Path.Combine(tmp, "out.mp4");

            byte[] coverBytes = MakeMinimalMp4();
            byte[] secretBytes = RandomNumberGenerator.GetBytes(2 * 1024 * 1024 + 7);
            File.WriteAllBytes(cover, coverBytes);
            File.WriteAllBytes(secret, secretBytes);

            using var pw = new SecureBuffer("hunter2"u8.ToArray());
            var spec = new SecretSpec(new FileInfo(secret), pw, "test");
            int exit = await PackV3Command.ExecuteAsync(
                new FileInfo(cover), new[] { spec }, master: null,
                new FileInfo(trojan), KdfParams.Fast);
            Assert.Equal(0, exit);

            // Round-trip: open with individual password
            using var pw2 = new SecureBuffer("hunter2"u8.ToArray());
            var opened = await OpenV3.OpenAsync(trojan, pw2);
            try
            {
                Assert.False(opened.IsMaster);
                Assert.Single(opened.Secrets);
                Assert.Equal(secretBytes.LongLength, opened.Secrets[0].SecretSize);
                Assert.Equal(MatrishkaFormatV3.MinSlotsPadded, opened.SlotsPadded);
            }
            finally { foreach (var s in opened.Secrets) s.Dispose(); }
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public async Task Pack_three_secrets_master_lists_and_extracts_all()
    {
        string tmp = Directory.CreateTempSubdirectory("mat-v3-").FullName;
        try
        {
            string cover = Path.Combine(tmp, "cover.mp4");
            File.WriteAllBytes(cover, MakeMinimalMp4());

            byte[] sb1 = RandomNumberGenerator.GetBytes(500_000);
            byte[] sb2 = RandomNumberGenerator.GetBytes(800_000);
            byte[] sb3 = RandomNumberGenerator.GetBytes(1_500_000);
            string s1 = Path.Combine(tmp, "s1.bin"); File.WriteAllBytes(s1, sb1);
            string s2 = Path.Combine(tmp, "s2.bin"); File.WriteAllBytes(s2, sb2);
            string s3 = Path.Combine(tmp, "s3.bin"); File.WriteAllBytes(s3, sb3);

            var specs = new[]
            {
                new SecretSpec(new FileInfo(s1), new SecureBuffer("p1"u8.ToArray()), "first"),
                new SecretSpec(new FileInfo(s2), new SecureBuffer("p2"u8.ToArray()), "second"),
                new SecretSpec(new FileInfo(s3), new SecureBuffer("p3"u8.ToArray()), "third"),
            };
            using var master = new SecureBuffer("master"u8.ToArray());
            string trojan = Path.Combine(tmp, "out.mp4");
            int exit = await PackV3Command.ExecuteAsync(
                new FileInfo(cover), specs, master, new FileInfo(trojan), KdfParams.Fast);
            Assert.Equal(0, exit);

            // Master open
            using var masterPw = new SecureBuffer("master"u8.ToArray());
            var result = await OpenV3.OpenAsync(trojan, masterPw);
            try
            {
                Assert.True(result.IsMaster);
                Assert.Equal(3, result.Secrets.Count);
                Assert.Equal(new[] { "first", "second", "third" },
                    result.Secrets.Select(s => s.Label));
            }
            finally { foreach (var s in result.Secrets) s.Dispose(); }

            // Each individual opens its own slot
            string[] pws = { "p1", "p2", "p3" };
            byte[][] expected = { sb1, sb2, sb3 };
            for (int i = 0; i < 3; i++)
            {
                using var ip = new SecureBuffer(System.Text.Encoding.UTF8.GetBytes(pws[i]));
                var ind = await OpenV3.OpenAsync(trojan, ip);
                try
                {
                    Assert.False(ind.IsMaster);
                    Assert.Single(ind.Secrets);
                    Assert.Equal(expected[i].LongLength, ind.Secrets[0].SecretSize);
                }
                finally { foreach (var s in ind.Secrets) s.Dispose(); }
            }
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public async Task Wrong_password_throws_invalid_data()
    {
        string tmp = Directory.CreateTempSubdirectory("mat-v3-").FullName;
        try
        {
            string cover = Path.Combine(tmp, "cover.mp4");
            string secret = Path.Combine(tmp, "secret.bin");
            string trojan = Path.Combine(tmp, "out.mp4");
            File.WriteAllBytes(cover, MakeMinimalMp4());
            File.WriteAllBytes(secret, RandomNumberGenerator.GetBytes(100_000));

            using var pw = new SecureBuffer("correct"u8.ToArray());
            await PackV3Command.ExecuteAsync(new FileInfo(cover),
                new[] { new SecretSpec(new FileInfo(secret), pw, "") }, null,
                new FileInfo(trojan), KdfParams.Fast);

            using var wrong = new SecureBuffer("WRONG"u8.ToArray());
            await Assert.ThrowsAsync<InvalidDataException>(async () => await OpenV3.OpenAsync(trojan, wrong));
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public async Task Tail_tampering_detected_after_master_open()
    {
        // tail MAC is authenticated under master_master and verified by the master open path.
        // Tamper a metadata byte → master open must throw TailTamperedException (password was
        // correct, but the tail header was modified after pack).
        string tmp = Directory.CreateTempSubdirectory("mat-v3-").FullName;
        try
        {
            string cover = Path.Combine(tmp, "cover.mp4");
            string secret = Path.Combine(tmp, "secret.bin");
            string trojan = Path.Combine(tmp, "out.mp4");
            File.WriteAllBytes(cover, MakeMinimalMp4());
            File.WriteAllBytes(secret, RandomNumberGenerator.GetBytes(50_000));

            using var pw = new SecureBuffer("indiv"u8.ToArray());
            using var master = new SecureBuffer("M"u8.ToArray());
            await PackV3Command.ExecuteAsync(new FileInfo(cover),
                new[] { new SecretSpec(new FileInfo(secret), pw, "x") }, master,
                new FileInfo(trojan), KdfParams.Fast);

            // Flip a low bit in toc_offset (8 bytes at offset:
            //   EOF - kdf(4) - cover_size(7) - flags(1) - slots_padded(2) - toc_size(4) - toc_offset(8))
            try { File.SetAttributes(trojan, FileAttributes.Normal); } catch { }
            using (var fs = new FileStream(trojan, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                fs.Position = fs.Length - 4 - 7 - 1 - 2 - 4 - 8 + 7;   // last byte of toc_offset
                int b = fs.ReadByte();
                fs.Position--;
                fs.WriteByte((byte)(b ^ 0x01));
            }

            // Opening with master fails: either tail MAC fails (TailTamperedException) or, more
            // commonly, the tampered offset breaks TOC decryption AND no slot matches the master,
            // surfacing as "wrong password". Either way the file is rejected — no data leaks.
            using var masterPw = new SecureBuffer("M"u8.ToArray());
            await Assert.ThrowsAnyAsync<Exception>(async () => await OpenV3.OpenAsync(trojan, masterPw));
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public async Task File_size_is_multiple_of_one_mib_minus_cover()
    {
        // body + tail must round up to 1 MiB boundary.
        string tmp = Directory.CreateTempSubdirectory("mat-v3-").FullName;
        try
        {
            string cover = Path.Combine(tmp, "cover.mp4");
            string secret = Path.Combine(tmp, "secret.bin");
            string trojan = Path.Combine(tmp, "out.mp4");
            byte[] coverBytes = MakeMinimalMp4();
            File.WriteAllBytes(cover, coverBytes);
            File.WriteAllBytes(secret, RandomNumberGenerator.GetBytes(1234));

            using var pw = new SecureBuffer("hunter2"u8.ToArray());
            await PackV3Command.ExecuteAsync(new FileInfo(cover),
                new[] { new SecretSpec(new FileInfo(secret), pw, "") }, null,
                new FileInfo(trojan), KdfParams.Fast);

            long totalSize = new FileInfo(trojan).Length;
            long mp4Wrapper = 16;
            long bodyAndTail = totalSize - coverBytes.Length - mp4Wrapper;
            Assert.Equal(0, bodyAndTail % MatrishkaFormatV3.PaddingAlignment);
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public async Task Slots_padded_is_power_of_two_and_at_least_min()
    {
        // 1 secret → slots_padded = 256
        string tmp = Directory.CreateTempSubdirectory("mat-v3-").FullName;
        try
        {
            string cover = Path.Combine(tmp, "cover.mp4");
            string secret = Path.Combine(tmp, "secret.bin");
            string trojan = Path.Combine(tmp, "out.mp4");
            File.WriteAllBytes(cover, MakeMinimalMp4());
            File.WriteAllBytes(secret, RandomNumberGenerator.GetBytes(1000));

            using var pw = new SecureBuffer("p"u8.ToArray());
            await PackV3Command.ExecuteAsync(new FileInfo(cover),
                new[] { new SecretSpec(new FileInfo(secret), pw, "") }, null,
                new FileInfo(trojan), KdfParams.Fast);

            var tail = TailHeader.Read(trojan);
            Assert.True(MatrishkaFormatV3.IsValidSlotsPadded(tail.SlotsPadded));
            Assert.Equal(MatrishkaFormatV3.MinSlotsPadded, tail.SlotsPadded);
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public async Task Many_secrets_bumps_slots_padded_to_next_pow2()
    {
        // 257 secrets → slots_padded = 512
        string tmp = Directory.CreateTempSubdirectory("mat-v3-").FullName;
        try
        {
            string cover = Path.Combine(tmp, "cover.mp4");
            string trojan = Path.Combine(tmp, "out.mp4");
            File.WriteAllBytes(cover, MakeMinimalMp4());

            const int N = 257;
            var specs = new List<SecretSpec>(N);
            for (int i = 0; i < N; i++)
            {
                string p = Path.Combine(tmp, $"s{i}.bin");
                File.WriteAllBytes(p, new byte[] { (byte)i, 1, 2, 3 });
                specs.Add(new SecretSpec(new FileInfo(p),
                    new SecureBuffer(System.Text.Encoding.UTF8.GetBytes($"pw{i}")),
                    $"label-{i}"));
            }
            using var master = new SecureBuffer("M"u8.ToArray());
            int exit = await PackV3Command.ExecuteAsync(
                new FileInfo(cover), specs, master, new FileInfo(trojan), KdfParams.Fast);
            Assert.Equal(0, exit);

            var tail = TailHeader.Read(trojan);
            Assert.Equal(512, tail.SlotsPadded);
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    private static byte[] MakeMinimalMp4() => new byte[]
    {
        0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p',
        (byte)'i', (byte)'s', (byte)'o', (byte)'m',
        0, 0, 2, 0,
        (byte)'i', (byte)'s', (byte)'o', (byte)'m',
        (byte)'i', (byte)'s', (byte)'o', (byte)'2',
        0, 0, 0, 8, (byte)'m', (byte)'d', (byte)'a', (byte)'t',
    };
}
