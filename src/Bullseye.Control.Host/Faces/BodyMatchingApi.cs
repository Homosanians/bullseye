using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Faces;

/// <summary><c>POST body-matching</c> (under the module's API prefix): the last <paramref name="Days"/> (30 unless said).</summary>
public sealed record BodyMatchingRequest(int? Days = null);

/// <summary>
/// The body matching measurement's API, under the faces module's API prefix. Admins only: it groups tracks by the person a face named.
/// <c>POST body-matching</c> starts one (202 at once, the run <c>planning</c>: the reading runs in the background; 409
/// <see cref="Problems.MeasureRunning"/> while one plans); <c>GET body-matching</c> is the latest (404 before the first), whether face
/// recognition is on or off, as every faces read is; a start needs it on. Numbers and camera ids only: no track, name or picture. Like
/// every faces route, both are gated by the faces feature, at manage.
/// </summary>
public static class BodyMatchingApi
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

        string matching = module.ApiPrefix[ApiRoot.Length..] + "/body-matching";

        UserFeature feature = FaceReaders.FeatureOf(module);
        api.MapPost(matching, (BodyMatchingRequest? request, IServiceProvider services) => Start(request, RunsOf(services, module)))
            .WithName("StartBodyMatching").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings).RequireFeature(feature, FeatureLevel.Manage)
            .Produces<BodyMatchingReport>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet(matching, (IServiceProvider services) =>
                RunsOf(services, module)?.Latest() is { } report ? Results.Ok(report) : Problems.Missing("A body matching measurement"))
            .WithName("GetBodyMatching").WithTags("Analysis")
            .RequireAccess(AccessAction.ChangeSystemSettings).RequireFeature(feature, FeatureLevel.Manage)
            .Produces<BodyMatchingReport>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>The module's measurement; none when it was not made (its manifest failed after the routes were mapped).</summary>
    private static BodyMatchingRuns? RunsOf(IServiceProvider services, ModuleManifest module) =>
        services.GetService<IReadOnlyList<BodyMatchingRuns>>()?.FirstOrDefault(runs => runs.ModuleId == module.Id);

    private static IResult Start(BodyMatchingRequest? request, BodyMatchingRuns? found)
    {
        if (found is not { } runs)
        {
            return Problems.Missing("The faces module");
        }

        int days = request?.Days ?? BodyMatchingRuns.DefaultDays;
        if (days is < 1 or > BodyMatchingRuns.MostDays)
        {
            return Problems.Invalid(new FieldError("days", $"Must be a whole number from 1 to {BodyMatchingRuns.MostDays.ToString(CultureInfo.InvariantCulture)}."));
        }

        try
        {
            return Results.Json(runs.Start(days), statusCode: StatusCodes.Status202Accepted);
        }
        catch (InvalidOperationException)
        {
            return Problems.Of(StatusCodes.Status409Conflict, Problems.MeasureRunning, "A measurement is still reading",
                "A body matching measurement is still reading. Wait for it to end.");
        }
    }
}
