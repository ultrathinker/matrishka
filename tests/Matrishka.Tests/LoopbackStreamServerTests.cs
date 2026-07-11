using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Matrishka.Core;
using Matrishka.Player;

namespace Matrishka.Tests;

public class LoopbackStreamServerTests : IDisposable
{
    private readonly string _tmpDir;

    public LoopbackStreamServerTests()
    {
        _tmpDir = Path.Combine(Path.GetTempPath(), "matrishka-srv-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tmpDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmpDir, recursive: true); } catch { }
    }

    private (string path, byte[] encKey, byte[] macKey, byte[] nonce, byte[] plaintext, long encStart, long secretSize)
        CreateAeadEncryptedFile(int secretSize)
    {
        string path = Path.Combine(_tmpDir, "enc.bin");
        byte[] plaintext = RandomNumberGenerator.GetBytes(secretSize);
        byte[] encKey = RandomNumberGenerator.GetBytes(32);
        byte[] macKey = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);

        const int prefixLen = 1000;
        byte[] prefix = RandomNumberGenerator.GetBytes(prefixLen);

        using var fs = File.Create(path);
        fs.Write(prefix);

        using var aes = new AesCtrTransform(encKey, nonce);
        using var hmac = new HMACSHA256(macKey);
        long chunkCount = ChunkedAead.ChunkCount(secretSize);
        for (long i = 0; i < chunkCount; i++)
        {
            int cs = ChunkedAead.PlaintextChunkSize(i, secretSize);
            long off = ChunkedAead.PlaintextOffsetForChunk(i);
            byte[] cipher = new byte[cs];
            byte[] mac = new byte[ChunkedAead.MacSize];
            ChunkedAead.EncryptAndSign(aes, hmac, i, plaintext.AsSpan((int)off, cs), cipher, mac);
            fs.Write(cipher);
            fs.Write(mac);
        }

        return (path, encKey, macKey, nonce, plaintext, prefixLen, secretSize);
    }

    [Fact]
    public async Task Get_WithoutAuth_Returns401()
    {
        var (path, encKey, macKey, nonce, _, encStart, size) = CreateAeadEncryptedFile(2000);
        await using var server = new LoopbackStreamServer(path, encStart, size, encKey, macKey, nonce);
        await server.StartAsync(CancellationToken.None);

        using var http = new HttpClient();
        var resp = await http.GetAsync(server.Url);
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    [Fact]
    public async Task Get_WithWrongToken_Returns401()
    {
        var (path, encKey, macKey, nonce, _, encStart, size) = CreateAeadEncryptedFile(2000);
        await using var server = new LoopbackStreamServer(path, encStart, size, encKey, macKey, nonce);
        await server.StartAsync(CancellationToken.None);

        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "wrong-token-value");
        var resp = await http.GetAsync(server.Url);
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    [Fact]
    public async Task Get_WithValidToken_ReturnsDecryptedFullStream()
    {
        var (path, encKey, macKey, nonce, plaintext, encStart, size) = CreateAeadEncryptedFile(5000);
        await using var server = new LoopbackStreamServer(path, encStart, size, encKey, macKey, nonce);
        await server.StartAsync(CancellationToken.None);

        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", server.Token);
        var resp = await http.GetAsync(server.Url);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        byte[] body = await resp.Content.ReadAsByteArrayAsync();
        Assert.Equal(plaintext, body);
    }

    [Fact]
    public async Task Get_WithRange_ReturnsCorrectPartialContent()
    {
        var (path, encKey, macKey, nonce, plaintext, encStart, size) = CreateAeadEncryptedFile(10_000);
        await using var server = new LoopbackStreamServer(path, encStart, size, encKey, macKey, nonce);
        await server.StartAsync(CancellationToken.None);

        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", server.Token);

        using var req = new HttpRequestMessage(HttpMethod.Get, server.Url);
        req.Headers.Range = new RangeHeaderValue(1234, 5678);
        var resp = await http.SendAsync(req);

        Assert.Equal(HttpStatusCode.PartialContent, resp.StatusCode);
        byte[] body = await resp.Content.ReadAsByteArrayAsync();
        Assert.Equal(plaintext.AsSpan(1234, 5678 - 1234 + 1).ToArray(), body);
    }

    [Fact]
    public async Task Get_WithSuffixRange_ReturnsLastNBytes()
    {
        var (path, encKey, macKey, nonce, plaintext, encStart, size) = CreateAeadEncryptedFile(10_000);
        await using var server = new LoopbackStreamServer(path, encStart, size, encKey, macKey, nonce);
        await server.StartAsync(CancellationToken.None);

        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", server.Token);

        using var req = new HttpRequestMessage(HttpMethod.Get, server.Url);
        req.Headers.TryAddWithoutValidation("Range", "bytes=-200");
        var resp = await http.SendAsync(req);

        Assert.Equal(HttpStatusCode.PartialContent, resp.StatusCode);
        byte[] body = await resp.Content.ReadAsByteArrayAsync();
        Assert.Equal(plaintext.AsSpan(9800, 200).ToArray(), body);
    }

    [Fact]
    public async Task Get_WithRange_AcrossChunkBoundary_ReturnsCorrectBytes()
    {
        int size = ChunkedAead.ChunkSize * 2 + 500;
        var (path, encKey, macKey, nonce, plaintext, encStart, secretSize) = CreateAeadEncryptedFile(size);
        await using var server = new LoopbackStreamServer(path, encStart, secretSize, encKey, macKey, nonce);
        await server.StartAsync(CancellationToken.None);

        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", server.Token);

        // Range that straddles 3 chunks
        long rangeStart = ChunkedAead.ChunkSize - 100;
        long rangeEnd = ChunkedAead.ChunkSize * 2 + 50;
        using var req = new HttpRequestMessage(HttpMethod.Get, server.Url);
        req.Headers.Range = new RangeHeaderValue(rangeStart, rangeEnd);
        var resp = await http.SendAsync(req);

        Assert.Equal(HttpStatusCode.PartialContent, resp.StatusCode);
        byte[] body = await resp.Content.ReadAsByteArrayAsync();
        int expectedLen = (int)(rangeEnd - rangeStart + 1);
        Assert.Equal(plaintext.AsSpan((int)rangeStart, expectedLen).ToArray(), body);
    }
}
