using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Faces;

/// <summary><c>POST coverage</c> (under the module's API prefix): the last <paramref name="Days"/> (7 unless said), and a dense re-read of <paramref name="Sample"/> tracks (50 unless said; 0 for none).</summary>
public sealed record FaceCoverageRequest(int? Days = null, int? Sample = null);

/// <summary>
/// The face coverage measurement's API, under the faces module's API prefix. Admins only: the dense re-read reads
/// recorded footage. <c>POST coverage</c> starts one (202 at once, the run <c>planning</c>: the analysis and the queueing run in the background; 409
/// <see cref="Problems.MeasureRunning"/> while one plans or measure jobs are still queued); <c>GET coverage</c> is the latest (404 before the
/// first), whether face recognition is on or off, as every faces read is; a start needs it on. Numbers and camera ids only: no face, name or picture. Like
/// every faces route, both are gated by the faces feature, at manage.
/// </summary>
public static class FaceCoverageApi
{
    /// <summary>Where a module's API prefix starts (its manifest's <c>api.prefix</c>).</summary>
    private const string ApiRoot = "/api/v1/";

    public static void Map(RouteGroupBuilder api, ModuleRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(registry);
        if (registry.All.FirstOrDefault(module => module.Tier2?.Kind == FaceSightingStore.Kind && module.ApiPrefix.StartsWith(ApiRoot, StringComparison.Ordinal))
            is not { } module)
        {
            return;
        }

        string coverage = module.ApiPrefix[ApiRoot.Length..] + "/coverage";

        UserFeature feature = FaceReaders.FeatureOf(module);
        api.MapPost(coverage, (FaceCoverageRequest? request, IServiceProvider services) => Start(request, RunsOf(services, module)))
            .WithName("StartFaceCoverage").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings).RequireFeature(feature, FeatureLevel.Manage)
            .Produces<FaceCoverageReport>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet(coverage, (IServiceProvider services) =>
                RunsOf(services, module)?.Latest() is { } report ? Results.Ok(report) : Problems.Missing("A face coverage measurement"))
            .WithName("GetFaceCoverage").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings).RequireFeature(feature, FeatureLevel.Manage)
            .Produces<FaceCoverageReport>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>The module's measurement; none when it was not made (its manifest failed after the routes were mapped).</summary>
    private static FaceCoverageRuns? RunsOf(IServiceProvider services, ModuleManifest module) =>
        services.GetService<IReadOnlyList<FaceCoverageRuns>>()?.FirstOrDefault(runs => runs.ModuleId == module.Id);

    private static IResult Start(FaceCoverageRequest? request, FaceCoverageRuns? found)
    {
        if (found is not { } runs)
        {
            return Problems.Missing("The faces module");
        }

        int days = request?.Days ?? FaceCoverageRuns.DefaultDays;
        int sample = request?.Sample ?? FaceCoverageRuns.DefaultSample;
        var errors = new List<FieldError>();
        if (days is < 1 or > FaceCoverageRuns.MostDays)
        {
            errors.Add(new FieldError("days", $"Must be a whole number from 1 to {FaceCoverageRuns.MostDays.ToString(CultureInfo.InvariantCulture)}."));
        }

        if (sample is < 0 or > FaceCoverageRuns.MostSample)
        {
            errors.Add(new FieldError("sample", $"Must be a whole number from 0 to {FaceCoverageRuns.MostSample.ToString(CultureInfo.InvariantCulture)}."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        try
        {
            return Results.Json(runs.Start(days, sample), statusCode: StatusCodes.Status202Accepted);
        }
        catch (InvalidOperationException)
        {
            return Problems.Of(StatusCodes.Status409Conflict, Problems.MeasureRunning, "A measurement is still reading",
                "Its dense re-read still has jobs waiting or running. Wait for it to end.");
        }
    }
}
