using System.Globalization;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>A corner of a zone: fractions 0 to 1 of the sub-stream picture, from its top left.</summary>
public sealed record ZonePointModel(double X, double Y);

/// <summary>
/// A zone (1d D9), as the zones routes answer it and take it. <paramref name="Kind"/> is <c>alert</c>, <c>exclude</c> or
/// <c>motion_mask</c>; <paramref name="Labels"/> (person, vehicle, animal) and <paramref name="Schedule"/> (7 strings of 24
/// <c>0</c>/<c>1</c>, Monday first, in the box's time zone; null is always) belong to an alert zone; <paramref name="MinBoxHeight"/>
/// is percent of the picture's height, null for the camera's <c>detection.min_box_height</c>; <paramref name="Color"/> names a
/// colour token. A zone sent without an id, or with one this camera's zones do not have, is given a new id. <paramref name="RuleId"/>,
/// in an answer only: the alert rule made from an alert zone, whose labels and schedule the zone answers and which alone
/// edits them since the Rules tab (15f); null for any other zone, or when the rule was edited to name other zones.
/// </summary>
public sealed record ZoneModel(
    string Id,
    string Name,
    string Kind,
    IReadOnlyList<ZonePointModel> Points,
    IReadOnlyList<string> Labels,
    IReadOnlyList<string>? Schedule,
    double? MinBoxHeight,
    string Color,
    string? RuleId = null);

/// <summary>A corner of a zone as sent: both coordinates are needed, so one left out is refused on its point rather than read as 0.</summary>
public sealed record ZonePointRequest(double? X, double? Y);

/// <summary>
/// A zone as <c>PUT devices/{id}/zones</c> takes it: <see cref="ZoneModel"/>, with the id optional. A new zone is sent without one,
/// and a zone keeps its id only when it is one of this camera's (the server makes the others).
/// </summary>
public sealed record ZoneRequest(
    string Name,
    string Kind,
    IReadOnlyList<ZonePointRequest> Points,
    IReadOnlyList<string> Labels,
    IReadOnlyList<string>? Schedule,
    double? MinBoxHeight,
    string Color,
    string? Id = null);

/// <summary>
/// A camera's zones, and the zone editor's picture (1d Task 12a). A camera the user may not see answers 404, as one that does not
/// exist; a camera they see with a right missing answers 403 (<see cref="Access.RequireCameraAccess"/>).
/// <list type="bullet">
/// <item><c>GET devices/{id}/zones</c> needs <c>ViewEvents</c>.</item>
/// <item><c>PUT devices/{id}/zones</c> needs <c>EditCamera</c> (the EditDeviceSettings right) and replaces the whole list, checked by
/// <see cref="ZoneRules"/>: 422 with one field error per problem.</item>
/// <item><c>GET devices/{id}/snapshot?width=</c> (320, the default, or 640) needs <c>ViewRecordings</c> or <c>EditCamera</c>: it is a
/// picture of recorded footage, the last keyframe of the newest closed sub-stream segment, made by the stills of 1c. The open segment
/// is never asked for.</item>
/// </list>
/// </summary>
public static class ZonesApi
{
    /// <summary>16 zones of 32 points, with names, labels and schedules, fit well within this.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    /// <summary>
    /// How far back from the end of the newest footage the closed segment is looked for: the segment being written and the one before
    /// it, at the longest segment length.
    /// </summary>
    public static readonly TimeSpan ClosedSegmentWindow = SettingLimits.MaxSegmentLength * 2;

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("devices/{id}/zones", List)
            .WithName("ListZones").WithTags("Zones")
            .RequireCameraAccess(AccessAction.ViewEvents)
            .Produces<IReadOnlyList<ZoneModel>>();

        api.MapPut("devices/{id}/zones", PutAsync)
            .WithName("PutZones").WithTags("Zones")
            .RequireCameraAccess(AccessAction.EditCamera)
            .TakesJson<List<ZoneRequest>>()
            .Produces<IReadOnlyList<ZoneModel>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("devices/{id}/snapshot", SnapshotAsync)
            .WithName("GetSnapshot").WithTags("Zones")
            .RequireCameraAccess(AccessAction.ViewRecordings, AccessAction.EditCamera).ServesFootage()
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static IResult List(string id, ZoneStore zones, HttpContext context) => Results.Ok(Models(id, zones.List(id), context));

    private static async Task<IResult> PutAsync(string id, HttpContext context, ZoneStore zones, CameraStore cameras, TimeProvider time, ILoggerFactory loggers)
    {
        JsonBody.Read<List<ZoneRequest?>> body = await JsonBody.ReadAsync<List<ZoneRequest?>>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        ZoneCheck check = ZoneRules.Check([.. body.Value!.Select(Draft)], zones.Ids(id), () => GlobalIds.New(time.GetUtcNow(), Random));
        if (check.Problems.Count > 0)
        {
            return Problems.Invalid([.. check.Problems.Select(found => new FieldError(found.Path, found.Message))]);
        }

        List<FieldError> owned = RuleOwned(id, zones.List(id), check.Zones, context);
        if (owned.Count > 0)
        {
            return Problems.Invalid([.. owned]);
        }

        if (!zones.Replace(id, check.Zones))
        {
            return Problems.Missing("The device");
        }

        int points = check.Zones.Sum(zone => zone.Points.Count);
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.ZonesSaved(logger, id, check.Zones.Count, points);
        string camera = cameras.Find(id)?.Name ?? id;
        context.Record(AuditActions.SettingsChanged, string.Create(CultureInfo.InvariantCulture, $"{context.SignedInUser()?.Name ?? "A user"} changed the zones of {camera}: {check.Zones.Count} zones."), id);
        return Results.Ok(Models(id, zones.List(id), context));
    }

    /// <summary>
    /// The zone editor's picture: the last keyframe of the newest closed sub-stream segment, at 320 or 640 px. It is newer as the
    /// camera records, so the browser asks each time.
    /// </summary>
    private static async Task<IResult> SnapshotAsync(string id, string? width, HttpContext context, IMediaCore media, StillService stills, StillRelayLimit limit, StillMeasurements measurements, TimeProvider time, ILoggerFactory loggers)
    {
        int widthPx = StillWidths.Default;
        if (width is not null && (!int.TryParse(width, NumberStyles.None, CultureInfo.InvariantCulture, out widthPx) || !StillWidths.IsAllowed(widthPx)))
        {
            return Problems.Invalid(new FieldError("width", "Must be 320 or 640."));
        }

        using IDisposable? place = FootageSearchApi.EnterStill(context, limit, measurements, loggers);
        if (place is null)
        {
            return FootageSearchApi.Busy(context);
        }

        long? atMs;
        try
        {
            atMs = await NewestClosedKeyframeAsync(media, id, time.GetUtcNow(), context.RequestAborted).ConfigureAwait(false);
        }
        catch (MediaUnavailableException)
        {
            return AdoptionApi.MediaDown();
        }
        catch (MediaRefusedException)
        {
            return Problems.Missing("The recording");
        }

        if (atMs is not { } moment)
        {
            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            ControlLog.SnapshotNoClosedSegment(logger, id);
            return Problems.Missing("The recording");
        }

        StillResult result = await stills.GetAsync(context.SignedInUser()?.Name ?? "-", id, "sub", moment, widthPx, context.RequestAborted).ConfigureAwait(false);
        return await FootageSearchApi.AnswerStillAsync(context, result, "private, no-cache").ConfigureAwait(false);
    }

    /// <summary>
    /// The last millisecond of the newest closed sub-stream segment, the moment whose keyframe at or before it is that segment's last;
    /// null when there is none. The newest footage is found with the footage lookup before now (however long ago it was), then the
    /// segments near its end are listed and the open one is passed over. When the newest stretch holds only the open segment, the
    /// stretch before it is looked at once more.
    /// </summary>
    internal static async Task<long?> NewestClosedKeyframeAsync(IMediaCore media, string camera, DateTimeOffset now, CancellationToken cancellation)
    {
        long before = now.ToUnixTimeMilliseconds();
        for (int lookup = 0; lookup < 2; lookup++)
        {
            Wire.FootageReply footage = await media.GetPreviousFootageAsync(
                new Wire.PreviousFootageRequest { CameraId = camera, Role = Wire.StreamRole.Sub, BeforeUnixMs = before, Count = 1 },
                cancellation).ConfigureAwait(false);
            if (footage.Ranges.Count == 0)
            {
                return null;
            }

            Wire.TimeRange range = footage.Ranges[^1];
            long from = Math.Max(range.StartUnixMs, range.EndUnixMs - (long)ClosedSegmentWindow.TotalMilliseconds);
            Wire.SegmentsReply segments = await media.ListSegmentsAsync(
                // A picture to draw zones on: the newest closed segment the index holds is as good as any while it is rebuilt.
                new Wire.SegmentsRequest { CameraId = camera, Role = Wire.StreamRole.Sub, FromUnixMs = from, ToUnixMs = range.EndUnixMs, AcceptIncomplete = true },
                cancellation).ConfigureAwait(false);
            if (segments.Segments.Where(segment => !segment.Open).MaxBy(segment => segment.StartUnixMs) is { } closed)
            {
                return closed.StartUnixMs + Math.Max(0, closed.DurationMs - 1);
            }

            if (segments.Segments.Where(segment => segment.Open).MinBy(segment => segment.StartUnixMs) is not { } open || open.StartUnixMs >= before)
            {
                return null;
            }

            before = open.StartUnixMs;
        }

        return null;
    }

    /// <summary>
    /// The zones as answered. An alert zone with a rule made from it that still names it alone answers that rule's id, and the rule's
    /// labels and schedule (since 15f the rule is their one place; a zone split by label answers its rules' labels together).
    /// </summary>
    private static List<ZoneModel> Models(string cameraId, IReadOnlyList<Zone> zones, HttpContext context)
    {
        IReadOnlyList<Domain.Alerts.AlertRule> rules = context.RequestServices.GetService<AlertRuleStore>()?.List() ?? [];
        return [.. zones.Select(zone => Model(zone, zone.Kind == ZoneKind.Alert ? ZoneRuleShim.RulesOf(rules, cameraId, zone.Id) : []))];
    }

    /// <summary>The labels an alert zone answers from its rules: their labels together, in the order the rules name them.</summary>
    private static List<string> LabelsOf(IReadOnlyList<Domain.Alerts.AlertRule> rules) =>
        [.. rules.SelectMany(rule => rule.Conditions.Labels.Include).Distinct(StringComparer.Ordinal)];

    private static ZoneModel Model(Zone zone, IReadOnlyList<Domain.Alerts.AlertRule> rules) => new(
        zone.Id,
        zone.Name,
        ZoneRules.NameOf(zone.Kind),
        [.. zone.Points.Select(point => new ZonePointModel(point.X, point.Y))],
        rules.Count > 0 ? LabelsOf(rules) : zone.Labels,
        rules.Count > 0 ? rules[0].Schedule?.Days : zone.Schedule?.Days,
        zone.MinBoxHeight,
        zone.Color,
        rules.Count > 0 ? rules[0].Id : null);

    /// <summary>
    /// The field errors of a save that changes the labels or the schedule of a saved alert zone whose rule holds them (15f): those are
    /// edited in the rule. Values equal to the rule's (as the zones route answers them) or to the zone's stored ones (a tab read before
    /// the rule was edited) are taken back as they are and change nothing.
    /// </summary>
    private static List<FieldError> RuleOwned(string cameraId, IReadOnlyList<Zone> before, IReadOnlyList<Zone> after, HttpContext context)
    {
        var errors = new List<FieldError>();
        IReadOnlyList<Domain.Alerts.AlertRule> rules = context.RequestServices.GetService<AlertRuleStore>()?.List() ?? [];
        for (int i = 0; i < after.Count; i++)
        {
            Zone zone = after[i];
            Zone? stored = before.FirstOrDefault(old => old.Id == zone.Id && old.Kind == ZoneKind.Alert);
            IReadOnlyList<Domain.Alerts.AlertRule> mine = zone.Kind == ZoneKind.Alert && stored is not null ? ZoneRuleShim.RulesOf(rules, cameraId, zone.Id) : [];
            if (mine.Count == 0)
            {
                continue;
            }

            string path = string.Create(CultureInfo.InvariantCulture, $"zones[{i}]");
            string words = $"Edit it in the alert rule {mine[0].Name}.";
            if (!SameLabels(zone.Labels, LabelsOf(mine)) && !SameLabels(zone.Labels, stored!.Labels))
            {
                errors.Add(new FieldError(path + ".labels", words));
            }

            if (!SameHours(zone.Schedule?.Days, mine[0].Schedule?.Days) && !SameHours(zone.Schedule?.Days, stored!.Schedule?.Days))
            {
                errors.Add(new FieldError(path + ".schedule", words));
            }
        }

        return errors;
    }

    private static bool SameLabels(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
        a.Order(StringComparer.Ordinal).SequenceEqual(b.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    private static bool SameHours(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        a is null ? b is null : b is not null && a.SequenceEqual(b, StringComparer.Ordinal);

    /// <summary>A zone as sent, with whatever is missing left null for the rules to name.</summary>
    private static ZoneDraft? Draft(ZoneRequest? model) => model is null
        ? null
        : new ZoneDraft(
            model.Id,
            model.Name,
            model.Kind,
            model.Points is null ? null : [.. model.Points.Select(point => point is { X: double x, Y: double y } ? new ZonePoint(x, y) : (ZonePoint?)null)],
            model.Labels,
            model.Schedule,
            model.MinBoxHeight,
            model.Color);
}
