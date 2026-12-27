using System.Net;
using HotelDruid.Extensions.Tls;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace HotelDruid.Api.Tests.Integration;

public class TlsLocalhostTests
{
    [Fact]
    public async Task Localhost_tls_setup_accepts_tls13_and_does_not_require_browser_trust()
    {
        using var certificate = TlsExtension.CreateLocalhostCertificate();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0, listen =>
            {
                listen.UseHttps(https =>
                {
                    https.ServerCertificate = certificate;
                    https.SslProtocols = System.Security.Authentication.SslProtocols.Tls13;
                });
            });
        });
        await using var app = builder.Build();
        app.MapGet("/health", (HttpContext context) =>
        {
            var tls = TlsExtension.Inspect(context);
            return Results.Ok(new { tls.Https, tls.Tls13, tls.LocalhostSetup });
        });
        await app.StartAsync();
        var address = app.Urls.Single();
        var (ok, error) = await TlsExtension.ValidateLocalhostAsync(new Uri(address.TrimEnd('/') + "/health"));
        Assert.True(ok, error);
        await app.StopAsync();
    }

    [Fact]
    public async Task Localhost_tls_validation_refuses_plain_http()
    {
        var (ok, error) = await TlsExtension.ValidateLocalhostAsync(new Uri("http://localhost/health"));
        Assert.False(ok);
        Assert.Equal("tls-required", error);
    }
}
