using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// One condition of the filter as re-checked against the event: its place in <c>filter.conditions.all</c>, its kind, and <c>matched</c>,
/// <c>not_matched</c> or <c>counted_at_the_time</c> (a stateful condition: not re-checked). A label's line has the object's score; a zone's,
/// the names of the zones the object entered; an attribute's, the event's value, its probability and word; a sentence's, the best score and word.
/// </summary>
public sealed record ExplainConditionModel(
    int Index,
    string Kind,
    string State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Score,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? ZonesEntered,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Value = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Word = null);

/// <summary>
/// One notice of the event from the notice log: when, whose (<c>mine</c>; the user's name), by which filter at which revision (its name now;
/// null when it is gone), the channel, the level and how it went: its result, what the user's delivery settings did with it (<c>sent</c>,
/// <c>silent</c>, <c>held</c>, <c>paused</c>, <c>no_channel</c>) and, for one held back or that reached no one, why.
/// </summary>
public sealed record ExplainNoticeModel(
    DateTimeOffset At,
    bool Mine,
    string UserName,
    string FilterId,
    string? FilterName,
    int FilterRevision,
    string Channel,
    string Level,
    string Result,
    string Delivery,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExplainReasonModel? Reason);

/// <summary>
/// Why a notice was held back or reached no one, as the box decided it then: <c>break</c> (the camera's break between pushes), <c>own_break</c>
/// (the filter's own break), <c>window</c> (one per trigger and camera in a window), <c>hourly_cap</c>, <c>retry_dropped</c> (no longer wanted
/// when it was tried again), <c>channels_off</c> (every channel of its level off) or <c>not_set_up</c> (no device or address). <c>since</c>:
/// when the push that started a break or the window went. <c>limit</c>: the break or window in seconds, or the hourly cap in notices.
/// </summary>
public sealed record ExplainReasonModel(
    string Code,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Since,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Limit);

/// <summary>
/// "Why is this here?" for one event in one filter, worked out when asked: the filter as the caller may read it, its
/// conditions re-checked against the stored event, whether the filter changed after the event (<c>asItIsNow</c>: checked against the filter as
/// it is now, at <c>revision</c>), the event's notices the caller may read, the event's urgency in this filter (<c>normal</c> or
/// <c>critical</c>) and whether it keeps footage.
/// </summary>
public sealed record ExplainEventModel(
    string EventId,
    FilterModel Filter,
    int Revision,
    bool AsItIsNow,
    IReadOnlyList<ExplainConditionModel> Conditions,
    IReadOnlyList<ExplainNoticeModel> Notices,
    string Urgency,
    bool KeepsFootage);

/// <summary>
/// <c>GET events/{id}/explain?filter=</c>: one event, one filter, nothing new kept per event. The caller must be able to read both the event
/// (its camera) and the filter, or the answer is a 404 alike for each; cameras the caller may not see are never named.
/// </summary>
public static class ExplainEventApi
{
    /// <summary>The most notices one answer lists: an event's notices are one per user, change and channel.</summary>
    public const int MaxNotices = 100;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("events/{id}/explain", Explain)
            .WithName("ExplainEvent").WithTags("Events")
            .WithDescription("Why is this event in this filter: each condition re-checked against the stored event (a stateful one counted at the time), the event's notices the caller may read, and its verdict.")
            .RequireAccess(AccessAction.UseApp)
            .Produces<ExplainEventModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static IResult Explain(
        string id, string? filter, HttpContext context, EventStore events, FilterStore filters, FilterListGroups groups, CameraStore cameras, ZoneStore zones, ObjectStore objects,
        SettingsStore settings, NoticeLogStore notices, VerdictStore verdicts, AccountStore accounts)
    {
        if (string.IsNullOrEmpty(filter))
        {
            return Problems.Invalid(new FieldError("filter", "Name the filter."));
        }

        Principal viewer = context.Principal()!;
        bool admin = viewer.User.Role == Role.Admin;
        if (id.Length > 64 || events.Find(id) is not { } e || !EventsApi.MaySee(viewer, e))
        {
            return Problems.Missing("The event");
        }

        if (filter.Length > 64 || filters.Find(filter) is not { } stored || !(FiltersApi.Usable(stored, viewer.User.Id) || admin))
        {
            return Problems.Missing("The filter");
        }

        // A module's conditions need its feature at view now (permissions layer 1): no plate is explained to a user without plates.
        if (Modules.ModuleGate.ConditionsFeatureRefusal(context, stored.Conditions, reading: true) is { } notViewed)
        {
            return notViewed;
        }

        // Its faces are checked only on a camera whose faces the viewer may read, and its lists only when they may view them.
        (FilterEvent read, FilterContext box) = FilterEvents.Read(e, objects, zones, settings, SmartSearch.FilterVectors.From(context.RequestServices), events: events);
        Filter asRead = Modules.FilterReading.For(context.RequestServices, stored, viewer, cameras);
        IReadOnlyList<ConditionExplained> lines = asRead.Conditions is { } conditions ? FilterExplain.Check(conditions, read, box) : [];
        Dictionary<string, string> zoneNames = box.Zones.ToDictionary(zone => zone.ZoneId, zone => zone.Name, StringComparer.Ordinal);

        Dictionary<string, string?> users = [];
        string? NameOf(string userId)
        {
            if (!users.TryGetValue(userId, out string? name))
            {
                name = accounts.FindUser(userId)?.Name;
                users[userId] = name;
            }

            return name;
        }

        ExplainNoticeModel[] noticed =
        [
            .. notices.ForEvent(e.Id, admin ? null : viewer.User.Id, MaxNotices).Select(row => new ExplainNoticeModel(
                row.At, row.UserId == viewer.User.Id, NameOf(row.UserId) ?? "A removed user", row.FilterId, filters.Find(row.FilterId)?.Name, row.FilterRevision,
                row.Channel, NoticeLevels.Name(row.Level), row.Result, NoticeDeliveries.Name(row.Delivery),
                row.Reason is { } why ? new ExplainReasonModel(why.Code, why.Since, why.Limit) : null)),
        ];

        // The verdict was worked out with every list and face in view. Said to someone from whom one is hidden, a critical one would tell the match
        // the conditions above do not, so it is said only of an event the filter passes as they read it. An admin is hidden nothing, and is told what
        // was decided at the time, whatever the filter asks now.
        StoredVerdict verdict = verdicts.Find(e.Id) ?? StoredVerdict.None;
        bool critical = verdict.Critical.Contains(stored.Id, StringComparer.Ordinal) && (admin || asRead.Passes(read, FilterReader.Admin, box));
        return Results.Ok(new ExplainEventModel(
            e.Id,
            FiltersApi.Model(stored, FiltersApi.ViewingOf(viewer, cameras, zones, groups)),
            stored.Revision,
            stored.Updated > e.StartUtc || noticed.Any(row => row.FilterId == stored.Id && row.FilterRevision != stored.Revision),
            [.. lines.Select(line => new ExplainConditionModel(line.Index, line.Kind, StateName(line.State), line.Score,
                line.ZonesEntered is { } entered ? [.. entered.Select(zone => zoneNames.GetValueOrDefault(zone, "A removed zone"))] : null, line.Value, line.Word))],
            noticed,
            critical ? "critical" : "normal",
            verdict.Verdict.KeepsFootage));
    }

    private static string StateName(ConditionCheck state) => state switch
    {
        ConditionCheck.Matched => "matched",
        ConditionCheck.NotMatched => "not_matched",
        _ => "counted_at_the_time",
    };
}
