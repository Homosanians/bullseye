using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

namespace Example;

/// <summary>
/// Does something when a vehicle comes to one camera, such as switching a light on: once for each vehicle, and only while it is news.
/// </summary>
/// <param name="server">The address of Bullseye, such as https://192.0.2.20.</param>
/// <param name="token">An access token with the right to read.</param>
/// <param name="camera">The camera's id, from GET cameras.</param>
/// <param name="onVehicle">
/// What to do, given the event's id. It must return its task at once and do nothing before that which takes long: until it has, no time limit
/// holds and the next vehicle waits. It must stop when it is cancelled: it is not waited for after that.
/// </param>
public sealed class GateLight(Uri server, string token, string camera, Func<string, CancellationToken, Task> onVehicle)
{
    /// <summary>An event is news for this long after its start, by the clock of the server.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);

    /// <summary>What is not done by then is given up, so that it holds up nothing that comes after it.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>The server sends something every 30 seconds at least. After this long without a word the line is dead.</summary>
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(90);

    private readonly Channel<Vehicle> _work = Channel.CreateUnbounded<Vehicle>();
    private readonly Dictionary<string, DateTimeOffset> _taken = [];
    private string? _cursor;

    /// <summary>Runs until it is stopped. Throws when the server does not let it in, and then does nothing more of what still waits.</summary>
    public async Task RunAsync(CancellationToken stop)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task work = WorkAsync(ended.Token);
        try
        {
            while (true)
            {
                await Task.Delay(await FollowAsync(http, stop), stop);
            }
        }
        finally
        {
            _work.Writer.Complete();
            try
            {
                await ended.CancelAsync();
            }
            catch (Exception error)
            {
                // Work that fails on being cancelled. Said here, so that it does not take the place of why the program ends.
                Console.Error.WriteLine(error.Message);
            }

            await work;
        }
    }

    /// <summary>Does the work, beside the reading: a program that works while it should read is cut off when it is too slow.</summary>
    private async Task WorkAsync(CancellationToken ended)
    {
        await foreach (Vehicle vehicle in _work.Reader.ReadAllAsync(CancellationToken.None))
        {
            // Asked again, because it may have waited here behind other work.
            if (ended.IsCancellationRequested || vehicle.Age + Stopwatch.GetElapsedTime(vehicle.Read) >= Fresh)
            {
                continue;
            }

            using var patience = CancellationTokenSource.CreateLinkedTokenSource(ended);
            patience.CancelAfter(Patience);
            try
            {
                await onVehicle(vehicle.EventId, patience.Token).WaitAsync(patience.Token);
            }
            catch (Exception error)
            {
                // The next vehicle may fare better.
                Console.Error.WriteLine($"Event {vehicle.EventId}: {error.Message}");
            }
        }
    }

    /// <summary>Follows the stream until it ends, and tells how long to wait before the next try.</summary>
    private async Task<TimeSpan> FollowAsync(HttpClient http, CancellationToken stop)
    {
        var address = new UriBuilder(new Uri(server, "/api/integration/v1/events/stream"))
        {
            Scheme = server.Scheme == "https" ? "wss" : "ws",
            Query = _cursor is null ? "" : "after=" + _cursor,
        };
        using var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(stop);
        try
        {
            silence.CancelAfter(Silence);
            await socket.ConnectAsync(address.Uri, http, silence.Token);
            while (await NextAsync(socket, silence.Token) is { } message)
            {
                silence.CancelAfter(Silence);
                Take(message);
            }
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException && !stop.IsCancellationRequested)
        {
            // The line was cut, or the server did not let the program in. The answer below says which.
        }

        switch (socket.HttpStatusCode)
        {
            case HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound:
                // Asking again would change nothing. A request for /me with the same token is answered in words.
                throw new InvalidOperationException($"Bullseye does not let this program in ({(int)socket.HttpStatusCode}).");
            case HttpStatusCode.Gone:
                // The cursor is good no more. This program goes on from now. One that keeps a list of events reads the list again first.
                _cursor = null;
                return TimeSpan.Zero;
            default:
                return socket.HttpResponseHeaders?.TryGetValue("Retry-After", out IEnumerable<string>? seconds) == true
                    ? TimeSpan.FromSeconds(int.Parse(seconds.First(), CultureInfo.InvariantCulture))
                    : TimeSpan.FromSeconds(5);
        }
    }

    /// <summary>The next message, which may come in several parts; null when the server closes the stream.</summary>
    private static async Task<Message?> NextAsync(ClientWebSocket socket, CancellationToken stop)
    {
        using var text = new MemoryStream();
        byte[] part = new byte[8192];
        while (true)
        {
            ValueWebSocketReceiveResult read = await socket.ReceiveAsync(part.AsMemory(), stop);
            if (read.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            text.Write(part, 0, read.Count);
            if (read.EndOfMessage)
            {
                return JsonSerializer.Deserialize<Message>(text.ToArray(), JsonSerializerOptions.Web);
            }
        }
    }

    private void Take(Message message)
    {
        _cursor = message.Cursor;

        // Replayed: it changed while the line was cut. An old start: it came long ago, and only a change of it is new. Neither is news.
        if (message is { Type: "event", Replayed: false, Event: { Source: "server_analytics", Kind: "vehicle" } vehicle }
            && vehicle.CameraId == camera
            && message.At - vehicle.Start < Fresh
            && _taken.TryAdd(vehicle.Id, vehicle.Start))
        {
            _work.Writer.TryWrite(new Vehicle(vehicle.Id, message.At - vehicle.Start, Stopwatch.GetTimestamp()));
        }

        // An event comes again each time it changes. Once it is a minute old its start keeps it out, and its id can be forgotten.
        foreach ((string id, DateTimeOffset start) in _taken)
        {
            if (message.At - start >= Fresh)
            {
                _taken.Remove(id);
            }
        }
    }

    /// <summary>A vehicle to do something about: how old its event was by the server's clock, and when that was read by this computer's.</summary>
    private sealed record Vehicle(string EventId, TimeSpan Age, long Read);

    // Only what this program needs. It passes over fields it does not know, so a later version of Bullseye may add some.
    private sealed record Message(string Type, DateTimeOffset At, string Cursor, Event? Event, bool Replayed);

    private sealed record Event(string Id, string CameraId, string Source, string Kind, DateTimeOffset Start);
}
