using System.Globalization;
using System.Security.Cryptography;
using Matrishka.Core;
using Microsoft.AspNetCore.Http;

namespace Matrishka.Player;

/// <summary>A parsed byte range with a sentinel: <c>Start == -1</c> means "unsatisfiable, return 416".</summary>
public readonly record struct ByteRange(long Start, long Length);

/// <summary>
/// Parses HTTP <c>Range</c> headers and streams the requested decrypted byte range to the response,
/// reading chunk-aligned blocks and verifying each chunk's HMAC before sending its plaintext bytes.
/// </summary>
public static class StreamRangeHandler
{
    /// <summary>
    /// Parses a Range header value. Returns null for "no range" (caller should serve 200 full),
    /// returns <c>(Start=-1, Length=-1)</c> for unsatisfiable (caller should 416).
    /// </summary>
    public static ByteRange? TryParseRange(string? header, long totalLength)
    {
        if (string.IsNullOrEmpty(header)) return null;
        if (!header.StartsWith("bytes=", StringComparison.Ordinal)) return null;

        string spec = header[6..];
        if (spec.Contains(','))
        {
            return new ByteRange(-1, -1);
        }

        int dash = spec.IndexOf('-');
        if (dash < 0) return null;

        string left = spec[..dash];
        string right = spec[(dash + 1)..];

        long start, end;
        if (string.IsNullOrEmpty(left))
        {
            if (!long.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out long suffix) || suffix <= 0)
                return null;
            if (suffix > totalLength) suffix = totalLength;
            start = totalLength - suffix;
            end = totalLength - 1;
        }
        else if (string.IsNullOrEmpty(right))
        {
            if (!long.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out start) || start < 0)
                return null;
            end = totalLength - 1;
        }
        else
        {
            if (!long.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out start) || start < 0)
                return null;
            if (!long.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out end) || end < start)
                return null;
            if (end >= totalLength) end = totalLength - 1;
        }

        if (start >= totalLength) return null;
        return new ByteRange(start, end - start + 1);
    }

    /// <summary>
    /// Streams the requested (or full) decrypted byte range from the underlying file to the
    /// HTTP response. Reads chunk-aligned blocks, verifies each chunk's HMAC, then writes the
    /// slice of plaintext that intersects the requested range.
    /// </summary>
    public static async Task ServeAsync(
        HttpContext ctx,
        string filePath,
        long encryptedRegionStart,
        long secretSize,
        byte[] encKey,
        byte[] macKey,
        byte[] nonce,
        CancellationToken ct)
    {
        var rangeHeader = ctx.Request.Headers.Range.ToString();
        ByteRange? maybeRange = TryParseRange(rangeHeader, secretSize);

        long start, length;
        bool isPartial;

        if (maybeRange is null)
        {
            start = 0;
            length = secretSize;
            isPartial = false;
        }
        else
        {
            var r = maybeRange.Value;
            if (r.Start < 0)
            {
                ctx.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                ctx.Response.Headers["Content-Range"] = $"bytes */{secretSize}";
                return;
            }
            start = r.Start;
            length = r.Length;
            isPartial = true;
        }

        ctx.Response.ContentType = "video/mp4";
        ctx.Response.Headers["Accept-Ranges"] = "bytes";
        ctx.Response.ContentLength = length;

        if (isPartial)
        {
            ctx.Response.StatusCode = StatusCodes.Status206PartialContent;
            ctx.Response.Headers["Content-Range"] =
                $"bytes {start}-{start + length - 1}/{secretSize}";
        }
        else
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
        }

        if (HttpMethods.IsHead(ctx.Request.Method))
        {
            return;
        }

        long startChunk = start / ChunkedAead.ChunkSize;
        long endInclusive = start + length - 1;
        long endChunk = endInclusive / ChunkedAead.ChunkSize;

        await using var src = new FileStream(
            filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            ChunkedAead.ChunkSize, useAsync: true);

        using var aes = new AesCtrTransform(encKey, nonce);
        using var hmac = new HMACSHA256(macKey);

        byte[] cipherBuf = new byte[ChunkedAead.ChunkSize];
        byte[] plainBuf = new byte[ChunkedAead.ChunkSize];
        byte[] macBuf = new byte[ChunkedAead.MacSize];

        try
        {
            for (long i = startChunk; i <= endChunk && !ct.IsCancellationRequested; i++)
            {
                int chunkSize = ChunkedAead.PlaintextChunkSize(i, secretSize);
                long fileOffset = ChunkedAead.ChunkFileOffset(i, encryptedRegionStart);
                src.Position = fileOffset;

                await ReadExactAsync(src, cipherBuf.AsMemory(0, chunkSize), ct);
                await ReadExactAsync(src, macBuf.AsMemory(0, ChunkedAead.MacSize), ct);

                ChunkedAead.VerifyAndDecrypt(
                    aes, hmac, i,
                    cipherBuf.AsSpan(0, chunkSize),
                    macBuf.AsSpan(0, ChunkedAead.MacSize),
                    plainBuf.AsSpan(0, chunkSize));

                long chunkPlainStart = i * (long)ChunkedAead.ChunkSize;
                long sliceStart = Math.Max(start, chunkPlainStart) - chunkPlainStart;
                long sliceEnd = Math.Min(endInclusive, chunkPlainStart + chunkSize - 1) - chunkPlainStart;
                int sliceLen = (int)(sliceEnd - sliceStart + 1);

                await ctx.Response.Body.WriteAsync(plainBuf.AsMemory((int)sliceStart, sliceLen), ct);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            CryptographicOperations.ZeroMemory(cipherBuf);
            CryptographicOperations.ZeroMemory(plainBuf);
            CryptographicOperations.ZeroMemory(macBuf);
        }
    }

    private static async Task ReadExactAsync(Stream stream, Memory<byte> buf, CancellationToken ct)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await stream.ReadAsync(buf[read..], ct);
            if (n <= 0)
                throw new EndOfStreamException($"Unexpected EOF (needed {buf.Length}, got {read})");
            read += n;
        }
    }
}
