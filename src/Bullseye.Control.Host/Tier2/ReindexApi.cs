using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// <c>POST reindex</c>: a module's current model over one camera's tracks that started in [<paramref name="From"/>, <paramref name="To"/>).
/// <paramref name="AllCameras"/> true, and no camera, runs it over every camera with the module on, with a read grant over all of them:
/// only that explicit flag asks for it.
/// </summary>
public sealed record ReindexRequest(string Module, DateTimeOffset From, DateTimeOffset To, string? Camera = null, bool AllCameras = false);

/// <summary>
/// A run as the API answers it (the web contract's <c>ReindexJob</c>): <paramref name="Camera"/> is null for a run over every camera;
/// <paramref name="State"/> is <c>queued</c>, <c>running</c>, <c>done</c> or <c>cancelled</c>; of <paramref name="ObjectsTotal"/> tracks,
/// <paramref name="ObjectsDone"/> were read again and <paramref name="FootageGone"/> kept their rows for want of footage.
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
    string ModelVersion,
    string RequestedBy,
    DateTimeOffset RequestedAt);

/// <summary><c>GET reindex</c>: the runs kept, newest first.</summary>
public sealed record ReindexJobsModel(IReadOnlyList<ReindexJobModel> Items);

/// <summary><c>GET reindex/stale</c>: per module with tier-2 work.</summary>
public sealed record ReindexStaleResponse(IReadOnlyList<ReindexStaleModel> Items);

/// <summary>
/// The re-index job's API (1f Task 15, D15). Admins only: a run reads recorded footage over hours, so it goes with a wide read grant
/// that is audited. <c>POST reindex</c> starts one (202: the work is queued); <c>GET reindex</c> lists them, newest first; <c>GET reindex/{id}</c> is one;
/// <c>POST reindex/{id}/cancel</c> cancels it (objects already read stay replaced, the rest keep their rows); <c>GET reindex/stale</c>
/// counts, per module, the hours holding reads of an older model version (the Intelligence page). The button is a later feature.
/// </summary>
public static class ReindexApi
{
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

        api.MapGet("reindex", (ReindexJobs runs) => Results.Ok(new ReindexJobsModel([.. runs.List().Select(Model)])))
            .WithName("ListReindex").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<ReindexJobsModel>();

        api.MapGet("reindex/stale", (ReindexJobs runs) => Results.Ok(new ReindexStaleResponse(runs.Stale())))
            .WithName("GetReindexStale").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<ReindexStaleResponse>();

        api.MapGet("reindex/{id}", (string id, ReindexJobs runs) => runs.Find(id) is { } run ? Results.Ok(Model(run)) : Problems.Missing("The re-index run"))
            .WithName("GetReindex").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<ReindexJobModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("reindex/{id}/cancel", (string id, ReindexJobs runs) => runs.Cancel(id) is { } run ? Results.Ok(Model(run)) : Problems.Missing("The re-index run"))
            .WithName("CancelReindex").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<ReindexJobModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    public static ReindexJobModel Model(ReindexRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return new ReindexJobModel(run.Id, run.CameraId == Bullseye.Security.ReadGrant.AnyCamera ? null : run.CameraId, run.Module, run.From, run.To,
            run.State, run.Done, run.Total, run.Gone, run.ModelVersion, run.RequestedBy, run.Requested);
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
        return Results.Accepted($"reindex/{run.Id}", Model(run));
    }
}
