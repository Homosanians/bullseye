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
                IReadOnlyList<UnknownGroup> shown = groups.Groups(context.Principal(), Readers(context, module)).Groups;
                // Show more goes on with the group of the cursor's track, so a page goes on when the group's id changed meanwhile.
                UnknownGroup? found = UnknownFaceGroups.TrackOf(cursor) is { } track
                    ? shown.FirstOrDefault(each => each.Faces.Any(face => face.ObjectId == track))
                    : null;
                found ??= shown.FirstOrDefault(each => each.Id == id);
                if (found is null)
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
                SplitGroupAsync(context, module, sightings, GroupsOf(context, module, sightings, settings, time, samples), naming, time, id))
            .WithName($"Split{name}UnknownGroup").ManagesFaces(module).TakesJson<SplitFaceGroupRequest>()
            .Produces<FaceGroupSplitModel>().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity).Writes();
    }

    private static UnknownFaceGroups GroupsOf(HttpContext context, ModuleManifest module, FaceSightingStore sightings, SettingsStore settings,
        TimeProvider time, FaceSampleStore samples) =>
        new(module, sightings, settings, time, context.RequestServices.GetService<UnknownFaceGroupLimits>(), samples);

    /// <summary>
    /// Split off: the sightings given (tracks of the group) go into a group of their own, the rest stay. The split is recorded as a
    /// cannot-link between the two sides (<see cref="FaceSightingStore.SplitOff"/>), apart from the face rows, so a re-index never loses it:
    /// nothing is deleted, and no face row is touched.
    /// <list type="bullet">
    /// <item>A sighting the manager may not read faces of is answered as no such sighting, before anything changes; one of theirs that is not
    /// in the group is refused, and so is the whole group (nothing would be left).</item>
    /// <item>The same request again changes nothing and answers the same, from the split as it was recorded
    /// (<see cref="UnknownFaceGroups.SplitOf"/> gives the same tracks the same split), even when the first moved the group's best face and so
    /// its id: the answer names the group of the sightings left, then the group of the sightings split off.</item>
    /// <item>Run one at a time with the namings of groups, so a group is never named and split at once.</item>
    /// </list>
    /// </summary>
    private static async Task<IResult> SplitGroupAsync(HttpContext context, ModuleManifest module, FaceSightingStore sightings, UnknownFaceGroups groups,
        FaceGroupNaming naming, TimeProvider time, string id)
    {
        JsonBody.Read<SplitFaceGroupRequest> body = await JsonBody.ReadAsync<SplitFaceGroupRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        string[] asked = [.. (body.Value!.SightingIds ?? []).Where(each => !string.IsNullOrEmpty(each)).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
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
            FaceSightingStore.SplitRow[] recorded = [.. sightings.Splits(asked, split)];
            if (recorded.Length > 0)
            {
                // Done already: answered from the split as it was recorded.
                return Results.Ok(Answer(shown, [.. recorded.Where(row => !row.Apart).Select(row => row.ObjectId)], asked));
            }

            if (shown.FirstOrDefault(each => each.Id == id) is not { } chosen)
            {
                return Problems.Missing("The group");
            }

            HashSet<string> tracks = [.. chosen.Faces.Select(face => face.ObjectId)];
            if (asked.Any(track => !tracks.Contains(track)))
            {
                return Problems.Invalid(new FieldError("sightingIds", "Only sightings of this group can be split off."));
            }

            string[] kept = [.. tracks.Except(asked, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            if (kept.Length == 0)
            {
                return Problems.Invalid(new FieldError("sightingIds", "Leave at least one sighting in the group."));
            }

            sightings.SplitOff(split, kept, asked, time.GetUtcNow());
            return Results.Ok(Answer(groups.Groups(who, readers).Groups, kept, asked));
        }, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// What a split answers: the group holding the most of the sightings left (a tie to the lower id), and the one holding the most of the
    /// sightings split off; null for a side none of whose sightings is shown.
    /// </summary>
    private static FaceGroupSplitModel Answer(IReadOnlyList<UnknownGroup> groups, IReadOnlyList<string> kept, IReadOnlyList<string> apart) =>
        new(Holding(groups, kept), Holding(groups, apart));

    private static string? Holding(IReadOnlyList<UnknownGroup> groups, IReadOnlyList<string> tracks) =>
        groups.Select(each => (each.Id, Count: each.Faces.Select(face => face.ObjectId).Distinct(StringComparer.Ordinal).Count(tracks.Contains)))
            .Where(each => each.Count > 0)
            .OrderByDescending(each => each.Count).ThenBy(each => each.Id, StringComparer.Ordinal)
            .Select(each => each.Id).FirstOrDefault();
}
