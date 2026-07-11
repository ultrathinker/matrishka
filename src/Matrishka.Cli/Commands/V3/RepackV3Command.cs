using System.Security.Cryptography;
using Matrishka.Cli;
using Matrishka.Core;
using Matrishka.Core.V3;
using Matrishka.Logging;

namespace Matrishka.Commands.V3;

/// <summary>
/// v0.3 repack: open <paramref name="file"/> with every password the user supplies (master and/or
/// individuals), extract every secret reachable that way, optionally add new secrets or omit by
/// slot index, and write a fresh file from scratch.
/// </summary>
public static class RepackV3Command
{
    public static async Task<int> ExecuteAsync(
        FileInfo file,
        FileInfo output,
        IReadOnlyList<string> openPasswords,
        IReadOnlyList<(string secretPath, string password, string label)> newSecrets,
        string? newMaster,
        KdfParams kdf,
        IReadOnlyList<int>? excludeSlots = null,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        MatrishkaLog.Logger.Info("RepackV3: file={File}, open_pws={N}, new={M}, exclude={K}",
            file.FullName, openPasswords.Count, newSecrets.Count, excludeSlots?.Count ?? 0);

        if (!file.Exists) throw new FileNotFoundException($"File not found: {file.FullName}");
        if (openPasswords.Count == 0 && newSecrets.Count == 0)
            throw new ArgumentException("At least one password or new secret is required");

        var exclude = (excludeSlots ?? Array.Empty<int>()).ToHashSet();

        // Open with each password; remember individual passwords per slot for re-pack.
        var reachable = new Dictionary<int, (long EncStart, long EncLength, long SecretSize,
            byte[] EncKey, byte[] MacKey, byte[] Nonce, IReadOnlyList<TocAttr> Attrs, string? IndividualPw)>();
        var attrsFromMaster = new Dictionary<int, IReadOnlyList<TocAttr>>();

        foreach (var pwText in openPasswords)
        {
            using var pw = new SecureBuffer(System.Text.Encoding.UTF8.GetBytes(pwText));
            try
            {
                var opened = await OpenV3.OpenAsync(file.FullName, pw, ct);
                if (opened.IsMaster)
                    foreach (var s in opened.Secrets) attrsFromMaster[s.SlotIndex] = s.Attrs;

                foreach (var s in opened.Secrets)
                {
                    if (exclude.Contains(s.SlotIndex)) continue;
                    if (reachable.TryGetValue(s.SlotIndex, out var existing))
                    {
                        if (existing.IndividualPw is null && !opened.IsMaster)
                            reachable[s.SlotIndex] = existing with { IndividualPw = pwText };
                    }
                    else
                    {
                        reachable[s.SlotIndex] = (s.EncryptedRegionAbsStart, s.EncryptedRegionLength,
                            s.SecretSize, (byte[])s.EncKey.Clone(), (byte[])s.MacKey.Clone(),
                            (byte[])s.Nonce.Clone(), s.Attrs, opened.IsMaster ? null : pwText);
                    }
                }
                foreach (var s in opened.Secrets) s.Dispose();
            }
            catch (InvalidDataException ex)
            {
                MatrishkaLog.Logger.Warn(ex, "Repack: password rejected");
                Console.Error.WriteLine($"⚠ Password rejected: {ex.Message}");
            }
        }

        // Promote master-known attributes onto each reachable slot.
        if (attrsFromMaster.Count > 0)
        {
            foreach (var slotIdx in reachable.Keys.ToList())
                if (attrsFromMaster.TryGetValue(slotIdx, out var attrs))
                    reachable[slotIdx] = reachable[slotIdx] with { Attrs = attrs };
        }

        var orphaned = reachable.Where(kv => kv.Value.IndividualPw is null).Select(kv => kv.Key).ToList();
        if (orphaned.Count > 0)
            throw new InvalidOperationException(
                $"{orphaned.Count} secret(s) were opened only via master — supply their individual passwords " +
                $"too (or accept loss). Orphaned slots: {string.Join(", ", orphaned)}");

        if (reachable.Count == 0 && newSecrets.Count == 0)
            throw new InvalidOperationException("No secrets unlocked, no new secrets given");

        Console.WriteLine($"Reachable: {reachable.Count} existing, adding {newSecrets.Count} new.");

        var tempDir = Directory.CreateTempSubdirectory("matrishka-repack-");
        var allSpecs = new List<SecretSpec>();
        try
        {
            foreach (var (slot, info) in reachable)
            {
                string tmp = Path.Combine(tempDir.FullName, $"reachable_{slot}.bin");
                await using (var srcFs = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read,
                    MatrishkaFormatV3.StreamChunkSize, useAsync: true))
                await using (var outFs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None,
                    MatrishkaFormatV3.StreamChunkSize, useAsync: true))
                {
                    await BodyAead.DecryptStreamAsync(srcFs, info.EncStart, outFs,
                        info.EncKey, info.MacKey, info.Nonce, info.SecretSize, null, ct);
                }
                allSpecs.Add(new SecretSpec(
                    new FileInfo(tmp),
                    new SecureBuffer(System.Text.Encoding.UTF8.GetBytes(info.IndividualPw!)),
                    info.Attrs));
                CryptographicOperations.ZeroMemory(info.EncKey);
                CryptographicOperations.ZeroMemory(info.MacKey);
                CryptographicOperations.ZeroMemory(info.Nonce);
            }

            foreach (var (path, pw, lbl) in newSecrets)
                allSpecs.Add(new SecretSpec(
                    new FileInfo(path),
                    new SecureBuffer(System.Text.Encoding.UTF8.GetBytes(pw)),
                    lbl));

            using SecureBuffer? master = newMaster is not null
                ? new SecureBuffer(System.Text.Encoding.UTF8.GetBytes(newMaster)) : null;

            // Recover cover bytes (plaintext, no password).
            var tail = TailHeader.Read(file.FullName);
            string coverTmp = Path.Combine(tempDir.FullName, $"cover{Path.GetExtension(file.Name)}");
            await using (var srcFs = file.OpenRead())
            await using (var dstFs = new FileStream(coverTmp, FileMode.Create, FileAccess.Write, FileShare.None,
                MatrishkaFormatV3.StreamChunkSize, useAsync: true))
            {
                byte[] buf = new byte[MatrishkaFormatV3.StreamChunkSize];
                long left = tail.CoverSize;
                while (left > 0)
                {
                    int n = await srcFs.ReadAsync(buf.AsMemory(0, (int)Math.Min(left, buf.Length)), ct);
                    if (n <= 0) throw new EndOfStreamException();
                    await dstFs.WriteAsync(buf.AsMemory(0, n), ct);
                    left -= n;
                }
            }

            return await PackV3Command.ExecuteAsync(
                new FileInfo(coverTmp), allSpecs, master, output, kdf, progress, ct);
        }
        finally
        {
            foreach (var s in allSpecs) s.Dispose();
            try { tempDir.Delete(recursive: true); } catch { }
        }
    }
}
