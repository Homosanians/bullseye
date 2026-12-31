using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.WebSockets;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>The event stream over a real connection on the loopback: what the server's socket does by itself, which the test server leaves out.</summary>
public sealed class StreamKestrelTests : IAsyncLifetime, IDisposable
{
    /// <summary>The ping's times and the program's work are both this much shorter than in life, so that what lies between them is the same.</summary>
    private const int Faster = 5;

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private readonly CapturedLogs _logs = new();
    private readonly byte[] _buffer = new byte[16 * 1024];
    private WebApplication _app = null!;

    public async Task InitializeAsync()
    {
        ControlOptions options = ControlHostFixture.OptionsFor(_directory.Path, withAdmin: true) with
        {
            Listen = true,
            BindAddress = IPAddress.Loopback,
            HttpPort = 0,
            HttpsPort = 0,
            PublicHttpsPort = 9443,
        };
        _app = ControlApp.Build(options, builder => ControlHostFixture.Configure(
            builder,
            _time,
            _logs,
            services => services.AddSingleton(new StreamPing(StreamPing.Default.Interval / Faster, StreamPing.Default.Timeout / Faster)),
            testServer: false));
        await ListenSetup.StartAsync(_app);
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    /// <summary>After <see cref="DisposeAsync"/>, which xUnit calls first.</summary>
    public void Dispose()
    {
        _logs.Dispose();
        _directory.Dispose();
    }

    private async Task<ClientWebSocket> OpenAsync(string? after = null)
    {
        UserRecord admin = _app.Services.GetRequiredService<AccountStore>().ListUsers()[0];
        string key = _app.Services.GetRequiredService<AccessTokens>().Create("Program", TokenRights.Read, null, null, admin.Id, admin.Name, out _)!.Value.Key;
        string bound = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single(address => address.StartsWith("https://", StringComparison.Ordinal));
        string served = _app.Services.GetRequiredService<ServingCertificate>().Certificate.Thumbprint;
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + key);
        using var invoker = new HttpMessageInvoker(new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.GetCertHashString() == served },
        });
        var address = new Uri(new Uri(bound.Replace("https://", "wss://", StringComparison.Ordinal)), $"{IntegrationWorld.Root}/events/stream{(after is null ? string.Empty : "?after=" + after)}");
        await socket.ConnectAsync(address, invoker, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        return socket;
    }

    /// <summary>The type of the next message; null when the server closed.</summary>
    private async Task<string?> NextAsync(ClientWebSocket socket)
    {
        int length = 0;
        while (true)
        {
            WebSocketReceiveResult part = await socket.ReceiveAsync(new ArraySegment<byte>(_buffer, length, _buffer.Length - length), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
            if (part.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            length += part.Count;
            if (part.EndOfMessage)
            {
                using JsonDocument message = JsonDocument.Parse(_buffer.AsMemory(0, length));
                return message.RootElement.GetProperty("type").GetString();
            }
        }
    }

    [Fact]
    public async Task A_program_that_works_on_each_event_and_reads_on_is_not_cut()
    {
        // More than it gets through here, so the buffers on the way are full all the time and a ping waits behind what is in them.
        EventStore events = _app.Services.GetRequiredService<EventStore>();
        DateTimeOffset start = _time.GetUtcNow();
        _app.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) => Enumerable.Range(0, 20_000).Sum(n => events.InsertIn(connection, transaction, new BoxEvent(
            IntegrationWorld.IdAt(start, n), AnalysisSources.ServerAnalytics, CameraEventKinds.Vehicle, IntegrationWorld.One, EventSeverity.Info, start, start.AddMinutes(1), "Seen", new Dictionary<string, string>()))));
        string beginning = _app.Services.GetRequiredService<EventCursors>().Seal(new EventCursor(events.Changes().Journal, 0));
        using ClientWebSocket socket = await OpenAsync(beginning);
        Assert.Equal("hello", await NextAsync(socket));

        // Fifty seconds of a program's life: past the second ping, and past the moment a wait of ten seconds for the first one's answer ends.
        int read = 0;
        for (long begun = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(begun) < TimeSpan.FromSeconds(50) / Faster;)
        {
            for (int n = 0; n < Faster; n++, read++)
            {
                Assert.Equal("event", await NextAsync(socket));
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        Assert.Equal(WebSocketState.Open, socket.State);
        Assert.InRange(read, 200, 19_000);
    }

    [Fact]
    public async Task A_program_is_told_that_the_server_stops()
    {
        using ClientWebSocket socket = await OpenAsync();
        Assert.Equal(("hello", "live"), (await NextAsync(socket), await NextAsync(socket)));

        Task stopping = _app.StopAsync();

        Assert.Null(await NextAsync(socket));
        Assert.Equal((1001, "going away"), ((int)socket.CloseStatus!, socket.CloseStatusDescription));
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await stopping.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
