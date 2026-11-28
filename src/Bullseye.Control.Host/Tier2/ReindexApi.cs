using System.Globalization;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// <c>POST reindex</c>: a module's current model over one camera's tracks that started in [<paramref name="From"/>, <paramref name="To"/>).
/// <paramref name="AllCameras"/> true, and no camera, runs it over every camera with the module on, with a read grant over all of them:
/// only that explicit flag asks for it.
/// </summary>
public sealed record ReindexRequest(string Module, DateTimeOffset From, DateTimeOffset To, string? Camera = null, bool AllCameras = false);

/// <summary><c>POST reindex/stale</c>: a run per camera over that camera's stale hours of <paramref name="Module"/>.</summary>
public sealed record ReindexStaleRequest(string Module);

/// <summary>
/// A run as the API answers it (the web contract's <c>ReindexJob</c>): <paramref name="Camera"/> is null for a run over every camera;
/// <paramref name="State"/> is <c>queued</c>, <c>running</c>, <c>done</c> or <c>cancelled</c>; of <paramref name="ObjectsTotal"/> tracks,
/// <paramref name="ObjectsDone"/> were read again, <paramref name="FootageGone"/> kept their rows for want of footage,
/// <paramref name="ObjectsUnchanged"/> were read with nothing found (they keep their rows too), and <paramref name="ObjectsFailed"/>
/// failed or were dropped (module off, invalid, purged with their tracks). <paramref name="RequestedBy"/> is the admin's name.
/// </summary>
public sealed record ReindexJobModel(
    string Id,
    string? Camera,
    string Module,
    DateTimeOffset From,
    DateTimeOffset To,
    string State,
    int ObjectsDone,
    int ObjectsTotal,
    int FootageGone,
    int ObjectsFailed,
    int ObjectsUnchanged,
    string ModelVersion,
    string RequestedBy,
    DateTimeOffset RequestedAt);

/// <summary><c>POST reindex/stale</c>: the runs it started.</summary>
public sealed record ReindexJobsModel(IReadOnlyList<ReindexJobModel> Items);

/// <summary>
/// <c>GET reindex</c>: the runs still waiting or running first, on every page, then the finished ones newest first; <paramref name="Next"/>,
/// while older finished runs remain, is the <c>before</c> that asks for them.
/// </summary>
public sealed record ReindexJobsPageModel(
    IReadOnlyList<ReindexJobModel> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Next);

/// <summary><c>GET reindex/stale</c>: per module with tier-2 work.</summary>
public sealed record ReindexStaleResponse(IReadOnlyList<ReindexStaleModel> Items);

/// <summary>
/// The re-index job's API (1f Task 15, D15). Admins only: a run reads recorded footage over hours, so it goes with a wide read grant
/// that is audited. <c>POST reindex</c> starts one (202: the work is queued); <c>GET reindex</c> lists them a page at a time, those still going first, then the finished newest first; <c>GET reindex/{id}</c> is one;
/// <c>POST reindex/{id}/cancel</c> cancels it (objects already read stay replaced, the rest keep their rows); <c>GET reindex/stale</c>
/// counts, per module, the hours holding reads of an older model version (the Intelligence page). That page's Re-analyse footage card starts, lists and cancels runs through these routes.
/// </summary>
public static class ReindexApi
{
    /// <summary>The finished runs a page holds unless asked otherwise, and the most it holds: the notice log's page sizes.</summary>
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapPost("reindex", Start)
            .WithName("StartReindex").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<ReindexJobModel>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // A model switch's reindex: each camera over its own stale hours, so the stale count reaches 0 once done.
        api.MapPost("reindex/stale", (ReindexStaleRequest? request, HttpContext context, ReindexJobs runs) =>
        {
            if (request is null || string.IsNullOrEmpty(request.Module) || runs.ModuleOf(request.Module) is null)
            {
                return Problems.Missing("The module");
            }

            UserRecord? user = context.SignedInUser();
            var requester = new GrantRequester(user?.Id, user?.Name, ClientAddress.Of(context)?.ToString());
            return Results.Json(new ReindexJobsModel([.. runs.StartStale(request.Module, requester).Select(run => Model(run, runs))]), statusCode: StatusCodes.Status202Accepted);
        })
            .WithName("StartStaleReindex").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<ReindexJobsModel>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("reindex", List)
            .WithName("ListReindex").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<ReindexJobsPageModel>()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("reindex/stale", (ReindexJobs runs) => Results.Ok(new ReindexStaleResponse(runs.Stale())))
            .WithName("GetReindexStale").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<ReindexStaleResponse>();

        api.MapGet("reindex/{id}", (string id, ReindexJobs runs) => runs.Find(id) is { } run ? Results.Ok(Model(run, runs)) : Problems.Missing("The re-index run"))
            .WithName("GetReindex").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<ReindexJobModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("reindex/{id}/cancel", Cancel)
            .WithName("CancelReindex").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<ReindexJobModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    public static ReindexJobModel Model(ReindexRun run, ReindexJobs runs)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(runs);
        return new ReindexJobModel(run.Id, run.CameraId == Bullseye.Security.ReadGrant.AnyCamera ? null : run.CameraId, run.Module, run.From, run.To,
            run.State, run.Done, run.Total, run.Gone, run.Failed, run.Unchanged, run.ModelVersion, runs.RequesterName(run), run.Requested);
    }

    /// <summary>
    /// <c>GET reindex</c>: the runs still waiting or running, then up to <c>limit</c> finished runs (<see cref="DefaultLimit"/> unless
    /// said, at most <see cref="MaxLimit"/>) newest first; <c>next</c>, while older ones remain, is the <c>before</c> of the next page.
    /// </summary>
    private static IResult List(ReindexJobs runs, string? before, string? limit)
    {
        var errors = new List<FieldError>();
        int count = DefaultLimit;
        if (limit is not null && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count is < 1 or > MaxLimit))
        {
            errors.Add(new FieldError("limit", $"Must be a whole number from 1 to {MaxLimit.ToString(CultureInfo.InvariantCulture)}."));
        }

        (long, string)? cursor = null;
        if (before is not null)
        {
            int colon = before.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && colon < before.Length - 1
                && long.TryParse(before.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out long ms))
            {
                cursor = (ms, before[(colon + 1)..]);
            }
            else
            {
                errors.Add(new FieldError("before", "Must be the next of a page before."));
            }
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        (IReadOnlyList<ReindexRun> going, IReadOnlyList<ReindexRun> finished, bool more) = runs.Page(cursor, count);
        string? next = more && finished.Count > 0
            ? $"{finished[^1].Requested.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)}:{finished[^1].Id}"
            : null;
        return Results.Ok(new ReindexJobsPageModel([.. going.Concat(finished).Select(run => Model(run, runs))], next));
    }

    /// <summary>Cancels a run; a run that was still going is audited (one entry), a finished one is answered as it is.</summary>
    private static IResult Cancel(string id, HttpContext context, ReindexJobs runs)
    {
        if (runs.Find(id) is not { } before)
        {
            return Problems.Missing("The re-index run");
        }

        ReindexRun run = runs.Cancel(id) ?? before;
        if (before.State is ReindexJobs.Queued or ReindexJobs.Running && run.State == ReindexJobs.Cancelled)
        {
            bool all = run.CameraId == Bullseye.Security.ReadGrant.AnyCamera;
            context.Record(AuditActions.ReindexCancelled,
                $"{context.SignedInUser()?.Name ?? "A user"} cancelled re-index run {run.Id} of {run.Module} on {(all ? "every camera" : run.CameraId)}: {run.Done} of {run.Total} read again.",
                all ? null : run.CameraId);
        }

        return Results.Ok(Model(run, runs));
    }

    private static IResult Start(ReindexRequest? request, HttpContext context, ReindexJobs runs, CameraStore cameras)
    {
        if (request is null)
        {
            return Problems.Invalid(new FieldError("body", "Send the module, the range and the camera."));
        }

        if (string.IsNullOrEmpty(request.Module) || runs.ModuleOf(request.Module) is null)
        {
            return Problems.Missing("The module");
        }

        if (request.To <= request.From)
        {
            return Problems.Invalid(new FieldError("to", "The range ends after it starts."));
        }

        if (request.AllCameras == (request.Camera is not null))
        {
            return Problems.Invalid(new FieldError("camera", "Name one camera, or set allCameras and no camera."));
        }

        if (request.Camera is { } camera)
        {
            if (cameras.Find(camera) is null)
            {
                return Problems.Missing("The camera");
            }

            if (runs.ModuleOn is { } on && !on(camera, request.Module))
            {
                return Problems.Of(StatusCodes.Status409Conflict, Problems.ModuleOff, "The module is off for this camera",
                    extensions: new Dictionary<string, object?> { ["module"] = request.Module });
            }
        }

        UserRecord? user = context.SignedInUser();
        var requester = new GrantRequester(user?.Id, user?.Name, ClientAddress.Of(context)?.ToString());
        ReindexRun run = runs.Start(request.Camera, request.Module, request.From, request.To, requester);
        return Results.Accepted($"reindex/{run.Id}", Model(run, runs));
    }
}
