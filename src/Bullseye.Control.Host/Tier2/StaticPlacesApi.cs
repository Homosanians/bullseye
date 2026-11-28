using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Bullseye.Control.Host.Tier2;

/// <summary>A static place's box on the camera's main picture, in fractions of it.</summary>
public sealed record StaticPlaceBoxModel(double X, double Y, double Width, double Height);

/// <summary>
/// One static place of a module (plates precision, Task 5): its camera's id and name (the id when the camera is gone), its state
/// (<c>candidate</c>, <c>learned</c> or <c>blocked</c>), its box, its first and last moments, when it was learned or blocked (null when
/// not), and how many tracks were sighted on it with a read that fitted no format.
/// </summary>
public sealed record StaticPlaceModel(
    string Id,
    string Camera,
    string CameraName,
    string State,
    StaticPlaceBoxModel Box,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt,
    DateTimeOffset? LearnedAt,
    DateTimeOffset? BlockedAt,
    int Tracks);

/// <summary>A module's static places, by camera.</summary>
public sealed record StaticPlacesResponse(IReadOnlyList<StaticPlaceModel> Items);

/// <summary>
/// The static places of every module whose manifest declares <c>tier2.staticPlaces</c>, under the module's own API prefix, so the core
/// names no module. Admins only (<see cref="AccessAction.ChangeSystemSettings"/>):
/// <list type="bullet">
/// <item><c>GET static-places?camera=</c>: every place of the module, candidates, learned and blocked, on one camera or on every camera.</item>
/// <item><c>DELETE static-places/{id}</c>: forgets one place of the module and its sightings, by its id: 204 whether or not it was there.
/// Audited once, when a place went. Gated by <see cref="ModuleGate"/> while the module is off. Nothing else is touched: no read, crop or
/// event, and no place of another module or by another id. A forgotten place may be learned again, a blocked one too.</item>
/// </list>
/// </summary>
public static class StaticPlacesApi
{
    /// <summary>A place being sighted, not yet learned.</summary>
    public const string Candidate = "candidate";

    /// <summary>A learned place: its jobs set plate boxes on it aside.</summary>
    public const string Learned = "learned";

    /// <summary>A spot a read that fitted a format landed on: never learned until it is forgotten.</summary>
    public const string Blocked = "blocked";

    private const string ApiRoot = "/api/v1/";

    public static void Map(RouteGroupBuilder api, ModuleRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(registry);
        foreach (ModuleManifest module in registry.All.Where(module => module.Tier2?.StaticPlaces == true))
        {
            if (module.ApiPrefix.StartsWith(ApiRoot, StringComparison.Ordinal))
            {
                MapModule(api.MapGroup(module.ApiPrefix[ApiRoot.Length..]).WithTags(module.Name), module);
            }
        }
    }

    /// <summary>The state of a place in the API's words.</summary>
    public static string StateOf(StaticPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        return place.Blocked is not null ? Blocked : place.Learned is not null ? Learned : Candidate;
    }

    private static void MapModule(RouteGroupBuilder group, ModuleManifest module)
    {
        string name = char.ToUpperInvariant(module.Id[0]) + module.Id[1..];

        group.MapGet("static-places", (string? camera, StaticPlaceStore places, CameraStore cameras) =>
            {
                IReadOnlyList<StaticPlace> listed = string.IsNullOrEmpty(camera) ? places.All(module.Id) : places.Places(module.Id, camera);
                return Results.Ok(new StaticPlacesResponse([.. listed.Select(place => Model(place, NameOf(cameras, place.CameraId)))]));
            })
            .WithName($"Get{name}StaticPlaces")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<StaticPlacesResponse>();

        group.MapDelete("static-places/{id}", (string id, HttpContext context, StaticPlaceStore places, CameraStore cameras) =>
            {
                // Looked up first, for the audit row's camera; a place already gone is no error, and nothing is recorded.
                if (places.Get(module.Id, id) is { } place && places.Forget(module.Id, id))
                {
                    context.Record(AuditActions.StaticPlaceForgotten,
                        $"{context.SignedInUser()?.Name ?? "-"} forgot an on-screen text place on {NameOf(cameras, place.CameraId)} of {module.Name}.",
                        place.CameraId);
                }

                return Results.NoContent();
            })
            .WithName($"Forget{name}StaticPlace")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces(StatusCodes.Status204NoContent);
    }

    private static string NameOf(CameraStore cameras, string cameraId) => cameras.Find(cameraId)?.Name ?? cameraId;

    private static StaticPlaceModel Model(StaticPlace place, string cameraName) => new(
        place.Id,
        place.CameraId,
        cameraName,
        StateOf(place),
        new StaticPlaceBoxModel(place.X, place.Y, place.Width, place.Height),
        place.FirstSeen,
        place.LastSeen,
        place.Learned,
        place.Blocked,
        place.Tracks);
}
