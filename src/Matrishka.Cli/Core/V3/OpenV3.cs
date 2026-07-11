using System.Security.Cryptography;
using Matrishka.Core;
using Matrishka.Core.Containers;
using Matrishka.Logging;

namespace Matrishka.Core.V3;

/// <summary>Distinct from <see cref="InvalidDataException"/>: the file's tail MAC didn't verify
/// under the derived key, which means someone (or something) modified the tail header bytes
/// after pack. Authentication failed AFTER the password matched, so the password was right.</summary>
public sealed class TailTamperedException : Exception
{
    public TailTamperedException(string message) : base(message) { }
}

/// <summary>
/// Open a matrishka v0.3 file with one password. Reads the tail (no password needed), derives
/// the candidate via Argon2id, tries the master TOC route first (if has_master_toc flag set),
/// then falls back to a constant-time scan over <c>slots_padded</c> slots. Bounds-validates
/// every body region before constructing keys, and verifies the tail MAC after a successful
/// open — failure throws <see cref="TailTamperedException"/>.
/// </summary>
public static class OpenV3
{
    public static async Task<OpenResultV3> OpenAsync(
        string filePath,
        SecureBuffer password,
        CancellationToken ct = default)
    {
        var tail = TailHeader.Read(filePath);
        long fileSize = new FileInfo(filePath).Length;
        var strategy = ContainerRegistry.DetectFromFile(new FileInfo(filePath));
        long bodyStart = tail.CoverSize + strategy.WrapperHeaderSize;
        long bodyEndLimit = fileSize - tail.TailSizeOnDisk;
        long bodyMaxSize = bodyEndLimit - bodyStart;
        if (bodyMaxSize < 0) throw new InvalidDataException("Cover + wrapper exceeds available body space");

        // === Derive candidate (Argon2id) — always exactly once, regardless of which route matches. ===
        byte[] candidate = await KeyDerivationV3.DeriveMasterAsync(password.Data, tail.GlobalSalt, tail.Kdf, ct);

        try
        {
            // === Master TOC route ===
            if (tail.HasMasterToc && tail.TocSize > 0)
            {
                if (tail.TocOffset < 0 || tail.TocOffset + tail.TocSize > bodyMaxSize)
                    throw new InvalidDataException(
                        $"TOC region [{tail.TocOffset}, {tail.TocOffset + tail.TocSize}) out of body bounds [0, {bodyMaxSize})");

                byte[] tocBytes = new byte[tail.TocSize];
                await using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    fs.Position = bodyStart + tail.TocOffset;
                    fs.ReadExactly(tocBytes, 0, tocBytes.Length);
                }

                var toc = TocCrypto.TryDecryptRegion(candidate, tocBytes);
                if (toc is not null)
                {
                    try
                    {
                        ValidateMasterEntries(toc.Entries, tail, bodyMaxSize);
                        var opened = new List<OpenedSecretV3>(toc.Entries.Count);
                        for (int i = 0; i < toc.Entries.Count; i++)
                        {
                            var e = toc.Entries[i];
                            long encAbs = bodyStart + e.BodyOffset;
                            var (encKey, macKey, nonce) = BodyAead.DeriveKeys(e.BodyMaster, e.SlotIndex);
                            (long secretSize, _) = ChunkedAead.DecodeRegionSize(e.BodyLength);
                            opened.Add(new OpenedSecretV3(
                                index: i, slotIndex: e.SlotIndex, attrs: e.Attrs,
                                encStart: encAbs, encLength: e.BodyLength, secretSize: secretSize,
                                encKey: encKey, macKey: macKey, nonce: nonce));
                        }
                        VerifyTailOrThrow(tail, candidate);    // master-only tail authentication
                        MatrishkaLog.Logger.Info("OpenV3: master matched, {N} entries", opened.Count);
                        return new OpenResultV3(true, opened, strategy, tail.CoverSize, fileSize, tail.SlotsPadded);
                    }
                    finally
                    {
                        // Body-master keys live in TOC entry plaintext; zero them now that we've
                        // derived the per-secret AEAD keys (OpenedSecretV3 owns its own copies).
                        foreach (var e in toc.Entries) CryptographicOperations.ZeroMemory(e.BodyMaster);
                    }
                }
            }

            // === Individual route: constant-time scan over slots_padded slots ===
            int matchIdx = -1;
            for (int i = 0; i < tail.SlotsPadded; i++)
            {
                var slot = SlotV3.Read(tail.SlotArea.AsSpan(i * MatrishkaFormatV3.SlotSize, MatrishkaFormatV3.SlotSize));
                bool ok = SlotCrypto.Test(candidate, slot);
                if (ok && matchIdx < 0) matchIdx = i;       // remember first match, do NOT early-exit
            }

            var decryptSlot = matchIdx >= 0
                ? SlotV3.Read(tail.SlotArea.AsSpan(matchIdx * MatrishkaFormatV3.SlotSize, MatrishkaFormatV3.SlotSize))
                : SlotV3.Random();
            byte[] decryptKey = matchIdx >= 0 ? candidate : RandomNumberGenerator.GetBytes(32);
            var payload = SlotCrypto.Decrypt(decryptKey, decryptSlot);

            if (matchIdx >= 0)
            {
                try
                {
                    ValidateBodyRegion(payload.BodyOffset, payload.BodyLength, bodyMaxSize, "matched slot");
                    long encAbs = bodyStart + payload.BodyOffset;
                    var (encKey, macKey, nonce) = BodyAead.DeriveKeys(payload.BodyMaster, matchIdx);
                    (long secretSize, _) = ChunkedAead.DecodeRegionSize(payload.BodyLength);
                    var opened = new OpenedSecretV3(
                        index: 0, slotIndex: matchIdx,
                        attrs: Array.Empty<TocAttr>(),
                        encStart: encAbs, encLength: payload.BodyLength, secretSize: secretSize,
                        encKey: encKey, macKey: macKey, nonce: nonce);
                    // Individual route does NOT verify tail MAC (caller doesn't hold master).
                    // Slot internals (body_offset/body_length) are authenticated by the slot's
                    // own HMAC; tampering with slots_padded / toc_offset is harmless for an
                    // individual open path, and we already bounds-checked them in TailHeader.Read.
                    MatrishkaLog.Logger.Info("OpenV3: individual matched slot {Slot}", matchIdx);
                    return new OpenResultV3(false, new[] { opened }, strategy, tail.CoverSize, fileSize, tail.SlotsPadded);
                }
                finally { CryptographicOperations.ZeroMemory(payload.BodyMaster); }
            }

            CryptographicOperations.ZeroMemory(payload.BodyMaster);
            CryptographicOperations.ZeroMemory(decryptKey);
            MatrishkaLog.Logger.Warn("OpenV3 failed: wrong password or not a matrishka v0.3 file ({File})", filePath);
            throw new InvalidDataException("Wrong password OR not a matrishka file");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(candidate);
        }
    }

    /// <summary>Throws <see cref="TailTamperedException"/> if the tail MAC doesn't verify.</summary>
    private static void VerifyTailOrThrow(TailHeader tail, byte[] candidate)
    {
        byte[] key = tail.DeriveTailMacKey(candidate);
        try
        {
            if (!tail.VerifyMac(key))
                throw new TailTamperedException(
                    "Tail header authentication failed: the file's metadata was modified after pack. " +
                    "The password is correct, but the cover_size / TOC location / slot count have been tampered with.");
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>Validate a single body region against the body bounds. Used in the individual path.</summary>
    private static void ValidateBodyRegion(long bodyOffset, long bodyLength, long bodyMaxSize, string context)
    {
        if (bodyOffset < 0)
            throw new InvalidDataException($"{context}: body_offset {bodyOffset} negative");
        if (bodyLength <= 0)
            throw new InvalidDataException($"{context}: body_length {bodyLength} non-positive");
        if (bodyOffset + bodyLength > bodyMaxSize)
            throw new InvalidDataException(
                $"{context}: body region [{bodyOffset}, {bodyOffset + bodyLength}) exceeds body bounds [0, {bodyMaxSize})");
    }

    /// <summary>Validate all master TOC entries: each region in-bounds and non-overlapping with
    /// any other secret, the TOC itself, or the tail. Made <c>internal</c> so unit tests can
    /// exercise hostile crafted inputs directly without a full pack-cycle.</summary>
    internal static void ValidateMasterEntries(IReadOnlyList<TocEntry> entries, TailHeader tail, long bodyMaxSize)
    {
        long tocStart = tail.TocOffset;
        long tocEnd = checked(tail.TocOffset + tail.TocSize);
        var sorted = entries
            .Select((e, idx) => (idx, e.BodyOffset, end: e.BodyOffset + e.BodyLength))
            .OrderBy(x => x.BodyOffset)
            .ToList();

        for (int i = 0; i < sorted.Count; i++)
        {
            var (idx, start, end) = sorted[i];
            if (start < 0) throw new InvalidDataException($"entry {idx}: body_offset {start} negative");
            if (end <= start) throw new InvalidDataException($"entry {idx}: empty/negative body region");
            // Hard upper bound: a secret region must fit entirely inside the body, never crossing
            // into the TOC area, the random padding, the slot area, or the fixed tail header.
            if (end > bodyMaxSize)
                throw new InvalidDataException(
                    $"entry {idx}: body region [{start},{end}) exceeds body bounds [0, {bodyMaxSize})");
            // Secrets must lie strictly before the TOC (that's the layout invariant at pack time).
            if (end > tocStart && start < tocEnd)
                throw new InvalidDataException(
                    $"entry {idx}: body region [{start},{end}) overlaps TOC [{tocStart},{tocEnd})");

            if (i > 0)
            {
                var prev = sorted[i - 1];
                if (start < prev.end)
                    throw new InvalidDataException(
                        $"entries {prev.idx} and {idx}: overlapping body regions " +
                        $"[{prev.BodyOffset},{prev.end}) and [{start},{end})");
            }
        }
    }
}
