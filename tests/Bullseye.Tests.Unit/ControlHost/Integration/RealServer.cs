using System.Net;
using System.Net.Security;
using System.Net.WebSockets;
using Bullseye.Control.Host.Hosting;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>A host that listens on the loopback, for what a socket does by itself there and the test server leaves out.</summary>
internal sealed class RealServer : IAsyncDisposable, IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly CapturedLogs _logs = new();
    private WebApplication? _app;

    public ManualTimeProvider Time { get; } = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));

    public CapturedLogs Logs => _logs;

    public WebApplication App => _app!;

    public async Task StartAsync(Action<IServiceCollection> services)
    {
        ControlOptions options = ControlHostFixture.OptionsFor(_directory.Path, withAdmin: true) with
        {
            Listen = true,
            BindAddress = IPAddress.Loopback,
            HttpPort = 0,
            HttpsPort = 0,
            PublicHttpsPort = 9443,
        };
        _app = ControlApp.Build(options, builder => ControlHostFixture.Configure(builder, Time, _logs, services, testServer: false));
        await ListenSetup.StartAsync(_app);
    }

    /// <summary>A program's socket at <paramref name="path"/>, opened with its key.</summary>
    public async Task<ClientWebSocket> OpenAsync(string key, string path)
    {
        string bound = App.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single(address => address.StartsWith("https://", StringComparison.Ordinal));
        string served = App.Services.GetRequiredService<ServingCertificate>().Certificate.Thumbprint;
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + key);
        using var invoker = new HttpMessageInvoker(new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.GetCertHashString() == served },
        });
        await socket.ConnectAsync(new Uri(new Uri(bound.Replace("https://", "wss://", StringComparison.Ordinal)), path), invoker, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        return socket;
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }

    /// <summary>After <see cref="DisposeAsync"/>.</summary>
    public void Dispose()
    {
        _logs.Dispose();
        _directory.Dispose();
    }
}
