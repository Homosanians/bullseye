using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace Bullseye.Control.Host.Modules.Added;

/// <summary>A message of a module's channel.</summary>
/// <param name="Type">state or alive.</param>
/// <param name="State">With state: where the module stands now.</param>
public sealed record ModuleChannelMessage(
    string Type,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ModuleState? State = null);

/// <summary>
/// The socket a module keeps open: first where it stands, then the same at each change. What changes only wakes it, and the state is read when
/// it can be sent, so a program that is slow to read gets the newest one and nothing waits for it in line. It is open while the key is good,
/// whatever the module may do, and while it is open the module is connected.
/// </summary>
internal sealed class ModuleChannel(
    ModuleStates states, AddedModules modules, AddedModuleStore store, ModulePresence presence, TokenGuard guard, TimeProvider time, IOptions<JsonOptions> json, ILoggerFactory loggers)
{
    /// <summary>How often it says that it is alive, whatever else it says. The state is looked at then too, for what changed and nobody told.</summary>
    public static readonly TimeSpan AliveEvery = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How its line is asked whether it stands. The answer may take less time than at the stream of events: there are few messages before it, and
    /// until it is missed the module is shown as connected.
    /// </summary>
    public static readonly StreamPing Ping = new(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30));

    /// <summary>What <see cref="Ping"/> is registered by.</summary>
    public const string PingKey = "module channel";

    /// <summary>
    /// Closes a channel whose place a newer one of the same module took. The program is not to come straight back: two copies of it would take
    /// the place from each other for ever.
    /// </summary>
    public const int ReplacedCode = 4409;

    private readonly JsonSerializerOptions _json = json.Value.SerializerOptions;
    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.ApiCategory);

    /// <summary>Serves the socket until the key, a newer channel, the program or the host ends it, and closes it with the reason.</summary>
    /// <param name="aborted">Cancelled when the line is gone.</param>
    public async Task ServeAsync(WebSocket socket, ModuleWatch watch, CancellationToken aborted, CancellationToken stopping)
    {
        string source = ModuleSource.Of(watch.Number);
        using IDisposable place = presence.Enter(watch.Number, out _, out CancellationToken replaced);
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(watch.Ended, replaced);
        if (guard.FirstInWindow("channel opened", source, out int leftOut))
        {
            ControlLog.ModuleChannelOpened(_logger, source, leftOut);
        }

        (int code, string reason) = await ProgramLine.ServeAsync(
            socket,
            line => TellAsync(line, watch, source),
            Why,
            error =>
            {
                if (guard.FirstInWindow("channel failed", source, out int others))
                {
                    ControlLog.ModuleChannelFailed(_logger, source, error.GetType().Name, others);
                }
            },
            time,
            ended.Token,
            aborted,
            stopping).ConfigureAwait(false);
        if (socket.CloseStatus is not null)
        {
            // It said goodbye, or answered ours.
            presence.Heard(watch.Number);
        }

        // Once, at the end, and not at each sign of life: a module that is connected for weeks would write to the disk all that time.
        if (presence.LastSeen(watch.Number) is { } heard)
        {
            watch.Keep(heard);
        }

        ControlLog.ModuleChannelEnded(_logger, source, reason.Length > 0 ? reason : "closed", code);

        (int, string)? Why()
        {
            if (watch.Reason is null && replaced.IsCancellationRequested)
            {
                // The key may have ended first, while this one stood in a message and did not look: another program with the new key is there then.
                try
                {
                    watch.Look();
                }
                catch (Exception error) when (error is SqliteException or InvalidOperationException or ObjectDisposedException)
                {
                    // It could not be asked just now, so what is known is told.
                }
            }

            return watch.Reason is { } why ? (VideoRelay.SessionEndedCode, why) : replaced.IsCancellationRequested ? (ReplacedCode, "replaced") : null;
        }
    }

    private async Task TellAsync(ProgramLine line, ModuleWatch watch, string source)
    {
        TaskCompletionSource woken = NewSignal();
        int isAliveDue = 0;

        // Listened to before anything is read: what changes from here on is in the state that is read, or wakes this again.
        modules.Changed += WakeFor;

        // The cameras are told here. The list of modules heard it first, as it listens since the server started.
        store.Changed += Wake;
        using ITimer alive = time.CreateTimer(
            _ =>
            {
                Volatile.Write(ref isAliveDue, 1);
                Wake();
            },
            null,
            AliveEvery,
            AliveEvery);
        try
        {
            byte[] last = [];
            while (true)
            {
                // Set before the state is read: a change that comes while it is read ends the wait below.
                TaskCompletionSource next = NewSignal();
                Volatile.Write(ref woken, next);
                watch.Look();
                line.Done.ThrowIfCancellationRequested();
                if (states.Of(source) is { } state)
                {
                    byte[] now = Written(new ModuleChannelMessage("state", state));
                    if (!now.AsSpan().SequenceEqual(last))
                    {
                        await line.SendAsync(now).ConfigureAwait(false);
                        last = now;
                    }
                }

                if (Interlocked.Exchange(ref isAliveDue, 0) != 0)
                {
                    // The line still stands, or its missing answers would have ended this.
                    presence.Heard(watch.Number);
                    await line.SendAsync(Written(new ModuleChannelMessage("alive"))).ConfigureAwait(false);
                }

                await next.Task.WaitAsync(line.Done).ConfigureAwait(false);
            }
        }
        finally
        {
            modules.Changed -= WakeFor;
            store.Changed -= Wake;
        }

        void Wake() => Volatile.Read(ref woken).TrySetResult();

        void WakeFor(long number)
        {
            if (number == watch.Number)
            {
                Wake();
            }
        }
    }

    private byte[] Written(ModuleChannelMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, _json);

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
