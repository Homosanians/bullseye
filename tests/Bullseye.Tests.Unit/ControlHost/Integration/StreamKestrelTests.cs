using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>The event stream over a real connection on the loopback: what the server's socket does by itself, which the test server leaves out.</summary>
public sealed class StreamKestrelTests : IAsyncLifetime, IDisposable
{
    /// <summary>The ping's times and the program's work are both this much shorter than in life, so that what lies between them is the same.</summary>
    private const int Faster = 5;

    private readonly RealServer _server = new();
    private readonly byte[] _buffer = new byte[16 * 1024];

    private WebApplication App => _server.App;

    public Task InitializeAsync() =>
        _server.StartAsync(services => services.AddSingleton(new StreamPing(StreamPing.Default.Interval / Faster, StreamPing.Default.Timeout / Faster)));

    public async Task DisposeAsync() => await _server.DisposeAsync();

    /// <summary>After <see cref="DisposeAsync"/>, which xUnit calls first.</summary>
    public void Dispose() => _server.Dispose();

    private Task<ClientWebSocket> OpenAsync(string? after = null)
    {
        UserRecord admin = App.Services.GetRequiredService<AccountStore>().ListUsers()[0];
        string key = App.Services.GetRequiredService<AccessTokens>().Create("Program", TokenRights.Read, null, null, admin.Id, admin.Name, out _)!.Value.Key;
        return _server.OpenAsync(key, $"{IntegrationWorld.Root}/events/stream{(after is null ? string.Empty : "?after=" + after)}");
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
        EventStore events = App.Services.GetRequiredService<EventStore>();
        DateTimeOffset start = _server.Time.GetUtcNow();
        App.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) => Enumerable.Range(0, 20_000).Sum(n => events.InsertIn(connection, transaction, new BoxEvent(
            IntegrationWorld.IdAt(start, n), AnalysisSources.ServerAnalytics, CameraEventKinds.Vehicle, IntegrationWorld.One, EventSeverity.Info, start, start.AddMinutes(1), "Seen", new Dictionary<string, string>()))));
        string beginning = App.Services.GetRequiredService<EventCursors>().Seal(new EventCursor(events.Changes().Journal, 0));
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

        Task stopping = App.StopAsync();

        Assert.Null(await NextAsync(socket));
        Assert.Equal((1001, "going away"), ((int)socket.CloseStatus!, socket.CloseStatusDescription));
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await stopping.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
