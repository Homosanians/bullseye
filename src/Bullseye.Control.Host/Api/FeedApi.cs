using System.Globalization;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.Primitives;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// One row of the feed. <paramref name="Show"/> is <c>alert</c>, <c>detection</c> or <c>event</c>. An alert names its rule, urgency (<c>normal</c> or <c>critical</c>), trigger
/// and whether it pushed and the user reviewed it; a detection and an alert name their object, label, score and the zones it entered.
/// <paramref name="BestFrame"/> is the address of the object's best frame, when it has one. <paramref name="PreRollMs"/> and
/// <paramref name="PostRollMs"/>: the camera's effective pre-roll and post-roll, the clip window the event player shows round the row, as a
/// search result has them; absent for a row of no camera. <paramref name="FoundLater"/>: true when a second look at frames the detector had no time for found it
/// (<c>detection.recheck_skipped</c>); absent otherwise. <paramref name="PtzAway"/>: true when its object was seen while its PTZ camera was turned away
/// from home and the filter listed (<c>filter</c>) let a zone stand for the whole picture, so the zone was not checked; absent otherwise.
/// </summary>
public sealed record FeedRowModel(
    string Id,
    string Show,
    string? CameraId,
    DateTimeOffset Start,
    DateTimeOffset? End,
    string? EventId,
    string? ObjectId,
    string? ReviewItemId,
    string Source,
    string? Kind,
    string? Label,
    double? Score,
    IReadOnlyList<string> Zones,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RuleId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RuleName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Urgency,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Trigger,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Pushed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Reviewed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BestFrame,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? PreRollMs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? PostRollMs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? FoundLater = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? PtzAway = null);

/// <summary>A rule's rows as filtered, and how many of them the user has not reviewed.</summary>
public sealed record FeedGroupModel(string RuleId, string Name, int Count, int Unreviewed);

/// <summary>
/// A page of the feed. <paramref name="Next"/> is the id to give as <c>before</c>, left out at the end. <paramref name="Groups"/> is given
/// for alerts on the first page only (no <c>before</c>), counted over the newest 10,000 rows the filter keeps; <paramref name="GroupsCapped"/>
/// is true when there were that many, and the counts are then "at least".
/// </summary>
public sealed record FeedPageModel(
    IReadOnlyList<FeedRowModel> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Next,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<FeedGroupModel>? Groups,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? GroupsCapped = null);

/// <summary>The user's unreviewed alerts, up to 999; <paramref name="More"/> past it ("999+").</summary>
public sealed record UnreviewedCountModel(int Count, bool More);

/// <summary>
/// "Mark reviewed" for many rows: <paramref name="Ids"/>, or every alert row started before <paramref name="Before"/> that the
/// <paramref name="Filter"/> keeps ("mark all"). Rows the user may not see are passed over.
/// </summary>
public sealed record MarkReviewedRequest(IReadOnlyList<string?>? Ids, DateTimeOffset? Before, FeedFilterModel? Filter);

/// <summary>How many rows were marked.</summary>
public sealed record MarkReviewedModel(int Marked);

/// <summary>What "False alarm" did: the row is reviewed; <paramref name="Recorded"/> when an object of our detector went into the dataset.</summary>
public sealed record FalseAlarmModel(bool Reviewed, bool Recorded);

/// <summary>A zone a row entered, by its id and its name now (null when the zone is gone).</summary>
public sealed record WhyZoneModel(string Id, string? Name);

/// <summary>
/// What matched: the zones entered, the label and the score, and whether the rule has a schedule (the match fell inside it).
/// </summary>
public sealed record WhyMatchModel(IReadOnlyList<WhyZoneModel> Zones, string? Label, double? Score, string Trigger, bool Scheduled);

/// <summary>
/// The push for the asking user: <c>pushed</c> (a notice of this track reached them), <c>held</c> (the rule's cooldown or the camera's break
/// held it) or <c>not-sent</c>; <paramref name="Reasons"/> say why, each one of <c>push-off</c>, <c>muted</c>,
/// <c>cooldown</c>, <c>camera-break</c>, <c>already-pushed-for-track</c>, <c>not-opted-in</c>, <c>rule-deleted</c>.
/// </summary>
public sealed record WhyPushModel(string State, IReadOnlyList<string> Reasons);

/// <summary>"Why is this here?": the rule as it is now (or its name as matched when it is gone), its conditions in words, what matched, the push.</summary>
public sealed record WhyModel(
    string AlertId,
    string RuleId,
    string RuleName,
    bool RuleExists,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Conditions,
    string Urgency,
    WhyMatchModel Matched,
    WhyPushModel Push);

/// <summary>
/// A filter as a view keeps it: the shape of an alert rule's conditions, plus the rules and the urgency (<c>normal</c> or <c>critical</c>).
/// <paramref name="Priority"/> is the urgency's name before a project decision (<c>normal</c> or <c>urgent</c>), still read for one release from a
/// cached app and never answered.
/// </summary>
public sealed record FeedFilterModel(
    RulePickRequest? Cameras, ZonesPickRequest? Zones, RulePickRequest? Labels, RulePickRequest? Sources, RulePickRequest? Kinds, RulePickRequest? Rules, string? Urgency,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Priority = null);

/// <summary>A personal view of the feed: a tab of the user's own.</summary>
public sealed record FeedViewModel(string Id, string Name, FeedFilterModel Filter, int Position);

/// <summary>A view as sent: its name (1 to 60 characters, unique among the user's views whatever the case) and its filter.</summary>
public sealed record FeedViewRequest(string? Name, FeedFilterModel? Filter);

/// <summary>Every one of the user's views' ids, in the order wanted.</summary>
public sealed record FeedViewOrderRequest(IReadOnlyList<string>? Ids);

/// <summary>
/// The Alerts feed (1d Task 15d): one row per tracked object and rule, the detections and every event under one filter, the
/// per-user reviewed mark, "False alarm" into the wrong-detection dataset (D29), "Why is this here?", and the user's own views. Every route
/// needs a session; every row is filtered for the user by the camera rule of the event list (<see cref="EventsApi.MaySee"/>), on the server.
/// </summary>
public static class FeedApi
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;

    /// <summary>The most rows one "mark all" marks.</summary>
    public const int MaxMarkAll = 10_000;

    private const int MaxBodyBytes = 64 * 1024;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("feed", Page)
            .WithName("ListFeed").WithTags("Feed")
            .RequireAccess(AccessAction.UseApp)
            .Produces<FeedPageModel>()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("feed/unreviewed-count", UnreviewedCount)
            .WithName("CountUnreviewedAlerts").WithTags("Feed")
            .RequireAccess(AccessAction.UseApp)
            .Produces<UnreviewedCountModel>();

        api.MapPost("feed/reviewed", MarkManyAsync)
            .WithName("MarkFeedReviewed").WithTags("Feed")
            .RequireAccess(AccessAction.UseApp)
            .TakesJson<MarkReviewedRequest>()
            .Produces<MarkReviewedModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapPut("feed/{alertId}/reviewed", (string alertId, HttpContext context, FeedStore feed, AlertMarkStore marks) => Reviewed(alertId, context, feed, marks, true))
            .WithName("MarkAlertReviewed").WithTags("Feed")
            .RequireAccess(AccessAction.UseApp)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapDelete("feed/{alertId}/reviewed", (string alertId, HttpContext context, FeedStore feed, AlertMarkStore marks) => Reviewed(alertId, context, feed, marks, false))
            .WithName("UnmarkAlertReviewed").WithTags("Feed")
            .RequireAccess(AccessAction.UseApp)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("feed/{alertId}/false-alarm", FalseAlarm)
            .WithName("MarkFalseAlarm").WithTags("Feed")
            .RequireAccess(AccessAction.UseApp)
            .Produces<FalseAlarmModel>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapDelete("feed/{alertId}/false-alarm", UndoFalseAlarm)
            .WithName("UndoFalseAlarm").WithTags("Feed")
            .RequireAccess(AccessAction.UseApp)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("feed/{alertId}/why", Why)
            .WithName("ExplainAlert").WithTags("Feed")
            .RequireAccess(AccessAction.UseApp)
            .Produces<WhyModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("feed-views", ListViews)
            .Deprecated()
            .WithName("ListFeedViews").WithTags("Feed")
            .RequireAccess(AccessAction.UseApp)
            .Produces<IReadOnlyList<FeedViewModel>>();

        api.MapPost("feed-views", AddViewAsync)
            .Deprecated()
            .WithName("CreateFeedView").WithTags("Feed")
            .RequireAccess(AccessAction.UseApp)
            .TakesJson<FeedViewRequest>()
            .Produces<FeedViewModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Before "feed-views/{id}", so "order" is never taken for an id.
        api.MapPut("feed-views/order", OrderViewsAsync)
            .Deprecated()
            .WithName("OrderFeedViews").WithTags("Feed")
            .RequireAccess(AccessAction.UseApp)
            .TakesJson<FeedViewOrderRequest>()
            .Produces<IReadOnlyList<FeedViewModel>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapPut("feed-views/{id}", UpdateViewAsync)
            .Deprecated()
            .WithName("UpdateFeedView").WithTags("Feed")
            .RequireAccess(AccessAction.UseApp)
            .TakesJson<FeedViewRequest>()
            .Produces<FeedViewModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapDelete("feed-views/{id}", DeleteView)
            .Deprecated()
            .WithName("DeleteFeedView").WithTags("Feed")
            .RequireAccess(AccessAction.UseApp)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>The cameras whose events the user may see; null for an admin, who sees every one.</summary>
    internal static IReadOnlyList<string>? CamerasOf(Principal viewer, CameraStore cameras)
    {
        if (viewer.User.Role == Role.Admin)
        {
            return null;
        }

        return [.. cameras.List().Select(camera => camera.Id).Where(camera => AccessControl.Decide(viewer, AccessAction.ViewEvents, camera).Allowed)];
    }

    /// <summary>Every zone of the box now, for a filter's zones by name.</summary>
    internal static IEnumerable<(string CameraId, string ZoneId, string Name)> ZonesOf(CameraStore cameras, ZoneStore zones) =>
        cameras.List().SelectMany(camera => zones.List(camera.Id).Select(zone => (camera.Id, zone.Id, zone.Name)));

    /// <summary>The filter of a request's query (<see cref="FeedFilter.QueryNames"/>); problems at their parameters.</summary>
    internal static (FeedFilter Filter, List<FieldError> Errors) QueryFilter(HttpRequest request, IReadOnlySet<string>? only = null) =>
        Filter(name => (only is null || only.Contains(name)) && request.Query.TryGetValue(name, out StringValues values) ? [.. values.Select(value => value ?? string.Empty)] : []);

    /// <summary>
    /// The filter parameters the event list and Search add to their own (<c>camera</c>, <c>source</c>, <c>kind</c> or <c>type</c>, which
    /// keep their meaning): what is left out, labels and zones.
    /// </summary>
    internal static readonly IReadOnlySet<string> ListParameters = new HashSet<string>(StringComparer.Ordinal)
    {
        "notCamera", "zone", "notZone", "label", "notLabel", "notSource", "notKind",
    };

    private static (FeedFilter Filter, List<FieldError> Errors) Filter(Func<string, IReadOnlyList<string>> values)
    {
        (FeedFilter filter, IReadOnlyList<RuleProblem> problems) = FeedFilter.FromQuery(values);
        return (filter, [.. problems.Select(problem => new FieldError(problem.Path, problem.Message))]);
    }

    // The filter parameters are named so the document lists them; they are read from the query as one (QueryFilter).
    private static IResult Page(
        HttpContext context, FeedStore feed, CameraStore cameras, ZoneStore zones, AlertRuleStore rules, FilterStore filters, SettingsStore settings, TimeProvider time,
        string? show, string? reviewed, string? from, string? to, string? before, string? limit,
        string[]? camera, string[]? notCamera, string[]? zone, string[]? notZone, string[]? label, string[]? notLabel,
        string[]? source, string[]? notSource, string[]? kind, string[]? notKind, string[]? rule, string[]? notRule, string? urgency, string? priority, string? filter,
        string? timeOfDayFrom, string? timeOfDayTo)
    {
        (FeedFilter feedFilter, List<FieldError> errors) = QueryFilter(context.Request);
        FeedShow? asked = show switch
        {
            null or "alerts" => FeedShow.Alerts,
            "detections" => FeedShow.Detections,
            "all" => FeedShow.All,
            _ => null,
        };
        if (asked is null)
        {
            errors.Add(new FieldError("show", "Choose alerts, detections or all."));
        }

        if (reviewed is not (null or "unreviewed" or "all"))
        {
            errors.Add(new FieldError("reviewed", "Choose unreviewed or all."));
        }

        DateTimeOffset? start = EventsApi.Time(from, "from", errors);
        DateTimeOffset? end = EventsApi.Time(to, "to", errors);
        int count = DefaultLimit;
        if (limit is not null && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count is < 1 or > MaxLimit))
        {
            errors.Add(new FieldError("limit", $"Must be a whole number from 1 to {MaxLimit.ToString(CultureInfo.InvariantCulture)}."));
        }

        if (before is { Length: > 64 })
        {
            errors.Add(new FieldError("before", "Must be a row id."));
        }

        Domain.Search.TimeOfDayWindow? timeOfDay = SearchApi.TimeOfDayOf(timeOfDayFrom, timeOfDayTo, errors);

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        (Domain.Filters.FilterClause? saved, IResult? unknown) = FiltersApi.Saved(filter, context, viewer, filters, cameras, zones, settings);
        if (unknown is not null)
        {
            return unknown;
        }

        FeedQuery query = Query(viewer, cameras, zones, feedFilter, reviewed == "unreviewed", start, end, string.IsNullOrEmpty(before) ? null : before, count) with
        {
            Saved = saved,
            // A saved filter's events come critical first, as its verdicts say (E2 review).
            SavedId = saved is null ? null : filter,
            TimeOfDay = timeOfDay is null ? null : new TimeOfDayClause(timeOfDay, settings.ResolveGlobal().Settings.TimeZone, time.GetUtcNow()),
        };
        (IReadOnlyList<FeedRow> rows, string? next) = feed.Page(asked!.Value, query);
        // Each row's clip window is its camera's pre-roll and post-roll, read once for the page (as the search's results have them).
        var rolls = new CameraRolls(settings.Snapshot());
        // "Camera was turned; the zone was not checked" only under a filter whose zone stood for the whole picture (PR 396 review), never on every
        // turned event of Detections or of a filter with no zone.
        bool turnedNote = saved is not null && filter is not null && filters.Find(filter)?.Conditions is { CountsWholePictureWhenTurned: true };
        FeedRowModel[] items =
        [
            .. rows.Select(row => rolls.Of(row.CameraId) is { } own ? Model(row) with { PreRollMs = own.Pre, PostRollMs = own.Post } : Model(row))
                .Select(model => turnedNote ? model : model with { PtzAway = null }),
        ];
        if (asked != FeedShow.Alerts || query.Before is not null)
        {
            return Results.Ok(new FeedPageModel(items, next, null));
        }

        (IReadOnlyList<FeedGroup> counted, bool capped) = feed.Groups(query);
        return Results.Ok(new FeedPageModel(
            items,
            next,
            [.. counted.Select(group => new FeedGroupModel(group.RuleId, rules.Find(group.RuleId)?.Name ?? group.Name, group.Count, group.Unreviewed))],
            capped ? true : null));
    }

    private static FeedQuery Query(Principal viewer, CameraStore cameras, ZoneStore zones, FeedFilter filter, bool unreviewed, DateTimeOffset? from, DateTimeOffset? to, string? before, int limit) =>
        new(viewer.User.Id, CamerasOf(viewer, cameras), filter.Resolve(ZonesOf(cameras, zones)), filter.Rules, filter.Urgency, unreviewed, from, to, before, limit)
        {
            BoxWide = viewer.User.Role == Role.Admin,

            // Q3: the recorder not answering and Bullseye having been down are the box-wide events everyone sees (EventsApi.MaySee).
            BoxWideKinds = [(EventSources.System, SystemEventKinds.RecorderUnreachable), (EventSources.System, SystemEventKinds.BullseyeOffline), (EventSources.System, SystemEventKinds.ModeChanged)],
        };

    private static FeedRowModel Model(FeedRow row) => new(
        row.Id,
        row.Show switch { FeedShow.Alerts => "alert", FeedShow.Detections => "detection", _ => "event" },
        row.CameraId,
        row.Start,
        row.End,
        row.EventId,
        row.ObjectId,
        row.ReviewItemId,
        row.Source,
        row.Kind,
        row.Label,
        row.Score,
        row.Zones,
        row.RuleId,
        row.RuleName,
        row.Urgency,
        row.Trigger,
        row.Show == FeedShow.Alerts ? row.Pushed : null,
        row.Show == FeedShow.Alerts ? row.Reviewed : null,
        row.ObjectId is { } objectId && row.BestFrameRef is not null ? $"objects/{objectId}/best-frame" : null,
        FoundLater: row.FoundLater ? true : null,
        PtzAway: row.PtzAway ? true : null);

    private static IResult UnreviewedCount(HttpContext context, FeedStore feed, CameraStore cameras)
    {
        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        (int count, bool more) = feed.Unreviewed(viewer.User.Id, CamerasOf(viewer, cameras));
        return Results.Ok(new UnreviewedCountModel(count, more));
    }

    /// <summary>The alert row when the user may see it; else null, which answers as a row that does not exist.</summary>
    private static FeedRow? Visible(string alertId, Principal viewer, FeedStore feed) =>
        feed.Alert(alertId, viewer.User.Id) is { CameraId: { } camera } row && AccessControl.Decide(viewer, AccessAction.ViewEvents, camera).Allowed ? row : null;

    private static IResult Reviewed(string alertId, HttpContext context, FeedStore feed, AlertMarkStore marks, bool mark)
    {
        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        if (Visible(alertId, viewer, feed) is null)
        {
            return Problems.Missing("The alert");
        }

        if (mark)
        {
            marks.Mark(alertId, viewer.User.Id);
        }
        else
        {
            marks.Unmark(alertId, viewer.User.Id);
        }

        return Results.NoContent();
    }

    // "Mark all" through a saved filter (query filter=) marks only what that filtered feed shows.
    private static async Task<IResult> MarkManyAsync(
        HttpContext context, FeedStore feed, AlertMarkStore marks, CameraStore cameras, ZoneStore zones, FilterStore filters, SettingsStore settings, string? filter)
    {
        JsonBody.Read<MarkReviewedRequest> body = await JsonBody.ReadAsync<MarkReviewedRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        MarkReviewedRequest request = body.Value!;
        List<FieldError> errors = [];
        if ((request.Ids is null) == (request.Before is null))
        {
            errors.Add(new FieldError("ids", "Give the ids, or a time before which every row is marked."));
        }

        if (request.Ids is { Count: > AlertMarkStore.MaxIds })
        {
            errors.Add(new FieldError("ids", $"At most {AlertMarkStore.MaxIds.ToString(CultureInfo.InvariantCulture)} ids."));
        }

        if (request.Ids?.Any(id => string.IsNullOrEmpty(id) || id.Length > 64) == true)
        {
            errors.Add(new FieldError("ids", "Each id must be a row id."));
        }

        FeedFilter feedFilter = FeedFilter.Any;
        if (request.Filter is { } sent)
        {
            (FeedFilter? read, List<FieldError> filterErrors) = FilterOf(sent, "filter");
            errors.AddRange(filterErrors);
            feedFilter = read ?? FeedFilter.Any;
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        (Domain.Filters.FilterClause? saved, IResult? unknown) = FiltersApi.Saved(filter, context, viewer, filters, cameras, zones, settings);
        if (unknown is not null)
        {
            return unknown;
        }

        List<string> ids;
        if (request.Ids is { } asked)
        {
            ids = [.. asked.Distinct(StringComparer.Ordinal).Where(id => Visible(id!, viewer, feed) is not null).Select(id => id!)];
        }
        else
        {
            FeedQuery query = Query(viewer, cameras, zones, feedFilter, true, null, null, null, MaxLimit) with { Saved = saved };
            ids = [.. feed.AlertIds(query, request.Before!.Value, MaxMarkAll)];
        }

        return Results.Ok(new MarkReviewedModel(marks.MarkMany(ids, viewer.User.Id)));
    }

    private static IResult FalseAlarm(string alertId, HttpContext context, FeedStore feed, AlertMarkStore marks, WrongDetectionStore wrong)
    {
        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        if (Visible(alertId, viewer, feed) is not { } row)
        {
            return Problems.Missing("The alert");
        }

        // The dataset keeps a copy of what was seen: it needs Playback on the camera, as the footage would.
        if (!AccessControl.Decide(viewer, AccessAction.ViewRecordings, row.CameraId!).Allowed)
        {
            return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "False alarm needs Playback on this camera");
        }

        marks.Mark(alertId, viewer.User.Id);
        bool recorded = row.ReviewItemId is { } item && row.ObjectId is { } objectId && wrong.Mark(item, viewer.User.Id, alertId, objectId);
        return Results.Ok(new FalseAlarmModel(true, recorded));
    }

    private static IResult UndoFalseAlarm(string alertId, HttpContext context, FeedStore feed, AlertMarkStore marks, WrongDetectionStore wrong)
    {
        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        if (Visible(alertId, viewer, feed) is not { } row)
        {
            return Problems.Missing("The alert");
        }

        if (!AccessControl.Decide(viewer, AccessAction.ViewRecordings, row.CameraId!).Allowed)
        {
            return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "False alarm needs Playback on this camera");
        }

        // Undo puts the row back as it was: unreviewed, and out of the dataset.
        marks.Unmark(alertId, viewer.User.Id);
        if (row.ReviewItemId is { } item)
        {
            wrong.Unmark(item, viewer.User.Id);
        }

        return Results.NoContent();
    }

    private static IResult Why(
        string alertId, HttpContext context, FeedStore feed, AlertRuleStore rules, ZoneStore zones, NotificationStore notifications,
        RuleMuteStore mutes, TimeProvider time)
    {
        if (context.Principal() is not { } viewer)
        {
            return Problems.NoSession();
        }

        if (Visible(alertId, viewer, feed) is not { } row)
        {
            return Problems.Missing("The alert");
        }

        AlertRule? rule = rules.Find(row.RuleId!);
        IReadOnlyList<Domain.Analysis.Zone> cameraZones = zones.List(row.CameraId!);
        var matched = new WhyMatchModel(
            [.. row.Zones.Select(id => new WhyZoneModel(id, cameraZones.FirstOrDefault(zone => zone.Id == id)?.Name))],
            row.Label,
            row.Score,
            row.Trigger!,
            rule?.Schedule is not null);
        return Results.Ok(new WhyModel(
            row.Id,
            row.RuleId!,
            rule?.Name ?? row.RuleName!,
            rule is not null,
            rule is null ? null : AlertRulesApi.SummaryOf(rule, zones),
            row.Urgency!,
            matched,
            PushOf(row, rule, viewer.User.Id, notifications, mutes, time)));
    }

    /// <summary>
    /// What became of the push for this user: read from the delivery log of the row's event (one push per track and user), else worked out
    /// from the rule and the user's mute as they are now.
    /// </summary>
    private static WhyPushModel PushOf(FeedRow row, AlertRule? rule, string userId, NotificationStore notifications, RuleMuteStore mutes, TimeProvider time)
    {
        IReadOnlyList<string> states = notifications.StatesOf(row.EventId!, userId);
        if (states.Any(state => state is DeliveryStates.Sent or DeliveryStates.Pending or DeliveryStates.Sending))
        {
            return new WhyPushModel("pushed", row.Pushed ? [] : ["already-pushed-for-track"]);
        }

        if (rule is null)
        {
            return new WhyPushModel("not-sent", ["rule-deleted"]);
        }

        if (!rule.Push)
        {
            return new WhyPushModel("not-sent", ["push-off"]);
        }

        if (states.Contains(DeliveryStates.Skipped))
        {
            return new WhyPushModel("held", [rule.Cooldown is null ? "camera-break" : "cooldown"]);
        }

        List<string> reasons = [];
        if (mutes.IsMuted(userId, rule.Id, time.GetUtcNow()))
        {
            reasons.Add("muted");
        }

        if (reasons.Count == 0)
        {
            reasons.Add("not-opted-in");
        }

        return new WhyPushModel("not-sent", reasons);
    }

    private static IResult ListViews(HttpContext context, FeedViewStore views) =>
        context.SignedInUser() is { } user ? Results.Ok(views.List(user.Id).Select(ViewModel).ToList()) : Problems.NoSession();

    private static async Task<IResult> AddViewAsync(HttpContext context, FeedViewStore views)
    {
        JsonBody.Read<FeedViewRequest> body = await JsonBody.ReadAsync<FeedViewRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        if (context.SignedInUser() is not { } user)
        {
            return Problems.NoSession();
        }

        (string? name, FeedFilter? filter, List<FieldError> errors) = ViewOf(body.Value!);
        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        (FeedView? view, FeedViewRefusal refusal) = views.Add(user.Id, name!, filter!);
        return refusal switch
        {
            FeedViewRefusal.None => Results.Created($"feed-views/{view!.Id}", ViewModel(view)),
            _ => Refused(refusal),
        };
    }

    private static async Task<IResult> UpdateViewAsync(string id, HttpContext context, FeedViewStore views)
    {
        JsonBody.Read<FeedViewRequest> body = await JsonBody.ReadAsync<FeedViewRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        if (context.SignedInUser() is not { } user)
        {
            return Problems.NoSession();
        }

        (string? name, FeedFilter? filter, List<FieldError> errors) = ViewOf(body.Value!);
        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        (FeedView? view, FeedViewRefusal refusal) = views.Update(user.Id, id, name!, filter!);
        return refusal == FeedViewRefusal.None ? Results.Ok(ViewModel(view!)) : Refused(refusal);
    }

    private static IResult DeleteView(string id, HttpContext context, FeedViewStore views)
    {
        if (context.SignedInUser() is not { } user)
        {
            return Problems.NoSession();
        }

        return views.Delete(user.Id, id) ? Results.NoContent() : Problems.Missing("The view");
    }

    private static async Task<IResult> OrderViewsAsync(HttpContext context, FeedViewStore views)
    {
        JsonBody.Read<FeedViewOrderRequest> body = await JsonBody.ReadAsync<FeedViewOrderRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        if (context.SignedInUser() is not { } user)
        {
            return Problems.NoSession();
        }

        if (body.Value!.Ids is not { } ids || !views.Order(user.Id, ids))
        {
            return Problems.Invalid(new FieldError("ids", "Name each of your views once."));
        }

        return Results.Ok(views.List(user.Id).Select(ViewModel).ToList());
    }

    private static IResult Refused(FeedViewRefusal refusal) => refusal switch
    {
        FeedViewRefusal.NotFound => Problems.Missing("The view"),
        FeedViewRefusal.NameTaken => Problems.Invalid(new FieldError("name", "Another of your views has this name.")),
        FeedViewRefusal.TooManyFilters => Problems.Invalid(new FieldError("name", $"You have {Domain.Filters.FilterLimits.MaxPrivatePerUser.ToString(CultureInfo.InvariantCulture)} private filters, the most there may be; a view is one of them.")),
        _ => Problems.Invalid(new FieldError("name", $"At most {FeedViewStore.MaxViews.ToString(CultureInfo.InvariantCulture)} views.")),
    };

    private static (string? Name, FeedFilter? Filter, List<FieldError> Errors) ViewOf(FeedViewRequest request)
    {
        List<FieldError> errors = [];
        string? name = request.Name;
        if (name is null || name.Trim().Length == 0 || name.Length > FeedViewStore.MaxNameLength || name.Trim().Length != name.Length)
        {
            errors.Add(new FieldError("name", $"Must be 1 to {FeedViewStore.MaxNameLength.ToString(CultureInfo.InvariantCulture)} characters, not starting or ending with a space."));
        }

        (FeedFilter? filter, List<FieldError> filterErrors) = FilterOf(request.Filter ?? new FeedFilterModel(null, null, null, null, null, null, null), "filter");
        errors.AddRange(filterErrors);
        return (name, filter, errors);
    }

    /// <summary>A filter as sent in a body, with problems at <paramref name="path"/>.</summary>
    private static (FeedFilter? Filter, List<FieldError> Errors) FilterOf(FeedFilterModel sent, string path)
    {
        List<FieldError> errors = [];
        Pick<string> Strings(RulePickRequest? pick, string at)
        {
            List<string> Of(IReadOnlyList<string?>? values, string list)
            {
                List<string> kept = [];
                for (int i = 0; i < (values?.Count ?? 0); i++)
                {
                    if (values![i] is { Length: > 0 } value && value.Trim().Length == value.Length)
                    {
                        kept.Add(value);
                    }
                    else
                    {
                        errors.Add(new FieldError(string.Create(CultureInfo.InvariantCulture, $"{path}.{at}.{list}[{i}]"), "Must not be empty or start or end with a space."));
                    }
                }

                return kept;
            }

            return new Pick<string>(Of(pick?.Include, "include"), Of(pick?.LeaveOut, "leaveOut"));
        }

        Pick<ZonePick> Zones(ZonesPickRequest? pick)
        {
            List<ZonePick> Of(IReadOnlyList<ZonePickModel?>? values, string list)
            {
                List<ZonePick> kept = [];
                for (int i = 0; i < (values?.Count ?? 0); i++)
                {
                    if (values![i] is { } value)
                    {
                        kept.Add(new ZonePick(value.Name, value.Id));
                    }
                    else
                    {
                        errors.Add(new FieldError(string.Create(CultureInfo.InvariantCulture, $"{path}.zones.{list}[{i}]"), "Name one zone by its name or by its id."));
                    }
                }

                return kept;
            }

            return new Pick<ZonePick>(Of(pick?.Include, "include"), Of(pick?.LeaveOut, "leaveOut"));
        }

        // A cached app of before a project decision sends priority (urgent is critical); the new name wins when both come.
        NoticeLevel? urgency = null;
        if ((sent.Urgency ?? sent.Priority) is { } named && (urgency = FeedFilter.UrgencyOf(named)) is null)
        {
            errors.Add(new FieldError(path + (sent.Urgency is null ? ".priority" : ".urgency"), "Choose normal or critical."));
        }

        var filter = new FeedFilter(
            new RuleConditions(Strings(sent.Cameras, "cameras"), Zones(sent.Zones), Strings(sent.Labels, "labels"), Strings(sent.Sources, "sources"), Strings(sent.Kinds, "kinds")),
            Strings(sent.Rules, "rules"),
            urgency);
        errors.AddRange(FeedFilter.Check(filter).Select(problem => new FieldError(path + "." + problem.Path, problem.Message)));
        return (errors.Count == 0 ? filter : null, errors);
    }

    private static FeedViewModel ViewModel(FeedView view)
    {
        static RulePickRequest Strings(Pick<string> pick) => new([.. pick.Include], [.. pick.LeaveOut]);
        RuleConditions conditions = view.Filter.Conditions;
        return new FeedViewModel(
            view.Id,
            view.Name,
            new FeedFilterModel(
                Strings(conditions.Cameras),
                new ZonesPickRequest([.. conditions.Zones.Include.Select(pick => new ZonePickModel(pick.Name, pick.Id))], [.. conditions.Zones.LeaveOut.Select(pick => new ZonePickModel(pick.Name, pick.Id))]),
                Strings(conditions.Labels),
                Strings(conditions.Sources),
                Strings(conditions.Kinds),
                Strings(view.Filter.Rules),
                FeedFilter.UrgencyName(view.Filter.Urgency)),
            view.Position);
    }
}
