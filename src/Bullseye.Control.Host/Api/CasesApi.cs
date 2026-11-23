using System.Globalization;
using System.Text;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Cases;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Cases;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Sharing;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// One case in the list. <paramref name="CanDelete"/> (add-only, permissions layer 1): the caller may delete it (their own case, or any
/// case with the cases feature at manage).
/// </summary>
public sealed record CaseSummaryModel(string Id, string Title, string Status, int ClipCount, IReadOnlyList<string> CameraIds, string OwnerName, DateTimeOffset UpdatedAt, bool CanDelete = false);

/// <summary>One clip of a case. <paramref name="EventId"/>: the event it was added from, which the case player opens; null for a time range and for clips added before it was kept.</summary>
public sealed record CaseClipModel(string Id, string CameraId, string CameraName, string Stream, DateTimeOffset Start, DateTimeOffset End, string Note, string AddedBy, DateTimeOffset AddedAt, string? EventId = null);

/// <summary>A share link of a case as its owner sees it. <paramref name="Id"/> is the link's id in hex, never its token; <paramref name="State"/> is active, expired or revoked.</summary>
public sealed record ShareLinkModel(string Id, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, int MaxViewers, int Viewers, string State);

/// <summary>The body of <c>POST cases/{caseId}/shares</c>: <paramref name="ExpiresIn"/> is 1h, 1d, 7d or 30d, <paramref name="MaxViewers"/> 1 to 6.</summary>
public sealed record NewShareRequest(string? ExpiresIn, int? MaxViewers);

/// <summary>A new share link. <paramref name="Link"/> is <c>&lt;base&gt;/#/share/&lt;token&gt;</c>, answered this once and never again.</summary>
public sealed record ShareCreatedModel(ShareLinkModel Share, string Link);

/// <summary>
/// A case with its clips. <paramref name="CanShare"/>: the user has Export on every camera of the case. Add-only (permissions layer 1):
/// <paramref name="CanEdit"/>, they may change it, its clips and its shares; <paramref name="CanDelete"/>, they may delete it. Both are true
/// for every case a user reaches today (their own, or every case at manage); layer 2's invited viewers will have them false.
/// </summary>
public sealed record CaseModel(string Id, string Title, string Summary, string Status, string OwnerName, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, IReadOnlyList<CaseClipModel> Clips, IReadOnlyList<ShareLinkModel> Shares, bool CanShare, bool CanEdit = false, bool CanDelete = false);

/// <summary>The body of <c>POST cases</c>.</summary>
public sealed record NewCaseRequest(string? Title);

/// <summary>The body of <c>PATCH cases/{caseId}</c>; what is absent stays.</summary>
public sealed record UpdateCaseRequest(string? Title, string? Summary, string? Status);

/// <summary>The body of <c>POST cases/{caseId}/clips</c>. <paramref name="EventId"/>: the event the clip is added from, if any.</summary>
public sealed record NewClipRequest(string? CameraId, string? Stream, DateTimeOffset? Start, DateTimeOffset? End, string? Note, string? EventId = null);

/// <summary>The body of <c>PATCH cases/{caseId}/clips/{clipId}</c>; what is absent stays.</summary>
public sealed record UpdateClipRequest(string? Note, DateTimeOffset? Start, DateTimeOffset? End);

/// <summary>
/// Cases (D10, D11): a title, a summary and clips of footage with notes, kept for good while they are in a case, and the case as
/// one ZIP archive. Every route needs <see cref="AccessAction.ManageCases"/> (Playback and a view scope that holds a camera); the
/// camera of a clip is checked in the handler, since it is in the body and not in the route.
/// <para>
/// Permissions layer 1 (after other case-management products: a case is an owned document): on top of that,
/// the user's level of the cases feature (<see cref="FeatureRules.Cases"/>). View is the user's own cases: make them, change them, add
/// and remove clips and notes, share them and delete them. Manage is every case: see, change and delete anyone's. An admin manages.
/// </para>
/// <para>
/// A case is its owner's: another user's case answers 404 as one that does not exist to anyone below manage, so that no case id is
/// confirmed to them. A case whose creator was deleted has no owner, so only a manager reaches it. Which clips a user sees stays
/// camera-scoped. <see cref="Mine"/> is the one place that answers "may this user reach this case": layer 2 (a case's own viewers and
/// editors, by invitation) joins there.
/// </para>
/// </summary>
public static class CasesApi
{
    public const int MaxBodyBytes = 64 * 1024;

    /// <summary>The longest event id a clip keeps: longer than any the server makes.</summary>
    private const int MaxEventId = 64;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder group = api.MapGroup(string.Empty).WithTags("Cases");

        group.MapGet("cases", List)
            .RequireAccess(AccessAction.ManageCases)
            .RequireFeature(FeatureRules.Cases, FeatureLevel.View)
            .WithName("ListCases")
            .Produces<ListModel<CaseSummaryModel>>();

        group.MapPost("cases", CreateAsync)
            .RequireAccess(AccessAction.ManageCases)
            .RequireFeature(FeatureRules.Cases, FeatureLevel.View)
            .WithName("CreateCase")
            .TakesJson<NewCaseRequest>()
            .Produces<CaseModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("cases/{caseId}", Get)
            .RequireAccess(AccessAction.ManageCases)
            .RequireFeature(FeatureRules.Cases, FeatureLevel.View)
            .WithName("GetCase")
            .Produces<CaseModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPatch("cases/{caseId}", UpdateAsync)
            .RequireAccess(AccessAction.ManageCases)
            .RequireFeature(FeatureRules.Cases, FeatureLevel.View)
            .WithName("UpdateCase")
            .TakesJson<UpdateCaseRequest>()
            .Produces<CaseModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapDelete("cases/{caseId}", Delete)
            .RequireAccess(AccessAction.ManageCases)
            .RequireFeature(FeatureRules.Cases, FeatureLevel.View)
            .WithName("DeleteCase")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("cases/{caseId}/clips", AddClipAsync)
            .RequireAccess(AccessAction.ManageCases)
            .RequireFeature(FeatureRules.Cases, FeatureLevel.View)
            .WithName("AddCaseClip")
            .TakesJson<NewClipRequest>()
            .Produces<CaseClipModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPatch("cases/{caseId}/clips/{clipId}", UpdateClipAsync)
            .RequireAccess(AccessAction.ManageCases)
            .RequireFeature(FeatureRules.Cases, FeatureLevel.View)
            .WithName("UpdateCaseClip")
            .TakesJson<UpdateClipRequest>()
            .Produces<CaseClipModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapDelete("cases/{caseId}/clips/{clipId}", RemoveClip)
            .RequireAccess(AccessAction.ManageCases)
            .RequireFeature(FeatureRules.Cases, FeatureLevel.View)
            .WithName("RemoveCaseClip")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // The archive streams: a footage route, so a user who may only watch live reaches it by no route.
        group.MapGet("cases/{caseId}/download", DownloadAsync)
            .RequireAccess(AccessAction.ManageCases)
            .RequireFeature(FeatureRules.Cases, FeatureLevel.View)
            .ServesFootage()
            .WithName("DownloadCase")
            .Produces(StatusCodes.Status200OK, contentType: "application/zip")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Task 19: a case shared by a signed, revocable link (D12, D13). The link is answered once, at its making.
        group.MapPost("cases/{caseId}/shares", ShareAsync)
            .RequireAccess(AccessAction.ManageCases)
            .RequireFeature(FeatureRules.Cases, FeatureLevel.View)
            .WithName("ShareCase")
            .TakesJson<NewShareRequest>()
            .Produces<ShareCreatedModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapDelete("cases/{caseId}/shares/{shareId}", Revoke)
            .RequireAccess(AccessAction.ManageCases)
            .RequireFeature(FeatureRules.Cases, FeatureLevel.View)
            .WithName("RevokeCaseShare")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static IResult List(HttpContext context, CaseStore store)
    {
        Principal? principal = context.Principal();
        IReadOnlyDictionary<string, IReadOnlyList<(string Camera, int Clips)>> overview = store.Overview();
        return Results.Ok(new ListModel<CaseSummaryModel>(
        [
            .. store.List(ManagesAll(context) ? null : context.SignedInUser()!.Id).Select(found =>
            {
                // Clips of cameras the caller may no longer play back are not listed, nor counted.
                (string Camera, int Clips)[] seen = overview.TryGetValue(found.Id, out IReadOnlyList<(string Camera, int Clips)>? known)
                    ? [.. known.Where(entry => MayPlay(principal, entry.Camera))]
                    : [];
                return new CaseSummaryModel(found.Id, found.Title, found.Status, seen.Sum(entry => entry.Clips), [.. seen.Select(entry => entry.Camera)], found.OwnerName, found.UpdatedUtc, MayDelete(context, found));
            }),
        ]));
    }

    private static async Task<IResult> CreateAsync(HttpContext context, CaseStore store, ILoggerFactory loggers)
    {
        JsonBody.Read<NewCaseRequest> body = await JsonBody.ReadAsync<NewCaseRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        string title = body.Value!.Title?.Trim() ?? string.Empty;
        if (TitleProblem(title) is { } problem)
        {
            return Problems.Invalid(problem);
        }

        UserRecord user = context.SignedInUser()!;
        CaseRecord made;
        try
        {
            made = store.Create(title, user.Id, user.Name);
        }
        catch (CaseLimitException)
        {
            return Full("The server holds as many cases as it may. Delete one you no longer need.");
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.CaseCreated(logger, user.Id, made.Id);
        return Results.Created($"/api/v1/cases/{made.Id}", View(context, store, made, Cameras(context)));
    }

    private static IResult Get(string caseId, HttpContext context, CaseStore store) =>
        Mine(context, store, caseId) is { } found ? Results.Ok(View(context, store, found, Cameras(context))) : Problems.Missing("The case");

    private static async Task<IResult> UpdateAsync(string caseId, HttpContext context, CaseStore store)
    {
        if (Mine(context, store, caseId) is null)
        {
            return Problems.Missing("The case");
        }

        JsonBody.Read<UpdateCaseRequest> body = await JsonBody.ReadAsync<UpdateCaseRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        UpdateCaseRequest request = body.Value!;
        var errors = new List<FieldError>();
        string? title = request.Title?.Trim();
        if (title is not null && TitleProblem(title) is { } titleProblem)
        {
            errors.Add(titleProblem);
        }

        if (request.Summary is { Length: > CaseRules.MaxSummary })
        {
            errors.Add(new FieldError("summary", $"The summary has at most {CaseRules.MaxSummary} characters."));
        }

        if (request.Status is not null and not ("open" or "closed"))
        {
            errors.Add(new FieldError("status", "The status is open or closed."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        try
        {
            CaseRecord changed = store.Update(caseId, title, request.Summary, request.Status);
            return Results.Ok(View(context, store, changed, Cameras(context)));
        }
        catch (KeyNotFoundException)
        {
            return Problems.Missing("The case");
        }
    }

    private static IResult Delete(string caseId, HttpContext context, CaseStore store, ILoggerFactory loggers)
    {
        if (Mine(context, store, caseId) is not { } found)
        {
            return Problems.Missing("The case");
        }

        // Deleting a case deletes its clips: every clip's camera must be one the user may play back (review, 2026-11-11), unless they are an admin.
        if (!MayDelete(context, found))
        {
            return Forbidden("The case holds clips of cameras you may not see, so only an admin may delete it.");
        }

        int clips = store.Clips(caseId).Count;
        if (!store.Delete(caseId))
        {
            return Problems.Missing("The case");
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        string userId = context.SignedInUser()!.Id;
        ControlLog.CaseDeleted(logger, userId, caseId, clips);
        return Results.NoContent();
    }

    private static async Task<IResult> AddClipAsync(string caseId, HttpContext context, CaseStore store, CameraStore cameras, EventStore events, MediaLink link, TimeProvider time, ILoggerFactory loggers)
    {
        if (Mine(context, store, caseId) is not { } owning)
        {
            return Problems.Missing("The case");
        }

        JsonBody.Read<NewClipRequest> body = await JsonBody.ReadAsync<NewClipRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        NewClipRequest request = body.Value!;
        var errors = new List<FieldError>();
        if (request.Stream is not ("main" or "sub"))
        {
            errors.Add(new FieldError("stream", "The stream is main or sub."));
        }

        if (request.Start is null)
        {
            errors.Add(new FieldError("start", "Give the start of the clip as a time such as 2026-10-13T08:00:00Z."));
        }

        if (request.End is null)
        {
            errors.Add(new FieldError("end", "Give the end of the clip as a time such as 2026-10-13T08:05:00Z."));
        }

        if (request.Note is { Length: > CaseRules.MaxNote })
        {
            errors.Add(new FieldError("note", $"The note has at most {CaseRules.MaxNote} characters."));
        }

        if (string.IsNullOrEmpty(request.CameraId))
        {
            errors.Add(new FieldError("cameraId", "Choose the camera."));
        }

        if (request.EventId is { Length: 0 or > MaxEventId })
        {
            errors.Add(new FieldError("eventId", "The event id is 1 to 64 characters, or left out for a time range."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        // The user's own right to play this camera back, before anything is said about whether it exists.
        string cameraId = request.CameraId!;
        if (!AccessControl.Decide(context.Principal(), AccessAction.ViewRecordings, cameraId).Allowed)
        {
            return Forbidden("You may not play back this camera, so you may not keep its footage in a case.");
        }

        if (cameras.Find(cameraId) is null)
        {
            return Problems.Missing("The camera");
        }

        // An event of another camera is not where this clip came from. One not found is kept all the same: an event still going on
        // may not be stored yet, and one pruned later is said to be gone where it is opened.
        if (request.EventId is { } eventId && events.Find(eventId) is { } source && source.CameraId != cameraId)
        {
            return Problems.Invalid(new FieldError("eventId", "The event is of another camera than the clip."));
        }

        DateTimeOffset start = Millisecond(request.Start!.Value);
        DateTimeOffset end = Millisecond(request.End!.Value);
        if (StartProblem(start, time) is { } startProblem)
        {
            return Problems.Invalid(startProblem);
        }

        if (!CaseRules.IsClipLength(end - start))
        {
            return ClipLength();
        }

        if (NoLocks(link, loggers, owning) is { } refused)
        {
            return refused;
        }

        UserRecord user = context.SignedInUser()!;
        try
        {
            ClipRecord added = store.AddClip(caseId, cameraId, request.Stream!, start, end, request.Note ?? string.Empty, user.Name, request.EventId);
            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            ControlLog.ClipAdded(logger, user.Id, caseId, added.Id, added.CameraId, added.Stream);
            return Results.Created($"/api/v1/cases/{caseId}/clips/{added.Id}", ClipView(added, CameraNames(cameras)));
        }
        catch (CaseLimitException)
        {
            return Full($"A case holds at most {CaseRules.MaxClipsPerCase} clips, and the server {CaseRules.MaxClipsPerBox} in all. Remove a clip you no longer need.");
        }
        catch (KeyNotFoundException)
        {
            return Problems.Missing("The case");
        }
    }

    private static async Task<IResult> UpdateClipAsync(string caseId, string clipId, HttpContext context, CaseStore store, CameraStore cameras, MediaLink link, TimeProvider time, ILoggerFactory loggers)
    {
        if (Mine(context, store, caseId) is not { } owning || store.FindClip(clipId) is not { } clip || clip.CaseId != caseId)
        {
            return Problems.Missing("The clip");
        }

        // A clip is changed only by someone who may still play its camera back; removing it stays open to them.
        if (!MayPlay(context.Principal(), clip.CameraId))
        {
            return Forbidden("You may not play back this clip's camera, so you may not change the clip.");
        }

        JsonBody.Read<UpdateClipRequest> body = await JsonBody.ReadAsync<UpdateClipRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        UpdateClipRequest request = body.Value!;
        if (request.Note is { Length: > CaseRules.MaxNote })
        {
            return Problems.Invalid(new FieldError("note", $"The note has at most {CaseRules.MaxNote} characters."));
        }

        DateTimeOffset start = request.Start is { } newStart ? Millisecond(newStart) : clip.StartUtc;
        DateTimeOffset end = request.End is { } newEnd ? Millisecond(newEnd) : clip.EndUtc;
        bool moved = start != clip.StartUtc || end != clip.EndUtc;
        if (request.Start is not null && StartProblem(start, time) is { } startProblem)
        {
            return Problems.Invalid(startProblem);
        }

        if (moved && !CaseRules.IsClipLength(end - start))
        {
            return ClipLength();
        }

        if (moved && NoLocks(link, loggers, owning) is { } refused)
        {
            return refused;
        }

        try
        {
            ClipRecord changed = store.UpdateClip(clipId, request.Note, request.Start is null ? null : start, request.End is null ? null : end);
            if (moved)
            {
                ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
                string userId = context.SignedInUser()!.Id;
                ControlLog.ClipMoved(logger, userId, caseId, clipId);
            }

            return Results.Ok(ClipView(changed, CameraNames(cameras)));
        }
        catch (KeyNotFoundException)
        {
            return Problems.Missing("The clip");
        }
    }

    private static IResult RemoveClip(string caseId, string clipId, HttpContext context, CaseStore store, ILoggerFactory loggers)
    {
        if (Mine(context, store, caseId) is null || store.FindClip(clipId) is not { } clip || clip.CaseId != caseId)
        {
            return Problems.Missing("The clip");
        }

        // A clip of a camera the user may not play back is not theirs to take out (review, 2026-11-11), unless they are an admin.
        if (!AccessControl.Decide(context.Principal(), AccessAction.ChangeSystemSettings).Allowed && !MayPlay(context.Principal(), clip.CameraId))
        {
            return Forbidden("You may not play back this clip's camera, so you may not remove it.");
        }

        if (!store.RemoveClip(clipId))
        {
            return Problems.Missing("The clip");
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        string userId = context.SignedInUser()!.Id;
        ControlLog.ClipRemoved(logger, userId, caseId, clipId);
        return Results.NoContent();
    }

    private static async Task<IResult> DownloadAsync(string caseId, HttpContext context, CaseStore store, CameraStore cameras, ILoggerFactory loggers)
    {
        if (Mine(context, store, caseId) is not { } found)
        {
            return Problems.Missing("The case");
        }

        // Only the clips of cameras the caller may export are in the archive; the rest are counted in its README. At least one must be.
        IReadOnlyList<ClipRecord> all = store.Clips(caseId);
        ClipRecord[] clips = Exportable(context.Principal(), all);
        if (all.Count == 0 ? !MayExport(context, all, cameras) : clips.Length == 0)
        {
            return Forbidden("You may not download the footage of any camera in this case.");
        }

        UserRecord user = context.SignedInUser()!;
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);

        // As the recordings route does: a request with no session has no place to count against, and is turned away too.
        return await ArchiveAsync(
            context,
            found,
            clips,
            all.Count - clips.Length,
            SessionMiddleware.SessionToken(context),
            () => ControlLog.CaseDownloadStarted(logger, user.Id, caseId, clips.Length),
            () => context.Audit(AuditActions.CaseDownloaded, $"{user.Name} downloaded the case {found.Title}.", target: found.Title)).ConfigureAwait(false);
    }

    /// <summary>
    /// Streams the case's ZIP of <paramref name="clips"/> (D11): the owner's download and a share link's (Task 19) are this one path,
    /// so a shared download is the same archive. The caller has chosen the clips and checked who asks.
    /// </summary>
    /// <param name="leftOut">How many clips of the case were left out, for the README.</param>
    /// <param name="limitKey">Whose files are counted against <see cref="RecordingRelayLimit.PerSession"/>; null is turned away with 429.</param>
    /// <param name="started">Logs the start, once the limit let the download in.</param>
    /// <param name="audited">The audit row, written once the first byte has gone out.</param>
    /// <param name="forShare">A share link's archive: camera labels in place of ids (see <see cref="CaseArchiveWriter"/>), and a removed camera by <see cref="SharedApi.RemovedCamera"/>.</param>
    internal static async Task<IResult> ArchiveAsync(HttpContext context, CaseRecord found, ClipRecord[] clips, int leftOut, string? limitKey, Action started, Func<AuditEntry> audited, bool forShare = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(clips);
        ArgumentNullException.ThrowIfNull(started);
        ArgumentNullException.ThrowIfNull(audited);
        IServiceProvider services = context.RequestServices;
        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);
        using IDisposable? place = limitKey is not null ? services.GetRequiredService<RecordingRelayLimit>().TryEnter(limitKey) : null;
        if (place is null)
        {
            ControlLog.RecordingsBusy(logger, RecordingRelayLimit.PerSession);
            context.Response.Headers.RetryAfter = "1";
            return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyRecordings, "Too many recordings are being read at once", "Wait for one to finish, then ask again.");
        }

        Dictionary<string, string> names = CameraNames(services.GetRequiredService<CameraStore>());

        // The headers are set when the response starts and only for an archive: a problem answered before the first byte has its own.
        HttpResponse response = context.Response;
        string file = $"case-{Slug(found.Title)}.zip";
        response.OnStarting(() =>
        {
            if (response.StatusCode == StatusCodes.Status200OK)
            {
                response.ContentType = "application/zip";
                response.Headers.ContentDisposition = $"attachment; filename=\"{file}\"";
                response.Headers.CacheControl = "no-store";
            }

            return Task.CompletedTask;
        });

        try
        {
            started();
            await CaseArchiveWriter.WriteAsync(found, clips, id => names.GetValueOrDefault(id, forShare ? SharedApi.RemovedCamera : id), id => names.ContainsKey(id), services.GetRequiredService<SegmentReader>(), services.GetRequiredService<TimeProvider>(), leftOut, response.Body, forShare, context.RequestAborted, services.GetService<ClipMasking>()).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The browser went away; nobody reads an answer. Whether the audit row is written depends on whether anything was sent.
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException or IOException or HttpRequestException)
        {
            if (!response.HasStarted)
            {
                return AdoptionApi.MediaDown(context, error, "The footage could not be read. Try the download again in a moment.");
            }

            // Cut off after the first byte: the archive has no central directory, so no program takes it for whole.
            ControlLog.CaseDownloadBroken(logger, found.Id, error.GetType().Name);
            context.Abort();
        }

        // Audited once the first byte has gone out, however the download ended; a browser that left before that took nothing.
        if (response.HasStarted)
        {
            context.Record(audited());
        }

        return Results.Empty;
    }

    /// <summary>The clips of cameras <paramref name="principal"/> may export, in their order: what a download, and a share, may carry.</summary>
    internal static ClipRecord[] Exportable(Principal? principal, IReadOnlyList<ClipRecord> clips) =>
        [.. clips.Where(clip => AccessControl.Decide(principal, AccessAction.Export, clip.CameraId).Allowed)];

    private static async Task<IResult> ShareAsync(string caseId, HttpContext context, CaseStore store, CameraStore cameras, ShareLinkStore links, ShareTokens tokens, SettingsStore settings, TimeProvider time, ILoggerFactory loggers)
    {
        if (Mine(context, store, caseId) is not { } found)
        {
            return Problems.Missing("The case");
        }

        // canShare: a share exposes every clip of the case, so the user must be able to export every one's camera.
        if (!MayExport(context, store.Clips(caseId), cameras))
        {
            return Forbidden("You may not export the footage of every camera in this case, so you may not share it.");
        }

        JsonBody.Read<NewShareRequest> body = await JsonBody.ReadAsync<NewShareRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        NewShareRequest request = body.Value!;
        var errors = new List<FieldError>();
        if (request.ExpiresIn is null || !ShareViewers.Durations.TryGetValue(request.ExpiresIn, out TimeSpan lasts))
        {
            errors.Add(new FieldError("expiresIn", "The link lasts 1h, 1d, 7d or 30d."));
            lasts = TimeSpan.Zero;
        }

        if (request.MaxViewers is not (>= ShareViewers.MinViewers and <= ShareViewers.MaxViewers))
        {
            errors.Add(new FieldError("maxViewers", $"A link opens on {ShareViewers.MinViewers} to {ShareViewers.MaxViewers} devices."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        UserRecord user = context.SignedInUser()!;
        DateTimeOffset now = Millisecond(time.GetUtcNow());
        ShareLinkRecord made = links.Create(caseId, user.Id, now, now + lasts, request.MaxViewers!.Value);
        string link = $"{BaseAddress(context, settings)}/#/share/{tokens.Issue(Convert.FromHexString(made.Id))}";
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.ShareCreated(logger, user.Id, caseId, made.Id, made.MaxViewers, made.ExpiresUtc);
        context.Record(context.Audit(AuditActions.ShareCreated, $"{user.Name} shared the case {found.Title} with up to {made.MaxViewers} devices.", target: found.Title));
        return Results.Created($"/api/v1/cases/{caseId}", new ShareCreatedModel(ShareView(new ShareLinkView(made, 0), now), link));
    }

    private static IResult Revoke(string caseId, string shareId, HttpContext context, CaseStore store, ShareLinkStore links, TimeProvider time, ILoggerFactory loggers)
    {
        if (Mine(context, store, caseId) is not { } found)
        {
            return Problems.Missing("The case");
        }

        // The id in hex, in either letter case; it is logged as the owner sees it, in lower case.
        if (shareId is not { Length: 32 } || !shareId.All(char.IsAsciiHexDigit) || !links.Revoke(caseId, Convert.FromHexString(shareId), time.GetUtcNow()))
        {
            return Problems.Missing("The share link");
        }

        UserRecord user = context.SignedInUser()!;
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        string revoked = Convert.ToHexStringLower(Convert.FromHexString(shareId));
        ControlLog.ShareRevoked(logger, user.Id, caseId, revoked);
        context.Record(context.Audit(AuditActions.ShareRevoked, $"{user.Name} revoked a share link of the case {found.Title}.", target: found.Title));
        return Results.NoContent();
    }

    /// <summary>The address people outside the box open it by when one is set (<c>network.public_url</c>), otherwise the one this request came to.</summary>
    private static string BaseAddress(HttpContext context, SettingsStore settings)
    {
        if (settings.ResolveGlobal().Settings.PublicUrl is { } address)
        {
            return SettingsCodec.PublicUrlText(address);
        }

        HttpRequest request = context.Request;
        return $"{request.Scheme}://{request.Host}{request.PathBase}".TrimEnd('/');
    }

    private static ShareLinkModel ShareView(ShareLinkView view, DateTimeOffset now) =>
        new(view.Link.Id, view.Link.CreatedUtc, view.Link.ExpiresUtc, view.Link.MaxViewers, view.Viewers, view.Link.State(now));

    /// <summary>
    /// The case, if the user may reach it: its owner (every route has checked the cases feature at view already), or a user with the cases
    /// feature at manage (an admin manages). Null otherwise, and when there is none, which the routes answer alike as 404. The one point
    /// for layer 2: a case's invited viewers and editors join here.
    /// </summary>
    private static CaseRecord? Mine(HttpContext context, CaseStore store, string caseId)
    {
        CaseRecord? found = store.Find(caseId);
        if (found is null)
        {
            return null;
        }

        string? you = context.Principal()?.User.Id;
        bool owns = found.OwnerId is not null && you is not null && string.Equals(found.OwnerId, you, StringComparison.Ordinal);
        return owns || ManagesAll(context) ? found : null;
    }

    /// <summary>Whether the caller manages every case: the cases feature at manage (an admin, and an admin-role token, do).</summary>
    private static bool ManagesAll(HttpContext context) =>
        AccessControl.DecideFeature(context.Principal(), FeatureRules.Cases, FeatureLevel.Manage).Allowed;

    /// <summary>
    /// Whether the caller may delete a case: they reach it (their own, or every case at manage), and every one of its clips is of a camera
    /// they may play back, or they are an admin (review, 2026-11-11: deleting a case deletes clips, as removing one does).
    /// </summary>
    private static bool MayDelete(HttpContext context, CaseRecord found)
    {
        CaseStore store = context.RequestServices.GetRequiredService<CaseStore>();
        Principal? principal = context.Principal();
        return Mine(context, store, found.Id) is not null
            && (AccessControl.Decide(principal, AccessAction.ChangeSystemSettings).Allowed || store.Clips(found.Id).All(clip => MayPlay(principal, clip.CameraId)));
    }

    /// <summary>Whether the user has Export on every camera of the case; on an empty case, on at least one camera.</summary>
    private static bool MayExport(HttpContext context, IReadOnlyList<ClipRecord> clips, CameraStore cameras)
    {
        Principal? principal = context.Principal();
        return clips.Count == 0
            ? cameras.List().Any(camera => AccessControl.Decide(principal, AccessAction.Export, camera.Id).Allowed)
            : clips.Select(clip => clip.CameraId).Distinct(StringComparer.Ordinal).All(camera => AccessControl.Decide(principal, AccessAction.Export, camera).Allowed);
    }

    private static Dictionary<string, string> CameraNames(CameraStore cameras) =>
        cameras.List().ToDictionary(camera => camera.Id, camera => camera.Name, StringComparer.Ordinal);

    private static Dictionary<string, string> Cameras(HttpContext context) => CameraNames(context.RequestServices.GetRequiredService<CameraStore>());

    private static CaseModel View(HttpContext context, CaseStore store, CaseRecord found, IReadOnlyDictionary<string, string> names)
    {
        IReadOnlyList<ClipRecord> clips = store.Clips(found.Id);
        Principal? principal = context.Principal();
        DateTimeOffset now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        return new CaseModel(
            found.Id,
            found.Title,
            found.Summary,
            found.Status,
            found.OwnerName,
            found.CreatedUtc,
            found.UpdatedUtc,

            // A clip of a camera the caller may no longer play back is not listed. A share exposes every clip, so canShare is judged on all of them.
            [.. clips.Where(clip => MayPlay(principal, clip.CameraId)).Select(clip => ClipView(clip, names))],
            [.. context.RequestServices.GetRequiredService<ShareLinkStore>().ForCase(found.Id).Select(view => ShareView(view, now))],
            MayExport(context, clips, context.RequestServices.GetRequiredService<CameraStore>()),
            Mine(context, store, found.Id) is not null,
            MayDelete(context, found));
    }

    private static bool MayPlay(Principal? principal, string cameraId) => AccessControl.Decide(principal, AccessAction.ViewRecordings, cameraId).Allowed;

    /// <summary>A clip starts after the year 2000 and not more than a day from now.</summary>
    private static FieldError? StartProblem(DateTimeOffset start, TimeProvider time) =>
        start < new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero) || start > time.GetUtcNow().AddDays(1)
            ? new FieldError("start", "A clip starts after the year 2000 and not more than a day from now.")
            : null;

    private static CaseClipModel ClipView(ClipRecord clip, IReadOnlyDictionary<string, string> names) =>
        new(clip.Id, clip.CameraId, names.GetValueOrDefault(clip.CameraId, clip.CameraId), clip.Stream, clip.StartUtc, clip.EndUtc, clip.Note, clip.AddedBy, clip.AddedUtc, clip.EventId);

    private static DateTimeOffset Millisecond(DateTimeOffset moment) => DateTimeOffset.FromUnixTimeMilliseconds(moment.ToUnixTimeMilliseconds());

    private static FieldError? TitleProblem(string title) =>
        title.Length is 0 or > CaseRules.MaxTitle ? new FieldError("title", $"The title has 1 to {CaseRules.MaxTitle} characters.") : null;

    /// <summary>
    /// A clip is kept by the media core's lock, so a media core that would ignore the lock (an older one) or that does not answer
    /// (so its revision is not known) takes no new clip: the footage would not be safe. The health report raises an alert for clips
    /// that exist already. A closed case locks nothing, so it takes the clip whatever the media core: the clip locks its footage
    /// when the case is re-opened, if that footage is still there.
    /// </summary>
    private static IResult? NoLocks(MediaLink link, ILoggerFactory loggers, CaseRecord owning)
    {
        MediaLinkSnapshot snapshot = link.Snapshot;
        if (owning.Status != "open" || snapshot.CoreKeepsLockedFootage)
        {
            return null;
        }

        int revision = snapshot.Status is null ? 0 : Wire.ContractRevision.Of(snapshot.Status);
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.ClipRefusedNoLocks(logger, owning.Id, revision, snapshot.Reachable);
        return snapshot.Reachable
            ? Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.MediaUnavailable, "The recorder cannot keep this footage", "This recorder is too old to keep the footage of a case: it would delete the clip as it ages out. Update the recorder, then add the clip.")
            : AdoptionApi.MediaDown("The recorder has to keep the clip's footage, and it does not answer now. Try again in a moment.");
    }

    private static IResult ClipLength() =>
        Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.ClipTooLong, "A clip lasts 1 second to 6 hours", "Choose a start and an end that are between one second and six hours apart.");

    private static IResult Full(string detail) =>
        Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.CaseFull, "No more clips fit here", detail);

    private static IResult Forbidden(string detail) =>
        Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "You may not do this", detail);

    /// <summary>A title as a file name: ASCII letters and digits in lower case, other runs as one dash; <c>export</c> when nothing is left, so the file is <c>case-export.zip</c>. At most 60 characters.</summary>
    internal static string Slug(string title)
    {
        var slug = new StringBuilder();
        foreach (char letter in title.Normalize(NormalizationForm.FormD))
        {
            if (slug.Length >= 60)
            {
                break;
            }

            if (letter is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                slug.Append(letter);
            }
            else if (letter is >= 'A' and <= 'Z')
            {
                slug.Append(char.ToLowerInvariant(letter));
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark && slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        string text = slug.ToString().Trim('-');
        return text.Length == 0 ? "export" : text;
    }
}
