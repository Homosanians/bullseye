using System.Globalization;
using System.Text;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Cases;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Cases;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>One case in the list.</summary>
public sealed record CaseSummaryModel(string Id, string Title, string Status, int ClipCount, IReadOnlyList<string> CameraIds, string OwnerName, DateTimeOffset UpdatedAt);

/// <summary>One clip of a case.</summary>
public sealed record CaseClipModel(string Id, string CameraId, string CameraName, string Stream, DateTimeOffset Start, DateTimeOffset End, string Note, string AddedBy, DateTimeOffset AddedAt);

/// <summary>A share link of a case as its owner sees it (Task 19 fills it).</summary>
public sealed record ShareLinkModel(string Id, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, int MaxViewers, int Viewers, string State);

/// <summary>A case with its clips. <paramref name="CanShare"/>: the user has Export on every camera of the case.</summary>
public sealed record CaseModel(string Id, string Title, string Summary, string Status, string OwnerName, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, IReadOnlyList<CaseClipModel> Clips, IReadOnlyList<ShareLinkModel> Shares, bool CanShare);

/// <summary>The body of <c>POST cases</c>.</summary>
public sealed record NewCaseRequest(string? Title);

/// <summary>The body of <c>PATCH cases/{caseId}</c>; what is absent stays.</summary>
public sealed record UpdateCaseRequest(string? Title, string? Summary, string? Status);

/// <summary>The body of <c>POST cases/{caseId}/clips</c>.</summary>
public sealed record NewClipRequest(string? CameraId, string? Stream, DateTimeOffset? Start, DateTimeOffset? End, string? Note);

/// <summary>The body of <c>PATCH cases/{caseId}/clips/{clipId}</c>; what is absent stays.</summary>
public sealed record UpdateClipRequest(string? Note, DateTimeOffset? Start, DateTimeOffset? End);

/// <summary>
/// Cases (D10, D11): a title, a summary and clips of footage with notes, kept for good while they are in a case, and the case as
/// one ZIP archive. Every route needs <see cref="AccessAction.ManageCases"/> (Playback and a view scope that holds a camera); the
/// camera of a clip is checked in the handler, since it is in the body and not in the route.
/// <para>
/// A case is its owner's: another user's case, whoever asks, answers 404 as one that does not exist, so that no case id is
/// confirmed to anyone else. An admin reaches every case.
/// </para>
/// </summary>
public static class CasesApi
{
    public const int MaxBodyBytes = 64 * 1024;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder group = api.MapGroup(string.Empty).WithTags("Cases");

        group.MapGet("cases", List)
            .RequireAccess(AccessAction.ManageCases)
            .WithName("ListCases")
            .Produces<ListModel<CaseSummaryModel>>();

        group.MapPost("cases", CreateAsync)
            .RequireAccess(AccessAction.ManageCases)
            .WithName("CreateCase")
            .TakesJson<NewCaseRequest>()
            .Produces<CaseModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("cases/{caseId}", Get)
            .RequireAccess(AccessAction.ManageCases)
            .WithName("GetCase")
            .Produces<CaseModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPatch("cases/{caseId}", UpdateAsync)
            .RequireAccess(AccessAction.ManageCases)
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
            .WithName("DeleteCase")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("cases/{caseId}/clips", AddClipAsync)
            .RequireAccess(AccessAction.ManageCases)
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
            .WithName("RemoveCaseClip")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // The archive streams: a footage route, so a user who may only watch live reaches it by no route.
        group.MapGet("cases/{caseId}/download", DownloadAsync)
            .RequireAccess(AccessAction.ManageCases)
            .ServesFootage()
            .WithName("DownloadCase")
            .Produces(StatusCodes.Status200OK, contentType: "application/zip")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static IResult List(HttpContext context, CaseStore store)
    {
        UserRecord user = context.SignedInUser()!;
        Principal? principal = context.Principal();
        IReadOnlyDictionary<string, IReadOnlyList<(string Camera, int Clips)>> overview = store.Overview();
        return Results.Ok(new ListModel<CaseSummaryModel>(
        [
            .. store.List(user.Role == Role.Admin ? null : user.Id).Select(found =>
            {
                // Clips of cameras the caller may no longer play back are not listed, nor counted.
                (string Camera, int Clips)[] seen = overview.TryGetValue(found.Id, out IReadOnlyList<(string Camera, int Clips)>? known)
                    ? [.. known.Where(entry => MayPlay(principal, entry.Camera))]
                    : [];
                return new CaseSummaryModel(found.Id, found.Title, found.Status, seen.Sum(entry => entry.Clips), [.. seen.Select(entry => entry.Camera)], found.OwnerName, found.UpdatedUtc);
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
        if (Mine(context, store, caseId) is null)
        {
            return Problems.Missing("The case");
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

    private static async Task<IResult> AddClipAsync(string caseId, HttpContext context, CaseStore store, CameraStore cameras, MediaLink link, TimeProvider time, ILoggerFactory loggers)
    {
        if (Mine(context, store, caseId) is null)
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

        if (NoLocks(link, loggers, caseId) is { } refused)
        {
            return refused;
        }

        UserRecord user = context.SignedInUser()!;
        try
        {
            ClipRecord added = store.AddClip(caseId, cameraId, request.Stream!, start, end, request.Note ?? string.Empty, user.Name);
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
        if (Mine(context, store, caseId) is null || store.FindClip(clipId) is not { } clip || clip.CaseId != caseId)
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

        if (moved && NoLocks(link, loggers, caseId) is { } refused)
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
        if (Mine(context, store, caseId) is null || store.FindClip(clipId) is not { } clip || clip.CaseId != caseId || !store.RemoveClip(clipId))
        {
            return Problems.Missing("The clip");
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        string userId = context.SignedInUser()!.Id;
        ControlLog.ClipRemoved(logger, userId, caseId, clipId);
        return Results.NoContent();
    }

    private static async Task<IResult> DownloadAsync(string caseId, HttpContext context, CaseStore store, CameraStore cameras, SegmentReader segments, RecordingRelayLimit limit, TimeProvider time, ILoggerFactory loggers)
    {
        if (Mine(context, store, caseId) is not { } found)
        {
            return Problems.Missing("The case");
        }

        // Only the clips of cameras the caller may export are in the archive; the rest are counted in its README. At least one must be.
        IReadOnlyList<ClipRecord> all = store.Clips(caseId);
        Principal? principal = context.Principal();
        ClipRecord[] clips = [.. all.Where(clip => AccessControl.Decide(principal, AccessAction.Export, clip.CameraId).Allowed)];
        if (all.Count == 0 ? !MayExport(context, all, cameras) : clips.Length == 0)
        {
            return Forbidden("You may not download the footage of any camera in this case.");
        }

        int leftOut = all.Count - clips.Length;
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);

        // As the recordings route does: a request with no session has no place to count against, and is turned away too.
        using IDisposable? place = SessionMiddleware.SessionToken(context) is { } token ? limit.TryEnter(token) : null;
        if (place is null)
        {
            ControlLog.RecordingsBusy(logger, RecordingRelayLimit.PerSession);
            context.Response.Headers.RetryAfter = "1";
            return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyRecordings, "Too many recordings are being read at once", "Wait for one to finish, then ask again.");
        }

        UserRecord user = context.SignedInUser()!;
        Dictionary<string, string> names = CameraNames(cameras);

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
            ControlLog.CaseDownloadStarted(logger, user.Id, caseId, clips.Length);
            await CaseArchiveWriter.WriteAsync(found, clips, id => names.GetValueOrDefault(id, id), id => names.ContainsKey(id), segments, time, leftOut, response.Body, context.RequestAborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The browser went away; nobody reads an answer. Whether the audit row is written depends on whether anything was sent.
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException or IOException or HttpRequestException)
        {
            if (!response.HasStarted)
            {
                return AdoptionApi.MediaDown("The footage could not be read. Try the download again in a moment.");
            }

            // Cut off after the first byte: the archive has no central directory, so no program takes it for whole.
            ControlLog.CaseDownloadBroken(logger, caseId, error.GetType().Name);
            context.Abort();
        }

        // Audited once the first byte has gone out, however the download ended; a browser that left before that took nothing.
        if (response.HasStarted)
        {
            context.Record(context.Audit(AuditActions.CaseDownloaded, $"{user.Name} downloaded the case {found.Title}.", target: found.Title));
        }

        return Results.Empty;
    }

    /// <summary>The case, if it is the user's or the user is an admin; null otherwise, which the routes answer as 404.</summary>
    private static CaseRecord? Mine(HttpContext context, CaseStore store, string caseId)
    {
        UserRecord user = context.SignedInUser()!;
        CaseRecord? found = store.Find(caseId);
        return found is not null && (user.Role == Role.Admin || (found.OwnerId is not null && found.OwnerId == user.Id)) ? found : null;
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
            [],
            MayExport(context, clips, context.RequestServices.GetRequiredService<CameraStore>()));
    }

    private static bool MayPlay(Principal? principal, string cameraId) => AccessControl.Decide(principal, AccessAction.ViewRecordings, cameraId).Allowed;

    /// <summary>A clip starts after the year 2000 and not more than a day from now.</summary>
    private static FieldError? StartProblem(DateTimeOffset start, TimeProvider time) =>
        start < new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero) || start > time.GetUtcNow().AddDays(1)
            ? new FieldError("start", "A clip starts after the year 2000 and not more than a day from now.")
            : null;

    private static CaseClipModel ClipView(ClipRecord clip, IReadOnlyDictionary<string, string> names) =>
        new(clip.Id, clip.CameraId, names.GetValueOrDefault(clip.CameraId, clip.CameraId), clip.Stream, clip.StartUtc, clip.EndUtc, clip.Note, clip.AddedBy, clip.AddedUtc);

    private static DateTimeOffset Millisecond(DateTimeOffset moment) => DateTimeOffset.FromUnixTimeMilliseconds(moment.ToUnixTimeMilliseconds());

    private static FieldError? TitleProblem(string title) =>
        title.Length is 0 or > CaseRules.MaxTitle ? new FieldError("title", $"The title has 1 to {CaseRules.MaxTitle} characters.") : null;

    /// <summary>
    /// A clip is kept by the media core's lock, so a media core that would ignore the lock (an older one) or that does not answer
    /// (so its revision is not known) takes no new clip: the footage would not be safe. The health report raises an alert for clips
    /// that exist already.
    /// </summary>
    private static IResult? NoLocks(MediaLink link, ILoggerFactory loggers, string caseId)
    {
        MediaLinkSnapshot snapshot = link.Snapshot;
        if (snapshot.CoreKeepsLockedFootage)
        {
            return null;
        }

        int revision = snapshot.Status is null ? 0 : Wire.ContractRevision.Of(snapshot.Status);
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.ClipRefusedNoLocks(logger, caseId, revision, snapshot.Reachable);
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
