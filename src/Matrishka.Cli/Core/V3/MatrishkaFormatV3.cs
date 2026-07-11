namespace Matrishka.Core.V3;

/// <summary>
/// Constants for the v0.3 file format. Read this docstring before changing anything in
/// <c>Matrishka.Core.V3</c> — every offset, label and bucket rule is load-bearing.
///
/// <para><b>Top-level layout</b> (file = cover + wrapper + body + tail):</para>
/// <code>
///   [ cover bytes              : cover_size                                     ]
///   [ container wrapper        : 0 / 16 / 14 / 8 B (MP4 free / MKV Void / AVI JUNK) ]
///   [ body                                                                       ]
///       [ secret regions, tightly packed (no gaps)                               ]
///       [ encrypted TOC region (variable, AEAD)                                  ]
///       [ random padding (until body+tail is a multiple of 1 MiB)                ]
///   [ tail (read from EOF backward)                                              ]
///       [ slot_area            : slots_padded × 108 B                            ]
///       [ global_salt          : 16 B                                            ]
///       [ tail_mac             : 32 B  HMAC-SHA256 (see Tail MAC below)          ]
///       [ toc_offset           :  8 B  body-local                                ]
///       [ toc_size             :  4 B                                            ]
///       [ slots_padded         :  2 B  always power of 2, &gt;= 256                ]
///       [ flags                :  1 B  bit0 = has_master_toc                     ]
///       [ cover_size           :  7 B  56-bit big-endian (cap ~72 PB)            ]
///       [ kdf_params           :  4 B  [ver=3, argon2_t, m_log2, argon2_p]       ]   ← EOF
/// </code>
///
/// <para><b>No magic, no CRC.</b> By design: any structural marker is a forensic
/// signature that breaks the deniability promise. The cost is that "is this a matrishka?"
/// can only be answered by trying a password (~1 s of Argon2id).</para>
///
/// <para><b>Slot internals (108 B each)</b>: salt(16) || nonce(12) || enc_payload(48) || mac(32).
/// Same layout as v0.2. Encrypted payload is body_master(32) || body_offset(8) || body_length(8).</para>
///
/// <para><b>TOC region (encrypted under master_master)</b>:
/// <code>
///   [ nonce(12) plaintext | ciphertext(N) | mac(32) ]
/// </code>
/// Plaintext layout: <c>[version(1) | count(2 BE) | entries...]</c>. Each entry:
/// <code>
///   slot_idx(1) | body_master(32) | body_offset(8 BE) | body_length(8 BE) |
///   attr_count(2 BE) | attrs...
/// </code>
/// Where each attr is a TLV record: <c>type(2 BE) | length(4 BE) | payload</c>.
/// Standard types (see <see cref="TocAttrType"/>): 0x0001 Label, 0x0002 Mime, 0x0003 MtimeMs.
/// Types in 0x8000–0xFFFF are reserved for vendor/experimental use.</para>
///
/// <para><b>Tail MAC</b>: covers everything from global_salt through kdf_params *except* the
/// tail_mac field itself. Concretely the MAC input is
/// <code>
///   global_salt || toc_offset || toc_size || slots_padded || flags || cover_size || kdf_params
/// </code>
/// (42 bytes). The MAC key is derived as <c>HKDF(master_master, "matrishka-tail-mac-v3", global_salt)</c>
/// and the MAC is verified ONLY in the master-open path — individual-slot opens don't hold
/// the master and would fail verification trivially. A failed master-path verification raises
/// <c>TailTamperedException</c> (distinct from "wrong password"). Files packed WITHOUT a master
/// have random bytes in the tail_mac field: there's no master key to bind the MAC to, and
/// using a public salt-derived key gives no real security since the salt is visible to any
/// reader. Random bytes also keep the field indistinguishable from a real MAC.</para>
///
/// <para><b>Constant-time slot scan</b>: the scan always iterates <c>slots_padded</c> entries
/// and always performs exactly one decrypt at the end (on the matched slot, or a junk slot
/// with a random key if no match). Total scan time leaks <c>slots_padded</c> (already public
/// in the tail) but not the populated count or the matched index.</para>
/// </summary>
public static class MatrishkaFormatV3
{
    // ───── Format version ─────
    public const byte FormatVersion = 3;

    // ───── Slot (same wire layout as v0.2; only domain-sep labels change) ─────
    public const int SlotSize       = 108;
    public const int SlotSaltSize   = 16;
    public const int SlotNonceSize  = 12;
    public const int SlotEncPayload = 48;   // body_master(32) || body_offset(8) || body_length(8)
    public const int SlotMacSize    = 32;

    // ───── Tail fixed-size fields (after slot_area, in reading-from-EOF order) ─────
    public const int GlobalSaltSize     = 16;
    public const int TailMacSize        = 32;
    public const int TocOffsetSize      = 8;
    public const int TocSizeSize        = 4;
    public const int SlotsPaddedSize    = 2;
    public const int FlagsSize          = 1;
    public const int CoverSizeSize      = 7;     // 56-bit BE
    public const int KdfParamsSize      = 4;

    /// <summary>Bytes after slot_area (sum of all fixed-size tail fields).</summary>
    public const int TailFixedSize =
        GlobalSaltSize + TailMacSize + TocOffsetSize + TocSizeSize +
        SlotsPaddedSize + FlagsSize + CoverSizeSize + KdfParamsSize;   // 74

    // ───── Flags bits ─────
    public const byte FlagHasMasterToc = 0x01;

    // ───── TOC region wire layout ─────
    public const int TocNonceSize = 12;
    public const int TocMacSize   = 32;
    public const byte TocVersion  = 1;
    /// <summary>Max single-TOC ciphertext size we ever try to read (32 MiB). Defends against
    /// hostile <c>toc_size</c> values that would force huge allocations.</summary>
    public const int TocMaxSize   = 32 * 1024 * 1024;

    // ───── Slot bucketing ─────
    /// <summary>Smallest <c>slots_padded</c> value any v0.3 file ever uses.</summary>
    public const int MinSlotsPadded = 256;
    /// <summary>Largest <c>slots_padded</c> value any v0.3 file ever uses.</summary>
    public const int MaxSlotsPadded = 16384;

    /// <summary>Round <paramref name="populatedCount"/> up to the next power of two, clamped to
    /// <c>[MinSlotsPadded, MaxSlotsPadded]</c>.</summary>
    public static int SlotsPaddedFor(int populatedCount)
    {
        if (populatedCount <= 0) return MinSlotsPadded;
        int v = populatedCount;
        v--;
        v |= v >> 1; v |= v >> 2; v |= v >> 4; v |= v >> 8; v |= v >> 16;
        v++;
        if (v < MinSlotsPadded) v = MinSlotsPadded;
        if (v > MaxSlotsPadded) throw new ArgumentException(
            $"Too many secrets for one matrishka: {populatedCount} > max bucket {MaxSlotsPadded}");
        return v;
    }

    /// <summary>True iff <paramref name="n"/> is a power of two within the allowed bucket range.</summary>
    public static bool IsValidSlotsPadded(int n) =>
        n >= MinSlotsPadded && n <= MaxSlotsPadded && (n & (n - 1)) == 0;

    // ───── Body padding ─────
    /// <summary>Body + tail size is always rounded up to a multiple of this value (1 MiB).</summary>
    public const long PaddingAlignment = 1L << 20;

    // ───── Per-secret cap ─────
    /// <summary>AES-CTR counter limit at 1 MiB chunks.</summary>
    public const long MaxSecretSize = 60L * 1024 * 1024 * 1024;

    /// <summary>I/O chunk size for body decryption (kept compatible with v0.1/v0.2 ChunkedAead).</summary>
    public const int StreamChunkSize = 64 * 1024;
}

/// <summary>Well-known TOC entry attribute types. Reserve <c>0x0001–0x7FFF</c> for the
/// standard set; <c>0x8000–0xFFFF</c> for vendor / experimental use.</summary>
public static class TocAttrType
{
    /// <summary>UTF-8 label / filename. For files-mode, this is the original filename including
    /// extension; for video-mode (PackV3), it's a human-readable label.</summary>
    public const ushort Label   = 0x0001;
    /// <summary>UTF-8 MIME type ("image/jpeg", "video/mp4", etc.).</summary>
    public const ushort Mime    = 0x0002;
    /// <summary>Original file mtime in Unix epoch milliseconds, 8 B BE int64.</summary>
    public const ushort MtimeMs = 0x0003;
}
