using System.Net;
using System.Security.Cryptography;
using Matrishka.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Matrishka.Player;

/// <summary>
/// Local Kestrel HTTP server that exposes the decrypted secret as <c>http://127.0.0.1:{port}/stream.mp4</c>.
/// Bearer token (in HTTP header) is checked with constant-time comparison on each request.
/// Streams via chunked AEAD verification per <see cref="StreamRangeHandler"/>.
/// </summary>
public sealed class LoopbackStreamServer : IAsyncDisposable
{
    private readonly string _filePath;
    private readonly long _encryptedRegionStart;
    private readonly long _secretSize;
    private readonly byte[] _encKey;
    private readonly byte[] _macKey;
    private readonly byte[] _nonce;
    private readonly string _token;

    private WebApplication? _app;
    private int _port;

    /// <summary>OS-assigned local port. Valid only after <see cref="StartAsync"/> completes.</summary>
    public int Port => _port;

    /// <summary>Per-instance random Bearer token (hex). Must be passed to the player via HTTP header.</summary>
    public string Token => _token;

    /// <summary>Loopback URL including port. Valid only after <see cref="StartAsync"/>.</summary>
    public string Url => $"http://127.0.0.1:{_port}/stream.mp4";

    /// <summary>Constructs a server bound to the encrypted region of <paramref name="filePath"/>.</summary>
    public LoopbackStreamServer(
        string filePath,
        long encryptedRegionStart,
        long secretSize,
        ReadOnlySpan<byte> encKey,
        ReadOnlySpan<byte> macKey,
        ReadOnlySpan<byte> nonce)
    {
        _filePath = filePath;
        _encryptedRegionStart = encryptedRegionStart;
        _secretSize = secretSize;
        _encKey = encKey.ToArray();
        _macKey = macKey.ToArray();
        _nonce = nonce.ToArray();
        _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    }

    /// <summary>Starts Kestrel on 127.0.0.1 with an OS-chosen port.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production,
        });

        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(opts =>
        {
            opts.Listen(IPAddress.Loopback, 0);
        });
        builder.WebHost.UseSetting("preventHostingStartup", "true");

        var app = builder.Build();

        app.Use(async (ctx, next) =>
        {
            string auth = ctx.Request.Headers.Authorization.ToString();
            const string prefix = "Bearer ";
            if (!auth.StartsWith(prefix, StringComparison.Ordinal))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            string presented = auth[prefix.Length..];
            byte[] presentedBytes = System.Text.Encoding.ASCII.GetBytes(presented);
            byte[] expectedBytes = System.Text.Encoding.ASCII.GetBytes(_token);
            bool ok = CryptographicOperations.FixedTimeEquals(presentedBytes, expectedBytes);
            CryptographicOperations.ZeroMemory(presentedBytes);
            CryptographicOperations.ZeroMemory(expectedBytes);
            if (!ok)
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            await next(ctx);
        });

        app.MapMethods("/stream.mp4", ["GET", "HEAD"], async (HttpContext ctx) =>
        {
            await StreamRangeHandler.ServeAsync(
                ctx, _filePath, _encryptedRegionStart, _secretSize,
                _encKey, _macKey, _nonce, ctx.RequestAborted);
        });

        await app.StartAsync(ct);
        _app = app;

        var addrFeature = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
            .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!;
        string address = addrFeature.Addresses.First();
        var uri = new Uri(address);
        _port = uri.Port;
    }

    /// <summary>Stops Kestrel and zeros key material.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            _app = null;
        }
        CryptographicOperations.ZeroMemory(_encKey);
        CryptographicOperations.ZeroMemory(_macKey);
        CryptographicOperations.ZeroMemory(_nonce);
    }
}
