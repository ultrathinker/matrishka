# Changelog

All notable changes to this project are documented here.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).
Matrishka is pre-1.0, so minor versions may include breaking format changes.

## [Unreleased]

## [0.3.0] — 2026-07-11

First public release.

### Added
- Hide any binary secret inside an MP4 / MKV-WebM / AVI cover video that still plays in any player.
- On-the-fly playback: decrypts through a `127.0.0.1` HTTP loopback with Bearer-token auth and streams to `mpv` — nothing written to disk in the clear.
- Chunked AEAD body: 1 MiB AES-256-CTR + per-chunk HMAC-SHA256; chunk index bound into the MAC (reordering fails).
- Argon2id (t=3, m=64 MB, p=2) → HKDF into distinct enc / tail / MAC sub-keys (KDF selectable via --kdf-strength fast/normal/paranoid).
- Single 74-byte tail read backward from EOF — no magic bytes, no CRC (deniability by design); an encrypted TOC carries per-secret metadata in master mode.
- CLI: `pack`, `play`, `extract`, `info`, `scan`, `add`, `forget`, `repack`, `recover-cover`.
- Cross-platform Avalonia GUI (Hide / Open / Save / Find) with drag-and-drop; single binary serves both GUI and CLI.
- Multi-secret packing with an optional master password.
- Single-file self-contained builds for linux-x64, linux-arm64, win-x64, osx-x64, osx-arm64.
