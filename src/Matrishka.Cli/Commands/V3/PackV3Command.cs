using System.Security.Cryptography;
using Matrishka.Core;
using Matrishka.Core.Containers;
using Matrishka.Core.V3;
using Matrishka.Logging;

namespace Matrishka.Commands.V3;

/// <summary>
/// v0.3 pack: cover + container wrapper + body + tail.
/// Body = secrets tightly packed | encrypted TOC at end | random padding to 1 MiB boundary.
/// Tail = slot area | fixed 74-byte authenticated header (no magic, no CRC).
/// </summary>
public static class PackV3Command
{
    public static async Task<int> ExecuteAsync(
        FileInfo cover,
        IReadOnlyList<SecretSpec> secrets,
        SecureBuffer? master,
        FileInfo? output,
        KdfParams kdf,
        IProgress<double>? progress = null,
        CancellationToken ct = default,
        string? outputPattern = null,
        Action<string>? onOutputWritten = null)
    {
        MatrishkaLog.Logger.Info("PackV3: cover={Cover}, secrets={N}, master={Master}",
            cover.FullName, secrets.Count, master is not null ? "yes" : "no");

        if (!cover.Exists) throw new FileNotFoundException($"Cover not found: {cover.FullName}");
        if (secrets.Count == 0) throw new ArgumentException("At least one secret required");
        int slotsPadded = MatrishkaFormatV3.SlotsPaddedFor(secrets.Count);

        foreach (var s in secrets)
        {
            if (!s.File.Exists) throw new FileNotFoundException($"Secret not found: {s.File.FullName}");
            if (s.File.Length <= 0) throw new ArgumentException($"Empty secret: {s.File.FullName}");
            if (s.File.Length > MatrishkaFormatV3.MaxSecretSize)
                throw new ArgumentException($"Secret {s.File.FullName} exceeds {MatrishkaFormatV3.MaxSecretSize} bytes (AES-CTR limit)");
        }

        var strategy = ContainerRegistry.DetectFromFile(cover);
        string outputPath = output?.FullName
            ?? FileNaming.UniquePathFromPattern(
                cover.DirectoryName ?? ".",
                outputPattern ?? FileNaming.DefaultEncodedPattern,
                Path.GetFileNameWithoutExtension(cover.Name),
                cover.Extension);

        if (Path.GetFullPath(outputPath) == cover.FullName)
            throw new ArgumentException("Output must differ from cover");
        foreach (var s in secrets)
            if (Path.GetFullPath(outputPath) == s.File.FullName)
                throw new ArgumentException("Output must differ from any secret");

        long coverSize;
        await using (var coverFs = cover.OpenRead()) coverSize = strategy.ValidateCover(coverFs);

        // === Layout planning (tightly packed, no gaps) ===
        long[] encLengths = secrets.Select(s => ChunkedAead.EncodeRegionSize(s.File.Length)).ToArray();
        long[] bodyOffsets = new long[secrets.Count];
        long cursor = 0;
        for (int i = 0; i < secrets.Count; i++) { bodyOffsets[i] = cursor; cursor += encLengths[i]; }
        long secretsTotal = cursor;

        // === Generate per-secret crypto material ===
        byte[] globalSalt = RandomNumberGenerator.GetBytes(MatrishkaFormatV3.GlobalSaltSize);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Console.Write($"Deriving keys (Argon2id × {secrets.Count + (master is not null ? 1 : 0)}) ... ");

        byte[][] ownMasters = new byte[secrets.Count][];
        for (int i = 0; i < secrets.Count; i++)
            ownMasters[i] = await KeyDerivationV3.DeriveMasterAsync(secrets[i].Password.Data, globalSalt, kdf, ct);
        byte[]? masterMaster = master is null
            ? null
            : await KeyDerivationV3.DeriveMasterAsync(master.Data, globalSalt, kdf, ct);

        sw.Stop();
        Console.WriteLine($"{sw.ElapsedMilliseconds} ms");

        // === Slot index assignment ===
        int[] slotIndices = PickSlotIndices(secrets.Count, slotsPadded);

        // === Body masters ===
        byte[][] bodyMasters = new byte[secrets.Count][];
        for (int i = 0; i < secrets.Count; i++) bodyMasters[i] = RandomNumberGenerator.GetBytes(32);

        // === TOC layout ===
        int tocPlaintextSize;
        int tocRegionSize;
        if (masterMaster is not null)
        {
            // Sum up entry sizes
            int entriesUsed = 1 + 2;   // version + count
            for (int i = 0; i < secrets.Count; i++)
            {
                // entry = 1 + 32 + 8 + 8 + 2 + sum(attrs)
                int attrSize = secrets[i].Attrs.Sum(a => a.SerializedSize);
                entriesUsed += 1 + 32 + 8 + 8 + 2 + attrSize;
            }
            // Pad to next 4 KB boundary with min 4 KB (gives slack for future `add` operations).
            tocPlaintextSize = Math.Max(4096, ((entriesUsed + 4095) / 4096) * 4096);
            if (tocPlaintextSize > MatrishkaFormatV3.TocMaxSize)
                throw new InvalidOperationException(
                    $"TOC plaintext {tocPlaintextSize} exceeds max {MatrishkaFormatV3.TocMaxSize}");
        }
        else
        {
            // No master: keep a small random-filled TOC region so the tail still has a TOC offset/size.
            tocPlaintextSize = 4096;
        }
        tocRegionSize = TocCrypto.RegionSize(tocPlaintextSize);

        // === Body + tail size + padding to 1 MiB ===
        long tocOffset = secretsTotal;
        long bodyWithoutPadding = secretsTotal + tocRegionSize;
        long tailSize = MatrishkaFormatV3.TailFixedSize + (long)slotsPadded * MatrishkaFormatV3.SlotSize;
        long bodyAndTailUnpadded = bodyWithoutPadding + tailSize;
        long bodyAndTailPadded = ((bodyAndTailUnpadded + MatrishkaFormatV3.PaddingAlignment - 1)
                                  / MatrishkaFormatV3.PaddingAlignment) * MatrishkaFormatV3.PaddingAlignment;
        long paddingBytes = bodyAndTailPadded - bodyAndTailUnpadded;
        long wrapperPayload = bodyAndTailPadded;   // wrapper wraps body + tail (including padding)

        // === Build slot table (108 B × slots_padded) ===
        var slotTable = new SlotV3[slotsPadded];
        for (int i = 0; i < slotsPadded; i++) slotTable[i] = SlotV3.Random();
        for (int i = 0; i < secrets.Count; i++)
        {
            var payload = new SlotPayload(bodyMasters[i], bodyOffsets[i], encLengths[i]);
            slotTable[slotIndices[i]] = SlotCrypto.Build(ownMasters[i], payload);
        }

        // === Build TOC region ===
        byte[] tocRegion;
        if (masterMaster is not null)
        {
            var toc = new TocContent();
            for (int i = 0; i < secrets.Count; i++)
                toc.Entries.Add(new TocEntry(
                    (byte)slotIndices[i], bodyMasters[i],
                    bodyOffsets[i], encLengths[i],
                    secrets[i].Attrs));
            tocRegion = TocCrypto.EncryptRegion(masterMaster, toc, tocRegionSize);
        }
        else
        {
            tocRegion = TocCrypto.RandomRegion(tocRegionSize);
        }

        // === Build TailHeader (without MAC), compute MAC, then re-build with MAC ===
        byte flags = masterMaster is not null ? MatrishkaFormatV3.FlagHasMasterToc : (byte)0;
        byte[] slotAreaBytes = new byte[(long)slotsPadded * MatrishkaFormatV3.SlotSize];
        for (int i = 0; i < slotsPadded; i++)
            slotTable[i].Write(slotAreaBytes.AsSpan(i * MatrishkaFormatV3.SlotSize, MatrishkaFormatV3.SlotSize));

        byte[] zeroMac = new byte[MatrishkaFormatV3.TailMacSize];
        var tailNoMac = new TailHeader(
            slotAreaBytes, globalSalt, zeroMac,
            tocOffset, tocRegionSize, slotsPadded, flags, coverSize, kdf);
        byte[] tailMac;
        byte[]? macKey = null;
        if (masterMaster is not null)
        {
            macKey = tailNoMac.DeriveTailMacKey(masterMaster);
            tailMac = tailNoMac.ComputeTailMac(macKey);
        }
        else
        {
            // No master → no authenticated metadata. tail_mac is random bytes so a forensic
            // reader can't distinguish "has master, MAC unverified" from "no master, MAC absent".
            tailMac = RandomNumberGenerator.GetBytes(MatrishkaFormatV3.TailMacSize);
        }
        var tail = new TailHeader(
            slotAreaBytes, globalSalt, tailMac,
            tocOffset, tocRegionSize, slotsPadded, flags, coverSize, kdf);

        // === Write file ===
        string tmpPath = outputPath + ".tmp";
        if (File.Exists(tmpPath)) File.Delete(tmpPath);
        try
        {
            await using (var outFs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                MatrishkaFormatV3.StreamChunkSize, useAsync: true))
            {
                // 1) cover
                await using (var coverFs = cover.OpenRead())
                    await coverFs.CopyToAsync(outFs, MatrishkaFormatV3.StreamChunkSize, ct);
                strategy.ApplyFixUp(outFs, coverSize);

                // 2) wrapper header (wraps body+tail = bodyAndTailPadded bytes)
                strategy.WriteWrapperHeader(outFs, wrapperPayload);

                // 3) secrets in body order (tightly packed)
                for (int i = 0; i < secrets.Count; i++)
                {
                    var (encKey, macKey2, nonce) = BodyAead.DeriveKeys(bodyMasters[i], slotIndices[i]);
                    await using (var srcFs = secrets[i].File.OpenRead())
                        await BodyAead.EncryptStreamAsync(srcFs, outFs, encKey, macKey2, nonce,
                            secrets[i].File.Length, progress, ct);
                    CryptographicOperations.ZeroMemory(encKey);
                    CryptographicOperations.ZeroMemory(macKey2);
                }

                // 4) TOC region
                await outFs.WriteAsync(tocRegion, ct);

                // 5) random padding
                await WriteRandomAsync(outFs, paddingBytes, ct);

                // 6) slot area
                await outFs.WriteAsync(slotAreaBytes, ct);

                // 7) fixed tail header
                await outFs.WriteAsync(tail.SerializeFixed(), ct);

                await outFs.FlushAsync(ct);
            }

            File.Move(tmpPath, outputPath, overwrite: true);
            ReadOnlyMarker.Mark(outputPath);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
        finally
        {
            if (macKey is not null) CryptographicOperations.ZeroMemory(macKey);
            for (int i = 0; i < secrets.Count; i++)
            {
                CryptographicOperations.ZeroMemory(ownMasters[i]);
                CryptographicOperations.ZeroMemory(bodyMasters[i]);
            }
            if (masterMaster is not null) CryptographicOperations.ZeroMemory(masterMaster);
            CryptographicOperations.ZeroMemory(globalSalt);
        }

        long totalSize = new FileInfo(outputPath).Length;
        MatrishkaLog.Logger.Info("PackV3 complete: out={Out}, total={Total}B, secrets={N}, slots_padded={SP}",
            outputPath, totalSize, secrets.Count, slotsPadded);

        onOutputWritten?.Invoke(outputPath);
        Console.WriteLine();
        Console.WriteLine($"✓ Packed: {outputPath}");
        Console.WriteLine($"  container       = {strategy.Name}");
        Console.WriteLine($"  cover_size      = {coverSize:N0} bytes");
        Console.WriteLine($"  secrets         = {secrets.Count}");
        Console.WriteLine($"  slots_padded    = {slotsPadded}");
        Console.WriteLine($"  master          = {(masterMaster is not null ? "yes" : "no")}");
        Console.WriteLine($"  toc_offset/size = {tocOffset:N0} / {tocRegionSize:N0} B");
        Console.WriteLine($"  padding         = {paddingBytes:N0} B");
        Console.WriteLine($"  total           = {totalSize:N0} bytes");
        Console.WriteLine("✓ Marked read-only.");
        return 0;
    }

    /// <summary>Pick <paramref name="n"/> distinct random slot indices in [0, <paramref name="poolSize"/>).</summary>
    private static int[] PickSlotIndices(int n, int poolSize)
    {
        if (n > poolSize) throw new ArgumentException($"n={n} > poolSize={poolSize}");
        var available = Enumerable.Range(0, poolSize).ToList();
        var chosen = new int[n];
        for (int i = 0; i < n; i++)
        {
            int pick = RandomNumberGenerator.GetInt32(0, available.Count);
            chosen[i] = available[pick];
            available.RemoveAt(pick);
        }
        return chosen;
    }

    private static async Task WriteRandomAsync(Stream s, long count, CancellationToken ct)
    {
        if (count <= 0) return;
        byte[] buf = new byte[Math.Min(count, 64 * 1024)];
        while (count > 0)
        {
            int chunk = (int)Math.Min(count, buf.Length);
            RandomNumberGenerator.Fill(buf.AsSpan(0, chunk));
            await s.WriteAsync(buf.AsMemory(0, chunk), ct);
            count -= chunk;
        }
    }
}
