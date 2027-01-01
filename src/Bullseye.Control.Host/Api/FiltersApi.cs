using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Autotrack;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// A filter as the routes answer it. <paramref name="Conditions"/> is the stored typed JSON, <c>{"version":1,"all":[…]}</c>, with
/// cameras the reader may not see left out of its camera conditions and counted in <paramref name="HiddenCameras"/>; null when this release cannot
/// read it (it matches nothing). <paramref name="BuiltIn"/> is <c>all_events</c>, <c>detections</c>, <c>system:&lt;trigger&gt;</c> or null.
/// <paramref name="Group"/> (add-only, 2026-11-08): the <see cref="FilterListGroup"/> it is listed under for the reader (<c>system</c>, <c>mine</c>,
/// <c>shared</c>, <c>other</c>, or a group a module added). <paramref name="Module"/> (add-only): the module whose list the filter was made with,
/// by its id; null for a person's filter and for Bullseye's own. Such a filter is renamed and deleted through its list only.
/// <paramref name="Urgency"/> (add-only): the level its notices go at before a user's own nudge, in the list of filters only; null elsewhere.
/// </summary>
public sealed record FilterModel(
    string Id,
    string Name,
    string Visibility,
    string? BuiltIn,
    string? OwnerUserId,
    string? CreatedBy,
    JsonElement? Conditions,
    int Revision,
    DateTimeOffset Created,
    DateTimeOffset Updated,
    int HiddenCameras,
    string? Note = null,
    string? Group = null,
    string? Module = null,
    string? Urgency = null);

/// <summary>
/// One group of the filter lists: its id, the label a drop-down shows over it, its place and, for a module's group, the page its lists are on
/// (<paramref name="Route"/>): a filter of the group is renamed and deleted there.
/// </summary>
public sealed record FilterListGroupModel(string Id, string Label, int Order, string? Route = null);

/// <summary>
/// The filters the user may use, placed ones first in their order, then the rest (system filters last). <paramref name="Others"/>: for an admin,
/// the other users' private filters, listed apart ("admins can list other users' private filters"); left out for anyone else.
/// <paramref name="Groups"/> (add-only, 2026-11-08): every group the lists are drawn under, in their order (order, then id); a list draws
/// only the groups that hold a filter.
/// </summary>
public sealed record FilterListModel(
    IReadOnlyList<FilterModel> Filters,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<FilterModel>? Others,
    IReadOnlyList<FilterListGroupModel>? Groups = null);

/// <summary>
/// A filter as <c>POST filters</c> and <c>PUT filters/{id}</c> take it: a name of 1 to 60 characters, <c>private</c> (the starting value) or
/// <c>public</c> (admins only; a public filter is never made private), and the conditions as typed JSON (left out: every event). A PUT left
/// without visibility keeps it.
/// </summary>
public sealed record FilterRequest(string? Name, string? Visibility, JsonElement? Conditions);

/// <summary>One place in the user's list of filters: the filter, pinned, hidden; <paramref name="Position"/> from 0.</summary>
public sealed record FilterPlaceModel(string FilterId, int Position, bool Pinned, bool Hidden);

/// <summary>One place as sent.</summary>
public sealed record FilterPlaceRequest(string? FilterId, bool? Pinned, bool? Hidden);

/// <summary>The user's places, in the order wanted; a usable filter left out loses its place.</summary>
public sealed record FilterPlacesRequest(IReadOnlyList<FilterPlaceRequest?>? Places);

/// <summary>
/// One event the preview found: the event, its camera (null for the box's own), when, its source and kind, its object's label and zones.
/// <paramref name="End"/> is when it ended, left out while it goes on; <paramref name="PreRollMs"/> and <paramref name="PostRollMs"/> are the
/// camera's effective pre-roll and post-roll, the clip window the event player shows round it, left out for an event of no camera.
/// </summary>
public sealed record FilterPreviewRowModel(
    string EventId,
    string? CameraId,
    DateTimeOffset At,
    string Source,
    string Kind,
    string? ObjectId,
    string? Label,
    IReadOnlyList<string> Zones,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? End = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? PreRollMs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? PostRollMs = null);

/// <summary>A draft's preview (<c>POST filters/preview</c>): the conditions as the editor holds them, before a save (left out: every event).</summary>
public sealed record FilterPreviewRequest(JsonElement? Conditions);

/// <summary>"Would have matched <paramref name="Count"/> times in the last 24 h" ("at least" when <paramref name="Capped"/>), on cameras the reader sees, and the newest rows.</summary>
public sealed record FilterPreviewModel(int Count, bool Capped, IReadOnlyList<FilterPreviewRowModel> Rows);

/// <summary>
/// A subscription. <paramref name="Channels"/>: its own, a visible override (<c>push</c>, <c>email</c>, or a channel added
/// later); empty while <paramref name="FollowsLevel"/>, when the channels the user's Settings give its level apply. <paramref name="Level"/>: <c>normal</c>,
/// <c>important</c>, <c>critical</c>. <paramref name="BreakSeconds"/> null is the camera's break. <paramref name="QuietHours"/> is deprecated,
/// kept readable for one release: the quiet hours stored before the delivery settings (<c>notifications/delivery</c>) took them over, read by
/// nothing that sends; a write takes it and ignores it. <paramref name="SetBy"/>: <c>self</c> or
/// <c>admin</c>. <paramref name="Policy"/>: <c>may_leave</c> or <c>mandatory</c> (no route sets it). <paramref name="MayLeave"/>: its user may delete it.
/// </summary>
public sealed record SubscriptionModel(
    string Id,
    string UserId,
    string FilterId,
    IReadOnlyList<string> Channels,
    string Level,
    int? BreakSeconds,
    IReadOnlyList<string>? QuietHours,
    string SetBy,
    string? SetByUserId,
    string Policy,
    DateTimeOffset? PausedUntil,
    bool MayLeave,
    bool FollowsLevel)
{
    /// <summary>
    /// The user's nudge of the filter's urgency: 0 follows it, 1 one level louder, -1 one level quieter (±2 only as the
    /// migration kept a level). <see cref="Level"/> is the level it goes at: <see cref="Urgency"/> moved by it.
    /// </summary>
    public int Nudge { get; init; }

    /// <summary>
    /// True when <see cref="Nudge"/> keeps a level from before (the migration's, or an older app's): it goes as that level went. False: the user's own,
    /// and a quieter one under a critical filter keeps the critical guarantee (owner to confirm).
    /// </summary>
    public bool NudgeKept { get; init; }

    /// <summary>The filter's urgency now: <c>normal</c>, <c>important</c> or <c>critical</c>.</summary>
    public string Urgency { get; init; } = "normal";
}

/// <summary>My subscription to a filter, null when I have none, and the filter's urgency now, which a new one follows.</summary>
public sealed record MySubscriptionModel(SubscriptionModel? Subscription)
{
    public string Urgency { get; init; } = "normal";
}

/// <summary>
/// <c>GET filters/notifying?camera=</c>: the ids of the filters I may use that can notify about the camera, in the list's order.
/// <paramref name="Others"/>: for an admin, by filter id, how many other people are subscribed (a filter none is left out); left out for
/// anyone else.
/// </summary>
public sealed record CameraFiltersModel(
    string CameraId,
    IReadOnlyList<string> FilterIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, int>? Others)
{
    /// <summary>False when I left the camera out of the cameras I want to hear about: then none of them notifies me about it.</summary>
    public bool Heard { get; init; } = true;
}

/// <summary>
/// One listed filter in <c>GET filters/summary</c> (add-only): its rules (the list's badges), whether it notifies me (the bell), and
/// how many events passed it in the last 24 h, <paramref name="Capped"/> past <c>SummaryCountCap</c>. <paramref name="Count"/> is null for a
/// filter whose events the reader may not read (a module's condition without its feature), which the feed and the preview refuse.
/// </summary>
public sealed record FilterSummaryModel(string FilterId, int? Count, bool Capped, bool NotifiesMe, IReadOnlyList<FilterRuleBadge> Rules)
{
    /// <summary>Its audience is everyone, people added later included (the list's people mark).</summary>
    public bool NotifiesEveryone { get; init; }
}

/// <summary>
/// What the list's badges need of one rule, for any reader: its kind, on or off and until when, and a priority's level (null for other kinds).
/// Never its params as stored, who made it or when: <c>GET filters/{id}/rules</c> is for administrators.
/// </summary>
public sealed record FilterRuleBadge(string Kind, bool On, DateTimeOffset? OffUntil, string? Level);

/// <summary>My subscription as sent: channels (null or left out: the level's in my Settings; a list: an override, at least one), nudge (-1, 0 or 1 of the filter's urgency; left out: kept, or 0 for a new one; an older app's level is taken as the nudge that keeps it), the break (null: the camera's), quiet hours, a pause.</summary>
public sealed record SubscriptionRequest(IReadOnlyList<string?>? Channels, string? Level, int? BreakSeconds, IReadOnlyList<string?>? QuietHours, DateTimeOffset? PausedUntil, int? Nudge = null);

/// <summary>
/// A public filter's audience: <c>everyone</c>, users made later included, given the admin's subscription at
/// <paramref name="Channels"/> and <paramref name="Level"/>; or <c>chosen</c>, the subscriptions as they stand (both left out).
/// </summary>
public sealed record FilterAudienceModel(string Audience, IReadOnlyList<string>? Channels, string? Level)
{
    /// <summary>The nudge of the filter's urgency people added later get; null: an audience from before, at <see cref="Level"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Nudge { get; init; }
}

/// <summary>An audience as sent: <c>everyone</c> with its channels (at least one) and level (left out: normal), or <c>chosen</c>.</summary>
public sealed record FilterAudienceRequest(string? Audience, IReadOnlyList<string?>? Channels, string? Level, int? Nudge = null);

/// <summary>An admin's subscription for a user (<c>POST subscriptions</c>): who, which filter, and as <see cref="SubscriptionRequest"/>; <paramref name="Policy"/> only <c>may_leave</c>.</summary>
public sealed record AdminSubscriptionRequest(
    string? UserId, string? FilterId, IReadOnlyList<string?>? Channels, string? Level, int? BreakSeconds, IReadOnlyList<string?>? QuietHours, string? Policy, int? Nudge = null);

/// <summary>
/// A rule on a filter. <paramref name="Kind"/>: <c>urgency</c> (params <c>{"level":"normal"|"important"|"critical"}</c>;
/// an older app's <c>priority</c> with <c>normal</c> or <c>urgent</c> is taken as it) or
/// <c>keep_footage</c> (no params), <c>ptz_autotrack</c> (params <c>{"camera_id"}</c>: a PTZ camera the filter covers follows what it matches there),
/// or a later kind this release keeps and does not act on (params null). <paramref name="On"/>, and off until
/// <paramref name="OffUntil"/> when given. <paramref name="MadeByUserId"/> null: made by the migration ("System").
/// </summary>
public sealed record FilterRuleModel(string Id, string FilterId, string Kind, JsonElement? Params, bool On, DateTimeOffset? OffUntil, string? MadeByUserId, DateTimeOffset Created, DateTimeOffset Updated);

/// <summary>A filter that may start a PTZ camera's follows: a public filter covering the camera.</summary>
public sealed record AutotrackRuleChoice(string FilterId, string Name);

/// <summary>
/// Which filter starts a PTZ camera's follows: its <c>ptz_autotrack</c> rule's filter, id and rule (nulls when none), whether the rule is on, and the
/// filters that may; or <see cref="Everything"/>, the camera following any object of its own with no filter.
/// </summary>
public sealed record CameraFollowRuleModel(string? FilterId, string? FilterName, string? RuleId, bool On, IReadOnlyList<AutotrackRuleChoice> Filters)
{
    /// <summary>False when the rule's filter was edited so that it leaves the camera out: the rule starts nothing there until the filter or the choice changes.</summary>
    public bool Covers { get; init; } = true;

    /// <summary>A follow ended and the camera is not back at its return point (home, or its return preset), so the rule starts nothing until it is.</summary>
    public bool WaitingForReturn { get; init; }

    /// <summary>
    /// The camera follows everything it detects, with no filter (<c>autotrack.follow_everything</c>): the filter and rule are then null.
    /// </summary>
    public bool Everything { get; init; }
}

/// <summary>
/// What is to start the camera's follows: a filter by its id, Everything (<paramref name="Everything"/> true, no filter), or neither for Off. One select:
/// Everything and a filter together are refused.
/// </summary>
public sealed record CameraFollowRuleRequest(string? FilterId, bool? Everything = null);

/// <summary>A new rule: its kind and params (without the version).</summary>
public sealed record FilterRuleRequest(string? Kind, JsonElement? Params);

/// <summary>A rule changed: params (its kind's), on or off, off until a moment; what is left out is kept, but <paramref name="OffUntil"/>, which ends when left out.</summary>
public sealed record FilterRuleChangeRequest(JsonElement? Params, bool? On, DateTimeOffset? OffUntil);

/// <summary>One notice by one channel: when, to whom, by which subscription and filter at which revision, about which event, and how it went. <c>delivery</c>: what the user's delivery settings did with it, <c>sent</c>, <c>silent</c> (quiet hours, important), <c>held</c> (quiet hours, normal: not sent) or <c>paused</c> (pause all: not sent).</summary>
public sealed record NoticeLogModel(
    string Id, DateTimeOffset At, string UserId, string SubscriptionId, string FilterId, int FilterRevision, string EventId, string Phase, string Trigger,
    string Channel, string Level, string Result, string Delivery);

/// <summary>A page of the notice log, newest first; <paramref name="Next"/> is the id to give as <c>before</c>, left out at the end.</summary>
public sealed record NoticeLogPageModel(IReadOnlyList<NoticeLogModel> Items, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Next);

/// <summary>
/// The filters: one entity for the feed, Search, the timeline and notifications.
/// <list type="bullet">
/// <item><c>filters</c>, <c>filters/{id}</c>, <c>filters/{id}/preview</c>, <c>filters/places</c>, <c>filters/{id}/subscription</c>,
/// <c>notice-log</c>: anyone signed in, for what they may use. A private filter is its owner's; an admin may read others' (never write them). A
/// public filter is made, changed and deleted by admins only. Built-ins are never changed or deleted.</item>
/// <item><c>subscriptions</c> (others' subscriptions) and <c>filters/{id}/rules</c>: admins.</item>
/// </list>
/// Every write of a filter, of a rule, and of a subscription an admin sets for someone else is audited (as <c>filter_changed</c>, <c>filter_rule_changed</c> or <c>subscription_changed</c>, the
/// filters' target being the filter's id) and logged.
/// </summary>
public static class FiltersApi
{
    /// <summary>The list's summary counts at most this many filters (the placed and shown ones first): one read for the left column, bounded.</summary>
    public const int SummaryMaxFilters = 40;

    /// <summary>A filter of 32 conditions of 64 entries each fits well within this.</summary>
    public const int MaxBodyBytes = 256 * 1024;

    /// <summary>How far back the preview looks: the rule preview's window.</summary>
    public static TimeSpan PreviewWindow => RulePreview.Window;

    /// <summary>The longest break a subscription takes, in seconds: <c>notifications.break_time</c>'s range.</summary>
    public const int MaxBreakSeconds = 3600;

    public const int DefaultLogLimit = 50;
    public const int MaxLogLimit = 200;

    private static readonly System.Security.Cryptography.RandomNumberGenerator Random = System.Security.Cryptography.RandomNumberGenerator.Create();

    /// <summary>The channels a subscription may name: push, e-mail and every channel the box registers.</summary>
    private static HashSet<string> AllowedChannels(IEnumerable<INotificationChannel> registered) =>
        new(["push", "email", .. registered.Select(channel => channel.Name)], StringComparer.Ordinal);

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("filters", List)
            .WithName("ListFilters").WithTags("Filters")
            .RequireAccess(AccessAction.UseApp)
            .Produces<FilterListModel>();

        api.MapPost("filters", CreateAsync)
            .WithName("CreateFilter").WithTags("Filters")
            .RequireAccess(AccessAction.UseApp)
            .TakesJson<FilterRequest>()
            .Produces<FilterModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Before "filters/{id}", so "places" is never taken for an id.
        api.MapGet("filters/summary", Summary)
            .WithName("FilterSummary").WithTags("Filters")
            .WithDescription($"My listed filters (at most {SummaryMaxFilters}, placed and shown first, built-ins included, system ones never): each one's rules, whether it notifies me, and its count in the last 24 h (capped). One read for the list.")
            .RequireAccess(AccessAction.UseApp)
            .Produces<IReadOnlyList<FilterSummaryModel>>()
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        api.MapGet("filters/notifying", Notifying)
            .WithName("FiltersNotifyingAboutCamera").WithTags("Filters")
            .WithDescription("The filters I may use that can notify about one camera (`camera=`), as the dispatcher lets notices through: a system filter by its trigger (camera offline and back online, never the box-wide ones), any other by its camera conditions, an OR group's included. For an admin, how many other people each one notifies. 404 for a camera out of my scope.")
            .RequireAccess(AccessAction.UseApp)
            .Produces<CameraFiltersModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("filters/places", Places)
            .WithName("ListFilterPlaces").WithTags("Filters")
            .RequireAccess(AccessAction.UseApp)
            .Produces<IReadOnlyList<FilterPlaceModel>>();

        api.MapPut("filters/places", PutPlacesAsync)
            .WithName("PutFilterPlaces").WithTags("Filters")
            .RequireAccess(AccessAction.UseApp)
            .TakesJson<FilterPlacesRequest>()
            .Produces<IReadOnlyList<FilterPlaceModel>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapPost("filters/preview", PreviewDraftAsync)
            .WithName("PreviewFilterDraft").WithTags("Filters")
            .RequireAccess(AccessAction.UseApp)
            .TakesJson<FilterPreviewRequest>()
            .Produces<FilterPreviewModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        api.MapGet("filters/{id}", Get)
            .WithName("GetFilter").WithTags("Filters")
            .RequireAccess(AccessAction.UseApp)
            .Produces<FilterModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPut("filters/{id}", UpdateAsync)
            .WithName("UpdateFilter").WithTags("Filters")
            .RequireAccess(AccessAction.UseApp)
            .TakesJson<FilterRequest>()
            .Produces<FilterModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapDelete("filters/{id}", Delete)
            .WithName("DeleteFilter").WithTags("Filters")
            .RequireAccess(AccessAction.UseApp)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        api.MapGet("filters/{id}/preview", PreviewAsync)
            .WithName("PreviewFilter").WithTags("Filters")
            .RequireAccess(AccessAction.UseApp)
            .Produces<FilterPreviewModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        api.MapGet("filters/{id}/subscription", MySubscription)
            .WithName("GetMyFilterSubscription").WithTags("Filters")
            .RequireAccess(AccessAction.UseApp)
            .Produces<MySubscriptionModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPut("filters/{id}/subscription", PutMySubscriptionAsync)
            .WithName("PutMyFilterSubscription").WithTags("Filters")
            .RequireAccess(AccessAction.UseApp)
            .TakesJson<SubscriptionRequest>()
            .Produces<SubscriptionModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapDelete("filters/{id}/subscription", LeaveMySubscription)
            .WithName("DeleteMyFilterSubscription").WithTags("Filters")
            .RequireAccess(AccessAction.UseApp)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("subscriptions/mine", MySubscriptions)
            .WithName("MySubscriptions").WithTags("Filters")
            .WithDescription("Every subscription of the signed-in user, on the filters they may use.")
            .RequireAccess(AccessAction.UseApp)
            .Produces<IReadOnlyList<SubscriptionModel>>();

        api.MapGet("subscriptions", ListSubscriptions)
            .WithName("ListSubscriptions").WithTags("Filters")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<IReadOnlyList<SubscriptionModel>>();

        api.MapPost("subscriptions", PutSubscriptionAsync)
            .WithName("PutSubscription").WithTags("Filters")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .TakesJson<AdminSubscriptionRequest>()
            .Produces<SubscriptionModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("filters/{id}/audience", GetAudience)
            .WithName("GetFilterAudience").WithTags("Filters")
            .WithDescription("A public filter's audience: everyone (people added later included) at its channels and level, or the chosen users.")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<FilterAudienceModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPut("filters/{id}/audience", PutAudienceAsync)
            .WithName("PutFilterAudience").WithTags("Filters")
            .WithDescription("Sets a public filter's audience. Everyone: every user but the setter and those who left it gets the admin's subscription now, and each user made later too. Chosen: the subscriptions stay as they are.")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .TakesJson<FilterAudienceRequest>()
            .Produces<FilterAudienceModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapDelete("subscriptions/{id}", DeleteSubscription)
            .WithName("DeleteSubscription").WithTags("Filters")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("devices/{id}/ptz/follow/rule", CameraFollowRule)
            .WithName("GetDevicePtzFollowRule").WithTags("PTZ")
            .WithDescription("For administrators: which filter starts this PTZ camera's follows (its ptz_autotrack rule; none when no filter does), and the public filters that cover the camera, any of which may.")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<CameraFollowRuleModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPut("devices/{id}/ptz/follow/rule", SetCameraFollowRuleAsync)
            .WithName("SetDevicePtzFollowRule").WithTags("PTZ")
            .WithDescription("For administrators: the filter that starts this camera's follows, or null for none. It writes the same ptz_autotrack rule on that filter that filters/{id}/rules does, and removes the camera's rule from any other filter; audited as a rule change. 422 in plain words when the filter does not cover the camera or the camera may not follow; 409 rule-exists when that filter starts another camera's follows.")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .TakesJson<CameraFollowRuleRequest>()
            .Produces<CameraFollowRuleModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("filters/{id}/rules", ListRules)
            .WithName("ListFilterRules").WithTags("Filters")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<IReadOnlyList<FilterRuleModel>>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("filters/{id}/rules", AddRuleAsync)
            .WithName("AddFilterRule").WithTags("Filters")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .TakesJson<FilterRuleRequest>()
            .Produces<FilterRuleModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapPut("filters/{id}/rules/{ruleId}", ChangeRuleAsync)
            .WithName("ChangeFilterRule").WithTags("Filters")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .TakesJson<FilterRuleChangeRequest>()
            .Produces<FilterRuleModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapDelete("filters/{id}/rules/{ruleId}", RemoveRule)
            .WithName("RemoveFilterRule").WithTags("Filters")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("notice-log", NoticeLog)
            .WithName("ListNoticeLog").WithTags("Filters")
            .RequireAccess(AccessAction.UseApp)
            .Produces<NoticeLogPageModel>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    /// <summary>
    /// Whose eyes a filter is read through: the cameras whose events the user may see (an admin: every one and every event about none), and,
    /// for anyone else, the box-wide events everyone sees, as the event list and the feed read them (<see cref="FeedApi"/>).
    /// </summary>
    internal static FilterReader ReaderOf(Principal viewer, CameraStore cameras) =>
        viewer.User.Role == Role.Admin
            ? FilterReader.Admin
            : new FilterReader(FeedApi.CamerasOf(viewer, cameras), false, [(EventSources.System, SystemEventKinds.RecorderUnreachable), (EventSources.System, SystemEventKinds.BullseyeOffline), (EventSources.System, SystemEventKinds.ModeChanged)]);

    /// <summary>
    /// The saved filter a feed or Search request names (<c>filter=</c>), as its query form over the alias <c>sf</c>: null with no problem when none
    /// is named; a 404 when the user may not use it; the 403 of <see cref="Modules.ModuleGate.ConditionsFeatureRefusal"/> when it holds a module's
    /// condition (a plate's text) whose feature the user does not view now (permissions layer 1: a filter saved before a user lost
    /// plates, or a shared one, reads no plates for them). What it names is cut to what is theirs instead (<see cref="Modules.FilterReading"/>).
    /// </summary>
    internal static (FilterClause? Clause, IResult? Problem) Saved(string? id, HttpContext context, Principal viewer, FilterStore filters, CameraStore cameras, ZoneStore zones, SettingsStore settings)
    {
        if (string.IsNullOrEmpty(id))
        {
            return (null, null);
        }

        if (id.Length > 64 || filters.Find(id) is not { } filter || !Usable(filter, viewer.User.Id))
        {
            return (null, Problems.Missing("The filter"));
        }

        if (Modules.ModuleGate.ConditionsFeatureRefusal(context, filter.Conditions, Modules.ConditionUse.Read) is { } notViewed)
        {
            return (null, notViewed);
        }

        // What it names only as far as the viewer may read it.
        filter = Modules.FilterReading.For(context.RequestServices, filter, viewer, cameras);
        return (FilterClause.Of(filter, ReaderOf(viewer, cameras), FilterEvents.Box(cameras, zones, settings, SmartSearch.FilterVectors.From(context.RequestServices)), "sf", "$sf"), null);
    }

    internal static bool Usable(Filter filter, string userId) => filter.OwnerUserId is null || filter.OwnerUserId == userId;

    private static bool IsSystem(Filter filter) => filter.BuiltIn?.StartsWith(BuiltInFilters.SystemPrefix, StringComparison.Ordinal) == true;

    private static IResult List(HttpContext context, FilterStore filters, FilterListGroups groups, CameraStore cameras, ZoneStore zones)
    {
        Principal viewer = context.Principal()!;
        Viewing reader = ViewingOf(viewer, cameras, zones, groups);
        Dictionary<string, int> placed = filters.Places(viewer.User.Id).ToDictionary(place => place.FilterId, place => place.Position, StringComparer.Ordinal);
        IEnumerable<Filter> usable = filters.Usable(viewer.User.Id).Shown(context.RequestServices)
            .OrderBy(filter => placed.TryGetValue(filter.Id, out int position) ? 0 : IsSystem(filter) ? 2 : 1)
            .ThenBy(filter => placed.TryGetValue(filter.Id, out int position) ? position : 0);
        IReadOnlyList<FilterRule> rules = context.RequestServices.GetRequiredService<FilterRuleStore>().All();
        FilterModel Listed(Filter filter) => Model(filter, reader) with { Urgency = NoticeLevels.Name(FilterRuleReader.UrgencyOf(rules, filter.Id)) };
        IReadOnlyList<FilterModel>? others = viewer.User.Role == Role.Admin ? [.. filters.OthersPrivate(viewer.User.Id).Select(Listed)] : null;
        return Results.Ok(new FilterListModel(
            [.. usable.Select(Listed)],
            others,
            [.. groups.Shown(context.RequestServices).Select(group => new FilterListGroupModel(group.Id, group.Label, group.Order, group.Route))]));
    }

    /// <summary>
    /// The filters I may use that can notify about the camera (<see cref="CameraNoticeReach"/>), in the list's order; for an admin, how many
    /// other people's subscriptions each one has. A camera out of my scope is not found, as it is everywhere else.
    /// </summary>
    private static IResult Notifying(
        string? camera, HttpContext context, FilterStore filters, SubscriptionStore subscriptions, CameraStore cameras, ZoneStore zones,
        AlertRuleStore alertRules, NotificationStore notifications)
    {
        Principal viewer = context.Principal()!;
        FilterReader reader = ReaderOf(viewer, cameras);
        if (string.IsNullOrEmpty(camera) || cameras.Find(camera) is null || reader.Cameras is { } seen && !seen.Contains(camera, StringComparer.Ordinal))
        {
            return Problems.Missing("The camera");
        }

        FilterZone[] cameraZones = [.. zones.List(camera).Select(zone => new FilterZone(camera, zone.Id, zone.Name))];
        HashSet<string> silent = alertRules.List().Where(rule => rule.Builtin is null && !rule.Push).Select(rule => rule.Id).ToHashSet(StringComparer.Ordinal);
        bool Reaches(Filter filter) => CameraNoticeReach.MayNotifyAbout(filter, camera, cameraZones, silent.Contains(filter.Id));

        string[] ids = [.. filters.Usable(viewer.User.Id).Shown(context.RequestServices).Where(Reaches).Select(filter => filter.Id)];
        Dictionary<string, int>? others = null;
        if (viewer.User.Role == Role.Admin)
        {
            // Over every filter that reaches the camera, whether or not I hear about it myself.
            HashSet<string> reaching = [.. filters.All().Shown(context.RequestServices).Where(Reaches).Select(filter => filter.Id)];
            others = subscriptions.List(null, null)
                .Where(one => one.UserId != viewer.User.Id && reaching.Contains(one.FilterId))
                .GroupBy(one => one.FilterId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        }

        // A camera left out of the ones I want to hear about tells me nothing, as the dispatcher's MayTell has it: said, the rows still listed.
        return Results.Ok(new CameraFiltersModel(camera, ids, others) { Heard = notifications.Cameras(viewer.User.Id).Contains(camera) });
    }

    private static IResult Get(string id, HttpContext context, FilterStore filters, FilterListGroups groups, CameraStore cameras, ZoneStore zones)
    {
        Principal viewer = context.Principal()!;
        return filters.Find(id) is { } filter && (Usable(filter, viewer.User.Id) || viewer.User.Role == Role.Admin)
            ? Results.Ok(Model(filter, ViewingOf(viewer, cameras, zones, groups)))
            : Problems.Missing("The filter");
    }

    private static async Task<IResult> CreateAsync(HttpContext context, FilterStore filters, FilterListGroups groups, CameraStore cameras, ZoneStore zones, ILoggerFactory loggers)
    {
        JsonBody.Read<FilterRequest> body = await JsonBody.ReadAsync<FilterRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        Principal viewer = context.Principal()!;
        bool textModelMissing = await ReadSentencesAsync(context, body.Value!).ConfigureAwait(false);
        (string? name, FilterVisibility? visibility, FilterConditions? conditions, List<FieldError> errors) = Draft(body.Value!, FilterVisibility.Private, TextReadOf(context), textModelMissing);
        // A module's conditions need its feature at view (permissions layer 1).
        if (errors.Count == 0 && Modules.ModuleGate.ConditionsFeatureRefusal(context, conditions, Modules.ConditionUse.Written) is { } notViewed)
        {
            return notViewed;
        }

        // Someone or something known is written only by who is shown it, answered as a made-up id otherwise; asked first, as a module that is
        // off is named, and that would tell whose it is.
        if (errors.Count == 0 && Modules.FilterReading.Of(context.RequestServices).Unshown(conditions, viewer, cameras, "conditions") is { } unshown)
        {
            errors.Add(unshown);
        }

        if (errors.Count == 0 && Modules.ModuleGate.ConditionsRefusal(context.RequestServices, conditions) is { } off)
        {
            errors.Add(off);
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        if (visibility == FilterVisibility.Public && viewer.User.Role != Role.Admin)
        {
            return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "Only an admin makes a filter public");
        }

        (Filter? made, FilterRefusal refusal, int count) = visibility == FilterVisibility.Public
            ? WithCount(filters.AddPublic(viewer.User.Id, name!, conditions!))
            : filters.AddPrivate(viewer.User.Id, name!, conditions!);
        if (Refused(refusal, count) is { } refused)
        {
            return refused;
        }

        Audit(context, loggers, made!, "created");
        return Results.Created($"filters/{made!.Id}", Model(made, ViewingOf(viewer, cameras, zones, groups)));
    }

    /// <summary>
    /// Why a filter that asks who was seen (<c>identity_match</c>, <c>unknown_face</c>) takes no rule: a rule acts for everyone on the
    /// detection, not on the read that named it, so it would never act, and what it marks would reach people who may not see who it was. Its
    /// notices still go, per person (rules on such filters wait until they read it per viewer).
    /// </summary>
    internal const string WhoRulesWords =
        "A rule for everyone cannot yet act on a filter that asks who was seen, by name or as an unknown face. Everyone the filter tells is still told; only those who may see who it was get the name.";

    /// <summary>The 422 of a rule on a filter that asks who was seen, at <paramref name="field"/>; null for any other filter.</summary>
    private static IResult? WhoRuleRefusal(FilterConditions? conditions, string field) =>
        conditions is not null && FilterScope.AsksWho(conditions.All) ? Problems.Invalid(new FieldError(field, WhoRulesWords)) : null;

    private static (Filter? Filter, FilterRefusal Refusal, int Count) WithCount((Filter? Filter, FilterRefusal Refusal) written) => (written.Filter, written.Refusal, 0);

    private static async Task<IResult> UpdateAsync(
        string id, HttpContext context, FilterStore filters, FilterListGroups groups, FilterRuleStore rules, AlertRuleStore alertRules, FeedViewStore views, FilterPaths paths,
        CameraStore cameras, ZoneStore zones, SettingsStore settings, ILoggerFactory loggers)
    {
        JsonBody.Read<FilterRequest> body = await JsonBody.ReadAsync<FilterRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        Principal viewer = context.Principal()!;
        if (filters.Find(id) is not { } stored || !(Usable(stored, viewer.User.Id) || viewer.User.Role == Role.Admin))
        {
            return Problems.Missing("The filter");
        }

        if (stored.BuiltIn is not null)
        {
            return BuiltIn();
        }

        if (MayNotWrite(stored, viewer) is { } refused)
        {
            return refused;
        }

        if (OldRouteOwns(stored, alertRules, views, paths) is { } owned)
        {
            return owned;
        }

        IReadOnlyList<string> kept = Modules.ModuleGate.NamedIn(stored.Conditions);
        bool textModelMissing = await ReadSentencesAsync(context, body.Value!, kept).ConfigureAwait(false);
        (string? name, FilterVisibility? visibility, FilterConditions? conditions, List<FieldError> errors) = Draft(body.Value!, stored.Visibility, TextReadOf(context), textModelMissing);
        // Conditions left out keep the stored ones (add-only): a rename never turns a filter into every event.
        bool keepConditions = body.Value!.Conditions is not { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) };
        if (keepConditions)
        {
            conditions = null;
        }

        if (errors.Count == 0 && visibility == FilterVisibility.Public && stored.Visibility == FilterVisibility.Private && viewer.User.Role != Role.Admin)
        {
            return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "Only an admin makes a filter public");
        }

        // A condition a module adds is accepted only while the module is on; the stored ones kept by a rename are not asked.
        // A module's conditions need its feature at view (permissions layer 1). What the stored filter names already is not asked again:
        // one that is deleted, hidden from the writer or of a module that is off must not keep them from the rest.
        if (errors.Count == 0 && Modules.ModuleGate.ConditionsFeatureRefusal(context, conditions, Modules.ConditionUse.Written, kept) is { } notViewed)
        {
            return notViewed;
        }

        if (errors.Count == 0 && Modules.FilterReading.Of(context.RequestServices).Unshown(conditions, viewer, cameras, "conditions", kept) is { } unshown)
        {
            errors.Add(unshown);
        }

        if (errors.Count == 0 && Modules.ModuleGate.ConditionsRefusal(context.RequestServices, conditions, kept) is { } off)
        {
            errors.Add(off);
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        // A filter with a rule takes no condition on who was seen (WhoRuleRefusal): its rule would never act on that. The check and the write hold the
        // rules routes' gate (FollowChoice), as adding a rule does, so such a condition and a rule written at once never both pass.
        bool asksWho = conditions is not null && FilterScope.AsksWho(conditions.All);
        if (asksWho)
        {
            await Autotrack.AutotrackApi.FollowChoice.WaitAsync(context.RequestAborted).ConfigureAwait(false);
        }

        Filter? changed;
        FilterRefusal refusal;
        FieldError? full = null;
        try
        {
            if (asksWho && rules.Of(id).Count > 0)
            {
                return Problems.Invalid(new FieldError("conditions", WhoRulesWords));
            }

            // Only an admin writes a public filter or makes one public, and an owner their own private one: neither reads it cut (Model), so a
            // save never widens a filter by cameras or zones its writer could not see.
            string? owner = visibility == FilterVisibility.Public ? null : stored.OwnerUserId;
            (changed, refusal) = filters.Change(id, name!, conditions, visibility!.Value,
                DwellGuard(id, owner, conditions ?? stored.Conditions, FilterEvents.Box(cameras, zones, settings), becomesLive: false, error => full = error));
        }
        finally
        {
            if (asksWho)
            {
                Autotrack.AutotrackApi.FollowChoice.Release();
            }
        }

        if (full is not null)
        {
            return Problems.Invalid(full);
        }

        if (Refused(refusal, 0) is { } refusedWrite)
        {
            return refusedWrite;
        }

        Audit(context, loggers, changed!, "changed");
        return Results.Ok(Model(changed!, ViewingOf(viewer, cameras, zones, groups)));
    }

    private static IResult Delete(string id, HttpContext context, FilterStore filters, AlertRuleStore alertRules, FeedViewStore views, FilterPaths paths, ILoggerFactory loggers)
    {
        Principal viewer = context.Principal()!;
        if (filters.Find(id) is not { } stored || !(Usable(stored, viewer.User.Id) || viewer.User.Role == Role.Admin))
        {
            return Problems.Missing("The filter");
        }

        if (stored.BuiltIn is not null)
        {
            return BuiltIn();
        }

        if (MayNotWrite(stored, viewer) is { } refused)
        {
            return refused;
        }

        if (OldRouteOwns(stored, alertRules, views, paths) is { } owned)
        {
            return owned;
        }

        if (Refused(filters.Remove(id), 0) is { } refusedWrite)
        {
            return refusedWrite;
        }

        Audit(context, loggers, stored, "deleted");
        return Results.NoContent();
    }

    private static Task<IResult> PreviewAsync(string id, HttpContext context, FilterStore filters, FilterQuery query, FilterPreviewGate gate, CameraStore cameras,
        ZoneStore zones, SettingsStore settings, TimeProvider time, ILoggerFactory loggers)
    {
        Principal viewer = context.Principal()!;
        if (filters.Find(id) is not { } filter || !Usable(filter, viewer.User.Id))
        {
            return Task.FromResult(Problems.Missing("The filter"));
        }

        // A module's conditions need its feature at view now (permissions layer 1); its faces are read through the viewer's own access.
        if (Modules.ModuleGate.ConditionsFeatureRefusal(context, filter.Conditions, Modules.ConditionUse.Read) is { } notViewed)
        {
            return Task.FromResult(notViewed);
        }

        return RunPreviewAsync(filter, context, viewer, query, gate, cameras, zones, settings, time, loggers);
    }

    /// <summary>The editor's preview before a save (E2): the conditions as sent, read as a saved filter's are, through the reader's scope.</summary>
    private static async Task<IResult> PreviewDraftAsync(HttpContext context, FilterQuery query, FilterPreviewGate gate, CameraStore cameras, ZoneStore zones,
        SettingsStore settings, TimeProvider time, ILoggerFactory loggers)
    {
        JsonBody.Read<FilterPreviewRequest> body = await JsonBody.ReadAsync<FilterPreviewRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        // A draft need not be named yet; its conditions are checked as a save's are.
        (_, _, FilterConditions? conditions, List<FieldError> errors) = Draft(new FilterRequest("Draft", null, body.Value!.Conditions), FilterVisibility.Private);
        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        // Read as the saved filter would be, so one keeping a list or a person its writer lost is still previewed while they change the rest.
        if (Modules.ModuleGate.ConditionsFeatureRefusal(context, conditions, Modules.ConditionUse.Read) is { } notViewed)
        {
            return notViewed;
        }

        Principal viewer = context.Principal()!;
        DateTimeOffset now = time.GetUtcNow();
        var draft = new Filter("draft", "Draft", viewer.User.Id, FilterVisibility.Private, null, conditions, 1, viewer.User.Id, now, now);
        return await RunPreviewAsync(draft, context, viewer, query, gate, cameras, zones, settings, time, loggers).ConfigureAwait(false);
    }

    /// <summary>
    /// A preview, saved or draft, through the box's <see cref="FilterPreviewGate"/>: at most two at once; one more waits briefly, then is asked to
    /// come back (429 with <c>Retry-After</c>). A request that closes stops its statement.
    /// </summary>
    private static async Task<IResult> RunPreviewAsync(Filter filter, HttpContext context, Principal viewer, FilterQuery query, FilterPreviewGate gate,
        CameraStore cameras, ZoneStore zones, SettingsStore settings, TimeProvider time, ILoggerFactory loggers)
    {
        CancellationToken aborted = context.RequestAborted;
        if (!await gate.EnterAsync(aborted).ConfigureAwait(false))
        {
            context.Response.Headers.RetryAfter = FilterPreviewGate.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyPreviews, "Other previews are running", "Ask again in a moment.");
        }

        // What it names only as far as the viewer may read it.
        filter = Modules.FilterReading.For(context.RequestServices, filter, viewer, cameras);
        Stopwatch watch = Stopwatch.StartNew();
        int count;
        bool capped;
        IReadOnlyList<FilterPreviewRow> rows;
        try
        {
            (count, capped, rows) = query.Preview(filter, ReaderOf(viewer, cameras), FilterEvents.Box(cameras, zones, settings, SmartSearch.FilterVectors.From(context.RequestServices)), time.GetUtcNow() - PreviewWindow,
                RulePreview.MaxObjects, RulePreview.MaxRows, aborted);
        }
        catch (Exception stopped) when (aborted.IsCancellationRequested && stopped is SqliteException or OperationCanceledException)
        {
            // The request closed: its statement was interrupted, and no one reads the answer.
            return Results.Empty;
        }
        finally
        {
            gate.Leave();
        }

        long elapsedMs = watch.ElapsedMilliseconds;
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.FilterPreviewed(logger, elapsedMs, count, capped);
        // Each row's clip window: its end and its camera's pre-roll and post-roll, read once for the page (as the feed's rows have them).
        var rolls = new CameraRolls(settings.Snapshot());
        return Results.Ok(new FilterPreviewModel(count, capped,
            [.. rows.Select(row => new FilterPreviewRowModel(row.EventId, row.CameraId, row.At, row.Source, row.Kind, row.ObjectId, row.Label, row.Zones, row.End,
                rolls.Of(row.CameraId)?.Pre, rolls.Of(row.CameraId)?.Post))]));
    }

    private static IResult Places(HttpContext context, FilterStore filters) =>
        Results.Ok(filters.Places(context.Principal()!.User.Id).Select(place => new FilterPlaceModel(place.FilterId, place.Position, place.Pinned, place.Hidden)).ToList());

    private static async Task<IResult> PutPlacesAsync(HttpContext context, FilterStore filters)
    {
        JsonBody.Read<FilterPlacesRequest> body = await JsonBody.ReadAsync<FilterPlacesRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        IReadOnlyList<FilterPlaceRequest?> sent = body.Value!.Places ?? [];
        if (sent.Any(place => place?.FilterId is not { Length: > 0 }))
        {
            return Problems.Invalid(new FieldError("places", "Name a filter in each place."));
        }

        string userId = context.Principal()!.User.Id;
        FilterPlace[] places = [.. sent.Select((place, i) => new FilterPlace(place!.FilterId!, i, place.Pinned ?? false, place.Hidden ?? false))];
        if (filters.SetPlaces(userId, places) != FilterRefusal.None)
        {
            return Problems.Invalid(new FieldError("places", "Name each filter you may use once; system filters have no place."));
        }

        return Places(context, filters);
    }

    private static IResult MySubscription(string id, HttpContext context, FilterStore filters, SubscriptionStore subscriptions)
    {
        Principal viewer = context.Principal()!;
        if (filters.Find(id) is not { } filter || !Usable(filter, viewer.User.Id))
        {
            return Problems.Missing("The filter");
        }

        NoticeLevel urgency = UrgencyOf(context, id);
        return Results.Ok(new MySubscriptionModel(subscriptions.Of(viewer.User.Id, id) is { } mine ? Model(mine, urgency) : null) { Urgency = NoticeLevels.Name(urgency) });
    }

    private static async Task<IResult> PutMySubscriptionAsync(
        string id, HttpContext context, FilterStore filters, SubscriptionStore subscriptions, FilterRuleStore rules, CameraStore cameras, ZoneStore zones,
        SettingsStore settings, IEnumerable<INotificationChannel> registered)
    {
        JsonBody.Read<SubscriptionRequest> body = await JsonBody.ReadAsync<SubscriptionRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        Principal viewer = context.Principal()!;
        if (filters.Find(id) is not { } filter || !Usable(filter, viewer.User.Id))
        {
            return Problems.Missing("The filter");
        }

        SubscriptionRequest sent = body.Value!;
        (Subscription? draft, List<FieldError> errors) = SubscriptionOf(sent.Channels, sent.Level, sent.BreakSeconds, null, AllowedChannels(registered));
        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        // Changing a subscription an admin set keeps who set it and its policy; a new one is the user's own.
        Subscription? before = subscriptions.Of(viewer.User.Id, id);
        NoticeLevel urgency = UrgencyOf(context, id);
        (Subscription? nudged, FieldError? wrong) = WithNudge(draft!, before, sent.Nudge, sent.Level, urgency);
        if (wrong is not null)
        {
            return Problems.Invalid(wrong);
        }

        Subscription subscription = nudged! with
        {
            Id = before?.Id ?? NewId(),
            UserId = viewer.User.Id,
            FilterId = id,
            QuietHours = before?.QuietHours,
            SetBy = before?.SetBy ?? SubscriptionSetBy.Self,
            SetByUserId = before?.SetByUserId,
            Policy = before?.Policy ?? SubscriptionPolicy.MayLeave,
            PausedUntil = sent.PausedUntil,
        };
        FieldError? full = null;
        (Subscription? written, _) = subscriptions.Put(subscription,
            DwellGuard(id, filter.OwnerUserId, filter.Conditions, FilterEvents.Box(cameras, zones, settings), becomesLive: true, error => full = error));
        if (full is not null)
        {
            return Problems.Invalid(full);
        }

        return written is null ? Problems.Missing("The filter") : Results.Ok(Model(written, urgency));
    }

    private static IResult LeaveMySubscription(string id, HttpContext context, FilterStore filters, SubscriptionStore subscriptions)
    {
        Principal viewer = context.Principal()!;
        if (filters.Find(id) is not { } filter || !Usable(filter, viewer.User.Id) || subscriptions.Of(viewer.User.Id, id) is not { } mine)
        {
            return Problems.Missing("The subscription");
        }

        return subscriptions.Leave(viewer.User.Id, mine.Id)
            ? Results.NoContent()
            : Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "An admin set this subscription, and it may not be left");
    }

    private static IResult MySubscriptions(HttpContext context, SubscriptionStore subscriptions, FilterStore filters)
    {
        string userId = context.Principal()!.User.Id;
        HashSet<string> usable = [.. filters.Usable(userId).Shown(context.RequestServices).Select(filter => filter.Id)];
        return Results.Ok(subscriptions.List(userId, null).Where(one => usable.Contains(one.FilterId)).Select(Models(context)).ToList());
    }

    /// <summary>
    /// The list's summary: for my listed filters, at most <see cref="SummaryMaxFilters"/>, their rules (the badges), whether one notifies me (the
    /// bell) and how many events passed it in the last 24 h, each count capped at <see cref="SummaryCountCap"/> and read through the same bounded
    /// query as the preview (a range of the event key, never a scan), behind the preview gate once for the whole list.
    /// </summary>
    private static async Task<IResult> Summary(HttpContext context, FilterStore filters, SubscriptionStore subscriptions, FilterRuleStore rules, FilterQuery query,
        FilterPreviewGate gate, CameraStore cameras, ZoneStore zones, SettingsStore settings, TimeProvider time)
    {
        Principal viewer = context.Principal()!;
        Dictionary<string, FilterPlace> placed = filters.Places(viewer.User.Id).ToDictionary(place => place.FilterId, StringComparer.Ordinal);
        List<Filter> listed = [.. filters.Usable(viewer.User.Id).Shown(context.RequestServices)
            .Where(filter => !IsSystem(filter) && !(placed.TryGetValue(filter.Id, out FilterPlace? place) && place.Hidden))
            .OrderBy(filter => placed.TryGetValue(filter.Id, out FilterPlace? place) ? place.Position : int.MaxValue)
            .Take(SummaryMaxFilters)];
        HashSet<string> mine = [.. subscriptions.List(viewer.User.Id, null).Select(one => one.FilterId)];
        IReadOnlySet<string> everyone = subscriptions.EveryoneFilterIds();
        CancellationToken aborted = context.RequestAborted;
        if (!await gate.EnterAsync(aborted).ConfigureAwait(false))
        {
            context.Response.Headers.RetryAfter = FilterPreviewGate.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyPreviews, "Other previews are running", "Ask again in a moment.");
        }

        try
        {
            FilterReader reader = ReaderOf(viewer, cameras);
            FilterContext box = FilterEvents.Box(cameras, zones, settings, SmartSearch.FilterVectors.From(context.RequestServices));
            DateTimeOffset since = time.GetUtcNow() - PreviewWindow;
            List<FilterSummaryModel> rows = [];
            foreach (Filter filter in listed)
            {
                // What the feed and the preview refuse is not counted either: the number alone would say what was read.
                bool read = context.RequestServices.GetService<Modules.ModuleRegistry>() is not { } registry
                    || Modules.ModuleGate.FeatureNotViewed(viewer, filter.Conditions, registry, Modules.FilterReading.Of(context.RequestServices), Modules.ConditionUse.Read) is null;
                (int? count, bool capped) = (null, false);
                if (read)
                {
                    (count, capped, _) = query.Preview(Modules.FilterReading.For(context.RequestServices, filter, viewer, cameras), reader, box, since, SummaryCountCap, 0, aborted);
                }

                rows.Add(new FilterSummaryModel(filter.Id, count, capped, mine.Contains(filter.Id), [.. rules.Of(filter.Id).Select(Badge)]) { NotifiesEveryone = everyone.Contains(filter.Id) });
            }

            return Results.Ok(rows);
        }
        catch (Exception stopped) when (aborted.IsCancellationRequested && stopped is SqliteException or OperationCanceledException)
        {
            return Results.Empty;
        }
        finally
        {
            gate.Leave();
        }
    }

    /// <summary>A list count stops here and says "999+".</summary>
    public const int SummaryCountCap = 999;

    private static IResult ListSubscriptions(HttpContext context, SubscriptionStore subscriptions, string? user, string? filter) =>
        Results.Ok(subscriptions.List(string.IsNullOrEmpty(user) ? null : user, string.IsNullOrEmpty(filter) ? null : filter).Select(Models(context)).ToList());

    private static async Task<IResult> PutSubscriptionAsync(
        HttpContext context, FilterStore filters, SubscriptionStore subscriptions, FilterRuleStore rules, AccountStore accounts, CameraStore cameras, ZoneStore zones,
        SettingsStore settings, ILoggerFactory loggers, IEnumerable<INotificationChannel> registered)
    {
        JsonBody.Read<AdminSubscriptionRequest> body = await JsonBody.ReadAsync<AdminSubscriptionRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        AdminSubscriptionRequest sent = body.Value!;
        (Subscription? draft, List<FieldError> errors) = SubscriptionOf(sent.Channels, sent.Level, sent.BreakSeconds, null, AllowedChannels(registered));
        if (sent.Policy is not (null or "may_leave"))
        {
            errors.Add(new FieldError("policy", "Must be may_leave; no route sets a mandatory subscription."));
        }

        if (sent.UserId is not { Length: > 0 })
        {
            errors.Add(new FieldError("userId", "Name the user."));
        }

        if (sent.FilterId is not { Length: > 0 })
        {
            errors.Add(new FieldError("filterId", "Name the filter."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        if (accounts.FindUser(sent.UserId!) is not { } user)
        {
            return Problems.Missing("The user");
        }

        if (filters.Find(sent.FilterId!) is not { } filter || !Usable(filter, user.Id))
        {
            return Problems.Missing("The filter");
        }

        Principal admin = context.Principal()!;
        bool forOther = user.Id != admin.User.Id;
        Subscription? before = subscriptions.Of(user.Id, filter.Id);
        NoticeLevel urgency = UrgencyOf(context, filter.Id);
        (Subscription? nudged, FieldError? wrong) = WithNudge(draft!, before, sent.Nudge, sent.Level, urgency);
        if (wrong is not null)
        {
            return Problems.Invalid(wrong);
        }

        Subscription subscription = nudged! with
        {
            Id = before?.Id ?? NewId(),
            UserId = user.Id,
            FilterId = filter.Id,
            QuietHours = before?.QuietHours,
            // A change keeps who set it and its policy: an admin never takes over a user's own subscription, nor unlocks a
            // mandatory one. Only a new one is set by the admin, may leave.
            SetBy = before?.SetBy ?? (forOther ? SubscriptionSetBy.Admin : SubscriptionSetBy.Self),
            SetByUserId = before is not null ? before.SetByUserId : forOther ? admin.User.Id : null,
            Policy = before?.Policy ?? SubscriptionPolicy.MayLeave,
            PausedUntil = before?.PausedUntil,
        };
        FieldError? full = null;
        (Subscription? written, _) = subscriptions.Put(subscription,
            DwellGuard(filter.Id, filter.OwnerUserId, filter.Conditions, FilterEvents.Box(cameras, zones, settings), becomesLive: true, error => full = error));
        if (full is not null)
        {
            return Problems.Invalid(full);
        }

        if (written is null)
        {
            return Problems.Missing("The filter");
        }

        if (forOther)
        {
            string words = before is null
                ? $"subscribed {user.Name} to the filter {filter.Name}"
                : $"changed the subscription of {user.Name} to the filter {filter.Name}";
            AuditFilter(context, loggers, AuditActions.SubscriptionChanged, filter.Id, words, "subscribed " + user.Id);
        }

        return Results.Ok(Model(written, urgency));
    }

    private static FilterAudienceModel AudienceModel(FilterAudience? audience) =>
        audience is null
            ? new FilterAudienceModel("chosen", null, null)
            : new FilterAudienceModel("everyone", audience.Channels, NoticeLevels.Name(audience.Level)) { Nudge = audience.Nudge };

    private static IResult GetAudience(string id, FilterStore filters, SubscriptionStore subscriptions) =>
        filters.Find(id) is { Visibility: FilterVisibility.Public } filter && !IsSystem(filter)
            ? Results.Ok(AudienceModel(subscriptions.AudienceOf(id)))
            : Problems.Missing("The filter");

    private static async Task<IResult> PutAudienceAsync(
        string id, HttpContext context, FilterStore filters, SubscriptionStore subscriptions, ILoggerFactory loggers, IEnumerable<INotificationChannel> registered)
    {
        JsonBody.Read<FilterAudienceRequest> body = await JsonBody.ReadAsync<FilterAudienceRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        if (filters.Find(id) is not { } filter || IsSystem(filter))
        {
            return Problems.Missing("The filter");
        }

        if (filter.Visibility != FilterVisibility.Public)
        {
            return Problems.Of(StatusCodes.Status409Conflict, Problems.AudiencePublicOnly, "Only a public filter notifies others", "Make the filter public first.");
        }

        FilterAudienceRequest sent = body.Value!;
        Principal admin = context.Principal()!;
        if (sent.Audience == "chosen")
        {
            subscriptions.SetAudience(filter.Id, null, admin.User.Id);
            AuditFilter(context, loggers, AuditActions.SubscriptionChanged, filter.Id, $"set the filter {filter.Name} to notify the chosen users", "audience chosen");
            return Results.Ok(AudienceModel(null));
        }

        if (sent.Audience != "everyone")
        {
            return Problems.Invalid(new FieldError("audience", "Must be everyone or chosen."));
        }

        (Subscription? draft, List<FieldError> errors) = SubscriptionOf(sent.Channels, sent.Level, null, null, AllowedChannels(registered));
        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        // People added later get the admin's nudge of the filter's urgency (owner to confirm): the one sent, an older app's
        // level as the nudge that keeps it, or the filter's own.
        (int? audienceNudge, FieldError? wrongNudge) = NudgeOf(sent.Nudge, sent.Level, UrgencyOf(context, filter.Id));
        if (wrongNudge is not null)
        {
            return Problems.Invalid(wrongNudge);
        }

        var everyone = new FilterAudience(filter.Id, draft!.Channels, draft.Level, admin.User.Id) { Nudge = audienceNudge ?? 0 };
        subscriptions.SetAudience(filter.Id, everyone, admin.User.Id);
        AuditFilter(context, loggers, AuditActions.SubscriptionChanged, filter.Id, $"set the filter {filter.Name} to notify everyone, including people added later", "audience everyone");
        return Results.Ok(AudienceModel(everyone));
    }

    private static IResult DeleteSubscription(string id, HttpContext context, SubscriptionStore subscriptions, FilterStore filters, AccountStore accounts, ILoggerFactory loggers)
    {
        if (subscriptions.Find(id) is not { } subscription || !subscriptions.Remove(id))
        {
            return Problems.Missing("The subscription");
        }

        if (subscription.UserId != context.Principal()!.User.Id)
        {
            string who = accounts.FindUser(subscription.UserId)?.Name ?? "a user";
            string what = filters.Find(subscription.FilterId)?.Name ?? "a filter";
            AuditFilter(context, loggers, AuditActions.SubscriptionChanged, subscription.FilterId, $"unsubscribed {who} from the filter {what}", "unsubscribed " + subscription.UserId);
        }

        return Results.NoContent();
    }

    private static IResult ListRules(string id, FilterStore filters, FilterRuleStore rules) =>
        filters.Find(id) is null ? Problems.Missing("The filter") : Results.Ok(rules.Of(id).Select(Model).ToList());

    /// <summary>A rule added under the camera's follow choice's gate (<see cref="Autotrack.AutotrackApi.FollowChoice"/>): its Everything check and its write see one state.</summary>
    private static async Task<IResult> AddRuleAsync(
        string id, HttpContext context, FilterStore filters, FilterRuleStore rules, AlertRuleStore alertRules, FeedViewStore views, FilterPaths paths, CameraStore cameras, ZoneStore zones, SettingsStore settings,
        PtzStore ptz, Ptz.PtzService ptzService, ILoggerFactory loggers)
    {
        // The body read first: the gate is never held while a client is still sending.
        JsonBody.Read<FilterRuleRequest> body = await JsonBody.ReadAsync<FilterRuleRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        await Autotrack.AutotrackApi.FollowChoice.WaitAsync(context.RequestAborted).ConfigureAwait(false);
        try
        {
            return AddRuleUnderGate(body.Value!, id, context, filters, rules, alertRules, views, paths, cameras, zones, settings, ptz, ptzService, loggers);
        }
        finally
        {
            Autotrack.AutotrackApi.FollowChoice.Release();
        }
    }

    private static IResult AddRuleUnderGate(
        FilterRuleRequest request,
        string id, HttpContext context, FilterStore filters, FilterRuleStore rules, AlertRuleStore alertRules, FeedViewStore views, FilterPaths paths, CameraStore cameras, ZoneStore zones, SettingsStore settings,
        PtzStore ptz, Ptz.PtzService ptzService, ILoggerFactory loggers)
    {

        if (filters.Find(id) is not { } filter)
        {
            return Problems.Missing("The filter");
        }

        if (WhoRuleRefusal(filter.Conditions, "kind") is { } faces)
        {
            return faces;
        }

        string kind = request.Kind ?? string.Empty;
        if (ParamsOf(kind, request.Params) is not { } @params)
        {
            return Problems.Invalid(new FieldError(Written(kind) ? "params" : "kind",
                "Give a rule of kind urgency (params level normal, important or critical), keep_footage, or ptz_autotrack (params camera_id, a PTZ camera the filter covers)."));
        }

        if (@params is PtzAutotrackParams target && FollowRuleRefused(filter, target, cameras, settings, ptz, ptzService) is { } refusedFollow)
        {
            return refusedFollow;
        }

        // One filter per camera, checked inside the write: two admins at once never leave two filters starting one camera.
        OneFilterPerCamera? follow = @params is PtzAutotrackParams followed ? new OneFilterPerCamera(followed.CameraId, id, null) : null;

        // An older app's priority rule (normal or urgent) is the filter's urgency, read once more here.
        kind = Shown(kind);

        if (OldRouteOwns(filter, alertRules, views, paths) is { } owned)
        {
            return owned;
        }

        FieldError? full = null;
        Func<SqliteConnection, SqliteTransaction, bool> dwell = DwellGuard(id, null, filter.Conditions, FilterEvents.Box(cameras, zones, settings), becomesLive: true, error => full = error);
        (FilterRule? made, FilterRuleRefusal refusal) = rules.Add(context.Principal()!.User, id, kind, @params,
            (connection, transaction) => (follow?.Check(connection, transaction) ?? true) && dwell(connection, transaction));
        if (full is not null)
        {
            return Problems.Invalid(full);
        }

        if (follow?.Refused(cameras, filters) is { } taken)
        {
            return taken;
        }

        if (RuleRefused(refusal) is { } refused)
        {
            return refused;
        }

        AuditFilter(context, loggers, AuditActions.FilterRuleChanged, id, $"added the {kind} rule to the filter {filter.Name}", "rule added");
        return Results.Created($"filters/{id}/rules/{made!.Id}", Model(made));
    }

    /// <summary>A rule changed under the camera's follow choice's gate (<see cref="Autotrack.AutotrackApi.FollowChoice"/>): its Everything check and its write see one state.</summary>
    private static async Task<IResult> ChangeRuleAsync(
        string id, string ruleId, HttpContext context, FilterStore filters, FilterRuleStore rules, AlertRuleStore alertRules, FeedViewStore views, FilterPaths paths, CameraStore cameras,
        SettingsStore settings, PtzStore ptz, Ptz.PtzService ptzService, ILoggerFactory loggers)
    {
        // The body read first: the gate is never held while a client is still sending.
        JsonBody.Read<FilterRuleChangeRequest> body = await JsonBody.ReadAsync<FilterRuleChangeRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        await Autotrack.AutotrackApi.FollowChoice.WaitAsync(context.RequestAborted).ConfigureAwait(false);
        try
        {
            return ChangeRuleUnderGate(body.Value!, id, ruleId, context, filters, rules, alertRules, views, paths, cameras, settings, ptz, ptzService, loggers);
        }
        finally
        {
            Autotrack.AutotrackApi.FollowChoice.Release();
        }
    }

    private static IResult ChangeRuleUnderGate(
        FilterRuleChangeRequest request,
        string id, string ruleId, HttpContext context, FilterStore filters, FilterRuleStore rules, AlertRuleStore alertRules, FeedViewStore views, FilterPaths paths, CameraStore cameras,
        SettingsStore settings, PtzStore ptz, Ptz.PtzService ptzService, ILoggerFactory loggers)
    {

        if (filters.Find(id) is not { } filter || rules.Of(id).FirstOrDefault(rule => rule.Id == ruleId) is not { } stored)
        {
            return Problems.Missing("The rule");
        }

        if (OldRouteOwns(filter, alertRules, views, paths) is { } owned)
        {
            return owned;
        }

        FilterRuleChangeRequest sent = request;

        // A rule kept on a filter that asks who was seen (from before they refused rules) may only go off, or be removed: never on again, never changed.
        if (filter.Conditions is { } held && FilterScope.AsksWho(held.All)
            && (sent.On != false || sent.Params is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) }))
        {
            return Problems.Invalid(new FieldError(sent.On != false ? "on" : "params", WhoRulesWords));
        }

        // An urgency's params are read by the reader of both names (normal, important, critical, and an older app's urgent).
        FilterRuleParams? @params = null;
        if (sent.Params is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } && (@params = ParamsOf(stored.Kind == FilterRuleKinds.Urgency ? FilterRuleKinds.LegacyPriority : stored.Kind, sent.Params)) is null)
        {
            return Problems.Invalid(new FieldError("params", "Give the params of the rule's kind."));
        }

        // A follow rule given a new camera, or switched on again, is checked as a new one is.
        OneFilterPerCamera? follow = null;
        if ((@params ?? (sent.On == true ? stored.Params : null)) is PtzAutotrackParams target)
        {
            if (FollowRuleRefused(filter, target, cameras, settings, ptz, ptzService) is { } refusedFollow)
            {
                return refusedFollow;
            }

            follow = new OneFilterPerCamera(target.CameraId, id, stored.Id);
        }

        // Its params and its switch in one write: both, or neither; one filter per camera checked inside it.
        FilterRuleRefusal changed = rules.Set(context.Principal()!.User, ruleId, @params, sent.On ?? stored.On, sent.OffUntil, follow is null ? null : follow.Check);
        if (follow?.Refused(cameras, filters) is { } taken)
        {
            return taken;
        }

        if (RuleRefused(changed) is { } refused)
        {
            return refused;
        }

        AuditFilter(context, loggers, AuditActions.FilterRuleChanged, id, $"changed the {Shown(stored.Kind)} rule of the filter {filter.Name}", "rule changed");
        return Results.Ok(Model(rules.Of(id).First(rule => rule.Id == ruleId)));
    }

    private static IResult RemoveRule(
        string id, string ruleId, HttpContext context, FilterStore filters, FilterRuleStore rules, AlertRuleStore alertRules, FeedViewStore views, FilterPaths paths, ILoggerFactory loggers)
    {
        if (filters.Find(id) is not { } filter || rules.Of(id).FirstOrDefault(rule => rule.Id == ruleId) is not { } stored)
        {
            return Problems.Missing("The rule");
        }

        if (OldRouteOwns(filter, alertRules, views, paths) is { } owned)
        {
            return owned;
        }

        if (RuleRefused(rules.Remove(context.Principal()!.User, ruleId)) is { } refused)
        {
            return refused;
        }

        AuditFilter(context, loggers, AuditActions.FilterRuleChanged, id, $"removed the {Shown(stored.Kind)} rule of the filter {filter.Name}", "rule removed");
        return Results.NoContent();
    }

    private static IResult NoticeLog(HttpContext context, NoticeLogStore log, string? user, string? before, string? limit)
    {
        Principal viewer = context.Principal()!;
        var errors = new List<FieldError>();
        int count = DefaultLogLimit;
        if (limit is not null && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count is < 1 or > MaxLogLimit))
        {
            errors.Add(new FieldError("limit", $"Must be a whole number from 1 to {MaxLogLimit.ToString(CultureInfo.InvariantCulture)}."));
        }

        long beforeId = 0;
        if (before is not null && !long.TryParse(before, NumberStyles.None, CultureInfo.InvariantCulture, out beforeId))
        {
            errors.Add(new FieldError("before", "Must be a row id."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        bool admin = viewer.User.Role == Role.Admin;
        if (!admin && user is not null && user != viewer.User.Id)
        {
            return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "Only an admin reads another user's notices");
        }

        string? whose = admin ? (string.IsNullOrEmpty(user) ? null : user) : viewer.User.Id;
        IReadOnlyList<(long Id, NoticeLogRow Row)> rows = log.Page(whose, before is null ? null : beforeId, count + 1);
        bool more = rows.Count > count;
        NoticeLogModel[] items =
        [
            .. rows.Take(count).Select(row => new NoticeLogModel(
                row.Id.ToString(CultureInfo.InvariantCulture), row.Row.At, row.Row.UserId, row.Row.SubscriptionId, row.Row.FilterId, row.Row.FilterRevision, row.Row.EventId,
                row.Row.Phase, row.Row.Trigger, row.Row.Channel, NoticeLevels.Name(row.Row.Level), row.Row.Result, NoticeDeliveries.Name(row.Row.Delivery))),
        ];
        return Results.Ok(new NoticeLogPageModel(items, more && items.Length > 0 ? items[^1].Id : null));
    }

    /// <summary>
    /// Whether the box keeps a vector of a <c>describes</c> sentence: a filter written with one never read is refused, since it would
    /// pass nothing. Without a module that reads sentences, none is read.
    /// </summary>
    private static Func<string, bool> TextReadOf(HttpContext context) =>
        SmartSearch.FilterVectors.From(context.RequestServices) is { } vectors ? vectors.IsRead : _ => false;

    /// <summary>
    /// Reads every <c>describes</c> sentence of the conditions sent, so a filter is refused only when the worker truly cannot read
    /// it: kept sentences are not read again, and a worker that is away leaves the check to refuse. Conditions that cannot be read are left
    /// to <see cref="Draft"/>. True when a sentence was not read because no text model is installed (<see cref="SmartSearch.TextNotRead.ModelMissing"/>):
    /// the check then names the model, never the worker. <paramref name="kept"/>: what the stored filter names already, not asked again.
    /// </summary>
    private static async Task<bool> ReadSentencesAsync(HttpContext context, FilterRequest request, IReadOnlyList<string>? kept = null)
    {
        if (request.Conditions is not { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } sent
            || SmartSearch.SentenceReader.From(context.RequestServices) is not { } reader
            || FilterConditions.FromJson(sent.GetRawText()) is not { } conditions)
        {
            return false;
        }

        // Only for a user who may use the conditions while their module is on: no one else makes the worker read, or pushes kept sentences out.
        if (context.RequestServices.GetService<Modules.ModuleRegistry>() is not { } registry
            || Modules.ModuleGate.FeatureNotViewed(context.Principal(), conditions, registry, Modules.FilterReading.Of(context.RequestServices), Modules.ConditionUse.Written, kept) is not null
            || Modules.ModuleGate.ConditionsRefusal(context.RequestServices, conditions, kept) is not null)
        {
            return false;
        }

        // One deadline for the whole save, and the first sentence the worker cannot read ends the reading: the check then refuses it.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(SentenceDeadline);
        try
        {
            foreach (string text in Sentences(conditions.All).Distinct(StringComparer.Ordinal))
            {
                if ((await reader.ReadAsync(text, deadline.Token).ConfigureAwait(false)).NotRead is { } notRead)
                {
                    return notRead == SmartSearch.TextNotRead.ModelMissing;
                }
            }
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            // The worker took too long: what was read is kept, and the check refuses the rest.
        }

        return false;
    }

    /// <summary>
    /// How long a filter's save waits for its sentences to be read, all of them together (a constant, no setting holds it): long
    /// enough for the worker to load its text model once, short of a request a browser gives up on.
    /// </summary>
    public static readonly TimeSpan SentenceDeadline = TimeSpan.FromSeconds(15);

    /// <summary>The texts of the <c>describes</c> conditions, those inside an any-of too.</summary>
    internal static IEnumerable<string> Sentences(IEnumerable<FilterCondition> conditions) =>
        conditions.SelectMany(condition => condition switch
        {
            DescribesCondition describes => [describes.Text],
            AnyOfCondition anyOf => anyOf.Groups.SelectMany(Sentences),
            _ => [],
        });

    /// <summary>The filter as sent: its name, visibility (left out: <paramref name="visibility"/>) and conditions, with every problem at its field.</summary>
    private static (string? Name, FilterVisibility? Visibility, FilterConditions? Conditions, List<FieldError> Errors) Draft(FilterRequest request, FilterVisibility visibility,
        Func<string, bool>? textRead = null, bool textModelMissing = false)
    {
        var errors = new List<FieldError>();
        string? name = request.Name;
        if (name is null || name.Trim().Length == 0 || name.Length > FilterLimits.MaxNameLength || name.Trim().Length != name.Length)
        {
            errors.Add(new FieldError("name", $"Must be 1 to {FilterLimits.MaxNameLength.ToString(CultureInfo.InvariantCulture)} characters, not starting or ending with a space."));
        }

        FilterVisibility? asked = request.Visibility switch
        {
            null => visibility,
            "private" => FilterVisibility.Private,
            "public" => FilterVisibility.Public,
            _ => null,
        };
        if (asked is null)
        {
            errors.Add(new FieldError("visibility", "Must be private or public."));
        }

        FilterConditions? conditions = FilterConditions.Everything;
        if (request.Conditions is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } sent)
        {
            conditions = FilterConditions.FromJson(sent.GetRawText());
            if (conditions is null)
            {
                errors.Add(new FieldError("conditions", $"Give conditions of version {FilterConditions.Version.ToString(CultureInfo.InvariantCulture)}, each of a kind this release knows."));
            }
            else
            {
                errors.AddRange(FilterConditions.Check(conditions, textRead, textModelMissing).Select(found => new FieldError(
                    found.Path.StartsWith("conditions[", StringComparison.Ordinal) ? "conditions.all" + found.Path["conditions".Length..] : found.Path, found.Message)));
            }
        }

        return (name, asked, conditions, errors);
    }

    /// <summary>
    /// The dwell room as a check inside the write that makes the filter live or changes it (no time between the check and the write): false,
    /// with <paramref name="refused"/> told why, when <see cref="DwellRoom"/> refuses.
    /// </summary>
    private static Func<SqliteConnection, SqliteTransaction, bool> DwellGuard(
        string filterId, string? ownerUserId, FilterConditions? conditions, FilterContext box, bool becomesLive, Action<FieldError> refused) =>
        (connection, transaction) =>
        {
            if (conditions is null || DwellRoom(connection, transaction, filterId, ownerUserId, conditions, box, becomesLive) is not { } full)
            {
                return true;
            }

            refused(full);
            return false;
        };

    /// <summary>
    /// The live dwell thresholds per zone (as PR 137 shapes them), counting the filters checked as events arrive
    /// (one with a subscription or a rule):
    /// <list type="bullet">
    /// <item>public filters hold at most <see cref="FilterLimits.MaxDwellThresholdsPerZone"/> per zone;</item>
    /// <item>each user's own private filters may add at most <see cref="FilterLimits.MaxOwnDwellThresholdsPerZone"/> per zone beyond those.</item>
    /// </list>
    /// A write that would add one past either is refused, naming the zone, the public thresholds and (for a private filter) the user's own,
    /// never another user's; a write that adds none passes.
    /// </summary>
    private static FieldError? DwellRoom(
        SqliteConnection connection, SqliteTransaction transaction, string filterId, string? ownerUserId, FilterConditions conditions, FilterContext box, bool becomesLive)
    {
        if (!conditions.All.Any(HasDwell))
        {
            return null;
        }

        var live = new HashSet<string>(
            SubscriptionStore.All(connection, transaction).Select(subscription => subscription.FilterId)
                .Concat(FilterRuleStore.All(connection, transaction).Select(rule => rule.FilterId)),
            StringComparer.Ordinal);
        if (!becomesLive && !live.Contains(filterId))
        {
            // A filter no one is told about and no rule reads is a query when opened: it asks the box to write nothing.
            return null;
        }

        Filter[] others = [.. FilterStore.All(connection, transaction).Where(filter => live.Contains(filter.Id) && filter.Id != filterId && filter.Conditions is not null)];
        Dictionary<string, long[]> Of(IEnumerable<Filter> filters) =>
            PerZone(LiveFilters.Thresholds([.. filters.Select(filter => new LiveFilter(filter.Id, filter.Conditions!))], box));
        Dictionary<string, long[]> publicOnes = Of(others.Where(filter => filter.OwnerUserId is null));
        Dictionary<string, long[]> own = ownerUserId is null ? [] : Of(others.Where(filter => filter.OwnerUserId == ownerUserId));
        Dictionary<string, long[]> asked = PerZone(LiveFilters.Thresholds([new LiveFilter(filterId, conditions)], box));
        static string Seconds(IEnumerable<long> ms) => string.Join(", ", ms.Order().Select(value => (value / 1000).ToString(CultureInfo.InvariantCulture)));
        foreach ((string zone, long[] mine) in asked)
        {
            long[] shared = publicOnes.TryGetValue(zone, out long[]? found) ? found : [];
            string name = zone.Length == 0 ? "the whole picture" : box.Zones.FirstOrDefault(known => known.ZoneId == zone)?.Name ?? zone;
            if (ownerUserId is null)
            {
                int after = shared.Union(mine).Count();
                if (after > FilterLimits.MaxDwellThresholdsPerZone && after > shared.Length)
                {
                    return new FieldError("conditions",
                        $"The zone {name} has {FilterLimits.MaxDwellThresholdsPerZone.ToString(CultureInfo.InvariantCulture)} public dwell thresholds in use ({Seconds(shared)} s); use one of them.");
                }

                continue;
            }

            long[] ownBefore = [.. (own.TryGetValue(zone, out long[]? had) ? had : []).Except(shared)];
            long[] ownAfter = [.. ownBefore.Union(mine).Except(shared)];
            if (ownAfter.Length > FilterLimits.MaxOwnDwellThresholdsPerZone && ownAfter.Length > ownBefore.Length)
            {
                return new FieldError("conditions",
                    $"The zone {name} has the public dwell thresholds ({Seconds(shared)} s) and your own {FilterLimits.MaxOwnDwellThresholdsPerZone.ToString(CultureInfo.InvariantCulture)} beyond them ({Seconds(ownBefore)} s); use one of them.");
            }
        }

        return null;
    }

    private static bool HasDwell(FilterCondition condition) =>
        condition is DwellCondition || condition is AnyOfCondition anyOf && anyOf.Groups.Any(group => group.Any(HasDwell));

    private static Dictionary<string, long[]> PerZone(IReadOnlyList<DwellThreshold> thresholds) =>
        thresholds.GroupBy(threshold => threshold.ZoneId ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(threshold => threshold.Ms).Distinct().Order().ToArray(), StringComparer.Ordinal);

    private static (Subscription? Draft, List<FieldError> Errors) SubscriptionOf(
        IReadOnlyList<string?>? channels, string? level, int? breakSeconds, DateTimeOffset? pausedUntil, HashSet<string> allowed)
    {
        var errors = new List<FieldError>();
        var kept = new List<string>();

        // No channels: the subscription follows its level's channels in the user's Settings. A list is a visible override,
        // and keeps at least one channel, as a critical one must.
        if (channels is { Count: 0 })
        {
            errors.Add(new FieldError("channels", "Choose at least one channel, or follow the level's channels in Settings."));
        }
        else if (channels is not null)
        {
            for (int i = 0; i < channels.Count; i++)
            {
                if (channels[i] is { } channel && allowed.Contains(channel))
                {
                    if (!kept.Contains(channel, StringComparer.Ordinal))
                    {
                        kept.Add(channel);
                    }
                }
                else
                {
                    errors.Add(new FieldError(string.Create(CultureInfo.InvariantCulture, $"channels[{i}]"), "Must be push or email."));
                }
            }
        }

        NoticeLevel? parsed = level is null ? NoticeLevel.Normal : NoticeLevels.Parse(level);
        if (parsed is null)
        {
            errors.Add(new FieldError("level", "Must be normal, important or critical."));
        }

        if (breakSeconds is < 0 or > MaxBreakSeconds)
        {
            errors.Add(new FieldError("breakSeconds", $"Must be 0 to {MaxBreakSeconds.ToString(CultureInfo.InvariantCulture)} seconds, or null for the camera's break."));
        }

        // A subscription's quiet hours are deprecated (the user's delivery settings hold them): an older app may still send them, and they are
        // taken without a word and kept by nothing, so its save still works.
        return errors.Count > 0
            ? (null, errors)
            : (new Subscription(string.Empty, string.Empty, string.Empty, kept, parsed!.Value, breakSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null, null,
                SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, pausedUntil)
            { FollowsLevel = channels is null }, errors);
    }

    /// <summary>
    /// The nudge a write gives: the one sent (-2 to 2: a migrated ±2 goes back as it came); else, from an older app's level, the
    /// nudge that keeps that level under the filter's urgency; else null, so a change keeps its nudge and a new one follows the filter.
    /// </summary>
    private static (int? Nudge, FieldError? Error) NudgeOf(int? nudge, string? level, NoticeLevel urgency)
    {
        if (nudge is { } given)
        {
            return given is < -Urgencies.MaxNudge or > Urgencies.MaxNudge ? (null, new FieldError("nudge", "Must be -1, 0 or 1.")) : (given, null);
        }

        return level is not null && NoticeLevels.Parse(level) is { } old ? (Urgencies.NudgeFor(old, urgency), null) : (null, null);
    }

    /// <summary>A subscription draft with its nudge, at the level it goes at (the stored level, read by nothing now, kept true).</summary>
    private static (Subscription? Draft, FieldError? Error) WithNudge(Subscription draft, Subscription? before, int? nudge, string? level, NoticeLevel urgency)
    {
        (int? given, FieldError? error) = NudgeOf(nudge, level, urgency);
        if (error is not null)
        {
            return (null, error);
        }

        int? kept = given ?? before?.Nudge ?? (before is null ? 0 : null);
        // An admin-set mandatory subscription never goes quieter than the filter (owner to confirm); one it has already is kept.
        if (before is { Policy: SubscriptionPolicy.Mandatory } && kept < 0 && kept != before.Nudge)
        {
            return (null, new FieldError("nudge", "An administrator set this notification: it may not be quieter than the filter."));
        }

        // The nudge the migration kept, or an older app's level, goes as that level went; one the user chooses keeps a critical filter's guarantee.
        bool keptByLevel = nudge is null && given is not null;
        bool same = before is not null && kept == before.Nudge;
        Subscription nudged = draft with { Nudge = kept, NudgeKept = keptByLevel || (same && before!.NudgeKept) };
        // With a nudge, its stored level is the one it goes at; one from before with none keeps its own level (the migration gives it one).
        return (kept is null ? nudged with { Level = before?.Level ?? draft.Level } : Urgencies.Effective(nudged, urgency) with { Guaranteed = false }, null);
    }

    /// <summary>The filter's urgency, from its rules.</summary>
    private static NoticeLevel UrgencyOf(HttpContext context, string filterId) =>
        FilterRuleReader.UrgencyOf(context.RequestServices.GetRequiredService<FilterRuleStore>().Of(filterId), filterId);

    /// <summary>The subscriptions as the routes show them: each with its filter's urgency, its nudge and the level it goes at.</summary>
    private static Func<Subscription, SubscriptionModel> Models(HttpContext context)
    {
        IReadOnlyList<FilterRule> rules = context.RequestServices.GetRequiredService<FilterRuleStore>().All();
        return subscription => Model(subscription, FilterRuleReader.UrgencyOf(rules, subscription.FilterId));
    }

    /// <summary>
    /// The camera's follow rule, if any, and the public filters that cover it. Never a built-in: the filter's own rules card, where the rule shows too, is not drawn
    /// on a built-in, so a rule there could not be seen or taken away on the filter. <c>covers</c> false: the rule's filter was edited so that it leaves the camera
    /// out, and starts nothing there; <c>waitingForReturn</c>: a follow ended and the camera is not back at its return point, so the rule waits. <c>everything</c>:
    /// the camera follows any object of its own, with no filter; a rule left beside it would start nothing, so none is said.
    /// </summary>
    private static CameraFollowRuleModel FollowRuleOf(string cameraId, FilterStore filters, FilterRuleStore rules, AutotrackService autotrack, SettingsStore settings)
    {
        bool everything = settings.Resolve(cameraId).Settings.AutotrackFollowEverything;
        FilterRule? rule = everything ? null : rules.All().FirstOrDefault(one => one.Params is PtzAutotrackParams target && string.Equals(target.CameraId, cameraId, StringComparison.Ordinal));
        Filter? filter = rule is null ? null : filters.Find(rule.FilterId);
        AutotrackRuleChoice[] choices =
        [
            .. filters.All()
                .Where(one => one.Visibility == FilterVisibility.Public && one.BuiltIn is null
                    && one.Conditions is { } conditions && conditions.Covers(cameraId))
                .OrderBy(one => one.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(one => new AutotrackRuleChoice(one.Id, one.Name)),
        ];
        bool covers = filter?.Conditions is { } held && held.Covers(cameraId);
        return new CameraFollowRuleModel(filter?.Id, filter?.Name, rule?.Id, rule?.On ?? false, choices)
        {
            Covers = filter is null || covers,
            WaitingForReturn = (rule is not null || everything) && autotrack.WaitingForReturn(cameraId),
            Everything = everything,
        };
    }

    private static IResult CameraFollowRule(string id, CameraStore cameras, FilterStore filters, FilterRuleStore rules, AutotrackService autotrack, SettingsStore settings) =>
        cameras.Find(id) is null ? Problems.Missing("The device") : Results.Ok(FollowRuleOf(id, filters, rules, autotrack, settings));

    private static async Task<IResult> SetCameraFollowRuleAsync(
        string id, HttpContext context, CameraStore cameras, FilterStore filters, FilterRuleStore rules, AlertRuleStore alertRules, FeedViewStore views, FilterPaths paths, ZoneStore zones,
        SettingsStore settings, PtzStore ptz, Ptz.PtzService ptzService, AutotrackService autotrack, ILoggerFactory loggers)
    {
        JsonBody.Read<CameraFollowRuleRequest> body = await JsonBody.ReadAsync<CameraFollowRuleRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        if (cameras.Find(id) is null)
        {
            return Problems.Missing("The device");
        }

        User writer = context.Principal()!.User;
        string? wanted = body.Value!.FilterId is { Length: > 0 } given ? given : null;
        bool everything = body.Value.Everything == true;
        if (everything && wanted is not null)
        {
            return Problems.Invalid(new FieldError("everything", "Pick Everything or a filter, not both."));
        }

        if (wanted is not null && filters.Find(wanted) is { } chosen && WhoRuleRefusal(chosen.Conditions, "filterId") is { } faces)
        {
            return faces;
        }

        // One choice at a time across this route, the filter rules routes and the settings: the checks and the writes below see one state.
        await Autotrack.AutotrackApi.FollowChoice.WaitAsync(context.RequestAborted).ConfigureAwait(false);
        try
        {
            return everything
                ? ChooseEverything(id, context, writer, cameras, filters, rules, settings, ptz, ptzService, autotrack, loggers)
                : ChooseFilterOrOff(id, wanted, context, writer, cameras, filters, rules, alertRules, views, paths, zones, settings, ptz, ptzService, autotrack, loggers);
        }
        finally
        {
            Autotrack.AutotrackApi.FollowChoice.Release();
        }
    }

    /// <summary>
    /// Everything: the camera may follow, as for a filter's rule; any filter's rule for it is taken away first and Everything written last,
    /// so the two are never on at once. Everything not saved: the rule is put back; if that fails too, the answer says the camera now follows nothing.
    /// </summary>
    private static IResult ChooseEverything(
        string id, HttpContext context, User writer, CameraStore cameras, FilterStore filters, FilterRuleStore rules, SettingsStore settings, PtzStore ptz,
        Ptz.PtzService ptzService, AutotrackService autotrack, ILoggerFactory loggers)
    {
        if (CameraMayNotFollow(id, cameras, settings, ptz, ptzService) is { } off)
        {
            return off;
        }

        (_, IReadOnlyList<FilterRule> removed, FilterRuleRefusal refusal) = rules.PlaceFollow(writer, id, null, null);
        if (RuleRefused(refusal) is { } refusedPlace)
        {
            return refusedPlace;
        }

        AuditRemoved(context, loggers, filters, removed);
        if (SetEverything(context, id, true, cameras, settings))
        {
            return Results.Ok(FollowRuleOf(id, filters, rules, autotrack, settings));
        }

        string? back = null;
        if (removed.Count > 0 && rules.PlaceFollow(writer, id, removed[0].FilterId, null) is { Made: { } made })
        {
            back = filters.Find(made.FilterId)?.Name ?? made.FilterId;
            AuditFilter(context, loggers, AuditActions.FilterRuleChanged, made.FilterId, $"added the {FilterRuleKinds.PtzAutotrack} rule to the filter {back} again", "rule added");
        }

        return Problems.Of(StatusCodes.Status409Conflict, Problems.SettingsUnreadable, "The camera's settings cannot be saved now",
            (removed.Count == 0
                ? "Nothing was changed."
                : back is not null
                    ? $"The camera follows by {back} as before."
                    : "The filter's rule was taken away, so the camera now follows nothing by itself.")
            + " Open the camera's settings, save or discard what they hold, then choose again.");
    }

    /// <summary>
    /// A filter, or Off: Everything is switched off first, then the filter's rule placed (the camera's rule on any other removed in the same write). A rule
    /// that could not be placed puts Everything back; if that fails too, the answer says so.
    /// </summary>
    private static IResult ChooseFilterOrOff(
        string id, string? wanted, HttpContext context, User writer, CameraStore cameras, FilterStore filters, FilterRuleStore rules, AlertRuleStore alertRules,
        FeedViewStore views, FilterPaths paths, ZoneStore zones, SettingsStore settings, PtzStore ptz, Ptz.PtzService ptzService, AutotrackService autotrack,
        ILoggerFactory loggers)
    {
        Filter? filter = null;
        Func<SqliteConnection, SqliteTransaction, bool>? dwell = null;
        FieldError? full = null;
        if (wanted is not null)
        {
            if ((filter = filters.Find(wanted)) is null)
            {
                return Problems.Invalid(new FieldError("filterId", "Pick a filter saved in Bullseye."));
            }

            if (OldRouteOwns(filter, alertRules, views, paths) is { } owned)
            {
                return owned;
            }

            if (FollowRuleRefused(filter, new PtzAutotrackParams(id), cameras, settings, ptz, ptzService, replacing: true) is { } refused)
            {
                return refused;
            }

            dwell = DwellGuard(wanted, null, filter.Conditions, FilterEvents.Box(cameras, zones, settings), becomesLive: true, error => full = error);
        }

        bool wasEverything = settings.Camera(id).AutotrackFollowEverything == true;
        if (wasEverything && !SetEverything(context, id, false, cameras, settings))
        {
            return Problems.Of(StatusCodes.Status409Conflict, Problems.SettingsUnreadable, "The camera's settings cannot be saved now",
                "Nothing was changed: the camera still follows everything. Open the camera's settings, save or discard what they hold, then choose again.");
        }

        // The rule made on that filter and the camera's rule on any other removed, in one write.
        (FilterRule? made, IReadOnlyList<FilterRule> removed, FilterRuleRefusal refusal) = rules.PlaceFollow(writer, id, wanted, dwell);
        IResult? failed = full is not null
            ? Problems.Invalid(full)
            : refusal == FilterRuleRefusal.Exists && filter is not null
                ? Problems.Of(StatusCodes.Status409Conflict, Problems.RuleExists, $"{filter.Name} starts another camera's follows",
                    "A filter starts one camera's follows. Pick another filter, or make one for this camera.")
                : RuleRefused(refusal);
        if (failed is not null)
        {
            // Refused: Everything as it was.
            if (wasEverything && !SetEverything(context, id, true, cameras, settings))
            {
                return Problems.Of(StatusCodes.Status409Conflict, Problems.SettingsUnreadable, "The camera now follows nothing by itself",
                    "The filter could not be chosen, and Everything could not be put back. Choose again in the camera's Follow automatically.");
            }

            return failed;
        }

        if (made is not null)
        {
            AuditFilter(context, loggers, AuditActions.FilterRuleChanged, made.FilterId, $"added the {FilterRuleKinds.PtzAutotrack} rule to the filter {filter!.Name}", "rule added");
        }

        AuditRemoved(context, loggers, filters, removed);
        return Results.Ok(FollowRuleOf(id, filters, rules, autotrack, settings));
    }

    private static void AuditRemoved(HttpContext context, ILoggerFactory loggers, FilterStore filters, IReadOnlyList<FilterRule> removed)
    {
        foreach (FilterRule old in removed)
        {
            AuditFilter(context, loggers, AuditActions.FilterRuleChanged, old.FilterId, $"removed the {FilterRuleKinds.PtzAutotrack} rule of the filter {filters.Find(old.FilterId)?.Name ?? old.FilterId}", "rule removed");
        }
    }

    /// <summary>
    /// Switches the camera's Everything (<c>autotrack.follow_everything</c>) on, or off (its layer no longer holding it); false when the save could not be made.
    /// Nothing is written, so no new revision, when it is as asked already.
    /// </summary>
    private static bool SetEverything(HttpContext context, string cameraId, bool on, CameraStore cameras, SettingsStore settings)
    {
        if ((settings.Camera(cameraId).AutotrackFollowEverything == true) == on)
        {
            return true;
        }

        SettingsSaveResult saved = on
            ? settings.UpdateCamera(cameraId, new Dictionary<string, JsonElement> { [Bullseye.Control.Domain.Settings.SettingPaths.AutotrackFollowEverything] = JsonSerializer.SerializeToElement(true) })
            : settings.UpdateCamera(cameraId, new Dictionary<string, JsonElement>(), [Bullseye.Control.Domain.Settings.SettingPaths.AutotrackFollowEverything]);
        if (!saved.IsSaved)
        {
            return false;
        }

        string who = context.SignedInUser()?.Name ?? "-";
        context.Record(AuditActions.SettingsChanged, $"{who} changed settings for {cameras.Find(cameraId)?.Name ?? cameraId}: {Bullseye.Control.Domain.Settings.SettingPaths.AutotrackFollowEverything}.", cameraId);
        return true;
    }

    /// <summary>The kinds the rules routes write.</summary>
    private static bool Written(string kind) =>
        kind is FilterRuleKinds.Urgency or FilterRuleKinds.LegacyPriority or FilterRuleKinds.KeepFootage or FilterRuleKinds.PtzAutotrack;

    /// <summary>
    /// One filter per camera, checked inside a rule's write with what that write reads, so two writes at once cannot both pass it. The rule another
    /// filter has for the camera, found by <see cref="Check"/>, becomes the plain-words 409 of <see cref="Refused"/>.
    /// </summary>
    private sealed class OneFilterPerCamera(string cameraId, string filterId, string? ruleId)
    {
        private FilterRule? _other;

        public bool Check(SqliteConnection connection, SqliteTransaction transaction)
        {
            _other = FilterRuleStore.FollowRulesOf(connection, transaction, cameraId).FirstOrDefault(rule => rule.Id != ruleId && rule.FilterId != filterId);
            return _other is null;
        }

        public IResult? Refused(CameraStore cameras, FilterStore filters)
        {
            if (_other is not { } other)
            {
                return null;
            }

            string camera = cameras.Find(cameraId)?.Name ?? cameraId;
            string name = filters.Find(other.FilterId)?.Name ?? "another filter";
            return Problems.Of(StatusCodes.Status409Conflict, Problems.RuleExists, $"{camera} already follows by {name}",
                $"A camera follows by one filter. Turn it off on {name}, or choose the filter in the camera's Autotrack settings.");
        }
    }

    /// <summary>
    /// Why a follow rule may not go on <paramref name="filter"/>, in plain words; null when it may. The filter is not a built-in (whose rules card is
    /// not drawn, so the rule could not be seen there); its camera is a camera of the box that the filter covers, and that may follow: autotrack and detection
    /// on, a PTZ that moves, and something that turns it (its steps or pulses, as for a click). One filter per camera is checked inside the write.
    /// </summary>
    /// <param name="replacing">The camera's Follow automatically is choosing this filter, so Everything goes with it; elsewhere a camera that follows everything
    /// takes no filter's rule (one select).</param>
    internal static IResult? FollowRuleRefused(Filter filter, PtzAutotrackParams target, CameraStore cameras, SettingsStore settings, PtzStore ptz, Ptz.PtzService ptzService, bool replacing = false)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(ptzService);
        if (cameras.Find(target.CameraId) is not { } camera)
        {
            return Problems.Invalid(new FieldError("params.camera_id", "Pick a camera added to Bullseye."));
        }

        if (filter.BuiltIn is not null)
        {
            return Problems.Invalid(new FieldError("params.camera_id", $"{filter.Name} is built in, so it cannot start a follow. Make a filter for {camera.Name} and pick that one."));
        }

        if (filter.Conditions is not { } conditions || !conditions.Covers(camera.Id))
        {
            return Problems.Invalid(new FieldError("params.camera_id", $"This filter leaves out {camera.Name}, so it could never start a follow there. Pick a camera the filter covers, or add {camera.Name} to its cameras."));
        }

        if (!replacing && settings.Resolve(camera.Id).Settings.AutotrackFollowEverything)
        {
            return Problems.Of(StatusCodes.Status409Conflict, Problems.RuleExists, $"{camera.Name} follows everything",
                $"{camera.Name} follows any object it detects, with no filter. To follow by {filter.Name}, choose it in the camera's Follow automatically.");
        }

        return CameraMayNotFollow(camera.Id, cameras, settings, ptz, ptzService);
    }

    /// <summary>Why a camera may not follow by itself, in plain words (autotrack and detection on, a PTZ that turns); null when it may.</summary>
    internal static IResult? CameraMayNotFollow(string cameraId, CameraStore cameras, SettingsStore settings, PtzStore ptz, Ptz.PtzService ptzService)
    {
        ArgumentNullException.ThrowIfNull(ptzService);
        if (cameras.Find(cameraId) is not { } camera)
        {
            return Problems.Invalid(new FieldError("params.camera_id", "Pick a camera added to Bullseye."));
        }

        Bullseye.Control.Domain.Settings.EffectiveSettings effective = Autotrack.AutotrackApi.Effective(settings.Resolve(camera.Id), ptz.Capabilities(camera.Id));
        if (Autotrack.AutotrackApi.Off(camera, effective, ptz.Capabilities(camera.Id), ptzService.Route(camera.Id)) is not null)
        {
            string why = ptz.Capabilities(camera.Id) is { NoWayHome: true }
                ? $"{camera.Name} can't say where it points and its own home did not pass the PTZ test, so it can't follow."
                : !effective.AutotrackEnabled
                ? $"Autotrack is off for {camera.Name}. Switch on Autotrack in the camera's PTZ settings first."
                : !effective.DetectionEnabled
                    ? $"Detection is off for {camera.Name}, so there is nothing to follow. Switch on detection for the camera first."
                    : $"{camera.Name} has no PTZ move that turns it, so it cannot follow.";
            return Problems.Invalid(new FieldError("params.camera_id", why));
        }

        return null;
    }

    private static FilterRuleParams? ParamsOf(string kind, JsonElement? sent)
    {
        if (!Written(kind))
        {
            return null;
        }

        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (sent is { ValueKind: JsonValueKind.Object } given)
        {
            foreach (JsonProperty property in given.EnumerateObject().Where(property => property.Name != "version"))
            {
                fields[property.Name] = property.Value;
            }
        }
        else if (sent is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
        {
            return null;
        }

        fields["version"] = JsonSerializer.SerializeToElement(FilterRuleParams.Version);
        return FilterRuleParams.FromJson(kind, JsonSerializer.Serialize(fields));
    }

    private static string NewId() => Bullseye.Security.GlobalIds.New(DateTimeOffset.UtcNow, Random);

    /// <summary>
    /// Until the switchover: a filter that is still an alert rule's or a feed view's is written and deleted through its rule or view only (the
    /// old routes sync it), so an edit here is never lost at the rule's next save, and nothing is left half-gone. 409 <c>filter-in-use</c>.
    /// Once switched the new tables are the truth: such a filter is written here like any other, and its delete takes its old row with it
    /// (<see cref="FilterStore.Remove"/>).
    /// </summary>
    private static IResult? OldRouteOwns(Filter filter, AlertRuleStore alertRules, FeedViewStore views, FilterPaths paths) =>
        paths.SwitchedAt is null && (alertRules.Find(filter.Id) is not null || (filter.OwnerUserId is { } owner && views.Find(owner, filter.Id) is not null))
            ? Problems.Of(StatusCodes.Status409Conflict, Problems.FilterInUse, "This filter is still an alert rule or a feed view",
                "Edit or delete it in Rules, or as a view of the feed; its filter follows.")
            : null;

    private static IResult BuiltIn() =>
        Problems.Of(StatusCodes.Status409Conflict, Problems.BuiltinRule, "A built-in filter cannot be changed or deleted", "Hide it from your list instead.");

    /// <summary>A private filter is written by its owner only (an admin may read it); a public one by an admin only.</summary>
    private static IResult? MayNotWrite(Filter filter, Principal viewer) =>
        filter.Visibility == FilterVisibility.Public
            ? viewer.User.Role == Role.Admin ? null : Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "Only an admin changes a public filter")
            : filter.OwnerUserId == viewer.User.Id ? null : Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "Only its owner changes a private filter");

    private static IResult? Refused(FilterRefusal refusal, int count) => refusal switch
    {
        FilterRefusal.None => null,
        FilterRefusal.NameTaken => Problems.Invalid(new FieldError("name", "Another filter has this name.")),
        FilterRefusal.TooMany => Problems.Invalid(new FieldError("name",
            $"You have {count.ToString(CultureInfo.InvariantCulture)} private filters; at most {FilterLimits.MaxPrivatePerUser.ToString(CultureInfo.InvariantCulture)}.")),
        FilterRefusal.NotFound => Problems.Missing("The filter"),
        FilterRefusal.BuiltIn => BuiltIn(),
        FilterRefusal.OfModule => Problems.Of(StatusCodes.Status409Conflict, Problems.ModuleFilter, "This filter belongs to a module's list",
            "Rename or delete the list instead, on the module's own screen; its filter goes along. What the filter matches and who it tells can be changed here."),
        FilterRefusal.KeepsItsList => Problems.Invalid(new FieldError("conditions", "This filter is a list's own: it keeps that list and takes no other. Make a filter of your own for several lists.")),
        FilterRefusal.NotToPrivate => Problems.Invalid(new FieldError("visibility", "A public filter stays public: others may have placed it, subscribed to it or put rules on it.")),
        _ => Problems.Invalid(new FieldError(string.Empty, "The filter was not written.")),
    };

    private static IResult? RuleRefused(FilterRuleRefusal refusal) => refusal switch
    {
        FilterRuleRefusal.None => null,
        FilterRuleRefusal.NotAdmin => Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "Only an admin writes rules"),
        FilterRuleRefusal.NoFilter => Problems.Missing("The filter"),
        FilterRuleRefusal.NoRule => Problems.Missing("The rule"),
        FilterRuleRefusal.Exists => Problems.Of(StatusCodes.Status409Conflict, Problems.RuleExists, "The filter has a rule of this kind already", "Change that rule instead."),
        FilterRuleRefusal.NotPublic => Problems.Of(StatusCodes.Status409Conflict, Problems.RulesPublicOnly, "Rules go on public filters only", "A rule acts for everyone; make the filter public first."),
        _ => Problems.Invalid(new FieldError(string.Empty, "The rule was not written.")),
    };

    /// <summary>Whose eyes a filter is answered through: the reader's scope, who they are, which camera each zone is on, and the groups filters are listed under.</summary>
    internal sealed record Viewing(FilterReader Reader, string UserId, IReadOnlyDictionary<string, string> ZoneCameras, FilterListGroups Groups);

    internal static Viewing ViewingOf(Principal viewer, CameraStore cameras, ZoneStore zones, FilterListGroups groups) =>
        new(ReaderOf(viewer, cameras), viewer.User.Id, FeedApi.ZonesOf(cameras, zones).GroupBy(zone => zone.ZoneId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().CameraId, StringComparer.Ordinal), groups);

    /// <summary>The condition fields that hold zone picks: a pick by id of a zone on a camera the reader may not see is left out of them.</summary>
    private static readonly string[] ZoneFields = ["include", "leaveOut", "zones"];

    /// <summary>
    /// The filter as the reader may read it (PR 137). The owner's own private filter is theirs, never cut. Elsewhere, cameras the
    /// reader may not see are left out of the camera conditions, and zone picks by id of zones on those cameras out of the zone, dwell,
    /// moving, count and first-step conditions; each such condition says how many entries it holds that the reader may not see
    /// (<c>hidden</c>), so an include of only hidden cameras never reads as "any camera", and the filter counts the cameras
    /// (<c>hiddenCameras</c>). Line conditions name lines, not cameras, and are left as they are.
    /// </summary>
    internal static FilterModel Model(Filter filter, Viewing viewing)
    {
        FilterReader reader = viewing.Reader;
        bool cut = reader.Cameras is not null && !(filter.OwnerUserId is { } owner && owner == viewing.UserId);
        bool Sees(string camera) => reader.Cameras is null || reader.Cameras.Contains(camera, StringComparer.Ordinal);
        var hidden = new HashSet<string>(StringComparer.Ordinal);

        int Strip(JsonArray group)
        {
            foreach (JsonObject condition in group.OfType<JsonObject>())
            {
                string? kind = condition["kind"]?.GetValue<string>();
                int left = 0;
                if (kind == CameraCondition.Name)
                {
                    foreach (string field in new[] { "include", "leaveOut" })
                    {
                        if (condition[field] is JsonArray cameras)
                        {
                            foreach (JsonNode? camera in cameras.ToList())
                            {
                                if (camera?.GetValue<string>() is { } id && !Sees(id))
                                {
                                    hidden.Add(id);
                                    cameras.Remove(camera);
                                    left++;
                                }
                            }
                        }
                    }
                }
                else if (kind == AnyOfCondition.Name && condition["groups"] is JsonArray groups)
                {
                    foreach (JsonArray inner in groups.OfType<JsonArray>())
                    {
                        Strip(inner);
                    }
                }
                else if (kind is ZoneCondition.Name or DwellCondition.Name or MovingCondition.Name or CountCondition.Name or FirstStepCondition.Name)
                {
                    foreach (string field in ZoneFields)
                    {
                        if (condition[field] is JsonArray picks)
                        {
                            foreach (JsonNode? pick in picks.ToList())
                            {
                                if (pick?["id"]?.GetValue<string>() is { } zone && viewing.ZoneCameras.TryGetValue(zone, out string? camera) && !Sees(camera))
                                {
                                    hidden.Add(camera);
                                    picks.Remove(pick);
                                    left++;
                                }
                            }
                        }
                    }
                }

                if (left > 0)
                {
                    condition["hidden"] = left;
                }
            }

            return hidden.Count;
        }

        JsonElement? conditions = null;
        if (filter.Conditions is { } read)
        {
            JsonNode root = JsonNode.Parse(read.ToJson())!;
            if (cut && root["all"] is JsonArray all)
            {
                Strip(all);
            }

            conditions = JsonSerializer.SerializeToElement(root);
        }

        return new FilterModel(
            filter.Id,
            filter.Name,
            filter.Visibility == FilterVisibility.Public ? "public" : "private",
            filter.BuiltIn,
            filter.OwnerUserId,
            filter.CreatedBy,
            conditions,
            filter.Revision,
            filter.Created,
            filter.Updated,
            hidden.Count,
            filter.Note,
            viewing.Groups.GroupOf(filter, viewing.UserId),
            filter.Module);
    }

    private static SubscriptionModel Model(Subscription subscription, NoticeLevel urgency) => new(
        subscription.Id,
        subscription.UserId,
        subscription.FilterId,
        subscription.Channels,
        NoticeLevels.Name(Urgencies.LevelOf(subscription, urgency)),
        subscription.Break is { } pause ? (int)pause.TotalSeconds : null,
        subscription.QuietHours?.Days,
        subscription.SetBy,
        subscription.SetByUserId,
        subscription.Policy == SubscriptionPolicy.Mandatory ? "mandatory" : "may_leave",
        subscription.PausedUntil,
        subscription.MayLeave,
        subscription.FollowsLevel)
    {
        Nudge = subscription.Nudge ?? Urgencies.NudgeFor(subscription.Level, urgency),
        Urgency = NoticeLevels.Name(urgency),
        NudgeKept = subscription.Nudge is null || subscription.NudgeKept,
    };

    private static FilterRuleModel Model(FilterRule rule) => new(
        rule.Id,
        rule.FilterId,
        Shown(rule.Kind),
        rule.Params is { } @params ? ParamsJson(@params) : null,
        rule.On,
        rule.OffUntil,
        rule.MadeByUserId,
        rule.Created,
        rule.Updated);

    private static FilterRuleBadge Badge(FilterRule rule) =>
        new(Shown(rule.Kind), rule.On, rule.OffUntil,
            rule.Params is { } @params && ParamsJson(@params).TryGetProperty("level", out JsonElement level) && level.ValueKind == JsonValueKind.String ? level.GetString() : null);

    /// <summary>A rule's kind as the routes name it: a priority rule not rewritten yet is the filter's urgency ("Priority" leaves the API).</summary>
    private static string Shown(string kind) => kind == FilterRuleKinds.LegacyPriority ? FilterRuleKinds.Urgency : kind;

    /// <summary>The params without their version, as the routes take them.</summary>
    private static JsonElement ParamsJson(FilterRuleParams @params)
    {
        using JsonDocument document = JsonDocument.Parse(FilterRuleParams.ToJson(@params));
        Dictionary<string, JsonElement> fields = document.RootElement.EnumerateObject().Where(property => property.Name != "version")
            .ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal);
        return JsonSerializer.SerializeToElement(fields);
    }

    private static void Audit(HttpContext context, ILoggerFactory loggers, Filter filter, string change) =>
        AuditFilter(context, loggers, AuditActions.FilterChanged, filter.Id, $"{change} the filter {filter.Name}", change);

    /// <summary>Audits a write about a filter (every filter write, every rule write, every subscription an admin sets for someone), the filter's id as its target.</summary>
    private static void AuditFilter(HttpContext context, ILoggerFactory loggers, string action, string filterId, string words, string change)
    {
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.FilterChanged(logger, filterId, change);
        string who = context.SignedInUser()?.Name ?? "A user";
        context.Record(context.Audit(action, $"{who} {words}.", target: filterId));
    }
}
