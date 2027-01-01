using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.WebSockets;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.HomeAway;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// The API for programs, <c>api/integration/v1</c>, open with an access token or an added module's key and with nothing else. Every route names the right it needs
/// (<see cref="TokenGate.RequireToken"/>), and answers in types of its own.
/// <para>
/// A token's maker is an administrator, and code that asks for the user's role sees the maker and not the token. So nothing here is taken from
/// the app's answers: each camera, and each event by its camera, is asked of <see cref="AccessControl"/> with the token. A camera the token may
/// not read answers as one that does not exist.
/// </para>
/// </summary>
public static class IntegrationApi
{
    /// <summary>The version of this API, the last part of its address. It goes on its own, apart from the app's.</summary>
    public const string Version = "v1";

    /// <summary>The document these routes are described in: not the app's.</summary>
    public const string DocumentName = "integration-" + Version;

    /// <summary>The most events a page holds, and how many it holds when nothing is said.</summary>
    public const int MaxLimit = 100;

    /// <summary>The most changes that are read for one answer, told or not: a filter that lets nothing through may not hold the database.</summary>
    internal const int MostRead = 10_000;

    /// <summary>How many of them are read of the store at once.</summary>
    private const int ReadAtOnce = 200;

    /// <summary>The seconds after which it is worth a token's while to ask again when it has too many streams. No promise that one has ended by then.</summary>
    private static readonly TimeSpan RetryStreamAfter = TimeSpan.FromSeconds(30);

    public static void Map(IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        RouteGroupBuilder api = MapForPrograms(app, "api/integration/" + Version, DocumentName).WithTags("Integration");
        api.MapGet("me", Me)
            .WithDescription("What this token may do.")
            .Produces<IntegrationTokenModel>()
            .RequireToken(null);
        api.MapGet("cameras", ListCameras)
            .WithDescription("The cameras the token may read.")
            .Produces<IntegrationCameras>()
            .RequireToken(AccessAction.ViewEvents);
        api.MapGet("events", ListEventsAsync)
            .WithDescription("The events, newest first, a page at a time with before. With after: what changed since that cursor, in the order it changed.")
            .Produces<IntegrationEvents>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireToken(AccessAction.ViewEvents);
        api.MapGet("events/{id}", OneEvent)
            .WithDescription("One event as it is now.")
            .Produces<IntegrationEvent>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireToken(AccessAction.ViewEvents);
        api.MapGet("events/stream", StreamAsync)
            .WithDescription("A WebSocket that sends live events, each whenever it changes. With after it sends first what was missed since that cursor. Events that were never live and corrections of the past are only in GET events with after. Each message is an `IntegrationMessage`. It closes with 4401 when the key is no good any more, and with 4403 when an added module may not read now: that can change, so ask again later.")
            .Produces(StatusCodes.Status101SwitchingProtocols)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireToken(AccessAction.ViewEvents);

        api.MapGet("mode", (ModeClock clock) => ModeNow(clock))
            .WithDescription("Whether the mode is Home or Away, and until when.")
            .Produces<IntegrationMode>()
            .RequireToken(AccessAction.SeeMode);
        api.MapPut("mode", SwitchModeAsync)
            .WithDescription("Switches the mode.")
            .TakesJson<IntegrationModeSwitch>()
            .Produces<IntegrationMode>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireToken(AccessAction.SwitchMode);
        api.MapDelete("mode", (HttpContext context, ModeClock clock) =>
            {
                clock.BackToSchedule(ModesApi.ActorOf(context));
                return ModeNow(clock);
            })
            .WithDescription("Ends a switch by hand: the schedule decides again.")
            .Produces<IntegrationMode>()
            .RequireToken(AccessAction.SwitchMode);

        IntegrationPictures.Map(api);

        // The same socket over HTTP/2, where a WebSocket is an extended CONNECT. In no document: OpenAPI has no CONNECT.
        api.MapMethods("events/stream", ["CONNECT"], StreamAsync)
            .RequireToken(AccessAction.ViewEvents)
            .ExcludeFromDescription();
    }

    /// <summary>A group of addresses for programs, described in a document of its own. What a program asks at any of them is counted in its one budget.</summary>
    internal static RouteGroupBuilder MapForPrograms(IEndpointRouteBuilder app, string address, string document)
    {
        RouteGroupBuilder api = app.MapGroup(address).WithGroupName(document);

        // Asked before the right of the route: a request that is refused by right counts too.
        api.AddEndpointFilter(async (context, next) => OverBudget(context.HttpContext) ?? await next(context).ConfigureAwait(false));
        api.ProducesProblem(StatusCodes.Status429TooManyRequests);
        api.WithMetadata(new AnswerHeader(StatusCodes.Status429TooManyRequests, HeaderNames.RetryAfter, JsonSchemaType.Integer, "The seconds to wait before asking again."));
        return api;
    }

    /// <summary>The 429 for a program that has made as many requests in the last minute as it may; null, and the request is counted, for one that has not.</summary>
    private static IResult? OverBudget(HttpContext context)
    {
        IServiceProvider services = context.RequestServices;
        ProgramCaller program = context.Program()!;
        if (services.GetRequiredService<TokenBudget>().Take(program.Id) is not { } wait)
        {
            return null;
        }

        int limit = services.GetRequiredService<Func<ProgramLimits>>()().RequestsPerMinute;
        if (services.GetRequiredService<TokenGuard>().FirstInWindow("budget", program.Id))
        {
            ControlLog.ProgramAsksTooOften(services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory), program.Id, limit);
        }

        services.GetRequiredService<ApiMeasurements>().Refused("token_budget");
        if (program.Module is not null)
        {
            return ModuleRefusals.Of(
                ModuleRefusals.OverLimit,
                $"A module may make {limit.ToString(CultureInfo.InvariantCulture)} requests in a minute. Wait as long as Retry-After says, then ask again.",
                wait);
        }

        context.Response.Headers.RetryAfter = Math.Ceiling(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        return Problems.Of(
            StatusCodes.Status429TooManyRequests,
            Problems.TooManyRequests,
            "This token asks too often",
            $"A token may make {limit.ToString(CultureInfo.InvariantCulture)} requests in a minute. Wait as long as Retry-After says, then ask again.");
    }

    private static IResult Me(HttpContext context)
    {
        ProgramCaller program = context.Program()!;

        // The store keeps null for a token without the right to read, and here null would say all cameras. A module has its cameras whatever its
        // rights: it sends events of them too.
        IReadOnlyList<string>? cameras = program.Module is not null || program.Rights.HasFlag(TokenRights.Read) ? program.Cameras : [];
        return Results.Ok(new IntegrationTokenModel(program.Name, program.RightNames, cameras is null, cameras, program.Token?.Expires, Version));
    }

    private static IResult ListCameras(HttpContext context, CameraStore cameras, MediaLink link, RecordingWatch recording)
    {
        Principal who = context.TokenPrincipal()!;
        MediaLinkSnapshot known = link.Snapshot;
        HashSet<string> online = known is { Reachable: true, Status: { } status }
            ? [.. status.Streams.Where(stream => stream.State == Wire.StreamStatusState.Receiving).Select(stream => stream.CameraId)]
            : [];
        return Results.Ok(new IntegrationCameras([.. cameras.List()
            .Where(camera => MayRead(who, camera.Id))
            .Select(camera => new IntegrationCamera(camera.Id, camera.Name, online.Contains(camera.Id), online.Contains(camera.Id) && recording.IsWriting(camera.Id)))]));
    }

    /// <summary>
    /// The events newest first, or, with <paramref name="after"/>, what changed since that cursor in the order it changed, corrections of the
    /// past among it.
    /// </summary>
    private static async Task<IResult> ListEventsAsync(HttpContext context, EventStore store, CameraStore cameras, EventSubjects subjects, EventCursors cursors, ProgramReads reads,
        [Description("Only events that started then or later.")] string? from,
        [Description("Only events that started before then.")] string? to,
        [Description("Only events of the camera with this id.")] string? camera,
        [Description("Only events of this kind.")] string? kind,
        [Description("How many events to answer at most.")] string? limit,
        [Description("The id of the last event of the page before: the list goes on below it. Not together with after.")] string? before,
        [Description("A cursor: what changed since then is answered, in the order it changed. Not together with before.")] string? after)
    {
        List<FieldError> errors = [];
        DateTimeOffset? start = EventsApi.Time(from, "from", errors);
        DateTimeOffset? end = EventsApi.Time(to, "to", errors);
        int count = MaxLimit;
        if (limit is not null && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count is < 1 or > MaxLimit))
        {
            errors.Add(new FieldError("limit", $"Must be a whole number from 1 to {MaxLimit.ToString(CultureInfo.InvariantCulture)}."));
        }

        if (before is not null && after is not null)
        {
            errors.Add(new FieldError("before", "Is for the list alone: what changed is read on with the cursor of the last answer."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        Principal who = context.TokenPrincipal()!;
        if (camera is not null && CameraRefusal(context, who, cameras, camera) is { } refusal)
        {
            return refusal;
        }

        try
        {
            using IDisposable? turn = await reads.EnterAsync(context.RequestAborted).ConfigureAwait(false);
            return turn is null
                ? TooManyReads(context)
                : ReadEvents(context, store, subjects, cursors, who, new Asked(start, end, camera, kind, count, before, after));
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The program hung up; nobody reads an answer.
            return Results.Empty;
        }
    }

    /// <summary>What a program asks of the event log, looked over.</summary>
    private sealed record Asked(DateTimeOffset? From, DateTimeOffset? To, string? Camera, string? Kind, int Limit, string? Before, string? After);

    /// <summary>The 429 for a read that found no turn in time.</summary>
    private static IResult TooManyReads(HttpContext context)
    {
        context.RequestServices.GetRequiredService<ApiMeasurements>().Refused("event_reads");
        context.Response.Headers.RetryAfter = Math.Ceiling(ProgramReads.Patience.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        return Problems.Of(
            StatusCodes.Status429TooManyRequests,
            Problems.TooManyRequests,
            "Programs read too much at once",
            $"Bullseye reads the events for {ProgramReads.AtOnce.ToString(CultureInfo.InvariantCulture)} requests of programs at once, and this one's turn did not come. Wait as long as Retry-After says, then ask again.");
    }

    private static IResult ReadEvents(HttpContext context, EventStore store, EventSubjects subjects, EventCursors cursors, Principal who, Asked asked)
    {
        // Taken before any row is read: what changes meanwhile is told twice, and never missed.
        (string journal, long last) = store.Changes();
        IReadOnlyList<string>? reach = Reach(context.Program()!, who);
        EventTeller teller = subjects.Now();
        if (asked.After is not { } after)
        {
            // An empty list of cameras would ask the store for every camera's events.
            IReadOnlyList<BoxEvent> rows = reach is { Count: 0 }
                ? []
                : store.List(new EventQuery(asked.From, asked.To, null, asked.Kind, asked.Camera, asked.Before, asked.Limit + 1) { AnyCameraOf = reach, OfACamera = true });
            return Results.Ok(new IntegrationEvents(
                Told(rows.Take(asked.Limit)), cursors.Seal(new EventCursor(journal, last)), rows.Count > asked.Limit, store.Oldest(reach)));
        }

        if (PlaceOf(cursors, after, journal, last) is not { } place)
        {
            return CursorGone(cursors, journal, last);
        }

        (IReadOnlyList<IntegrationEvent> told, long read, bool more) = ReadChanges(store, place, last, asked.Limit, e =>
            (asked.From is null || e.StartUtc >= asked.From)
            && (asked.To is null || e.StartUtc < asked.To)
            && (asked.Camera is null || string.Equals(e.CameraId, asked.Camera, StringComparison.Ordinal))
            && (asked.Kind is null || string.Equals(e.Kind, asked.Kind, StringComparison.Ordinal))
                ? teller.Tell(who, e)
                : null, context.RequestAborted);
        return Results.Ok(new IntegrationEvents(told, cursors.Seal(new EventCursor(journal, read)), more, store.Oldest(reach)));

        IReadOnlyList<IntegrationEvent> Told(IEnumerable<BoxEvent> events) => [.. events.Select(e => teller.Tell(who, e)).OfType<IntegrationEvent>()];
    }

    /// <summary>
    /// Reads the changes after <paramref name="place"/> until <paramref name="limit"/> events are told and it is known whether there is
    /// another. What is not told is passed over without a word: a page that was short or empty because of it would say how much happens at
    /// cameras the token may not see. Only at <see cref="MostRead"/> does a page end early.
    /// </summary>
    /// <param name="last">
    /// The journal's last number when the program asked, and the end of what it is answered. An event that changes meanwhile has a higher
    /// one, so it is not told twice in one answer, and the cursor leaves it to the next.
    /// </param>
    /// <param name="tell">The event as the program is told it; null for one it is not to know of, or did not ask for.</param>
    /// <param name="cancellation">The program hung up: no further page is read for it.</param>
    /// <returns>The events, how far the program has now read, and whether it is to ask again at once.</returns>
    internal static (IReadOnlyList<IntegrationEvent> Told, long Read, bool More) ReadChanges(
        EventStore store, long place, long last, int limit, Func<BoxEvent, IntegrationEvent?> tell, CancellationToken cancellation)
    {
        var told = new List<IntegrationEvent>();
        long lastTold = place;
        for (int left = MostRead; left > 0;)
        {
            cancellation.ThrowIfCancellationRequested();
            EventPage page = store.ChangedAfter(place, Math.Min(ReadAtOnce, left), live: false);
            foreach ((BoxEvent e, long change) in page.Items.TakeWhile(item => item.Change <= last))
            {
                if (tell(e) is not { } known)
                {
                    continue;
                }

                if (told.Count == limit)
                {
                    return (told, lastTold, true);
                }

                told.Add(known);
                lastTold = change;
            }

            if (!page.More || page.Scanned >= last)
            {
                return (told, last, false);
            }

            place = page.Scanned;
            left -= page.Items.Count;
        }

        return (told, place, true);
    }

    private static IResult OneEvent(string id, HttpContext context, EventStore store, EventSubjects subjects) =>
        TryFindEvent(id, context, store, subjects, out _, out IntegrationEvent? told, out IResult? refusal) ? Results.Ok(told) : refusal;

    /// <summary>
    /// The event and what the request's token is told of it; or the 404 when there is no such event, or it is not the token's to know of, word
    /// for word the same.
    /// </summary>
    internal static bool TryFindEvent(string id, HttpContext context, EventStore store, EventSubjects subjects,
        [NotNullWhen(true)] out BoxEvent? e, [NotNullWhen(true)] out IntegrationEvent? told, [NotNullWhen(false)] out IResult? refusal)
    {
        refusal = null;
        told = null;
        e = store.FindListed(id);
        if (e is { CameraId: { } camera })
        {
            Principal who = context.TokenPrincipal()!;
            told = subjects.Now().Tell(who, e);
            if (told is not null)
            {
                return true;
            }

            if (!MayRead(who, camera))
            {
                refusal = TokenGate.RefuseHidden(context, camera, Problems.Missing("The event"));
                return false;
            }
        }

        refusal = Problems.Missing("The event");
        return false;
    }

    /// <summary>
    /// The stream from <paramref name="after"/> on, or from now without it. Everything that can refuse it does so before the socket is one, so
    /// the program is told by an answer it can read.
    /// </summary>
    private static async Task<IResult> StreamAsync(HttpContext context, EventStore store, EventCursors cursors, ProgramStreams streams, Func<ProgramLimits> limits, IntegrationStream stream, StreamPing ping,
        IHostApplicationLifetime lifetime, ILoggerFactory loggers,
        [Description("A cursor: what changed since then is sent first. Left out, the stream begins now.")] string? after)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            return Problems.Of(StatusCodes.Status400BadRequest, Problems.Validation, "This address is a WebSocket");
        }

        (string journal, long last) = store.Changes();
        if ((after is null ? last : PlaceOf(cursors, after, journal, last)) is not { } from)
        {
            return CursorGone(cursors, journal, last);
        }

        ProgramCaller program = context.Program()!;
        using IDisposable? place = streams.TryEnter(program.Id);
        if (place is null)
        {
            if (program.Module is not null)
            {
                return ModuleRefusals.Of(
                    ModuleRefusals.OverLimit,
                    $"A module has at most {limits().StreamsPerToken.ToString(CultureInfo.InvariantCulture)} streams at once. Close one, then ask again.",
                    RetryStreamAfter);
            }

            context.Response.Headers.RetryAfter = RetryStreamAfter.TotalSeconds.ToString(CultureInfo.InvariantCulture);
            return Problems.Of(
                StatusCodes.Status429TooManyRequests,
                Problems.TooManyStreams,
                "This token has too many streams open",
                $"A token has at most {limits().StreamsPerToken.ToString(CultureInfo.InvariantCulture)} at once. Close one, then ask again.");
        }

        using IProgramWatch watch = context.WatchProgram();
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync(ping.ToAcceptContext()).ConfigureAwait(false);
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.ProgramStreamOpened(logger, program.Id);
        await stream.ServeAsync(socket, watch, new EventCursor(journal, from), last, context.RequestAborted, lifetime.ApplicationStopping).ConfigureAwait(false);
        return Results.Empty;
    }

    private static async Task<IResult> SwitchModeAsync(HttpContext context, ModeClock clock)
    {
        JsonBody.Read<IntegrationModeSwitch> body = await JsonBody.ReadAsync<IntegrationModeSwitch>(context, ModesApi.MaxBodyBytes).ConfigureAwait(false);
        return body.Problem ?? ModesApi.Switch(context, clock, body.Value!.Mode, body.Value.Hold) ?? ModeNow(clock);
    }

    private static IResult ModeNow(ModeClock clock)
    {
        ActiveMode active = clock.Current;
        bool manual = active.Reason != ActiveModeReason.Schedule;
        return Results.Ok(new IntegrationMode(active.Mode, manual ? active.Until : clock.NextScheduledChange(), manual));
    }

    /// <summary>
    /// Where <paramref name="after"/> is in the journal; null when it is no place there: not a cursor, one of another journal, or one past the
    /// last number, from after a copy that was put back.
    /// </summary>
    private static long? PlaceOf(EventCursors cursors, string after, string journal, long last) =>
        cursors.Open(after) is { } cursor && string.Equals(cursor.Journal, journal, StringComparison.Ordinal) && cursor.Change <= last ? cursor.Change : null;

    /// <summary>The answer to a cursor that is no place in the journal, with one that is.</summary>
    private static IResult CursorGone(EventCursors cursors, string journal, long last) => Problems.Of(
        StatusCodes.Status410Gone,
        Problems.CursorGone,
        "This cursor cannot be read on from",
        "It is not from this event journal as it is now. Read the list of events again, then go on from the cursor in this answer.",
        extensions: new Dictionary<string, object?> { ["cursor"] = cursors.Seal(new EventCursor(journal, last)) });

    private static bool MayRead(Principal who, string camera) => AccessControl.Decide(who, AccessAction.ViewEvents, camera).Allowed;

    /// <summary>The cameras the program reads the events of; null for every one, those of deleted cameras too.</summary>
    private static IReadOnlyList<string>? Reach(ProgramCaller program, Principal who) => program.Cameras is null ? null : [.. program.Cameras.Where(camera => MayRead(who, camera))];

    /// <summary>The 404 for a camera that does not exist or is not the token's to read; null for one it may ask about.</summary>
    internal static IResult? CameraRefusal(HttpContext context, Principal who, CameraStore cameras, string camera)
    {
        IResult missing = Problems.Missing("The camera");
        return !CameraIds.IsCanonical(camera) || cameras.Find(camera) is null ? missing
            : MayRead(who, camera) ? null
            : TokenGate.RefuseHidden(context, camera, missing);
    }
}
