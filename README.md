# Matrishka

> **Hide one video inside another.** A cover video plays normally in any player; the hidden secret is decrypted and streamed on-the-fly with a password — and the secret can be **any file**, not just video.

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)
![Platforms](https://img.shields.io/badge/platforms-Linux%20%7C%20Windows%20%7C%20macOS-informational.svg)

Matrishka's flagship trick is **video-in-video**: it embeds one encrypted video inside another.
The cover plays normally in any media player, while the hidden video is decrypted on-the-fly
through a local HTTP loopback and streamed to a player — nothing is ever written to disk in the
clear. But the secret isn't limited to video: you can stash **any files** — documents, archives,
photos, anything — inside a cover video, and recover them later with a password (files-mode packs
several under one master password). See the **Threat model** section below for what this does and
does not protect against.

## Screenshots

| Pick an action | Hide videos | Extract |
|:---:|:---:|:---:|
| ![Landing screen](docs/screenshots/landing.png) | ![Hide videos](docs/screenshots/hide.png) | ![Extract](docs/screenshots/extract.png) |

The same executable is also a full CLI (see below) — the GUI just wraps it.

## Status

MVP — chunk-based AEAD + multi-format cover support. Built and smoke-tested on Linux (.NET 10). Should work on Windows; not exhaustively tested there.

## Build

**Single-file self-contained binary** (recommended — no .NET runtime required on target):

```bash
./build.sh                          # builds for all platforms (linux-x64, linux-arm64, win-x64, osx-x64, osx-arm64)
./build.sh linux-x64                # or just one target
```

Output: `dist/<rid>/matrishka` (~58 MB, single executable with both GUI and CLI). Copy anywhere in `PATH` and run.

**Development build** (requires .NET 10 SDK):

```bash
dotnet build -c Release
# binary at src/Matrishka.Cli/bin/Release/net10.0/matrishka
```

## Supported containers

| Format | Extensions | Wrapper | Stealth |
|---|---|---|---|
| **MP4 family** (ISO BMFF) | `.mp4` `.mov` `.m4v` `.3gp` `.3g2` | 16-byte `free` box | High (valid MP4 padding) |
| **Matroska / WebM** (EBML) | `.mkv` `.webm` | none (appended) | Medium (most players ignore) |
| **AVI** (RIFF) | `.avi` | none (appended) | Medium (most players ignore) |

Format is detected by content sniffing the first 16 bytes (file extension is informational). The `secret` can be **any binary** — it does not have to match the cover format.

## GUI

Run `matrishka` with no arguments to open the graphical interface (Avalonia, cross-platform). The window has four big cards — Hide, Open, Save, Find — and supports drag-and-drop from the file manager.

The same binary serves both UI and CLI; the dispatch is:

```
matrishka              → opens the GUI window
matrishka pack ...     → runs CLI (any non-zero args)
```

## CLI

```
matrishka pack    <cover> <secret>       [-o <output>] [-p <password>]
matrishka play    <file>                 [-p <password>] [--player <path>]
matrishka extract <file> <output_secret> [-p <password>]
matrishka info    <file>
matrishka scan    <folder>               [-p <password>]
```

If `-p` is omitted, the password is prompted with masking (Backspace and Escape supported).

### pack

```bash
matrishka pack ozero.mp4 family.mkv -o trojan.mp4 -p mypass
```

The cover container is auto-detected (MP4 here), the secret can be any binary (MKV here — extract recovers it as MKV). The output file is marked **read-only** to discourage accidental modification by media servers.

### play

Decrypts on-the-fly through a `127.0.0.1` HTTP loopback server with Bearer token auth, then launches the player:

```bash
matrishka play trojan.mp4
```

Requires `mpv` in `PATH` (override with `--player /path/to/mpv`). The token is passed via HTTP header so it never appears in process command-line, history, or watch_later files. 24-hour safety timeout.

### extract / info / scan

```bash
matrishka extract trojan.mp4 recovered.mkv     # decrypts to a real file (not read-only)
matrishka info    trojan.mp4                   # structural info, no password
matrishka scan    ~/Movies -p mypass           # finds matrishkas in a folder
```

`info` reads top-level container structure. For MP4 it walks all boxes; for MKV/AVI it only confirms the format (decryption is the only way to fully validate). `scan` decrypts each candidate's 24-byte footer (~1 s per file via Argon2id).

## File format

```
[0 .. cover_size]                       — original cover (unmodified)
[cover_size .. cover_size + W]          — wrapper header (W = 16 for MP4, 0 for MKV/AVI)
[ ... encrypted region ... ]            — AES-256-CTR ciphertext + per-chunk HMAC-SHA256:
                                            [chunk 0: 1 MiB cipher][HMAC₀ 32 B]
                                            [chunk 1: 1 MiB cipher][HMAC₁ 32 B]
                                            ...
                                            [chunk N-1: ≤1 MiB cipher][HMAC_{N-1} 32 B]
[EOF - 168 .. EOF - 84]                 — backup footer (84 B, byte-identical to trailing)
[EOF -  84 .. EOF]                      — trailing footer (84 B):
                                            salt(16) | nonce(12) |
                                            AES-CTR(footer_key)(magic|version|reserved|cover_size) (24 B) |
                                            HMAC-SHA256(mac_key, salt||nonce||enc_payload) (32 B)
```

**Crypto pipeline:** Argon2id (t=3, m=64 MB, p=2) → master key → HKDF-Expand into three sub-keys:
- `enc_key`    (info=`matrishka-enc-v1`)    — AES-256-CTR keystream for chunks
- `footer_key` (info=`matrishka-footer-v1`) — AES-256-CTR for the 24-byte footer payload
- `mac_key`    (info=`matrishka-mac-v1`)    — HMAC-SHA256 for both per-chunk MACs and the footer MAC

**Per-file overhead:** 184 bytes (16 wrapper + 2×84 footers) + 32 bytes per 1 MiB chunk (≈ 0.003% of secret size).

**Footer recovery:** `extract` and `play` try the trailing footer first; if its bytes are corrupted
(bad sector, partial truncation), they automatically fall back to the byte-identical backup copy at
offset −168. A warning is printed when the backup is used.

**Tamper resistance:** Every chunk and the footer itself have HMAC-SHA256 tags. Bit-flips, swaps, or
substitutions are detected immediately — extract fails with a clear "HMAC verification failed" error
rather than producing garbled output.

## Threat model

**Defends against:**
- Casual observers (your friend looking through movies on your NAS)
- Simple forensic tools (`file`, `binwalk`)
- Automated media servers — with caveats below
- Bit-flipping / tampering attacks on the encrypted region (per-chunk HMAC detects any modification)

**Does NOT defend against:**
- Forensics-grade entropy analysis of file tail
- Government coercion (presence of `matrishka` binary breaks deniability)
- Known-plaintext attacks if the cover is publicly known
- Re-encoding / re-muxing of the cover container (always destroys the payload)

## Warnings

- ⚠ **Do NOT store matrishka files in media-server libraries** (Plex, Jellyfin, Emby, Kodi auto-organize, Handbrake batch transcoding). These will repack the container and destroy the hidden payload.
- ⚠ **Forgetting the password = data loss.** No recovery.
- ⚠ **MP4 covers are the most stealthy.** MKV/AVI have no native padding wrapper — encrypted bytes follow the container directly. Lenient players still play them, but `binwalk` will flag the trailing data.
- ⚠ **Do not use publicly known films as covers** for critical secrets — known-plaintext size-diff attacks become possible.

## Known limitations

- **Passwords linger in process memory.** Both `--password` (System.CommandLine string)
  and the GUI password input (Avalonia `TextBox.Text` returns `System.String`) yield CLR
  strings that cannot be reliably overwritten — the GC may move, copy, or intern them.
  We copy the password into a self-zeroing `SecureBuffer` as early as possible, but the
  original string can survive until the process exits. Treat the running `matrishka`
  process as holding key material for its lifetime; do not run unattended on a multi-user
  machine and do not produce core dumps. Fully fixing this needs a custom Avalonia
  password control that exposes `char[]` — out of scope for v0.1.

## Limits

- Maximum secret size: 60 GB (AES-CTR counter limit).
- One secret per cover.
- Cover sniffed by content, so renamed files still work; but extension matters for `scan` (only known video extensions are scanned).

## Tests

```bash
dotnet test
```

79 tests cover:
- **Crypto:** NIST SP 800-38A AES-CTR vector, RFC 5869 HKDF vector, Argon2id determinism, chunked AEAD round-trip, bit-flip detection, MAC tampering detection (chunk + footer), chunk-index reordering rejection
- **Parsers:** MP4 box walker (multi-mdat, extended size, size=0 fix-up), EBML / RIFF sniffing
- **Footer:** round-trip read/write, magic / version / cover-size validation, MAC tampering, backup-footer recovery, both-footers-corrupted rejection
- **Integration:** pack/extract round-trip on all container formats, wrong-password rejection, Range header parsing (3 forms), HTTP loopback server (auth, ranges, cross-chunk reads)
- **Regressions:** `SecureBuffer.FromCharArray` zeros input, MP4 pre-sniff filter, `FooterRaw` auto-zero, `MpvLauncher` doesn't leak temp config on failure

## Roadmap

Matrishka is pre-1.0 and evolving. Rough direction:

- **Now** — CLI + Avalonia GUI, chunked AEAD, multi-container (MP4/MKV/AVI), multi-secret packing.
- **Next** — a custom Avalonia password control exposing `char[]` (see *Known limitations*), more container formats, hardening around large-file streaming.
- **Later** — server mode (decrypted streams exposed to set-top boxes over the local network), companion mobile viewer.

Ideas and PRs welcome — see [CONTRIBUTING.md](CONTRIBUTING.md).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Security issues: please follow [SECURITY.md](SECURITY.md) — do **not** open a public issue.

## License

[MIT](LICENSE) © 2026 universeissilent42.

The application icon is a derivative of the OpenMoji "Nesting Dolls" emoji (CC BY-SA 4.0);
see [`src/Matrishka.App/Assets/icon/NOTICE.md`](src/Matrishka.App/Assets/icon/NOTICE.md).
Third-party dependency licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
