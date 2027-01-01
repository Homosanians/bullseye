using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Bullseye.Control.Host.Integration;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>A program's side of the event stream.</summary>
internal sealed class ProgramStream : IDisposable
{
    private readonly WebSocket _socket;
    private readonly byte[] _buffer = new byte[16 * 1024];

    private ProgramStream(WebSocket socket) => _socket = socket;

    /// <summary>Every message received, as it came.</summary>
    public List<string> Received { get; } = [];

    private static string PathOf(string? after) => $"{IntegrationWorld.Root}/events/stream{(after is null ? string.Empty : "?after=" + after)}";

    public static Task<ProgramStream> OpenAsync(IntegrationWorld world, string key, string? after = null) => OpenAtAsync(world, key, PathOf(after));

    /// <summary>A socket of another address for programs.</summary>
    public static async Task<ProgramStream> OpenAtAsync(IntegrationWorld world, string key, string path)
    {
        WebSocketClient client = world.Host.Server.CreateWebSocketClient();
        client.ConfigureRequest = request => request.Headers.Authorization = "Bearer " + key;
        return new ProgramStream(await client.ConnectAsync(new Uri("ws://bullseye.test/" + path), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));
    }

    /// <summary>The answer to a program whose stream is refused: a socket's client is told no more than the status.</summary>
    public static Task<(HttpStatusCode Status, string? RetryAfter, string Body)> RefusedAsync(IntegrationWorld world, string key, string? after = null) =>
        RefusedAsync(world.Host.Server, key, after);

    /// <inheritdoc cref="RefusedAsync(IntegrationWorld, string, string?)"/>
    public static Task<(HttpStatusCode Status, string? RetryAfter, string Body)> RefusedAsync(TestServer server, string key, string? after = null) =>
        RefusedAtAsync(server, key, PathOf(after));

    /// <inheritdoc cref="RefusedAsync(IntegrationWorld, string, string?)"/>
    public static async Task<(HttpStatusCode Status, string? RetryAfter, string Body)> RefusedAtAsync(TestServer server, string key, string path)
    {
        var address = new Uri("ws://bullseye.test/" + path);
        HttpContext answered = await server.SendAsync(context =>
        {
            context.Request.Method = "GET";
            context.Request.Scheme = "http";
            context.Request.Host = new HostString(address.Host);
            context.Request.Path = address.AbsolutePath;
            context.Request.QueryString = new QueryString(address.Query);
            context.Request.Headers.Authorization = "Bearer " + key;
            context.Request.Headers.Connection = "Upgrade";
            context.Request.Headers.Upgrade = "websocket";
            context.Request.Headers.SecWebSocketVersion = "13";
            context.Request.Headers.SecWebSocketKey = "dGhlIHNhbXBsZSBub25jZQ==";
            context.Features.Set<IHttpUpgradeFeature>(new NeverUpgraded());
        }).WaitAsync(TimeSpan.FromSeconds(30));
        using var reader = new StreamReader(answered.Response.Body);
        return ((HttpStatusCode)answered.Response.StatusCode, answered.Response.Headers.RetryAfter, await reader.ReadToEndAsync());
    }

    /// <summary>The next message; the test fails when none comes, or the stream is closed instead.</summary>
    public async Task<JsonElement> NextAsync()
    {
        (string? message, WebSocketReceiveResult last) = await ReceiveAsync();
        Assert.True(message is not null, $"The stream was closed: {(int?)last.CloseStatus} {last.CloseStatusDescription}");
        return JsonDocument.Parse(message).RootElement;
    }

    public async Task<JsonElement> NextAsync(string type)
    {
        JsonElement message = await NextAsync();
        Assert.Equal(type, message.GetProperty("type").GetString());
        return message;
    }

    /// <summary>The messages up to <c>live</c>, with it.</summary>
    public async Task<List<JsonElement>> ToLiveAsync()
    {
        List<JsonElement> messages = [];
        do
        {
            messages.Add(await NextAsync());
        }
        while (messages[^1].GetProperty("type").GetString() != "live");

        return messages;
    }

    /// <summary>How the server closed the stream; what it still sent before that is read.</summary>
    public async Task<(int Code, string? Reason)> ClosedAsync()
    {
        while (true)
        {
            (string? message, WebSocketReceiveResult last) = await ReceiveAsync();
            if (message is null)
            {
                return ((int)last.CloseStatus!, last.CloseStatusDescription);
            }
        }
    }

    /// <summary>Closes in the proper way, and waits for the server to have answered.</summary>
    public Task CloseAsync() => _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

    /// <summary>Cuts the line.</summary>
    public void Dispose()
    {
        _socket.Abort();
        _socket.Dispose();
    }

    private async Task<(string? Message, WebSocketReceiveResult Last)> ReceiveAsync()
    {
        using var message = new MemoryStream();
        while (true)
        {
            WebSocketReceiveResult part = await _socket.ReceiveAsync(_buffer, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
            if (part.MessageType == WebSocketMessageType.Close)
            {
                return (null, part);
            }

            message.Write(_buffer, 0, part.Count);
            if (part.EndOfMessage)
            {
                string text = System.Text.Encoding.UTF8.GetString(message.ToArray());
                Received.Add(text);
                return (text, part);
            }
        }
    }

    /// <summary>What makes a request one for a socket, for one that is to be refused before it becomes one.</summary>
    private sealed class NeverUpgraded : IHttpUpgradeFeature
    {
        public bool IsUpgradableRequest => true;

        public Task<Stream> UpgradeAsync() => throw new InvalidOperationException("The stream was to be refused.");
    }
}

internal static class StreamMessages
{
    public static string Type(this JsonElement message) => message.GetProperty("type").GetString()!;

    public static string EventId(this JsonElement message) => message.GetProperty("event").GetProperty("id").GetString()!;

    public static bool Replayed(this JsonElement message) => message.TryGetProperty("replayed", out JsonElement replayed) && replayed.GetBoolean();

    public static string Cursor(this JsonElement message) => message.GetProperty("cursor").GetString()!;

    /// <summary>The number in a message's cursor.</summary>
    public static long Change(this JsonElement message, IntegrationWorld world) => world.ChangeIn(message.Cursor());
}
