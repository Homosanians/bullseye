using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Search;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// One event as the API gives it. <paramref name="CameraId"/> is null for an event about the whole box.
/// <paramref name="End"/> is null while the event goes on. <paramref name="Ended"/> is "cap" for a camera event the box ended because it had
/// been open for <c>events.max_duration</c> (<see cref="Bullseye.Control.Domain.Events.CameraEventData.Ended"/>), and left out otherwise.
/// <paramref name="Reason"/> is why the recorder was down, for a <c>bullseye_offline</c> event (<see cref="OutageData.Reason"/>), and left out otherwise.
/// </summary>
public sealed record BoxEventModel(
    string Id,
    string Source,
    string Kind,
    string? CameraId,
    EventSeverity Severity,
    DateTimeOffset Start,
    DateTimeOffset? End,
    string Message,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Ended = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Reason = null)
{
    /// <summary>How many episodes a health problem stands for (<see cref="HealthData.Count"/>, one when it never came back); left out for any other event.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? Count { get; init; }

    /// <summary>Seconds of recorded video a health problem lost while it was open (<see cref="HealthData.LostSeconds"/>); left out for any other event.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? LostSeconds { get; init; }

    /// <summary>The AI module a server event is of (a module stuck, or far over its usual load); left out for any other event.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ModuleId { get; init; }
}

/// <summary>
/// The answer to <c>GET events</c>. <paramref name="Next"/> is left out unless the scan stopped before the end of the log with a page
/// that is not full (the rows it passed were not the user's to see): it is the id to give as <c>before</c> to go on from there.
/// </summary>
public sealed record EventListModel(IReadOnlyList<BoxEventModel> Items, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Next = null);

/// <summary>One pair of source and kind the log holds events of, with its class: <c>alarm</c> or <c>status</c> (<see cref="EventClasses"/>).</summary>
public sealed record EventKindModel(string Source, string Kind, string Class);

/// <summary>The answer to <c>GET events/kinds</c>.</summary>
public sealed record EventKindListModel(IReadOnlyList<EventKindModel> Items);

/// <summary>A text message of the event stream.</summary>
public sealed record EventStreamMessage(string Type, BoxEventModel Event);

/// <summary>A stream of a camera started writing its recordings (<c>started</c>), or stopped (<c>stopped</c>), as the recorder's status showed it at <c>At</c>.</summary>
public sealed record RecordingChangeModel(string CameraId, string Role, string State, DateTimeOffset At);

/// <summary>A text message of the event stream about recording: <c>{"type":"recording","recording":…}</c>. Added later; a reader ignores a type it does not know.</summary>
public sealed record RecordingStreamMessage(string Type, RecordingChangeModel Recording);

/// <summary>One entry of a camera's counted list: a source, and one kind of it or (no kind) every kind.</summary>
public sealed record CountedTypeModel(string Source, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Kind);

/// <summary>The event types that are Alerts on one camera (its effective <c>events.counted</c>).</summary>
public sealed record CameraCountedModel(string Camera, IReadOnlyList<CountedTypeModel> Counted);

/// <summary>The answer to <c>GET events/counted</c>.</summary>
public sealed record CountedListModel(IReadOnlyList<CameraCountedModel> Items);

/// <summary>
/// The event list and the live event stream. Every route needs a session (<see cref="AccessAction.UseApp"/>)
/// and every row is filtered for the user on the server, before it is sent, never in the browser: an event about a
/// camera goes to a user whose view scope holds that camera and who has Live (<see cref="AccessAction.ViewEvents"/>),
/// an event about the whole box to admins only.
/// </summary>
public static class EventsApi
{
    public const int DefaultLimit = 100;
    public const int MaxLimit = 500;

    /// <summary>The most pages the list reads to fill one answer when a user may see few of the rows.</summary>
    public const int MaxPages = 5;

    /// <summary>How many messages wait for one stream's socket.</summary>
    public const int StreamQueueLength = 256;

    /// <summary>Closes a stream whose browser cannot keep up (the code the live socket uses for the same).</summary>
    public const int TooSlowCode = 4002;

    private static readonly TimeSpan CloseGrace = TimeSpan.FromSeconds(2);

    /// <summary>The most a close may take in all. The server waits <see cref="ControlApp.ShutdownTimeout"/> for everything when it stops, and no one on the other side is to use that up.</summary>
    private static readonly TimeSpan CloseWithin = TimeSpan.FromSeconds(4);

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("events", ListEvents)
            .WithName("ListEvents").WithTags("Events")
            .RequireAccess(AccessAction.UseApp)
            .Produces<EventListModel>()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("events/kinds", ListKinds)
            .WithName("ListEventKinds").WithTags("Events")
            .RequireAccess(AccessAction.UseApp)
            .Produces<EventKindListModel>();

        api.MapGet("events/counted", ListCounted)
            .WithName("ListCountedEvents").WithTags("Events")
            .RequireAccess(AccessAction.UseApp)
            .Produces<CountedListModel>();

        api.MapGet("events/stream", StreamAsync)
            .WithName("WatchEvents").WithTags("Events")
            .WithDescription("A WebSocket of text messages: {\"type\":\"event\",\"event\":BoxEventModel} for each event the user may see as it opens, changes and ends, and {\"type\":\"recording\",\"recording\":{\"cameraId\",\"role\",\"state\":\"started\"|\"stopped\",\"at\"}} when a stream of a camera the user may see starts or stops writing its recordings (read from the recorder's status, a few seconds after the fact), and {\"type\":\"autotrack\",\"autotrack\":{\"cameraId\",\"state\":\"started\"|\"ended\",\"trackId\",\"label\",\"startedBy\":\"person\"|\"filter\",\"reason\",\"by\",\"at\"}} when a PTZ camera the user may see starts or ends a follow (reason, on an end: lost, timeout, stopped, taken_over, detection_off, ai_gone, camera_gone or cannot_turn; by: the person who started, stopped or took the camera, where one did); as the socket opens, each follow already under way on such a camera comes first as its started message. Every 20 s it sends {\"type\":\"heartbeat\"}, nothing else, so a reader can tell a half-open socket from a quiet one. A reader ignores a message type it does not know. With ?replay=<replayId> the socket is bound to that analysis replay instead, by the session that started it: it carries only {\"type\":\"replayTrace\",\"replayId\",…} messages, and closing it cancels the replay.")
            .RequireAccess(AccessAction.UseApp)
            .Produces(StatusCodes.Status101SwitchingProtocols)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        // The same socket over HTTP/2, where a WebSocket is an extended CONNECT. Not in the document: OpenAPI has no CONNECT.
        api.MapMethods("events/stream", ["CONNECT"], StreamAsync)
            .RequireAccess(AccessAction.UseApp)
            .ExcludeFromDescription();
    }

    /// <summary>True when the user may be told of the event.</summary>
    internal static bool MaySee(Principal viewer, BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(e);
        // The recorder not answering, and Bullseye having been down, are the box-wide events everyone sees, because their live view stops too.
        // Every other event about the whole box is for admins; an event about a camera follows the camera.
        // A change of mode is about the whole box too, and everyone sees the mode.
        if (e.Source == EventSources.System && e.Kind is SystemEventKinds.RecorderUnreachable or SystemEventKinds.BullseyeOffline or SystemEventKinds.ModeChanged)
        {
            return true;
        }

        return e.CameraId is null
            ? viewer.User.Role == Role.Admin
            : AccessControl.Decide(viewer, AccessAction.ViewEvents, e.CameraId).Allowed;
    }

    /// <summary>
    /// An event as the API shows it. A health problem that has cleared and waits out <c>health.merge_within</c> is still open in the log, and is
    /// shown as ended where it cleared: the timeline, the list and the history read it as over; it is shown open again if it comes back.
    /// </summary>
    internal static BoxEventModel Model(BoxEvent e) => new(
        e.Id,
        e.Source,
        e.Kind,
        e.CameraId,
        e.Severity,
        e.StartUtc,
        EndOf(e),
        e.Message,
        e.EndUtc is not null && e.Data.TryGetValue(CameraEventData.Ended, out string? ended) && ended == CameraEventData.EndedByLimit ? ended : null,
        e.Source == EventSources.System && e.Kind == SystemEventKinds.BullseyeOffline ? e.Data.GetValueOrDefault(OutageData.Reason) : null)
    {
        Count = IsHealth(e) ? HealthCount(e) : null,
        LostSeconds = IsHealth(e) ? HealthLost(e) : null,
        ModuleId = e.Source == EventSources.System ? e.Data.GetValueOrDefault(Health.HealthAlertEvents.FromModule) : null,
    };

    /// <summary>When an event ended: a health problem that cleared is over where it cleared, though it may come back. Null while it goes on.</summary>
    internal static DateTimeOffset? EndOf(BoxEvent e) => e.EndUtc ?? ClearedAt(e);

    private static bool IsHealth(BoxEvent e) => e.Source == EventSources.System && SystemEventKinds.Health.Contains(e.Kind);

    /// <summary>A health problem's episodes: one when it opened, one more each time it came back; one when the event holds no count.</summary>
    internal static int HealthCount(BoxEvent e) =>
        int.TryParse(e.Data.GetValueOrDefault(HealthData.Count), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) && count > 0 ? count : 1;

    /// <summary>A health problem's lost seconds; zero when the event holds none.</summary>
    internal static long HealthLost(BoxEvent e) =>
        long.TryParse(e.Data.GetValueOrDefault(HealthData.LostSeconds), NumberStyles.Integer, CultureInfo.InvariantCulture, out long lost) && lost > 0 ? lost : 0;

    private static DateTimeOffset? ClearedAt(BoxEvent e) =>
        e.Source == EventSources.System
        && SystemEventKinds.Health.Contains(e.Kind)
        && long.TryParse(e.Data.GetValueOrDefault(HealthData.ClearedAt), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : null;

    // The leave-out and zone parameters are the one filter beyond the lanes, read from the query as one (FeedApi.QueryFilter); named here so the
    // document lists them.
    private static IResult ListEvents(
        HttpContext context, EventStore store, CameraStore cameraStore, ZoneStore zones,
        string? from, string? to, string? source, string? kind, string[]? camera, string? before, string? limit,
        string[]? notCamera, string[]? zone, string[]? notZone, string[]? label, string[]? notLabel, string[]? notSource, string[]? notKind,
        string[]? severity)
    {
        (FeedFilter feedFilter, List<FieldError> errors) = FeedApi.QueryFilter(context.Request, FeedApi.ListParameters);
        ResolvedFilter filter = feedFilter.Resolve(FeedApi.ZonesOf(cameraStore, zones));
        DateTimeOffset? start = Time(from, "from", errors);
        DateTimeOffset? end = Time(to, "to", errors);
        int count = DefaultLimit;
        if (limit is not null && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count is < 1 or > MaxLimit))
        {
            errors.Add(new FieldError("limit", $"Must be a whole number from 1 to {MaxLimit.ToString(CultureInfo.InvariantCulture)}."));
        }

        // One camera, or several (a grid's) in one paged query, as many as a search takes.
        string[] cameras = [.. (camera ?? []).Distinct(StringComparer.Ordinal)];
        if (cameras.Any(c => !CameraIds.IsCanonical(c)))
        {
            errors.Add(new FieldError("camera", "Must be a camera id."));
        }

        if (cameras.Length > EventFilter.MaxCameras)
        {
            errors.Add(new FieldError("camera", $"At most {EventFilter.MaxCameras.ToString(CultureInfo.InvariantCulture)} cameras."));
        }

        // Any of these severities (System, Health's history filters by it); repeatable.
        List<EventSeverity> severities = [];
        foreach (string name in severity ?? [])
        {
            if (name switch { "error" => EventSeverity.Error, "warning" => EventSeverity.Warning, "info" => EventSeverity.Info, _ => (EventSeverity?)null } is { } known)
            {
                severities.Add(known);
            }
            else
            {
                errors.Add(new FieldError("severity", "Must be error, warning or info."));
                break;
            }
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        // Pages are read until the user has as many rows as asked for, so that a user who may see few of them still gets a full page
        // when there is one. Five pages bound the work; if they end before the log does and the page is not full, the answer names
        // where the scan stopped (next), and the caller asks again from there as it would from the last row of a full page.
        List<BoxEventModel> kept = [];
        string? cursor = before;
        bool more = false;
        for (int page = 0; page < MaxPages && kept.Count < count; page++)
        {
            more = false;
            IReadOnlyList<BoxEvent> rows = store.List(new EventQuery(start, end, source, kind, null, cursor, count) { AnyCameraOf = cameras, Filter = filter, AnySeverityOf = severities });
            foreach (BoxEvent row in rows)
            {
                if (MaySee(viewer, row))
                {
                    kept.Add(Model(row));
                    if (kept.Count == count)
                    {
                        break;
                    }
                }
            }

            if (rows.Count < count)
            {
                break;
            }

            cursor = rows[^1].Id;
            more = true;
        }

        return Results.Ok(new EventListModel(kept, more && kept.Count < count ? cursor : null));
    }

    /// <summary>
    /// Which event types are Alerts on each camera the user may see the events of: the effective <c>events.counted</c>, global
    /// with the camera's override. Deprecated: the setting is retired, and alerts are filters ("Camera alarms"). Until the box
    /// converted it answers the lists as they stood; after, every camera's list is empty.
    /// </summary>
    private static IResult ListCounted(HttpContext context, CameraStore cameras, Alerts.CameraAlarmsState alarms)
    {
        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        bool converted = alarms.ConvertedAt is not null;
        return Results.Ok(new CountedListModel([.. cameras.List()
            .Where(camera => AccessControl.Decide(viewer, AccessAction.ViewEvents, camera.Id).Allowed)
            .Select(camera => new CameraCountedModel(
                camera.Id,
                converted ? [] : [.. alarms.Lists.For(camera.Id).Select(item => new CountedTypeModel(EventSourceNames.Name(item.Source), item.Kind))]))]));
    }

    /// <summary>
    /// The pairs of source and kind the user's visible events hold, for the filter lists: sorted by source, then kind. Whether a user may
    /// see a pair is decided by the rule of the list and the stream (<see cref="MaySee"/>), run over an event of that source, kind and camera.
    /// </summary>
    private static IResult ListKinds(HttpContext context, EventStore store)
    {
        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        HashSet<(string, string)> pairs = [];
        foreach ((string source, string kind, string? camera) in store.Kinds())
        {
            var probe = new BoxEvent(string.Empty, source, kind, camera, EventSeverity.Info, default, null, string.Empty, new Dictionary<string, string>());
            if (MaySee(viewer, probe))
            {
                pairs.Add((source, kind));
            }
        }

        return Results.Ok(new EventKindListModel([.. pairs.OrderBy(pair => pair.Item1, StringComparer.Ordinal).ThenBy(pair => pair.Item2, StringComparer.Ordinal).Select(pair => new EventKindModel(pair.Item1, pair.Item2, EventClasses.Of(pair.Item1, pair.Item2)))]));
    }

    internal static DateTimeOffset? Time(string? value, string field, List<FieldError> errors)
    {
        if (value is null)
        {
            return null;
        }

        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset at))
        {
            return at;
        }

        errors.Add(new FieldError(field, $"{field} must be a time such as 2026-10-13T08:00:00Z."));
        return null;
    }

    private static async Task<IResult> StreamAsync(HttpContext context, IEventBus bus, AccountStore accounts, TimeProvider time, IHostApplicationLifetime lifetime, ILoggerFactory loggers, IOptions<JsonOptions> json, RecordingWatch recording, ReplaySessions replays, Autotrack.AutotrackService autotrack)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            return Problems.Of(StatusCodes.Status400BadRequest, Problems.Validation, "This address is a WebSocket");
        }

        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        if (context.Request.Query.TryGetValue(ReplayQuery, out Microsoft.Extensions.Primitives.StringValues replayId))
        {
            return await ReplayStreamAsync(context, replayId.ToString(), replays, accounts, time, lifetime).ConfigureAwait(false);
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);

        // A stream lives no longer than the session that opened it: sign-out, a password change and expiry end it. The viewer is read once, at the
        // upgrade, and not again: a change of the user's scope or permissions ends their sessions, which closes this stream with 4401.
        using var session = new SessionWatch(accounts, SessionMiddleware.SessionToken(context), time);
        using var done = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping, session.Ended);

        // Listening begins before the upgrade is answered, so that a change made once the browser has its socket is never missed.
        using var feed = new EventStreamFeed(bus, viewer, json.Value.SerializerOptions, StreamQueueLength, () => done.Cancel(), recording, autotrack, time);
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        ControlLog.EventStreamOpened(logger, context.SignedInUser()?.Name ?? "-");
        ChannelReader<byte[]> outbox = feed.Messages;

        // The browser's side is read on a token of its own: cancelling a read aborts the socket, and the close must still go out.
        using var stopListening = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        Task listening = ListenAsync(socket, done, stopListening.Token);
        Task? sending = null;
        try
        {
            while (await outbox.WaitToReadAsync(done.Token).ConfigureAwait(false))
            {
                while (outbox.TryRead(out byte[]? message))
                {
                    // The send is not cancelled with the stream: cancelling a send aborts the socket, and the close must still go out.
                    sending = socket.SendAsync(message, WebSocketMessageType.Text, true, stopListening.Token);
                    await sending.WaitAsync(done.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ended: the session, the host, the browser, or a queue that filled.
        }
        catch (WebSocketException)
        {
            // The browser went away.
        }

        (int code, string reason) = await CloseAsync(
            socket,
            sending,
            listening,
            stopListening,
            time,
            () => feed.TooSlow
                ? (TooSlowCode, "too slow")
                : session.Ended.IsCancellationRequested
                    ? (VideoRelay.SessionEndedCode, "session ended")
                    : lifetime.ApplicationStopping.IsCancellationRequested ? (VideoRelay.GoingAway, "going away") : ((int)WebSocketCloseStatus.NormalClosure, string.Empty),
            context.RequestAborted).ConfigureAwait(false);
        ControlLog.EventStreamEnded(logger, reason.Length > 0 ? reason : "closed", code);
        return Results.Empty;
    }

    /// <summary>
    /// Closes a stream that has ended, telling the other side why, and answers what it was told. <paramref name="why"/> is asked once the last
    /// send is over, or was given up. The last send, the close and its answer have <see cref="CloseGrace"/> each, and <see cref="CloseWithin"/>
    /// together, whatever the other side does; then the socket is aborted.
    /// </summary>
    /// <param name="sending">The last send, which may still be going; null when nothing was sent.</param>
    /// <param name="listening"><see cref="ListenAsync"/>, until <paramref name="stopListening"/>.</param>
    internal static async Task<(int Code, string Reason)> CloseAsync(
        WebSocket socket, Task? sending, Task listening, CancellationTokenSource stopListening, TimeProvider time, Func<(int Code, string Reason)> why, CancellationToken aborted)
    {
        long begun = time.GetTimestamp();
        TimeSpan Left()
        {
            TimeSpan left = CloseWithin - time.GetElapsedTime(begun);
            return left < TimeSpan.Zero ? TimeSpan.Zero : left < CloseGrace ? left : CloseGrace;
        }

        // A send still going when the stream ended gets a moment to finish; a browser that does not read is let go.
        bool clear = true;
        if (sending is { IsCompleted: false })
        {
            clear = await EndsWithinAsync(sending, Left(), time).ConfigureAwait(false);
        }

        if (sending is { IsCompleted: true })
        {
            try
            {
                await sending.ConfigureAwait(false);
            }
            catch (Exception error) when (error is WebSocketException or OperationCanceledException)
            {
                clear = false;
            }
        }

        if (!clear)
        {
            socket.Abort();
        }

        (int code, string reason) = why();
        if (clear && !aborted.IsCancellationRequested && socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                // The close needs room on the way as every message does, and the other side may have stopped reading just now.
                await socket.CloseOutputAsync((WebSocketCloseStatus)code, reason, CancellationToken.None).WaitAsync(Left(), time, CancellationToken.None).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                socket.Abort();
            }
            catch (Exception error) when (error is WebSocketException or OperationCanceledException)
            {
                // Gone already, or found dead just now: a socket aborted under a send ends it as cancelled.
            }
        }

        // The browser answers a close with its own; if it does not, the socket is given up after a moment.
        await EndsWithinAsync(listening, Left(), time).ConfigureAwait(false);
        await stopListening.CancelAsync().ConfigureAwait(false);
        await listening.ConfigureAwait(false);
        return (code, reason);
    }

    /// <summary>True when the task ended, well or not, within that time. It is not stopped, and its failure is not thrown.</summary>
    private static async Task<bool> EndsWithinAsync(Task task, TimeSpan within, TimeProvider time)
    {
        using var ended = new CancellationTokenSource();
        bool inTime = await Task.WhenAny(task, Task.Delay(within, time, ended.Token)).ConfigureAwait(false) == task;
        await ended.CancelAsync().ConfigureAwait(false);
        return inTime;
    }

    /// <summary>How often the event stream says <c>{"type":"heartbeat"}</c>: the page takes 45 s without a message for a dead socket.</summary>
    public static readonly TimeSpan StreamHeartbeat = TimeSpan.FromSeconds(20);

    /// <summary>The query that binds the socket to one analysis replay.</summary>
    public const string ReplayQuery = "replay";

    /// <summary>
    /// How long one message of a replay's socket may take to go out. A slow reader is waited for, but a browser that stops
    /// reading for this long is let go and its replay cancelled, so it cannot hold the box's one replay.
    /// </summary>
    public static readonly TimeSpan ReplaySendWithin = TimeSpan.FromSeconds(30);

    /// <summary>One send of a replay's socket within <see cref="ReplaySendWithin"/>.</summary>
    /// <exception cref="TimeoutException">The browser did not take it in time.</exception>
    internal static async Task SendWithinAsync(WebSocket socket, byte[] message, TimeProvider time, CancellationToken send, CancellationToken ended)
    {
        // The send itself is not cancelled by the limit: cancelling a send aborts the socket, which the caller does once it gives up.
        Task sending = socket.SendAsync(message, WebSocketMessageType.Text, true, send);
        try
        {
            await sending.WaitAsync(ReplaySendWithin, time, ended).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            socket.Abort();
            throw;
        }
    }

    /// <summary>
    /// The socket of one analysis replay: only the session that started it binds it, once. It carries only that replay's
    /// <c>replayTrace</c> messages, from a queue that waits for a slow reader rather than closing it, then the end the control host
    /// wrote itself, if any. The socket closing, whoever closes it, cancels the replay.
    /// </summary>
    private static async Task<IResult> ReplayStreamAsync(HttpContext context, string replayId, ReplaySessions replays, AccountStore accounts, TimeProvider time, IHostApplicationLifetime lifetime)
    {
        if (replays.Bind(replayId, SessionMiddleware.SessionToken(context)) is not { } replay)
        {
            return Problems.Missing("The replay");
        }

        using var session = new SessionWatch(accounts, SessionMiddleware.SessionToken(context), time);
        using var stopListening = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        WebSocket socket;
        try
        {
            socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        }
        catch
        {
            replays.Cancel(replay.Id, replay.CameraId);
            throw;
        }

        using (socket)
        {
            // A cancelled replay still sends what it queued and its end: the reads below wait on the browser and the session only.
            using var reading = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping, session.Ended);
            Task listening = ListenAsync(socket, reading, stopListening.Token);
            bool clear = true;
            try
            {
                while (await replay.Messages.WaitToReadAsync(reading.Token).ConfigureAwait(false))
                {
                    while (replay.Messages.TryRead(out byte[]? message))
                    {
                        await SendWithinAsync(socket, message, time, stopListening.Token, reading.Token).ConfigureAwait(false);
                    }
                }

                if (replay.Final is { } last)
                {
                    await SendWithinAsync(socket, last, time, stopListening.Token, reading.Token).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is OperationCanceledException or WebSocketException or TimeoutException)
            {
                // The browser, the session or the host ended it, or the browser stopped reading: the replay is cancelled below.
                clear = false;
            }
            finally
            {
                replays.Cancel(replay.Id, replay.CameraId);
            }

            // A browser that closed is answered with the close; a stream ended here closes when nothing was cut off mid-send.
            if (socket.State == WebSocketState.CloseReceived || (clear && socket.State == WebSocketState.Open))
            {
                try
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, CancellationToken.None).ConfigureAwait(false);
                }
                catch (WebSocketException)
                {
                    // Gone already.
                }
            }
            else if (!clear && socket.State is WebSocketState.Open)
            {
                socket.Abort();
            }

            await Task.WhenAny(listening, Task.Delay(CloseGrace, time)).ConfigureAwait(false);
            await stopListening.CancelAsync().ConfigureAwait(false);
            await listening.ConfigureAwait(false);
        }

        return Results.Empty;
    }

    /// <summary>Reads what the browser sends, which is nothing the stream uses, so that its close is noticed.</summary>
    internal static async Task ListenAsync(WebSocket socket, CancellationTokenSource done, CancellationToken stop)
    {
        byte[] buffer = new byte[256];
        try
        {
            while (socket.State is WebSocketState.Open)
            {
                WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, stop).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    await done.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }

            await done.CancelAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Ended from the other side.
        }
        catch (WebSocketException)
        {
            await done.CancelAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>
/// What one event stream is sent: a subscription to the bus that keeps, as ready-to-send text, only the changes the viewer
/// may see, in a queue of <c>capacity</c> messages. The filter runs here, before anything is queued. A viewer whose
/// queue fills is too slow: <see cref="TooSlow"/> is set and <c>overflowed</c> is called once, and nothing more is queued.
/// </summary>
internal sealed class EventStreamFeed : IDisposable
{
    private readonly Channel<byte[]> _outbox;
    private readonly IDisposable _subscription;
    private readonly IDisposable? _recordingSubscription;
    private readonly IDisposable? _autotrackSubscription;
    private readonly ITimer? _heartbeat;
    private int _tooSlow;

    /// <summary>The heartbeat's text: <c>{"type":"heartbeat"}</c>, nothing else.</summary>
    private static readonly byte[] Heartbeat = Encoding.UTF8.GetBytes("""{"type":"heartbeat"}""");

    public EventStreamFeed(IEventBus bus, Principal viewer, JsonSerializerOptions json, int capacity, Action overflowed, RecordingWatch? recording = null, Autotrack.AutotrackService? autotrack = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(overflowed);
        _outbox = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
        _subscription = bus.Subscribe("event-stream", (change, _) =>
        {
            // A weak detection is not streamed: every screen shows only what passes the camera's threshold.
            if (Volatile.Read(ref _tooSlow) == 0 && EventsApi.MaySee(viewer, change.Event) && !Domain.Analysis.WeakDetections.Of(change.Event.Data))
            {
                byte[] message = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new EventStreamMessage("event", EventsApi.Model(change.Event)), json));
                if (!_outbox.Writer.TryWrite(message) && Interlocked.Exchange(ref _tooSlow, 1) == 0)
                {
                    overflowed();
                }
            }

            return ValueTask.CompletedTask;
        });

        // When a camera records is a fact of its recordings: only a viewer who may see them hears of it.
        _recordingSubscription = recording?.Subscribe(change =>
        {
            if (Volatile.Read(ref _tooSlow) == 0 && AccessControl.Decide(viewer, AccessAction.ViewRecordings, change.CameraId).Allowed)
            {
                var model = new RecordingChangeModel(change.CameraId, change.Role, change.Started ? "started" : "stopped", change.At);
                byte[] message = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new RecordingStreamMessage("recording", model), json));
                if (!_outbox.Writer.TryWrite(message) && Interlocked.Exchange(ref _tooSlow, 1) == 0)
                {
                    overflowed();
                }
            }
        });

        // A follow's start and end, for the Following badge: every viewer who may see the camera's live picture hears of it.
        void TellFollow(Autotrack.AutotrackChangeModel change)
        {
            if (Volatile.Read(ref _tooSlow) == 0 && AccessControl.Decide(viewer, AccessAction.ViewLive, change.CameraId).Allowed)
            {
                byte[] message = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Autotrack.AutotrackStreamMessage("autotrack", change), json));
                if (!_outbox.Writer.TryWrite(message) && Interlocked.Exchange(ref _tooSlow, 1) == 0)
                {
                    overflowed();
                }
            }
        }

        _autotrackSubscription = autotrack?.Subscribe(TellFollow);

        // A heartbeat every StreamHeartbeat, so the page can tell a half-open socket from a quiet one (it takes 45 s of silence for dead).
        // A queue that is full already says the stream is too slow; the heartbeat is not queued then, and never counts as overflow.
        _heartbeat = time?.CreateTimer(
            _ =>
            {
                if (Volatile.Read(ref _tooSlow) == 0)
                {
                    _outbox.Writer.TryWrite(Heartbeat);
                }
            },
            null,
            EventsApi.StreamHeartbeat,
            EventsApi.StreamHeartbeat);

        // Then each follow under way, as its start: a page that opens during one shows its badge. A change heard since
        // subscribing is newer than the start it follows, and the page keeps the newer word.
        foreach (Autotrack.AutotrackChangeModel running in autotrack?.Running() ?? [])
        {
            TellFollow(running);
        }
    }

    /// <summary>The messages to send, in the order the changes were made.</summary>
    public ChannelReader<byte[]> Messages => _outbox.Reader;

    /// <summary>True once the queue filled.</summary>
    public bool TooSlow => Volatile.Read(ref _tooSlow) != 0;

    public void Dispose()
    {
        _subscription.Dispose();
        _recordingSubscription?.Dispose();
        _autotrackSubscription?.Dispose();
        _heartbeat?.Dispose();
        _outbox.Writer.TryComplete();
    }
}
