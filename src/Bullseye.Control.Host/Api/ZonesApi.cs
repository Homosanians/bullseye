using System.Globalization;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>A corner of a zone: fractions 0 to 1 of the sub-stream picture, from its top left.</summary>
public sealed record ZonePointModel(double X, double Y);

/// <summary>A filter that refers to a zone: its id and name, for the zone editor's "Used by".</summary>
public sealed record ZoneUserModel(string Id, string Name);

/// <summary>
/// A zone, as the zones routes answer it. <paramref name="Kind"/> is <c>zone</c> (a place: it tags detections, and
/// filters refer to it), <c>object_mask</c> (an object of its <paramref name="Labels"/>, every label when none, is no detection there),
/// <c>privacy_mask</c> (blacked out wherever the picture is shown; refused on a camera that turns) or
/// <c>motion_mask</c>. A zone carries no labels or schedule: they live on filters, so a zone and a motion mask answer no
/// labels. <paramref name="MinBoxHeight"/> is percent of the picture's height, null for the camera's <c>detection.min_box_height</c>;
/// <paramref name="Color"/> names a colour token. <paramref name="UsedBy"/>: the filters the signed-in user may use (the built-in and
/// public ones and their own) that refer to it (<see cref="ZoneUses"/>), by name; never anyone else's private filter.
/// <paramref name="Schedule"/> is always null, kept for one release so that a tab of the web app from before zones lost their schedule, which
/// reads it, still loads the zones; remove it in the release after.
/// </summary>
public sealed record ZoneModel(
    string Id,
    string Name,
    string Kind,
    IReadOnlyList<ZonePointModel> Points,
    IReadOnlyList<string> Labels,
    double? MinBoxHeight,
    string Color,
    IReadOnlyList<ZoneUserModel> UsedBy,
    IReadOnlyList<string>? Schedule = null);

/// <summary>
/// A camera's privacy masks for a player (<c>GET devices/{id}/privacy-masks</c>, for anyone who may watch the camera live or recorded):
/// each a polygon of fractions of the picture, to black out at display. Empty for a camera with none.
/// </summary>
public sealed record PrivacyMasksModel(IReadOnlyList<IReadOnlyList<ZonePointModel>> Masks);

/// <summary>A corner of a zone as sent: both coordinates are needed, so one left out is refused on its point rather than read as 0.</summary>
public sealed record ZonePointRequest(double? X, double? Y);

/// <summary>
/// A zone as <c>PUT devices/{id}/zones</c> takes it: <see cref="ZoneModel"/> without <c>usedBy</c>, the id optional. A new zone is sent
/// without one, and a zone keeps its id only when it is one of this camera's (the server makes the others). An older client's values are
/// still taken: the kinds <c>alert</c> and <c>exclude</c> are read as <c>zone</c> and <c>object_mask</c>, and a zone's labels and
/// <paramref name="Schedule"/> are dropped (a mask's schedule is refused: a mask has none).
/// </summary>
public sealed record ZoneRequest(
    string Name,
    string Kind,
    IReadOnlyList<ZonePointRequest> Points,
    double? MinBoxHeight,
    string Color,
    IReadOnlyList<string>? Labels = null,
    IReadOnlyList<string>? Schedule = null,
    string? Id = null);

/// <summary>
/// A camera's zones, and the zone editor's picture. A camera the user may not see answers 404, as one that does not
/// exist; a camera they see with a right missing answers 403 (<see cref="Access.RequireCameraAccess"/>).
/// <list type="bullet">
/// <item><c>GET devices/{id}/zones</c> needs <c>ViewEvents</c>.</item>
/// <item><c>PUT devices/{id}/zones</c> needs <c>EditCamera</c> (the EditDeviceSettings right) and replaces the whole list, checked by
/// <see cref="ZoneRules"/>: 422 with one field error per problem.</item>
/// <item><c>GET devices/{id}/snapshot?width=</c> (320, the default, or 640) needs <c>ViewRecordings</c> or <c>EditCamera</c>: it is a
/// picture of recorded footage, the last keyframe of the newest closed sub-stream segment, made by the stills. The open segment
/// is never asked for.</item>
/// </list>
/// </summary>
public static class ZonesApi
{
    /// <summary>Why a privacy mask on a camera that turns is refused.</summary>
    public const string PtzPrivacyMaskRefused = "A camera that turns cannot have a privacy mask yet: once it turns, the mask would cover the wrong place.";

    /// <summary>Why a privacy mask is refused on a camera that could not say whether it turns.</summary>
    public const string PtzPrivacyMaskUnknown = "Bullseye could not tell whether this camera turns, so it cannot have a privacy mask yet. Try again when the camera answers.";

    /// <summary>16 zones of 24 points, with names and labels (and an older client's schedules), fit well within this.</summary>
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

        // Every viewer of the camera's pictures, live or recorded, gets its privacy masks to black them out at display. The
        // recordings' routes ask ViewRecordings alone, so either right answers here; a camera the user may do neither on is not there.
        api.MapGet("devices/{id}/privacy-masks", (string id, HttpContext context, CameraStore cameras) =>
            {
                if (context.Principal() is not { } principal)
                {
                    return Problems.NoSession();
                }

                if (!CameraIds.IsCanonical(id) || cameras.Find(id) is null
                    || !(AccessControl.Decide(principal, AccessAction.ViewLive, id).Allowed || AccessControl.Decide(principal, AccessAction.ViewRecordings, id).Allowed))
                {
                    return Problems.Missing("The device");
                }

                return Results.Ok(new PrivacyMasksModel([.. (context.RequestServices.GetService<PrivacyMasks>()?.Of(id) ?? [])
                    .Select(mask => (IReadOnlyList<ZonePointModel>)[.. mask.Select(point => new ZonePointModel(point.X, point.Y))])]));
            })
            .WithName("GetPrivacyMasks").WithTags("Zones")
            .RequireAccess(AccessAction.UseApp)
            .Produces<PrivacyMasksModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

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

        // A privacy mask is drawn on one picture of the camera. A camera that turns shows other pictures, where the mask would cover the
        // wrong place, and the box keeps no record of where it pointed for playback and exports: none is taken until it can follow it. A
        // camera the box can reach by ONVIF whose PTZ is not known yet is asked; one that cannot be asked is refused too (fail closed).
        if (check.Zones.Any(zone => zone.Kind == ZoneKind.PrivacyMask) && await TurnsAsync(id, context).ConfigureAwait(false) is { } turns)
        {
            return Problems.Invalid([.. check.Zones
                .Select((zone, index) => (zone, index))
                .Where(each => each.zone.Kind == ZoneKind.PrivacyMask)
                .Select(each => new FieldError(string.Create(CultureInfo.InvariantCulture, $"zones[{each.index}].kind"), turns))]);
        }

        // Zones are places: the save touches no filter and no rule, whatever it adds, changes or removes.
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

    /// <summary>How long a camera whose PTZ is not known is given to say whether it turns, before a privacy mask is refused.</summary>
    internal static readonly TimeSpan TurnsAskTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Why the camera takes no privacy mask, because it turns or may: null when it does not. Known capabilities decide; a camera added
    /// by its stream addresses (no ONVIF) has no PTZ the box drives; any other is asked, and one that does not answer counts as turning.
    /// </summary>
    private static async Task<string?> TurnsAsync(string id, HttpContext context)
    {
        // PTZ controls switched off (ptz.enabled): the camera counts as fixed, and nothing of the box turns it.
        if (context.RequestServices.GetService<SettingsStore>()?.Resolve(id).Settings.PtzEnabled == false)
        {
            return null;
        }

        if (context.RequestServices.GetService<PtzStore>()?.Capabilities(id) is { } known)
        {
            // A node the camera told of, a move that worked, or one the test could not check: all a camera that turns.
            if (known.Node is not null || known.CanMove || known.MoveUnchecked)
            {
                return PtzPrivacyMaskRefused;
            }
        }

        if (context.RequestServices.GetService<CameraStore>()?.Find(id) is not { DeviceService: not null }
            || context.RequestServices.GetService<Ptz.PtzService>() is not { } ptz)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TurnsAskTimeout);
        try
        {
            return (await ptz.CapabilitiesAsync(id, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false)).HasPtz ? PtzPrivacyMaskRefused : null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return PtzPrivacyMaskUnknown;
        }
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
            (atMs, _) = await NewestClosedKeyframeAsync(media, id, Wire.StreamRole.Sub, time.GetUtcNow(), context.RequestAborted).ConfigureAwait(false);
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
    /// The last millisecond of the newest closed segment of a stream, the moment whose keyframe at or before it is that segment's last;
    /// null when there is none, with whether one is being written. The newest footage is found with the footage lookup before now
    /// (however long ago it was), then the segments near its end are listed and the open one is passed over. When the newest stretch
    /// holds only the open segment, the stretch before it is looked at once more.
    /// </summary>
    internal static async Task<NewestKeyframe> NewestClosedKeyframeAsync(IMediaCore media, string camera, Wire.StreamRole role, DateTimeOffset now, CancellationToken cancellation)
    {
        long before = now.ToUnixTimeMilliseconds();
        bool writing = false;
        for (int lookup = 0; lookup < 2; lookup++)
        {
            Wire.FootageReply footage = await media.GetPreviousFootageAsync(
                new Wire.PreviousFootageRequest { CameraId = camera, Role = role, BeforeUnixMs = before, Count = 1 },
                cancellation).ConfigureAwait(false);
            if (footage.Ranges.Count == 0)
            {
                return new NewestKeyframe(null, writing);
            }

            Wire.TimeRange range = footage.Ranges[^1];
            long from = Math.Max(range.StartUnixMs, range.EndUnixMs - (long)ClosedSegmentWindow.TotalMilliseconds);
            Wire.SegmentsReply segments = await media.ListSegmentsAsync(
                // A picture to draw zones on: the newest closed segment the index holds is as good as any while it is rebuilt.
                new Wire.SegmentsRequest { CameraId = camera, Role = role, FromUnixMs = from, ToUnixMs = range.EndUnixMs, AcceptIncomplete = true },
                cancellation).ConfigureAwait(false);
            writing |= segments.Segments.Any(segment => segment.Open);
            if (segments.Segments.Where(segment => !segment.Open).MaxBy(segment => segment.StartUnixMs) is { } closed)
            {
                return new NewestKeyframe(closed.StartUnixMs + Math.Max(0, closed.DurationMs - 1), writing);
            }

            if (segments.Segments.Where(segment => segment.Open).MinBy(segment => segment.StartUnixMs) is not { } open || open.StartUnixMs >= before)
            {
                return new NewestKeyframe(null, writing);
            }

            before = open.StartUnixMs;
        }

        return new NewestKeyframe(null, writing);
    }

    /// <summary>
    /// The zones as answered: a zone and a motion mask with no labels (a zone's from before alert rules are day one's alone), each with
    /// the filters the signed-in user may use that refer to it, in the order the box lists them.
    /// </summary>
    private static List<ZoneModel> Models(string cameraId, IReadOnlyList<Zone> zones, HttpContext context)
    {
        string? user = context.SignedInUser()?.Id;
        IReadOnlyList<Filter> filters = user is null ? [] : [.. context.RequestServices.GetService<FilterStore>()?.Usable(user).Shown(context.RequestServices) ?? []];
        return [.. zones.Select(zone => Model(zone, [.. filters
            .Where(filter => ZoneUses.Refers(filter.Conditions, cameraId, zone))
            .Select(filter => new ZoneUserModel(filter.Id, filter.Name))]))];
    }

    private static ZoneModel Model(Zone zone, IReadOnlyList<ZoneUserModel> usedBy) => new(
        zone.Id,
        zone.Name,
        ZoneRules.NameOf(zone.Kind),
        [.. zone.Points.Select(point => new ZonePointModel(point.X, point.Y))],
        zone.Kind == ZoneKind.ObjectMask ? zone.Labels : [],
        zone.MinBoxHeight,
        zone.Color,
        usedBy);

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

/// <summary>The newest keyframe a picture can be made of; null when there is none, and then <paramref name="Writing"/> says whether one is on its way.</summary>
internal readonly record struct NewestKeyframe(long? AtMs, bool Writing);
