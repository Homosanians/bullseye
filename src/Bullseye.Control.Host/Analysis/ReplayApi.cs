using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Ai = Bullseye.Contracts.Ai;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// <c>POST devices/{id}/replay</c>: a span of the camera's recording to run through its analysis again. <paramref name="Stream"/> is
/// <c>auto</c> (or left out) or <c>main_full</c>; <paramref name="Values"/> are the values to try, each left out for the camera's own.
/// <paramref name="PlayerStream"/> is the stream the span was picked on (<c>main</c> or <c>sub</c>); left out, the stream read. The span
/// moves by the camera's sub-to-main offset when the two differ. <paramref name="Model"/> is the detector model to replay on, by its name in
/// the model library as <c>detection.model</c> names one: an installed detector, loaded apart for this replay and released after it;
/// left out, the model live analysis runs. Live's model is never changed. A field the route does not know is refused (422).
/// </summary>
public sealed record ReplayRequestModel(
    DateTimeOffset? From, DateTimeOffset? To, string? Stream = null, ReplayValuesRequest? Values = null, string? PlayerStream = null, string? Model = null);

/// <summary>The values a replay tries, each null for the camera's own (Least score, Smallest object, motion sensitivity, rate, Look for, keep weak).</summary>
public sealed record ReplayValuesRequest(
    double? MinScore = null,
    double? MinBoxHeight = null,
    int? MotionSensitivity = null,
    int? RateFps = null,
    IReadOnlyList<string>? Labels = null,
    bool? KeepWeak = null);

/// <summary>The values a replay runs with: the camera's own, with the tried ones over them.</summary>
public sealed record ReplayValuesModel(double MinScore, double MinBoxHeight, int MotionSensitivity, int RateFps, IReadOnlyList<string> Labels, bool KeepWeak);

/// <summary>
/// The 201: the replay's id, the stream sent to the AI host (<c>sub</c>, <c>main_scaled</c> or <c>main_full</c>), the camera's
/// sub-to-main offset in ms (main = sub + offset; null while unmeasured), the notes as codes, the values it runs with, the detector model
/// it runs on and the one live analysis runs (unchanged by the replay; the two differ when a model was chosen, with the note
/// <c>model_tried</c>).
/// </summary>
public sealed record ReplayStartedModel(string ReplayId, string Stream, long? OffsetMs, IReadOnlyList<string> Notes, ReplayValuesModel Settings, string Model, string LiveModel);

/// <summary>
/// The analysis replay's API (analysis replay Task 7). An admin (<see cref="AccessAction.ChangeSystemSettings"/>) who may watch the
/// camera's recordings runs one span of it through its tier 0 and tier 1 analysis on the AI host, one replay at a time per box.
/// The records come on the events socket bound to the replay (<c>events/stream?replay=</c>). Nothing of it is stored: the read grant's
/// audit line is its one trace.
/// </summary>
public static class ReplayApi
{
    /// <summary>The largest request body: a span, a stream and six values.</summary>
    public const int MaxBodyBytes = 8 * 1024;

    /// <summary>How many stored events one page of the wake rebuild reads.</summary>
    private const int EventPage = 500;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("devices/{id}/replay", StartAsync)
            .WithName("StartReplay").WithTags("Analysis")
            .WithDescription("Runs a span of the camera's recording through its analysis again, nothing stored. Admins who may watch the camera's recordings. 201 with the replay; its records come on events/stream?replay=<replayId>, which the starting session binds within 10 s.")
            .RequireCameraAccess(AccessAction.ViewRecordings).ServesFootage()
            .TakesJson<ReplayRequestModel>()
            .Produces<ReplayStartedModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapDelete("devices/{id}/replay/{replayId}", Cancel)
            .WithName("CancelReplay").WithTags("Analysis")
            .WithDescription("Stops the camera's replay and frees the box for the next one.")
            .RequireCameraAccess(AccessAction.ViewRecordings).ServesFootage()
            .Produces(StatusCodes.Status204NoContent);
    }

    /// <summary>Only the caller's own replay: another user's, even an admin's, answers as one that does not exist.</summary>
    private static IResult Cancel(string id, string replayId, HttpContext context, ReplaySessions sessions) =>
        Access.Require(context, AccessAction.ChangeSystemSettings, id)
        ?? (sessions.Cancel(replayId, id, context.SignedInUser()!.Id) ? Results.NoContent() : Problems.Missing("The replay"));

    private static async Task<IResult> StartAsync(
        string id, HttpContext context, ReplaySessions sessions, SettingsStore settings, ZoneStore zones, PtzStore ptz, ControlDatabase database,
        EventStore events, IMediaCore media, ReadGrants grants, CancellationToken cancellation)
    {
        if (Access.Require(context, AccessAction.ChangeSystemSettings, id) is { } refused)
        {
            return refused;
        }

        JsonBody.Read<ReplayRequestModel> body = await JsonBody.ReadAsync<ReplayRequestModel>(context, MaxBodyBytes, StrictOptions(context)).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            // Not JSON of this shape, an unknown field included: the route's validation problem, as the web reads it.
            return body.Problem is IStatusCodeHttpResult { StatusCode: StatusCodes.Status400BadRequest }
                ? Problems.Invalid(new FieldError("body", "Send the span, and only the fields this route takes."))
                : body.Problem;
        }

        ReplayRequestModel ask = body.Value!;
        if (ask.From is not { } from || ask.To is not { } to)
        {
            return Problems.Invalid(new FieldError(ask.From is null ? "from" : "to", "Send the span's start and end."));
        }

        string asked = ask.Stream ?? ReplayPlan.Auto;
        if (!ReplayPlan.IsKnownAsk(asked))
        {
            return Problems.Invalid(new FieldError("stream", "The stream is auto or main_full."));
        }

        if (ask.PlayerStream is not (null or ReplayPlan.Main or ReplayPlan.Sub))
        {
            return Problems.Invalid(new FieldError("playerStream", "The player's stream is main or sub."));
        }

        StoredSettings stored = settings.Snapshot();
        EffectiveSettings global = stored.ResolveGlobal().Settings;
        switch (ReplayPlan.Check(from, to, global.ReplayMax))
        {
            case ReplayPlan.Invalid:
                return Problems.Invalid(new FieldError("to", "The span ends after it starts."));
            case ReplayPlan.TooLong:
                return Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.ReplayTooLong, "The span is too long to replay",
                    $"A replay runs at most {(int)global.ReplayMax.TotalSeconds} seconds of recording.",
                    extensions: new Dictionary<string, object?> { ["maxSeconds"] = (int)global.ReplayMax.TotalSeconds });
        }

        ReplayValues values = ValuesOf(ask.Values);
        if (ReplayPlan.Validate(values) is { Count: > 0 } problems)
        {
            return Problems.Invalid([.. problems.Select(problem => new FieldError("values." + problem.Path, problem.Message))]);
        }

        if (ask.Model is { } chosen && ModelRefusal(chosen, context.RequestServices.GetService<Library.ModelLibrary>()) is { } refusal)
        {
            return Problems.Invalid(new FieldError("model", refusal));
        }

        UserRecord user = context.SignedInUser()!;
        if (sessions.TryReserve(id, user.Id, user.Name, SessionMiddleware.SessionToken(context), out string? replaying) is not { } replay)
        {
            return Busy(replaying);
        }

        bool running = false;
        try
        {
            IResult result = await RunAsync(replay, id, from, to, asked, ask.PlayerStream, values, ask.Model, stored, global, context, sessions, zones, ptz, database, events, media, grants, cancellation).ConfigureAwait(false);
            running = replay.Started;
            return result;
        }
        finally
        {
            if (!running)
            {
                sessions.Release(replay);
            }
        }
    }

    private static async Task<IResult> RunAsync(
        ReplaySessions.Replay replay, string id, DateTimeOffset from, DateTimeOffset to, string asked, string? playerStream, ReplayValues values, string? chosenModel, StoredSettings stored,
        EffectiveSettings global, HttpContext context, ReplaySessions sessions, ZoneStore zones, PtzStore ptz, ControlDatabase database, EventStore events,
        IMediaCore media, ReadGrants grants, CancellationToken cancellation)
    {
        // The stream read, by what was recorded over the span (D12): never by recording.streams, which may have changed since.
        string stream;
        try
        {
            Wire.CoverageReply coverage = await media.GetCoverageAsync(
                new Wire.CoverageRequest { CameraId = id, FromUnixMs = from.ToUnixTimeMilliseconds(), ToUnixMs = to.ToUnixTimeMilliseconds() }, cancellation).ConfigureAwait(false);
            stream = ReplayPlan.ChooseStream(asked, Covers(coverage, Wire.StreamRole.Sub, from, to), Covers(coverage, Wire.StreamRole.Main, from, to));
        }
        catch (MediaUnavailableException)
        {
            return AdoptionApi.MediaDown();
        }

        if (stream == ReplayPlan.None)
        {
            return asked == ReplayPlan.MainFull
                ? Problems.Of(StatusCodes.Status404NotFound, Problems.NotFound, "The main stream was not recorded for this span",
                    extensions: new Dictionary<string, object?> { ["reason"] = ReplayPlan.None })
                : Problems.Missing("A recording of this span");
        }

        EffectiveSettings camera = stored.Resolve(id).Settings;
        TimeSpan preroll = global.ReplayPreroll;
        TimeSpan? offset = new StreamOffsetStore(database).Find(id)?.Offset;

        // The span as picked on the player's stream, on the clock of the stream read (D13: main = sub + offset), and on the sub
        // stream's clock, the one live compared camera events with. Left out, the player's stream is the one read.
        string player = playerStream ?? (stream == ReplayPlan.Sub ? ReplayPlan.Sub : ReplayPlan.Main);
        (DateTimeOffset subFrom, DateTimeOffset subTo) = (ReplayPlan.OnClockOf(from, player, ReplayPlan.Sub, offset), ReplayPlan.OnClockOf(to, player, ReplayPlan.Sub, offset));
        (from, to) = (ReplayPlan.OnClockOf(from, player, stream, offset), ReplayPlan.OnClockOf(to, player, stream, offset));

        // The tried values over the stored layers, as copies: nothing here is saved. The detector is on, as the AI host runs it.
        (SettingsLayer triedGlobalLayer, SettingsLayer triedCameraLayer) = ReplayPlan.Apply(stored.Global, stored.Cameras.GetValueOrDefault(id), values);
        EffectiveSettings tried = SettingsResolver.Resolve(BuiltInDefaults.Settings, triedGlobalLayer, triedCameraLayer with { DetectionEnabled = true }).Settings;
        EffectiveSettings triedGlobal = SettingsResolver.Resolve(BuiltInDefaults.Settings, triedGlobalLayer).Settings;
        bool canMove = ptz.Capabilities(id)?.CanMove == true && tried.PtzEnabled;
        AnalysisPlan plan = AnalysisConfigurationBuilder.Build(database.SiteId(), triedGlobal, [new AnalysisCameraInput(id, tried, canMove, zones.List(id))]);
        Ai.CameraAnalysis wire = AnalysisWire.ToWire(plan, version: 0).Cameras[0];
        wire.Detector = true;

        // The wakes as live sent them, from the stored camera events (those started up to events.max_duration before the pre-roll too).
        // Live compared them with sub-stream frames: on the main stream they move by the offset.
        IReadOnlyList<(DateTimeOffset At, DateTimeOffset Until)> wakes = ReplayPlan.Wakes(
            StoredEvents(events, id, ReplayPlan.EventsFrom(subFrom, preroll, camera.MaxEventDuration), subTo), camera.DetectionWake, camera.MaxEventDuration, subFrom, subTo, preroll);

        string? model = await sessions.WaitForAiHostAsync(replay, cancellation).ConfigureAwait(false);
        if (model is null)
        {
            return AiDown();
        }

        // A model chosen for the replay alone: the AI host loads it apart and releases it after; live's stays in force.
        string replayModel = chosenModel is { } named && named != model ? named : string.Empty;

        UserRecord? user = context.SignedInUser();
        (DateTimeOffset grantFrom, DateTimeOffset grantTo) = ReplayPlan.GrantWindow(from, to, preroll);
        TimeSpan lifetime = ReplayPlan.GrantLifetime(from, to, preroll);
        string grant = grants.ForReplay(id, grantFrom, grantTo, lifetime, new GrantRequester(user?.Id, user?.Name, ClientAddress.Of(context)?.ToString()));

        var request = new Ai.ReplayRequest
        {
            ReplayId = replay.Id,
            Camera = wire,
            Model = model,
            HwDecode = plan.HardwareDecode,
            PrerollFromUnixMs = ReplayPlan.PrerollFrom(from, preroll).ToUnixTimeMilliseconds(),
            FromUnixMs = from.ToUnixTimeMilliseconds(),
            ToUnixMs = to.ToUnixTimeMilliseconds(),
            Stream = stream,
            Grant = grant,
            ReplayModel = replayModel,
            LiveImpactPercent = global.ReplayLiveImpactPercent,
        };
        request.Wakes.AddRange(wakes.Select(wake => new Ai.ReplayWake
        {
            AtUnixMs = ReplayPlan.OnClockOf(wake.At, ReplayPlan.Sub, stream, offset).ToUnixTimeMilliseconds(),
            UntilUnixMs = ReplayPlan.OnClockOf(wake.Until, ReplayPlan.Sub, stream, offset).ToUnixTimeMilliseconds(),
        }));

        // The grant's one audit line is written once the AI host has answered, saying whether the replay started.
        bool started = false;
        try
        {
            started = await sessions.StartAsync(replay, request, lifetime, cancellation).ConfigureAwait(false);
            if (!started)
            {
                return Busy(null);
            }
        }
        catch (ReplayRefusedException error)
        {
            return Problems.Invalid(new FieldError("body", error.Message));
        }
        catch (AiHostUnavailableException)
        {
            return AiDown();
        }
        finally
        {
            grants.AuditReplay(id, grantFrom, grantTo, new GrantRequester(user?.Id, user?.Name, ClientAddress.Of(context)?.ToString()), lifetime, started);
        }

        List<string> notes = [];
        if (!camera.DetectionEnabled)
        {
            notes.Add("detection_off");
        }

        if (stream == ReplayPlan.MainScaled)
        {
            notes.Add("main_scaled");
        }

        if (stream == ReplayPlan.MainFull)
        {
            notes.Add("main_full_not_live");
        }

        if (offset is null)
        {
            notes.Add("offset_unmeasured");
        }

        if (values.AnyTried)
        {
            notes.Add("values_tried");
        }

        if (replayModel.Length > 0)
        {
            notes.Add("model_tried");
        }

        var answer = new ReplayStartedModel(
            replay.Id,
            stream,
            offset is { } measured ? (long)measured.TotalMilliseconds : null,
            notes,
            new ReplayValuesModel(tried.DetectionMinScore, tried.DetectionMinBoxHeight, tried.MotionSensitivity, tried.DetectionRateFps, tried.DetectionLabels, tried.DetectionKeepWeak),
            replayModel.Length > 0 ? replayModel : model,
            model);
        return Results.Created($"devices/{id}/replay/{replay.Id}", answer);
    }

    /// <summary>
    /// Why <paramref name="name"/> cannot be replayed on, in words; null when it can: an installed detector of the model library, as
    /// <c>detection.model</c> may name one. Without a library (a host that has none) only the name's shape is checked; the AI host still
    /// refuses a model it cannot load.
    /// </summary>
    internal static string? ModelRefusal(string name, Library.ModelLibrary? library)
    {
        if (!Ai.ModelLimits.IsName(name))
        {
            return "Must be the name of a model: letters, digits, dots, dashes or underscores.";
        }

        if (library?.Find(name) is not { } entry)
        {
            return library is null ? null : "This model is not installed. Install it in the model library first.";
        }

        if (entry.Model.Task != Library.ModelCatalogue.DetectTask)
        {
            return "This model is not a detector: a replay runs only on an object detector.";
        }

        return entry.Offered ? null : "This model is not installed. Install it in the model library first.";
    }

    private static ReplayValues ValuesOf(ReplayValuesRequest? values) => values is null
        ? ReplayValues.None
        : new ReplayValues(values.MinScore, values.MinBoxHeight, values.MotionSensitivity, values.RateFps, values.Labels, values.KeepWeak);

    /// <summary>Whether <paramref name="role"/> has any footage in [<paramref name="from"/>, <paramref name="to"/>): a gap inside is the replay's to show.</summary>
    private static bool Covers(Wire.CoverageReply coverage, Wire.StreamRole role, DateTimeOffset from, DateTimeOffset to)
    {
        long start = from.ToUnixTimeMilliseconds();
        long end = to.ToUnixTimeMilliseconds();
        return coverage.Streams.Any(streamCoverage => streamCoverage.Role == role
            && streamCoverage.Ranges.Any(range => range.StartUnixMs < end && range.EndUnixMs > start));
    }

    /// <summary>Every stored event of the camera that started in [<paramref name="from"/>, <paramref name="to"/>), page by page.</summary>
    private static List<BoxEvent> StoredEvents(EventStore events, string cameraId, DateTimeOffset from, DateTimeOffset to)
    {
        List<BoxEvent> all = [];
        string? before = null;
        while (true)
        {
            IReadOnlyList<BoxEvent> page = events.List(new EventQuery(from, to, null, null, cameraId, before, EventPage));
            all.AddRange(page);
            if (page.Count < EventPage)
            {
                return all;
            }

            before = page[^1].Id;
        }
    }

    private static IResult Busy(string? replayingUser) =>
        Problems.Of(StatusCodes.Status409Conflict, Problems.ReplayBusy, "A replay runs already",
            "Bullseye runs one analysis replay at a time.",
            extensions: replayingUser is null ? null : new Dictionary<string, object?> { ["replayingUser"] = replayingUser });

    private static JsonSerializerOptions? _strict;

    /// <summary>The app's JSON options, refusing a field the model does not have (made once, from the app's).</summary>
    private static JsonSerializerOptions StrictOptions(HttpContext context) =>
        Volatile.Read(ref _strict) ?? Interlocked.CompareExchange(ref _strict, new JsonSerializerOptions(JsonBody.AppOptions(context))
        {
            UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        }, null) ?? Volatile.Read(ref _strict)!;

    private static IResult AiDown() =>
        Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.AiUnavailable, "The analysis service did not start",
            "Try again in a moment.");
}
