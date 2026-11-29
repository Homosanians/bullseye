using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// A group of unknown faces opened (every time it was seen, and the faces that are someone else taken out): its sightings
/// a page at a time, and Split off. Both find the group as the Unknown faces tab does (<see cref="UnknownFaceGroups.Groups"/>), from only the
/// faces of cameras whose recordings the user may watch, so a group or a sighting the user is not shown is answered as none.
/// </summary>
public static partial class FacesApi
{
    /// <summary>The most sightings one split moves: the most unknown faces a group is made of.</summary>
    private const int MostSplit = 600;

    private static void MapGroupSightings(RouteGroupBuilder group, ModuleManifest module, string name)
    {
        group.MapGet("unknown-groups/{id}/sightings", (string id, string? cursor, int? limit, HttpContext context, FaceSightingStore sightings,
                SettingsStore settings, TimeProvider time, FaceSampleStore samples) =>
            {
                int size = limit ?? UnknownFaceGroups.SightingsPage;
                if (size is < 1 or > UnknownFaceGroups.SightingsPage)
                {
                    return Problems.Invalid(new FieldError("limit",
                        string.Create(CultureInfo.InvariantCulture, $"Ask for 1 to {UnknownFaceGroups.SightingsPage} sightings.")));
                }

                UnknownFaceGroups groups = GroupsOf(context, module, sightings, settings, time, samples);
                if (groups.Groups(context.Principal(), Readers(context, module)).Groups.FirstOrDefault(each => each.Id == id) is not { } found)
                {
                    return Problems.Missing("The group");
                }

                return groups.Sightings(found, cursor, size) is { } page
                    ? Results.Ok(page)
                    : Problems.Invalid(new FieldError("cursor", "This cursor is not one this list gave."));
            })
            .WithName($"Get{name}UnknownGroupSightings").ReadsFaces(module)
            .Produces<UnknownGroupSightingsPage>().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("unknown-groups/{id}/split", (string id, HttpContext context, FaceSightingStore sightings, SettingsStore settings, TimeProvider time,
                FaceSampleStore samples, FaceGroupNaming naming) =>
                SplitGroupAsync(context, module, sightings, GroupsOf(context, module, sightings, settings, time, samples), naming, id))
            .WithName($"Split{name}UnknownGroup").ManagesFaces(module).TakesJson<SplitFaceGroupRequest>()
            .Produces<FaceGroupSplitModel>().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity).Writes();
    }

    private static UnknownFaceGroups GroupsOf(HttpContext context, ModuleManifest module, FaceSightingStore sightings, SettingsStore settings,
        TimeProvider time, FaceSampleStore samples) =>
        new(module, sightings, settings, time, context.RequestServices.GetService<UnknownFaceGroupLimits>(), samples);

    /// <summary>
    /// Split off: the sightings given (tracks of the group) go into a group of their own, the rest stay. Only their face rows' split changes
    /// (<see cref="FaceSightingStore.SplitOff"/>): nothing is deleted, and nothing but those tracks is touched.
    /// <list type="bullet">
    /// <item>A sighting the manager may not read faces of is answered as no such sighting, before anything changes; one of theirs that is not
    /// in the group is refused, and so is the whole group (nothing would be left).</item>
    /// <item>The same request again changes nothing and answers the same (<see cref="UnknownFaceGroups.SplitOf"/> gives the same tracks the
    /// same split): sightings already split off together count as done.</item>
    /// <item>Run one at a time with the namings of groups, so a group is never named and split at once.</item>
    /// </list>
    /// </summary>
    private static async Task<IResult> SplitGroupAsync(HttpContext context, ModuleManifest module, FaceSightingStore sightings, UnknownFaceGroups groups,
        FaceGroupNaming naming, string id)
    {
        JsonBody.Read<SplitFaceGroupRequest> body = await JsonBody.ReadAsync<SplitFaceGroupRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        string[] asked = [.. (body.Value!.SightingIds ?? []).Where(each => !string.IsNullOrEmpty(each)).Distinct(StringComparer.Ordinal)];
        if (asked.Length is 0 or > MostSplit)
        {
            return Problems.Invalid(new FieldError("sightingIds",
                string.Create(CultureInfo.InvariantCulture, $"Give 1 to {MostSplit} sightings of the group to split off.")));
        }

        FaceReaders readers = Readers(context, module);
        Principal? who = context.Principal();
        if (asked.Any(track => !readers.MayReadSighting(who, track)))
        {
            return Problems.Missing("The sighting");
        }

        string split = UnknownFaceGroups.SplitOf(asked);
        return await naming.AloneAsync(() =>
        {
            IReadOnlyList<UnknownGroup> shown = groups.Groups(who, readers).Groups;
            UnknownGroup? chosen = shown.FirstOrDefault(each => each.Id == id);
            HashSet<string> done = [.. shown.SelectMany(each => each.Faces).Where(face => face.Split == split).Select(face => face.ObjectId)];
            if (chosen is null && !asked.All(done.Contains))
            {
                return Problems.Missing("The group");
            }

            HashSet<string> tracks = [.. chosen?.Faces.Select(face => face.ObjectId) ?? []];
            string[] moving = [.. asked.Where(track => !done.Contains(track))];
            if (moving.Any(track => !tracks.Contains(track)))
            {
                return Problems.Invalid(new FieldError("sightingIds", "Only sightings of this group can be split off."));
            }

            if (moving.Length > 0 && tracks.All(asked.Contains))
            {
                return Problems.Invalid(new FieldError("sightingIds", "Leave at least one sighting in the group."));
            }

            sightings.SplitOff(module.Id, moving, split);
            IReadOnlyList<UnknownGroup> after = moving.Length == 0 ? shown : groups.Groups(who, readers).Groups;
            string? left = tracks.FirstOrDefault(track => !asked.Contains(track, StringComparer.Ordinal));
            return Results.Ok(new FaceGroupSplitModel(
                left is null ? chosen?.Id : GroupHolding(after, left),
                GroupHolding(after, asked[0])));
        }, context.RequestAborted).ConfigureAwait(false);
    }

    private static string? GroupHolding(IReadOnlyList<UnknownGroup> groups, string track) =>
        groups.FirstOrDefault(each => each.Faces.Any(face => face.ObjectId == track))?.Id;
}
