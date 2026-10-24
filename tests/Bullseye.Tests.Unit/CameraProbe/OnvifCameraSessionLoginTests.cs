using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Control.Onvif;
using Bullseye.Tools.CameraProbe;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.CameraProbe;

/// <summary>
/// How the probe answers a camera that asks for a login with HTTP authentication: by Digest, and by Basic over https
/// only. The camera here is a local server that challenges every request and records what came back.
/// </summary>
public class OnvifCameraSessionLoginTests
{
    private const string User = "viewer";
    private const string Password = "made-up-sim-password";

    private sealed record Seen(string? Authorization);

    /// <summary>A server on the loopback that answers 401 with the given challenge, and keeps each request's Authorization.</summary>
    private static async Task<(WebApplication App, ConcurrentQueue<Seen> Requests, Uri Address)> ServeAsync(string challenge, X509Certificate2? certificate = null)
    {
        var requests = new ConcurrentQueue<Seen>();
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen =>
        {
            listen.Protocols = HttpProtocols.Http1;
            if (certificate is not null)
            {
                listen.UseHttps(certificate);
            }
        }));
        WebApplication app = builder.Build();
        app.Run(context =>
        {
            requests.Enqueue(new Seen(context.Request.Headers.Authorization.ToString() is { Length: > 0 } header ? header : null));
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = challenge;
            return Task.CompletedTask;
        });
        await app.StartAsync();
        int port = new Uri(app.Urls.First()).Port;
        return (app, requests, new Uri($"{(certificate is null ? "http" : "https")}://127.0.0.1:{port}/onvif/device_service"));
    }

    private static async Task TryLogInAsync(Uri deviceService)
    {
        using var session = new OnvifCameraSession(new DiscoveredDevice(deviceService, null, null), new ProbeLogin(User, Password), TimeProvider.System, NullLoggerFactory.Instance);
        // The camera never accepts the login, so this fails; what it sent is what the test is about.
        await Assert.ThrowsAnyAsync<Exception>(() => session.LogInAsync(CancellationToken.None));
    }

    [Fact]
    public async Task The_probe_sends_no_basic_login_over_plain_http()
    {
        (WebApplication app, ConcurrentQueue<Seen> requests, Uri address) = await ServeAsync("Basic realm=\"camera\"");
        await using WebApplication owned = app;

        await TryLogInAsync(address);

        Assert.NotEmpty(requests);
        Assert.All(requests, request => Assert.Null(request.Authorization));
    }

    [Fact]
    public async Task The_probe_answers_a_digest_challenge_over_plain_http()
    {
        (WebApplication app, ConcurrentQueue<Seen> requests, Uri address) = await ServeAsync("Digest realm=\"camera\", nonce=\"0123456789abcdef\", qop=\"auth\", algorithm=MD5");
        await using WebApplication owned = app;

        await TryLogInAsync(address);

        Seen answered = Assert.Single(requests, request => request.Authorization is not null);
        Assert.StartsWith("Digest ", answered.Authorization, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, answered.Authorization, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_probe_answers_a_basic_challenge_over_https()
    {
        using X509Certificate2 certificate = SelfSigned();
        (WebApplication app, ConcurrentQueue<Seen> requests, Uri address) = await ServeAsync("Basic realm=\"camera\"", certificate);
        await using WebApplication owned = app;

        await TryLogInAsync(address);

        Seen answered = Assert.Single(requests, request => request.Authorization is not null);
        Assert.Equal("Basic " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{User}:{Password}")), answered.Authorization);
    }

    private static X509Certificate2 SelfSigned()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Sim camera", key, HashAlgorithmName.SHA256);
        using X509Certificate2 made = request.CreateSelfSigned(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2036, 1, 1, 0, 0, 0, TimeSpan.Zero));

        // Kestrel on Windows needs a key it can reach again, which a key made in memory is not.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }
}
