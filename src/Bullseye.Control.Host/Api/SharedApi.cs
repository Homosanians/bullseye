using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Cases;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Sharing;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// One clip of a shared case. A share never answers a camera id, a user name or an address. <paramref name="PrivacyMasks"/> are its
/// camera's privacy masks, which the page lays over the video in opaque black; null when it has none.
/// </summary>
public sealed record SharedClipModel(string Id, string CameraName, string Stream, DateTimeOffset Start, DateTimeOffset End, string Note, IReadOnlyList<IReadOnlyList<ZonePointModel>>? PrivacyMasks = null);

/// <summary>A shared case as its link's devices see it.</summary>
public sealed record SharedCaseModel(string Title, string Summary, DateTimeOffset ExpiresAt, IReadOnlyList<SharedClipModel> Clips);

/// <summary>The answer of <c>POST shared/download</c>: a same-origin path with a ticket good for 60 s and one use.</summary>
public sealed record SharedDownloadModel(string Url);

/// <summary>
/// The shared case (D12, D13, Q6, Q7): what a share link's recipient, who has no account, reaches. Every route is open
/// (<see cref="Access.AllowWithoutSession"/>) and carries <see cref="Footage.SharedRouteMetadata"/>; the proof is the token in
/// <see cref="Header"/>, which is never in an address. Each route, in this order:
/// <list type="number">
/// <item>an address that had <see cref="RefusalsBeforeStop"/> refusals in <see cref="RefusalWindow"/> is answered 429 for <see cref="StoppedFor"/>;</item>
/// <item>the token's MAC is checked (<see cref="ShareTokens.TryRead"/>) before any row is read;</item>
/// <item>the link's row: unknown, expired and revoked get one answer, 403 <see cref="Problems.ShareNotValid"/>;</item>
/// <item>the device (<see cref="ShareViewers.Admit"/>): a link opens on at most its number of devices, 403 <see cref="Problems.ShareViewersFull"/>.</item>
/// </list>
/// A link serves only the clips its maker may still export, by the filter the owner's download uses; a link whose maker is gone
/// serves nothing. Every footage request is bounded to a clip's window. Every refusal is audited, folded per address and minute.
/// </summary>
public static class SharedApi
{
    /// <summary>The request header that carries a share's token.</summary>
    public const string Header = "X-Bullseye-Share";

    /// <summary>The label of a clip whose camera was deleted, in the answer and in the archive alike: never its id.</summary>
    public const string RemovedCamera = "A removed camera";

    /// <summary>After this many refusals from one address in <see cref="RefusalWindow"/>, it is answered 429 for <see cref="StoppedFor"/>.</summary>
    public const int RefusalsBeforeStop = 30;

    public static readonly TimeSpan RefusalWindow = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan StoppedFor = TimeSpan.FromMinutes(10);

    /// <summary>A device's opening of a link is audited at most once in this time.</summary>
    public static readonly TimeSpan OpenedAuditEvery = TimeSpan.FromHours(1);

    /// <summary>Refusals from one address within this time are one audit row.</summary>
    public static readonly TimeSpan RefusalFold = TimeSpan.FromMinutes(1);

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder group = api.MapGroup(string.Empty).WithTags("Shared");

        group.MapGet("shared", OpenCase)
            .SharedFootage()
            .WithName("GetSharedCase")
            .Produces<SharedCaseModel>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapGet("shared/clips/{clipId}/segments", SegmentsAsync)
            .SharedFootage()
            .WithName("ListSharedSegments")
            .Produces<ListModel<RecordedSegmentModel>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("shared/clips/{clipId}/recordings/{start:long}.mp4", RecordingAsync)
            .SharedFootage()
            .WithName("GetSharedRecording")
            .Produces(StatusCodes.Status200OK, contentType: "video/mp4")
            .Produces(StatusCodes.Status206PartialContent, contentType: "video/mp4")
            .Produces(StatusCodes.Status416RangeNotSatisfiable)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("shared/download", Ticket)
            .SharedFootage()
            .WithName("RequestSharedDownload")
            .Produces<SharedDownloadModel>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // The ticket is the proof here: a browser follows a download link with no header of ours.
        group.MapGet("shared/download", DownloadAsync)
            .SharedFootage()
            .WithName("DownloadSharedCase")
            .Produces(StatusCodes.Status200OK, contentType: "application/zip")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static IResult OpenCase(HttpContext context, ShareGuard guard, CameraStore cameras, TimeProvider time)
    {
        if (Enter(context) is not { } entered)
        {
            return Refused(context);
        }

        if (guard.ShouldAuditOpened(entered.Link.Id, entered.Viewer.Hash, time.GetUtcNow()))
        {
            context.Record(ShareEntry(context, entered.Link, AuditActions.ShareOpened, "done", $"A share link of the case {entered.Case.Title} was opened.", target: entered.Case.Title));
        }

        Dictionary<string, string> names = cameras.List().ToDictionary(camera => camera.Id, camera => camera.Name, StringComparer.Ordinal);
        return Results.Ok(new SharedCaseModel(
            entered.Case.Title,
            entered.Case.Summary,
            entered.Link.ExpiresUtc,
            [.. entered.Clips.Select(clip => new SharedClipModel(clip.Id, names.GetValueOrDefault(clip.CameraId, RemovedCamera), clip.Stream, clip.StartUtc, clip.EndUtc, clip.Note, MasksOf(context, clip.CameraId)))]));
    }

    /// <summary>
    /// A clip of a camera with privacy masks is not played to a share link's recipient: its segments are the camera's
    /// whole picture, masked only by the page, and the recipient has no right to the camera. The archive download has them burned in.
    /// </summary>
    private static IResult? MaskedRefusal(HttpContext context, string cameraId) =>
        context.RequestServices.GetService<Stills.PrivacyMasks>()?.Of(cameraId) is { Count: > 0 }
            ? Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "This clip is only downloaded", "Its camera has a privacy mask: download the case to watch it with the mask burned in.")
            : null;

    private static IReadOnlyList<IReadOnlyList<ZonePointModel>>? MasksOf(HttpContext context, string cameraId) =>
        context.RequestServices.GetService<Stills.PrivacyMasks>()?.Of(cameraId) is { Count: > 0 } masks
            ? [.. masks.Select(mask => (IReadOnlyList<ZonePointModel>)[.. mask.Select(point => new ZonePointModel(point.X, point.Y))])]
            : null;

    private static async Task<IResult> SegmentsAsync(string clipId, HttpContext context, CameraStore cameras, SegmentReader segments)
    {
        if (Enter(context) is not { } entered)
        {
            return Refused(context);
        }

        if (entered.Clips.FirstOrDefault(clip => clip.Id == clipId) is not { } found)
        {
            return Problems.Missing("The clip");
        }

        if (MaskedRefusal(context, found.CameraId) is { } masked)
        {
            return masked;
        }

        try
        {
            IReadOnlyList<Wire.Segment> listed = await InWindowAsync(found, cameras, segments, context.RequestAborted).ConfigureAwait(false);
            return Results.Ok(new ListModel<RecordedSegmentModel>([.. listed.Select(segment => new RecordedSegmentModel(DateTimeOffset.FromUnixTimeMilliseconds(segment.StartUnixMs), segment.DurationMs, segment.SizeBytes, segment.Open, Audio: null))]));
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
        {
            return AdoptionApi.MediaDown(context, error);
        }
    }

    private static async Task<IResult> RecordingAsync(string clipId, long start, HttpContext context, CameraStore cameras, SegmentReader segments, ViewAuditThrottle viewed, TimeProvider time)
    {
        if (Enter(context) is not { } entered)
        {
            return Refused(context);
        }

        if (entered.Clips.FirstOrDefault(clip => clip.Id == clipId) is not { } found)
        {
            return Problems.Missing("The recording");
        }

        if (MaskedRefusal(context, found.CameraId) is { } masked)
        {
            return masked;
        }

        // Only a segment the clip's window holds: the start must be one the index lists for that window.
        try
        {
            IReadOnlyList<Wire.Segment> listed = await InWindowAsync(found, cameras, segments, context.RequestAborted).ConfigureAwait(false);
            if (!listed.Any(segment => segment.StartUnixMs == start))
            {
                return Problems.Missing("The recording");
            }
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
        {
            return AdoptionApi.MediaDown(context, error);
        }

        string viewer = "share:" + entered.Viewer.Hash;
        return await RecordingRelay.RelayAsync(context, found.CameraId, found.Stream, start, viewer, "share", () =>
        {
            // One row per device, camera and stream in ten minutes, as for a user (D18).
            if (viewed.ShouldWrite(viewer, found.CameraId, found.Stream, time.GetUtcNow()))
            {
                string camera = cameras.Find(found.CameraId)?.Name ?? "a removed camera";
                context.Record(ShareEntry(context, entered.Link, AuditActions.PlaybackViewed, "done", $"A share link's device played back {camera}, {found.Stream} stream, of the case {entered.Case.Title}.", found.CameraId, entered.Case.Title));
            }
        }).ConfigureAwait(false);
    }

    private static IResult Ticket(HttpContext context, DownloadTickets tickets) =>
        Enter(context) is { } entered
            ? Results.Ok(new SharedDownloadModel($"api/v1/shared/download?ticket={tickets.Issue(Convert.FromHexString(entered.Link.Id))}"))
            : Refused(context);

    private static async Task<IResult> DownloadAsync(string? ticket, HttpContext context, ShareGuard guard, DownloadTickets tickets, ShareLinkStore links, CaseStore cases, AccountStore accounts, TimeProvider time, ILoggerFactory loggers)
    {
        DateTimeOffset now = time.GetUtcNow();
        string source = Source(context);
        if (guard.StoppedFor(source, now) is { } wait)
        {
            return TooMany(context, wait);
        }

        // The ticket is used up here, whatever follows; the link is read again, so one revoked since the ticket was issued is refused.
        if (tickets.Redeem(ticket) is not { } linkId || links.Find(linkId) is not { } link || !link.IsActive(now) || Served(link, cases, accounts) is not { } served)
        {
            return Refuse(context, guard, source, now, "the download ticket is unknown, used or out of time, or its link no longer opens", NotValid());
        }

        (CaseRecord found, IReadOnlyList<ClipRecord> all, ClipRecord[] clips) = served;

        // As the owner's download refuses: an archive with no footage the maker may export is no download.
        if (clips.Length == 0)
        {
            return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "You may not do this", "This share holds no footage that may be downloaded.");
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        return await CasesApi.ArchiveAsync(
            context,
            found,
            clips,
            all.Count - clips.Length,
            "share-link:" + link.Id,
            () => ControlLog.SharedDownloadStarted(logger, link.Id, found.Id, clips.Length),
            () => ShareEntry(context, link, AuditActions.CaseDownloaded, "done", $"A share link's device downloaded the case {found.Title}.", target: found.Title),
            forShare: true).ConfigureAwait(false);
    }

    /// <summary>What a request let in has reached: the link, the device, the case and the clips the link serves.</summary>
    private sealed record Entered(ShareLinkRecord Link, ShareViewer Viewer, CaseRecord Case, ClipRecord[] Clips);

    /// <summary>The checks every route but the download makes, in their order; null when one refused, and the refusal is in <see cref="RefusalKey"/>.</summary>
    private static Entered? Enter(HttpContext context)
    {
        IServiceProvider services = context.RequestServices;
        ShareGuard guard = services.GetRequiredService<ShareGuard>();
        DateTimeOffset now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        string source = Source(context);
        if (guard.StoppedFor(source, now) is { } wait)
        {
            context.Items[RefusalKey] = TooMany(context, wait);
            return null;
        }

        // The MAC first: a token that is not the box's own reads no row.
        string? token = context.Request.Headers[Header].Count == 1 ? context.Request.Headers[Header].ToString() : null;
        if (!services.GetRequiredService<ShareTokens>().TryRead(token, out byte[] linkId))
        {
            context.Items[RefusalKey] = Refuse(context, guard, source, now, "the token is not one the box made", NotValid());
            return null;
        }

        ShareLinkStore links = services.GetRequiredService<ShareLinkStore>();
        if (links.Find(linkId) is not { } link || !link.IsActive(now) || Served(link, services.GetRequiredService<CaseStore>(), services.GetRequiredService<AccountStore>()) is not { } served)
        {
            context.Items[RefusalKey] = Refuse(context, guard, source, now, "the link is unknown, expired or revoked", NotValid());
            return null;
        }

        if (services.GetRequiredService<ShareViewers>().Admit(context, link, now) is not { } viewer)
        {
            context.Items[RefusalKey] = Refuse(context, guard, source, now, "every device place of the link is taken", Problems.Of(StatusCodes.Status403Forbidden, Problems.ShareViewersFull, "This link is open on as many devices as it may", "Ask whoever sent it to share the case again for this device."));
            return null;
        }

        return new Entered(link, viewer, served.Case, served.Clips);
    }

    private const string RefusalKey = "bullseye.share.refusal";

    private static IResult Refused(HttpContext context) => (IResult)context.Items[RefusalKey]!;

    /// <summary>
    /// The case of a link and the clips it serves: those of cameras its maker may export now, by the filter the owner's download uses
    /// (a share never reaches further than its maker can). Null when the case is gone, or its maker is deleted, disabled, or no longer
    /// reaches the case (permissions layer 1: they own it with the cases feature, or manage cases).
    /// </summary>
    private static (CaseRecord Case, IReadOnlyList<ClipRecord> All, ClipRecord[] Clips)? Served(ShareLinkRecord link, CaseStore cases, AccountStore accounts)
    {
        if (cases.Find(link.CaseId) is not { } found || accounts.FindUser(link.CreatedBy) is not { Status: not UserStatus.Disabled } maker
            || !MakerReaches(maker, found))
        {
            return null;
        }

        IReadOnlyList<ClipRecord> all = cases.Clips(found.Id);
        return (found, all, CasesApi.Exportable(new Principal(maker.ToAccessUser()), all));
    }

    /// <summary>Whether the maker of a link still reaches its case, as <c>CasesApi.Mine</c> decides for them: they own it and view cases, or manage cases.</summary>
    private static bool MakerReaches(UserRecord maker, CaseRecord found) =>
        maker.LevelOf(FeatureRules.Cases) switch
        {
            FeatureLevel.Manage => true,
            FeatureLevel.View => found.OwnerId is not null && string.Equals(found.OwnerId, maker.Id, StringComparison.Ordinal),
            _ => false,
        };

    /// <summary>The segments of a clip's window, those that overlap it only; none for a camera that was deleted.</summary>
    private static async Task<IReadOnlyList<Wire.Segment>> InWindowAsync(ClipRecord clip, CameraStore cameras, SegmentReader segments, CancellationToken cancellation)
    {
        if (cameras.Find(clip.CameraId) is null)
        {
            return [];
        }

        long from = clip.StartUtc.ToUnixTimeMilliseconds();
        long to = clip.EndUtc.ToUnixTimeMilliseconds();
        IReadOnlyList<Wire.Segment> listed = await segments.ListAsync(clip.CameraId, clip.Stream, clip.StartUtc, clip.EndUtc, cancellation).ConfigureAwait(false);
        return [.. listed.Where(segment => segment.StartUnixMs < to && segment.StartUnixMs + Math.Max(segment.DurationMs, 1) > from)];
    }

    private static string Source(HttpContext context) => ClientAddress.Of(context)?.ToString() ?? "unknown";

    private static IResult Refuse(HttpContext context, ShareGuard guard, string source, DateTimeOffset now, string reason, IResult answer)
    {
        ILogger logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);
        ControlLog.ShareRefused(logger, source, reason);
        if (guard.Refused(source, now))
        {
            ControlLog.ShareGuessingStopped(logger, source, RefusalsBeforeStop, (int)RefusalWindow.TotalMinutes, (int)StoppedFor.TotalMinutes);
        }

        context.Record(RefusalEntry(context, source, $"A shared request was refused: {reason}."));
        return answer;
    }

    private static IResult TooMany(HttpContext context, TimeSpan wait)
    {
        context.Record(RefusalEntry(context, Source(context), "A shared request was refused: too many refusals from this address."));
        context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyAttempts, "Too many attempts", "Wait as long as Retry-After says and try again.");
    }

    private static IResult NotValid() =>
        Problems.Of(StatusCodes.Status403Forbidden, Problems.ShareNotValid, "This link does not open", "The link is unknown, has expired or was revoked. Ask whoever sent it for a new one.");

    /// <summary>A refusal, folded with the others from its address in <see cref="RefusalFold"/>.</summary>
    private static AuditEntry RefusalEntry(HttpContext context, string source, string description) =>
        new(AuditActions.ShareRefused, "refused", "share", null, null, null, null, description, ClientAddress.Of(context)?.ToString())
        {
            FoldKey = "share_refused|" + source,
            FoldWithin = RefusalFold,
        };

    /// <summary>An entry whose actor is a link's device: the link by its id in hex, never its token.</summary>
    private static AuditEntry ShareEntry(HttpContext context, ShareLinkRecord link, string action, string outcome, string description, string? cameraId = null, string? target = null) =>
        new(action, outcome, "share", link.Id, null, cameraId, target, description, ClientAddress.Of(context)?.ToString());
}

/// <summary>
/// What the shared routes remember in memory: the refusals of each address (after <see cref="SharedApi.RefusalsBeforeStop"/> in
/// <see cref="SharedApi.RefusalWindow"/> it is stopped for <see cref="SharedApi.StoppedFor"/>), and when each device last had its
/// opening of a link audited. Forgotten at a restart, which only lets a guesser start again from nothing.
/// </summary>
public sealed class ShareGuard
{
    private const int PruneAbove = 10_000;

    private readonly Dictionary<string, Queue<DateTimeOffset>> _refusals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _stopped = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _opened = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>How much longer this address is stopped; null when it is not.</summary>
    public TimeSpan? StoppedFor(string source, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            if (!_stopped.TryGetValue(source, out DateTimeOffset until))
            {
                return null;
            }

            if (now < until)
            {
                return until - now;
            }

            _stopped.Remove(source);
            return null;
        }
    }

    /// <summary>Counts a refusal; true when it is the one that stops the address.</summary>
    public bool Refused(string source, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            if (!_refusals.TryGetValue(source, out Queue<DateTimeOffset>? times))
            {
                Prune(now);
                times = new Queue<DateTimeOffset>();
                _refusals[source] = times;
            }

            while (times.Count > 0 && now - times.Peek() >= SharedApi.RefusalWindow)
            {
                times.Dequeue();
            }

            times.Enqueue(now);
            if (times.Count < SharedApi.RefusalsBeforeStop)
            {
                return false;
            }

            times.Clear();
            _stopped[source] = now + SharedApi.StoppedFor;
            return true;
        }
    }

    /// <summary>True when this device's opening of this link was not audited in the last <see cref="SharedApi.OpenedAuditEvery"/>.</summary>
    public bool ShouldAuditOpened(string linkId, string viewer, DateTimeOffset now)
    {
        string key = linkId + "|" + viewer;
        lock (_gate)
        {
            if (_opened.TryGetValue(key, out DateTimeOffset last) && now - last < SharedApi.OpenedAuditEvery && now >= last)
            {
                return false;
            }

            if (_opened.Count > PruneAbove)
            {
                foreach (string stale in _opened.Where(pair => now - pair.Value >= SharedApi.OpenedAuditEvery).Select(pair => pair.Key).ToList())
                {
                    _opened.Remove(stale);
                }
            }

            _opened[key] = now;
            return true;
        }
    }

    private void Prune(DateTimeOffset now)
    {
        if (_refusals.Count <= PruneAbove)
        {
            return;
        }

        foreach (string stale in _refusals.Where(pair => pair.Value.Count == 0 || now - pair.Value.Last() >= SharedApi.RefusalWindow).Select(pair => pair.Key).ToList())
        {
            _refusals.Remove(stale);
        }
    }
}
