using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// A face list ("Staff", "Watch"): its members, the filter born with it that alerts for it, and its break between pushes about one person
/// on one camera in seconds (<paramref name="CooldownSeconds"/>; 0 for none, null when it follows the module's setting for its lists).
/// </summary>
public sealed record FaceListModel(string Id, string Name, int MemberCount, string? RuleId, int? CooldownSeconds);

/// <summary>A face list's own break between pushes, in seconds, 0 to a day (0 for none); null follows the module's setting for its lists.</summary>
public sealed record SaveFaceListCooldownRequest(int? Seconds);

/// <summary>The faces module's lists, by name.</summary>
public sealed record FaceListsResponse(IReadOnlyList<FaceListModel> Items);

/// <summary>A face list's name.</summary>
public sealed record SaveFaceListRequest(string? Name);

/// <summary>A person on a list: how many samples they have and their best sample's picture (null with none).</summary>
public sealed record FaceListMemberModel(string IdentityId, string Name, int SampleCount, string? CropUrl);

/// <summary>A list's people, by when they were put on it.</summary>
public sealed record FaceListMembersResponse(IReadOnlyList<FaceListMemberModel> Items);

/// <summary>Puts a person on a list.</summary>
public sealed record AddFaceListMemberRequest(string? IdentityId);

/// <summary>
/// One sample of a person's gallery: from a sighting (<paramref name="SightingId"/>, the track it was cut from) or an uploaded photo.
/// </summary>
public sealed record FaceSampleModel(string Id, string Source, string? SightingId, double Quality, string AddedBy, DateTimeOffset AddedAt, string CropUrl);

/// <summary>A person as the list of people shows them.</summary>
public sealed record FaceIdentitySummaryModel(string Id, string Name, int SampleCount, IReadOnlyList<ModuleNamedRef> Lists, string? CropUrl);

/// <summary>The faces module's people, by when they were enrolled.</summary>
public sealed record FaceIdentitiesResponse(IReadOnlyList<FaceIdentitySummaryModel> Items);

/// <summary>How many tracks a face named the person on, and the start of the latest, on the cameras the user may watch.</summary>
public sealed record FaceSeenModel(string IdentityId, int Count, DateTimeOffset LastAt);

/// <summary>The people the user is shown who were seen, most recently seen first.</summary>
public sealed record FaceSeenResponse(IReadOnlyList<FaceSeenModel> Items);

/// <summary>One person with their samples, best first.</summary>
public sealed record FaceIdentityModel(string Id, string Name, IReadOnlyList<ModuleNamedRef> Lists, IReadOnlyList<FaceSampleModel> Samples, DateTimeOffset CreatedAt);

/// <summary>Enrols a person: a name, and the sighting whose face is their first sample, if any.</summary>
public sealed record CreateFaceIdentityRequest(string? Name, string? SightingId);

/// <summary>A person's name.</summary>
public sealed record SaveFaceIdentityRequest(string? Name);

/// <summary>Merges the person <paramref name="From"/> into the one in the path, confirmed with <paramref name="From"/>'s name.</summary>
public sealed record MergeFaceIdentityRequest(string? From, string? Confirm);

/// <summary>
/// Adds a sighting's face to a person (Add to person). <paramref name="Resolve"/> answers a face linked to someone else (409
/// <see cref="Problems.FaceGroupLinked"/>): <see cref="AddAnyway"/> adds it to the person chosen all the same. <paramref name="ConfirmSplit"/>
/// answers a face split off from that person's group earlier (409 <see cref="Problems.FaceSplitFrom"/>): true adds it all the same.
/// <paramref name="ConfirmNotPerson"/> answers a face said not to be that person (409 <see cref="Problems.FaceNotPerson"/>): true adds it
/// all the same and takes back the Not.
/// </summary>
public sealed record AddFaceSampleRequest(string? SightingId, string? Resolve = null, bool ConfirmSplit = false, bool ConfirmNotPerson = false)
{
    /// <summary>Add the face to the person chosen although it is linked to someone else.</summary>
    public const string AddAnyway = "addAnyway";
}

/// <summary>
/// "Add to list" on one face: the new person's <paramref name="Name"/> (not asked when adding to the person it is linked to),
/// the face lists to put them on, and <paramref name="Resolve"/>, the answer to a face linked to someone (<see cref="NameFaceGroupRequest"/>'s).
/// </summary>
public sealed record AddFaceToListRequest(string? Name, IReadOnlyList<string>? ListIds, string? Resolve = null, string? IdentityId = null);

/// <summary>
/// The faces module's people, lists and samples, under its API prefix. A sighting is a person track, named by the track's
/// object id. Who reads and changes them is decided in one place, <see cref="FaceReaders"/>: every read needs the
/// faces feature at view, a face and its picture its camera's recordings too, and every write the feature at manage; admins have both.
/// Every write is audited (with the user and the person's name; never a face, a vector or a file); writes are refused (409) while face
/// recognition is off on every camera, except deleting a person, which is always allowed. A name never reaches a log line.
/// <list type="bullet">
/// <item><c>lists</c>: the module's lists through the core's list store, each born with its filter, and each list's own break
/// between pushes.</item>
/// <item><c>reads/{id}/crop</c>: one face's picture, the one a face list's push carries, for a faces viewer who may see the recordings of
/// its camera.</item>
/// <item><c>identities</c>: enrolment with an optional first sample from a sighting, renaming, deleting (<see cref="IdentityDeletion"/>, by a
/// manager of every camera of the person's data, with <c>confirm</c> set to the person's id), merging one person into another
/// (<see cref="IdentityMerge"/>, by a manager of every camera of both people's data, confirmed with the merged person's name), and the samples: added from a sighting
/// (<see cref="FaceGallery"/>), removed, and their pictures.</item>
/// </list>
/// </summary>
public static partial class FacesApi
{
    /// <summary>The longest name of a list or a person.</summary>
    public const int MaxNameLength = 64;

    private const int MaxBodyBytes = 16 * 1024;
    private const string ApiRoot = "/api/v1/";
    private const string Person = "person";

    public static void Map(RouteGroupBuilder api, ModuleRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(registry);
        foreach (ModuleManifest module in registry.All.Where(module => module.Tier2?.Kind == FaceSightingStore.Kind && module.ApiPrefix.StartsWith(ApiRoot, StringComparison.Ordinal)))
        {
            MapModule(api.MapGroup(module.ApiPrefix[ApiRoot.Length..]).WithTags(module.Name), module);
        }
    }

    private static void MapModule(RouteGroupBuilder group, ModuleManifest module)
    {
        string name = char.ToUpperInvariant(module.Id[0]) + module.Id[1..];

        group.MapGet("lists", (HttpContext context, ListStore lists, FaceSampleStore samples) => Results.Ok(new FaceListsResponse(
                Readers(context, module).MayRead(context.Principal()) ? [.. lists.List(module.Id).Select(list => ListModel(context, module, lists, samples, list))] : [])))
            .WithName($"Get{name}Lists").ReadsFaces(module)
            .Produces<FaceListsResponse>();

        group.MapPost("lists", (HttpContext context, ListStore lists, FaceSampleStore samples) => CreateList(context, module, lists, samples))
            .WithName($"Create{name}List").ManagesFaces(module).TakesJson<SaveFaceListRequest>()
            .Produces<FaceListModel>(StatusCodes.Status201Created).Writes();

        group.MapPut("lists/{id}", (string id, HttpContext context, ListStore lists, FaceSampleStore samples) => RenameList(context, module, lists, samples, id))
            .WithName($"Save{name}List").ManagesFaces(module).TakesJson<SaveFaceListRequest>()
            .Produces<FaceListModel>().ProducesProblem(StatusCodes.Status404NotFound).Writes();

        group.MapPut("lists/{id}/cooldown", (string id, HttpContext context, ListStore lists, FaceSampleStore samples) => SaveCooldown(context, module, lists, samples, id))
            .WithName($"Save{name}ListCooldown").ManagesFaces(module).TakesJson<SaveFaceListCooldownRequest>()
            .Produces<FaceListModel>().ProducesProblem(StatusCodes.Status404NotFound).Writes();

        group.MapGet("reads/{id}/crop", (string id, HttpContext context, FaceSightingStore sightings, EnrichmentCropStore crops) =>
                ReadCropAsync(context, module, sightings, crops, id))
            .WithName($"Get{name}ReadCrop").ReadsFaces(module)
            .Produces<byte[]>(StatusCodes.Status200OK, "image/jpeg").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapDelete("lists/{id}", (string id, HttpContext context, ListStore lists) => DeleteList(context, module, lists, id))
            .WithName($"Delete{name}List").ManagesFaces(module)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("lists/{id}/members", (string id, HttpContext context, ListStore lists, IdentityStore identities, FaceSampleStore samples) =>
                Readers(context, module).MayRead(context.Principal()) && lists.Get(id) is { } list && list.Module == module.Id
                    ? Results.Ok(new FaceListMembersResponse([.. lists.Members(id).Select(member => identities.Get(member.IdentityId)).OfType<Identity>()
                        .Where(identity => Visible(context, module, samples, identity.Id))
                        .Select(identity => MemberModel(module, samples, identity, Shows(context, module)))]))
                    : Problems.Missing("The list"))
            .WithName($"Get{name}ListMembers").ReadsFaces(module)
            .Produces<FaceListMembersResponse>().ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("lists/{id}/members", (string id, HttpContext context, ListStore lists, IdentityStore identities, FaceSampleStore samples, FacePeople people) =>
                AddMember(context, module, lists, identities, samples, people, id))
            .WithName($"Add{name}ListMember").ManagesFaces(module).TakesJson<AddFaceListMemberRequest>()
            .Produces<FaceListMemberModel>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status404NotFound).Writes();

        group.MapDelete("lists/{id}/members/{identityId}", (string id, string identityId, HttpContext context, ListStore lists, IdentityStore identities,
                FaceSampleStore samples) =>
            {
                // A person the manager is not shown is answered as no such member, before anything is changed or audited.
                if (lists.Get(id) is not { } list || list.Module != module.Id || !Visible(context, module, samples, identityId)
                    || !lists.RemoveMember(id, identityId))
                {
                    return Problems.Missing("The member");
                }

                RecordPerson(context, AuditActions.ListChanged, identityId, $"{Typed(User(context))} took {AuditTargets.Placeholder} off the list {Typed(list.Name)} of {Typed(module.Name)}.");
                return Results.NoContent();
            })
            .WithName($"Remove{name}ListMember").ManagesFaces(module)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("identities", (HttpContext context, IdentityStore identities, ListStore lists, FaceSampleStore samples) => Results.Ok(new FaceIdentitiesResponse(
                Readers(context, module).MayRead(context.Principal())
                    ? [.. identities.List(module.Id, Person).Where(identity => Visible(context, module, samples, identity.Id))
                        .Select(identity => SummaryModel(module, lists, samples, identity, Shows(context, module)))]
                    : [])))
            .WithName($"Get{name}Identities").ReadsFaces(module)
            .Produces<FaceIdentitiesResponse>();

        // The People tab: how often each person was seen and when last, read with the cameras the user may watch and
        // only for the people they are shown, as the sightings are.
        group.MapGet("seen", (HttpContext context, FaceSightingStore sightings, CameraStore cameras, FacePeople people, FaceSampleStore samples) =>
            {
                FaceReaders readers = Readers(context, module);
                Principal? who = context.Principal();
                string[] watched = readers.MayRead(who) ? [.. cameras.List().Select(camera => camera.Id).Where(camera => readers.MayRead(who, camera))] : [];
                return Results.Ok(new FaceSeenResponse([.. sightings.Seen(watched)
                    .GroupBy(row => row.IdentityId, StringComparer.Ordinal)
                    .Where(person => people.IsPerson(person.Key) && Visible(context, module, samples, person.Key))
                    .Select(person => new FaceSeenModel(person.Key, person.Sum(row => row.Tracks),
                        DateTimeOffset.FromUnixTimeMilliseconds(person.Max(row => row.LastMs))))
                    .OrderByDescending(person => person.LastAt)
                    .ThenBy(person => person.IdentityId, StringComparer.Ordinal)]));
            })
            .WithName($"Get{name}Seen").ReadsFaces(module)
            .Produces<FaceSeenResponse>();

        group.MapPost("identities", (HttpContext context, IdentityStore identities, ListStore lists, FaceSampleStore samples, FaceGallery gallery) =>
                Enrol(context, module, identities, lists, samples, gallery))
            .WithName($"Create{name}Identity").ManagesFaces(module).TakesJson<CreateFaceIdentityRequest>()
            .Produces<FaceIdentityModel>(StatusCodes.Status201Created).Writes();

        group.MapGet("identities/{id}", (string id, HttpContext context, IdentityStore identities, ListStore lists, FaceSampleStore samples, FacePeople people) =>
                people.IsPerson(id) && Visible(context, module, samples, id)
                    ? Results.Ok(IdentityModel(module, lists, samples, identities.Get(id)!, Shows(context, module)))
                    : Problems.Missing("The person"))
            .WithName($"Get{name}Identity").ReadsFaces(module)
            .Produces<FaceIdentityModel>().ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("identities/{id}", (string id, HttpContext context, IdentityStore identities, ListStore lists, FaceSampleStore samples, FacePeople people) =>
                Rename(context, module, identities, lists, samples, people, id))
            .WithName($"Save{name}Identity").ManagesFaces(module).TakesJson<SaveFaceIdentityRequest>()
            .Produces<FaceIdentityModel>().ProducesProblem(StatusCodes.Status404NotFound).Writes();

        group.MapDelete("identities/{id}", (string id, string? confirm, HttpContext context, FaceSampleStore samples, IdentityDeletion deletion) =>
                DeletePerson(context, module, samples, deletion, id, confirm))
            .WithName($"Delete{name}Identity").ManagesFaces(module)
            // A person's data is always deleted on request, with face recognition off too.
            .AnswersWhileModuleOff()
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("identities/{id}/merge", (string id, HttpContext context, IdentityStore identities, ListStore lists, FaceSampleStore samples,
                IdentityDeletion deletion, IdentityMerge merge) => MergeAsync(context, module, identities, lists, samples, deletion, merge, id))
            .WithName($"Merge{name}Identity").ManagesFaces(module).TakesJson<MergeFaceIdentityRequest>()
            .Produces<FaceIdentityModel>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).Writes();

        group.MapPost("identities/{id}/samples", (string id, HttpContext context, IdentityStore identities, FaceSampleStore samples, FaceGallery gallery,
                FacePeople people, EventStore events, FaceGroupNaming naming) => AddSample(context, module, identities, samples, gallery, people, events, naming, id))
            .WithName($"Add{name}IdentitySample").ManagesFaces(module).TakesJson<AddFaceSampleRequest>()
            .Produces<FaceSampleModel>().Produces<FaceSampleModel>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status404NotFound).Writes();

        group.MapDelete("identities/{id}/samples/{sampleId}", (string id, string sampleId, HttpContext context, FaceSampleStore samples, FacePeople people) =>
            {
                // A person or a sample the manager is not shown is answered as none at all: a different answer would tell the ids apart.
                if (!people.IsPerson(id) || !Visible(context, module, samples, id)
                    || samples.Samples(id).FirstOrDefault(sample => sample.Id == sampleId) is not { } found
                    || !Readers(context, module).MayReadSample(context.Principal(), found)
                    || !people.RemoveSample(id, sampleId))
                {
                    return Problems.Missing("The sample");
                }

                RecordPerson(context, AuditActions.IdentityChanged, id, $"{Typed(User(context))} removed a sample of {AuditTargets.Placeholder} of {Typed(module.Name)}.");
                return Results.NoContent();
            })
            .WithName($"Remove{name}IdentitySample").ManagesFaces(module)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("identities/{id}/samples/{sampleId}/crop", (string id, string sampleId, HttpContext context, FaceSampleStore samples, FacePeople people,
                EnrichmentCropStore crops) =>
            {
                if (!people.IsPerson(id) || samples.Samples(id).FirstOrDefault(sample => sample.Id == sampleId) is not { } found
                    || !Readers(context, module).MayReadSample(context.Principal(), found) || crops.PathOf(found.CropRef) is not { } path)
                {
                    return Problems.Missing("The picture");
                }

                context.Response.Headers.CacheControl = "private, no-cache";
                return Results.File(path, "image/jpeg");
            })
            .WithName($"Get{name}IdentitySampleCrop").ReadsFaces(module)
            .Produces<byte[]>(StatusCodes.Status200OK, "image/jpeg").ProducesProblem(StatusCodes.Status404NotFound);

        // The Faces screen's Recent sightings and Unknown faces.
        group.MapGet("sightings", (string? camera, DateTimeOffset? from, DateTimeOffset? to, string? identity, string? list, bool? unknown, string? cursor,
                string[]? @object, HttpContext context, FaceSightingStore sightings, IdentityStore identities, ListStore lists, CameraStore cameras,
                FaceGallery gallery, FaceSampleStore samples) =>
            {
                // The faces of a page of results' tracks, at most a page of them.
                string[]? objects = @object is { Length: > 0 } asked ? [.. asked.Distinct(StringComparer.Ordinal)] : null;
                if (objects is { Length: > FaceSightings.PageSize })
                {
                    return Problems.Invalid(new FieldError("object", string.Create(CultureInfo.InvariantCulture, $"At most {FaceSightings.PageSize} tracks.")));
                }

                return Results.Ok(new FaceSightings(module, sightings, identities, lists, cameras, gallery, samples).Page(context.Principal(), Readers(context, module),
                    new FaceSightingsQuery(camera, from, to, identity, list, unknown == true, cursor, objects)));
            })
            .WithName($"Get{name}Sightings").ReadsFaces(module)
            .Produces<FaceSightingsPage>().ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("sightings/{id}/crop", (string id, HttpContext context, FaceSightingStore sightings, IdentityStore identities, ListStore lists,
                CameraStore cameras, EventStore events, EnrichmentCropStore crops, FaceGallery gallery) =>
                new FaceSightings(module, sightings, identities, lists, cameras, gallery).LeadFace(id, events) is { } lead
                    ? ReadCropAsync(context, module, sightings, crops, lead.EnrichmentId)
                    : Task.FromResult(Problems.Missing("The face")))
            .WithName($"Get{name}SightingCrop").ReadsFaces(module)
            .Produces<byte[]>(StatusCodes.Status200OK, "image/jpeg").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status429TooManyRequests);

        // "Add to list" on any face, wherever a face is shown.
        group.MapPost("sightings/{id}/lists", (string id, HttpContext context, IdentityStore identities, ListStore lists, FaceSampleStore samples,
                FaceGallery gallery, EventStore events, TimeProvider time, FaceGroupNaming naming) =>
                AddFaceToListAsync(context, module, identities, lists, samples, gallery, events, naming, time, id))
            .WithName($"Add{name}SightingToList").ManagesFaces(module).TakesJson<AddFaceToListRequest>()
            .Produces<FaceIdentityModel>().Produces<FaceIdentityModel>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status404NotFound).Writes();

        group.MapGet("unknown-groups", (HttpContext context, FaceSightingStore sightings, SettingsStore settings, TimeProvider time, FaceSampleStore samples,
                FaceGallery gallery) =>
            {
                var groups = new UnknownFaceGroups(module, sightings, settings, time, context.RequestServices.GetService<UnknownFaceGroupLimits>(), samples);
                FaceReaders readers = Readers(context, module);
                Principal? who = context.Principal();
                UnknownGroups found = groups.Groups(who, readers);
                IdentityStore identities = context.RequestServices.GetRequiredService<IdentityStore>();
                // Only groups that could be named: with a face fit to be a sample, by the rule naming refuses by. The others' faces stay
                // in Recent sightings and the Events search. Whom a group looks like, by the add's own rule, and only when this manager is
                // shown them: a link to someone they may not see is never told.
                return Results.Ok(new UnknownFaceGroupsResponse([.. found.Groups
                    .Where(each => UnknownFaceGroups.HasFaceFitToEnrol(each, gallery, track => readers.MayReadSighting(who, track)))
                    .Select(each => groups.Model(each,
                    LooksLike(context, module, groups, gallery, samples, readers, who, each) is { } person
                        ? new ModuleNamedRef(person.Id, person.Name ?? string.Empty) : null))], found.Truncated));
            })
            .WithName($"Get{name}UnknownGroups").ReadsFaces(module)
            .Produces<UnknownFaceGroupsResponse>();

        group.MapGet("unknown-groups/{id}/crop", (string id, HttpContext context, FaceSightingStore sightings, EnrichmentCropStore crops) =>
                sightings.IsUnknownFace(module.Id, id) ? ReadCropAsync(context, module, sightings, crops, id) : Task.FromResult(Problems.Missing("The face")))
            .WithName($"Get{name}UnknownGroupCrop").ReadsFaces(module)
            .Produces<byte[]>(StatusCodes.Status200OK, "image/jpeg").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapPost("unknown-groups/{id}/name", (string id, HttpContext context, IdentityStore identities, ListStore lists, FaceSampleStore samples,
                FaceGallery gallery, FaceSightingStore sightings, SettingsStore settings, TimeProvider time, FaceGroupNaming naming) =>
                NameGroupAsync(context, module, identities, lists, samples, gallery,
                    new UnknownFaceGroups(module, sightings, settings, time, context.RequestServices.GetService<UnknownFaceGroupLimits>(), samples), naming, time, id))
            .WithName($"Name{name}UnknownGroup").ManagesFaces(module).TakesJson<NameFaceGroupRequest>()
            .Produces<FaceGroupEnrolledModel>().Produces<FaceGroupEnrolledModel>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status404NotFound).Writes();

        // The reviews of face matches and the calibrated threshold.
        CalibrationApi.Map(group, module, name);

        // Add to person on a group, and enrolling from an uploaded photo.
        MapPeopleAdditions(group, module, name);

        // A group of unknown faces opened: its sightings, and Split off.
        MapGroupSightings(group, module, name);

        // Correcting a face in place: Not <name> and Move to….
        MapCorrections(group, module, name);
    }

    /// <summary>
    /// Names a group of unknown faces once: the group's faces that agree with each other (<see cref="UnknownFaceGroups.Enrolment"/>,
    /// at most <see cref="UnknownFaceGroups.SamplesFromGroup"/>, each the best usable face of its track) enrolled through the gallery so
    /// each keeps its camera, the person put on the lists, and the group's tracks decided again so their faces name them from then on. The
    /// answer counts the faces enrolled and those left out (a chained group gave one person another's faces). A group
    /// with no face fit to enrol is refused on <c>id</c> before any link is asked about. One naming at a time. A group the manager is not
    /// shown is answered as no such group.
    /// <list type="bullet">
    /// <item>A group linked to a person already enrolled whom the manager is shown (<see cref="UnknownGroup.NamedAs"/>, read from the
    /// data) is never answered silently with them: without <c>resolve</c> it is a 409 <see cref="Problems.FaceGroupLinked"/> naming them;
    /// <c>addToExisting</c> adds the group's faces to them, <c>newPerson</c> makes a new person anyway. A link to a person the manager is
    /// not shown is never told: the naming goes on as for a group linked to no one, and <c>addToExisting</c> is refused as such.</item>
    /// <item>The same request for the group just named answers with the same result (a double submit), only while its person is shown.</item>
    /// </list>
    /// </summary>
    private static async Task<IResult> NameGroupAsync(HttpContext context, ModuleManifest module, IdentityStore identities, ListStore lists,
        FaceSampleStore samples, FaceGallery gallery, UnknownFaceGroups groups, FaceGroupNaming naming, TimeProvider time, string id)
    {
        JsonBody.Read<NameFaceGroupRequest> body = await JsonBody.ReadAsync<NameFaceGroupRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        NameFaceGroupRequest request = body.Value!;
        var errors = new List<FieldError>();
        if (NameProblem(request.Name) is { } nameProblem)
        {
            errors.Add(nameProblem);
        }

        string[] listIds = [.. (request.ListIds ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        if (listIds.Any(listId => lists.Get(listId) is not { } found || found.Module != module.Id))
        {
            errors.Add(new FieldError("listIds", "A list was not found."));
        }

        if (request.Resolve is not (null or NameFaceGroupRequest.AddToExisting or NameFaceGroupRequest.NewPerson))
        {
            errors.Add(new FieldError("resolve", $"Give {NameFaceGroupRequest.AddToExisting}, {NameFaceGroupRequest.NewPerson} or nothing."));
        }

        // Add to the person it looks like names the person confirmed, so a link that moved meanwhile asks again (PR 532).
        if (request.Resolve == NameFaceGroupRequest.AddToExisting && string.IsNullOrEmpty(request.IdentityId))
        {
            errors.Add(NoConfirmedPerson());
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        FaceReaders readers = Readers(context, module);
        Principal? who = context.Principal();
        string name = request.Name!.Trim();
        string user = User(context);
        // The same request again (a double submit) is known by everything it asks.
        // The same request again by the same manager (a double submit); another manager's is their own, with its own answer and audit.
        string requestKey = string.Join('\u001f', "group", context.SignedInUser()?.Id ?? string.Empty, id, name, string.Join(',', listIds),
            request.Resolve ?? string.Empty, request.IdentityId ?? string.Empty);

        return await naming.AloneAsync(() =>
        {
            DateTimeOffset now = time.GetUtcNow();
            if (naming.NamedAs(requestKey, now) is { } held && identities.Get(held.IdentityId) is { } before)
            {
                // Answered again only while that person is shown to this manager, else as if there were no such group.
                FaceGroupEnrolledModel again = FaceGroupEnrolledModel.Of(IdentityModel(module, lists, samples, before, Shows(context, module)), held.Enrolled, held.LeftOut);
                return !Visible(context, module, samples, before.Id) ? Problems.Missing("The group")
                    : held.Created ? Results.Created((string?)null, again)
                    : Results.Ok(again);
            }

            if (groups.Groups(who, readers).Groups.FirstOrDefault(group => group.Id == id) is not { } chosen)
            {
                return Problems.Missing("The group");
            }

            // A group with no face fit to enrol is refused at once, before anyone is asked about a link: the rule the Unknown faces tab
            // shows groups by.
            if (!UnknownFaceGroups.HasFaceFitToEnrol(chosen, gallery, track => readers.MayReadSighting(who, track)))
            {
                return Problems.Invalid(NoGroupFace("enrol"));
            }

            GroupEnrolment plain = groups.Enrolment(chosen, gallery, track => readers.MayReadSighting(who, track));

            string[] tracks = [.. chosen.Faces.Select(face => face.ObjectId).Distinct(StringComparer.Ordinal)];
            Identity? linked = LooksLike(context, module, groups, gallery, samples, readers, who, chosen);
            // Asked first; asked again when the person the manager confirmed is no longer the one the group looks like (PR 532:
            // a chained group's link can move while the dialog is open, and the faces never go to someone the manager did not confirm).
            if (linked is not null && (request.Resolve is null
                || (request.Resolve == NameFaceGroupRequest.AddToExisting && request.IdentityId != linked.Id)))
            {
                return Problems.Of(StatusCodes.Status409Conflict, Problems.FaceGroupLinked, "This group looks like someone already enrolled",
                    $"Add its faces to {linked.Name} or make a new person.",
                    extensions: new Dictionary<string, object?> { ["linkedPerson"] = new ModuleNamedRef(linked.Id, linked.Name ?? string.Empty) });
            }

            if (request.Resolve == NameFaceGroupRequest.AddToExisting && linked is null)
            {
                return Problems.Invalid(new FieldError("resolve", "This group is linked to no one you may add it to."));
            }

            bool adding = request.Resolve == NameFaceGroupRequest.AddToExisting;
            if (adding && chosen.SplitFrom.Contains(linked!.Id))
            {
                return Problems.Invalid(SplitFromThem(linked.Name));
            }

            // Only faces that agree with each other are enrolled, anchored on the person added to: a chained group never gives one person
            // another's faces. The rest stay unknown and are counted.
            GroupEnrolment plan = adding
                ? groups.Enrolment(chosen, gallery, groups.NotSaidOtherwise(track => readers.MayReadSighting(who, track), linked!.Id), samples.Samples(linked.Id))
                : plain;
            if (plan.Tracks.Count == 0)
            {
                return Problems.Invalid(plan.Incomparable ? Incomparable() : NotAlike());
            }

            Identity identity = adding ? linked! : identities.Create(module.Id, Person, name, user);
            int added = plan.Tracks.Count(track => gallery.AddFromSighting(identity.Id, track, user).Outcome == EnrolOutcome.Added);
            if (added == 0)
            {
                // The faces went between the check and the copy (retention, a purge): nobody new is kept, and the person added to is as they were.
                if (!adding)
                {
                    identities.Delete(identity.Id);
                }

                return Problems.Invalid(NoGroupFace("enrol"));
            }

            foreach (string listId in listIds)
            {
                if (lists.AddMember(module.Id, listId, identity.Id, user))
                {
                    RecordPerson(context, AuditActions.ListChanged, identity.Id, $"{Typed(user)} put {AuditTargets.Placeholder} on the list {Typed(lists.Get(listId)?.Name)} of {Typed(module.Name)}.");
                }
            }

            RecordPerson(context, AuditActions.IdentityChanged, identity.Id, adding
                ? FaceGroupNaming.AddedWords(Typed(user), Typed(module.Name), added, plan.LeftOut)
                : FaceGroupNaming.AuditWords(Typed(user), Typed(module.Name), added, plan.LeftOut));
            // From now on the group's faces name the person: decided again quietly, so the group is gone and no list pushes for old sightings.
            if (context.RequestServices.GetService<IReadOnlyList<Tier2.ITier2Results>>()?.OfType<FaceIngest>().FirstOrDefault(ingest => ingest.ModuleId == module.Id)
                is { } decider)
            {
                // The faces left out stay unknown: never decided again here, so the person they did not agree with never names them.
                foreach (string track in tracks.Except(plan.LeftOutTracks, StringComparer.Ordinal))
                {
                    decider.Redecide(track);
                }
            }

            naming.Remember(requestKey, identity.Id, created: !adding, now, added, plan.LeftOut);
            FaceGroupEnrolledModel model = FaceGroupEnrolledModel.Of(IdentityModel(module, lists, samples, identities.Get(identity.Id)!, Shows(context, module)),
                added, plan.LeftOut);
            return adding ? Results.Ok(model) : Results.Created((string?)null, model);
        }, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// "Add to list" on one face: the sighting's best usable face enrolled through the gallery, so its camera stays with it,
    /// as a new person named <c>name</c> or, asked, the person it is linked to; then that person put on the lists. Audited (never in a log
    /// line), one at a time, and idempotent: the same request again answers with the same person, a face already theirs is not added twice,
    /// and a list they are on is not audited again. A face of a camera the manager may not read faces of is answered as no such face.
    /// <list type="bullet">
    /// <item>A face linked to a person already enrolled whom the manager is shown (its event names them with their word, or it is already one
    /// of their samples) is never added to them silently: without <c>resolve</c> it is a 409 <see cref="Problems.FaceGroupLinked"/> naming
    /// them, as for a group (PR 469); <c>addToExisting</c> adds to them, <c>newPerson</c> makes a new person anyway. A suggestion is no link:
    /// it never names anyone.</item>
    /// <item>A new person needs a usable face (at least 80 px, sharp and frontal enough): a small face only links a track and is refused,
    /// leaving no one behind. Added to an existing person, a face that cannot be a sample still puts them on the lists.</item>
    /// <item>The track is decided again quietly, so its face names the person from then on and no list pushes for it.</item>
    /// </list>
    /// </summary>
    private static async Task<IResult> AddFaceToListAsync(HttpContext context, ModuleManifest module, IdentityStore identities, ListStore lists,
        FaceSampleStore samples, FaceGallery gallery, EventStore events, FaceGroupNaming naming, TimeProvider time, string id)
    {
        JsonBody.Read<AddFaceToListRequest> body = await JsonBody.ReadAsync<AddFaceToListRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        FaceReaders readers = Readers(context, module);
        Principal? who = context.Principal();
        if (!readers.MayReadSighting(who, id))
        {
            return Problems.Missing("The face");
        }

        AddFaceToListRequest request = body.Value!;
        bool adding = request.Resolve == NameFaceGroupRequest.AddToExisting;
        var errors = new List<FieldError>();
        if (!adding && NameProblem(request.Name) is { } nameProblem)
        {
            errors.Add(nameProblem);
        }

        string[] listIds = [.. (request.ListIds ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        if (listIds.Any(listId => lists.Get(listId) is not { } found || found.Module != module.Id))
        {
            errors.Add(new FieldError("listIds", "A list was not found."));
        }

        if (request.Resolve is not (null or NameFaceGroupRequest.AddToExisting or NameFaceGroupRequest.NewPerson))
        {
            errors.Add(new FieldError("resolve", $"Give {NameFaceGroupRequest.AddToExisting}, {NameFaceGroupRequest.NewPerson} or nothing."));
        }

        if (adding && string.IsNullOrEmpty(request.IdentityId))
        {
            errors.Add(NoConfirmedPerson());
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        string name = adding ? string.Empty : request.Name!.Trim();
        string user = User(context);
        // The same request again by the same manager (a double submit); another manager's is their own, with its own answer and audit.
        string requestKey = string.Join('\u001f', "sighting", context.SignedInUser()?.Id ?? string.Empty, id, name, string.Join(',', listIds),
            request.Resolve ?? string.Empty, request.IdentityId ?? string.Empty);

        return await naming.AloneAsync(() =>
        {
            DateTimeOffset now = time.GetUtcNow();
            if (naming.NamedAs(requestKey, now) is { } held && identities.Get(held.IdentityId) is { } before)
            {
                return !Visible(context, module, samples, before.Id) ? Problems.Missing("The face")
                    : held.Created ? Results.Created((string?)null, IdentityModel(module, lists, samples, before, Shows(context, module)))
                    : Results.Ok(IdentityModel(module, lists, samples, before, Shows(context, module)));
            }

            Identity? linked = LinkedPerson(context, module, identities, samples, events, id);
            // Asked again when the person the manager confirmed is no longer the one the face looks like (PR 532).
            if (linked is not null && (request.Resolve is null || (adding && request.IdentityId != linked.Id)))
            {
                return Problems.Of(StatusCodes.Status409Conflict, Problems.FaceGroupLinked, "This face looks like someone already enrolled",
                    $"Add it to {linked.Name} or make a new person.",
                    extensions: new Dictionary<string, object?> { ["linkedPerson"] = new ModuleNamedRef(linked.Id, linked.Name ?? string.Empty) });
            }

            if (adding && linked is null)
            {
                return Problems.Invalid(new FieldError("resolve", "This face is linked to no one you may add it to."));
            }

            // A new person needs a face fit to be a sample, checked before anyone is made: a refused enrolment leaves no person behind.
            if (!adding && gallery.Pick(id) is { Face: null } unusable)
            {
                return Problems.Invalid(UnusableSighting("id", unusable.Verdict));
            }

            Identity identity = adding ? linked! : identities.Create(module.Id, Person, name, user);
            bool sampled = false;
            if (!samples.Samples(identity.Id).Any(sample => sample.SourceObjectId == id))
            {
                EnrolResult result = gallery.AddFromSighting(identity.Id, id, user);
                if (!adding && result.Outcome != EnrolOutcome.Added)
                {
                    // Its face went between the check and the copy (retention, a purge): nothing is kept of the person.
                    identities.Delete(identity.Id);
                    return Problems.Invalid(UnusableSighting("id", result.Verdict));
                }

                sampled = result.Outcome == EnrolOutcome.Added;
            }

            if (!adding)
            {
                RecordPerson(context, AuditActions.IdentityChanged, identity.Id, $"{Typed(user)} enrolled {AuditTargets.Placeholder} of {Typed(module.Name)} from a face.");
            }
            else if (sampled)
            {
                RecordPerson(context, AuditActions.IdentityChanged, identity.Id, $"{Typed(user)} added a sample to {AuditTargets.Placeholder} of {Typed(module.Name)} from a face.");
            }

            foreach (string listId in listIds)
            {
                bool already = lists.Members(listId).Any(member => member.IdentityId == identity.Id);
                if (!already && lists.AddMember(module.Id, listId, identity.Id, user))
                {
                    RecordPerson(context, AuditActions.ListChanged, identity.Id, $"{Typed(user)} put {AuditTargets.Placeholder} on the list {Typed(lists.Get(listId)?.Name)} of {Typed(module.Name)}.");
                }
            }

            // From now on the face names the person: decided again quietly, so no list pushes for an old sighting.
            if (sampled && context.RequestServices.GetService<IReadOnlyList<Tier2.ITier2Results>>()?.OfType<FaceIngest>()
                    .FirstOrDefault(ingest => ingest.ModuleId == module.Id) is { } decider)
            {
                decider.Redecide(id);
            }

            naming.Remember(requestKey, identity.Id, created: !adding, now);
            FaceIdentityModel model = IdentityModel(module, lists, samples, identities.Get(identity.Id)!, Shows(context, module));
            return adding ? Results.Ok(model) : Results.Created((string?)null, model);
        }, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// The person a face is linked to, when the manager is shown them: the one its event names with their word, else one it is already a
    /// sample of. A suggestion is never a link.
    /// </summary>
    /// <remarks>
    /// A person the face was said not to be (Not &lt;name&gt;) is no link, nor is <paramref name="besides"/>, the person a move takes it off.
    /// </remarks>
    private static Identity? LinkedPerson(HttpContext context, ModuleManifest module, IdentityStore identities, FaceSampleStore samples, EventStore events,
        string sightingId, string? besides = null)
    {
        IReadOnlySet<string> not = context.RequestServices.GetRequiredService<FaceSightingStore>().NotPeople(sightingId);
        bool Links(string person) => person != besides && !not.Contains(person);
        if (events.Find(Tier2.EnrichmentIngest.EventIdOf(module.Id, sightingId)) is { } face
            && face.Data.GetValueOrDefault(FaceIngest.IdentityData) is { Length: > 0 } named && face.Data.GetValueOrDefault(FaceIngest.WordData) is { Length: > 0 }
            && Links(named) && identities.Get(named) is { Kind: Person } person && person.Module == module.Id && Visible(context, module, samples, person.Id))
        {
            return person;
        }

        return identities.List(module.Id, Person)
            .FirstOrDefault(person => Links(person.Id) && samples.Samples(person.Id).Any(sample => sample.SourceObjectId == sightingId)
                && Visible(context, module, samples, person.Id));
    }

    private static RouteHandlerBuilder Writes(this RouteHandlerBuilder route) => route
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

    /// <summary>The one rule of who reads and changes the module's people, lists and faces, built once at start.</summary>
    private static FaceReaders Readers(HttpContext context, ModuleManifest module) => FaceReaders.Of(context.RequestServices, module);

    /// <summary>
    /// Whether the signed-in user is shown this person: through a picture of theirs they may see, or a face naming them on a camera they
    /// may read (<see cref="FaceReaders.Shows"/>). What a stopped delete left of a person (no identity) is shown by their pictures alone.
    /// The people named on readable cameras are read once per request (<see cref="FaceReaders.NamedOnReadable"/>), so a list of people asks
    /// one query, not one per person.
    /// </summary>
    /// <summary>
    /// The person a group looks like to this manager (<see cref="UnknownFaceGroups.LooksLike"/>): shown to them, and one the group's faces
    /// could be added to by the add's own rule, over the sightings they may read. The one rule behind the group's "Looks like", the question
    /// asked before naming it and the question asked before adding it to someone else.
    /// </summary>
    private static Identity? LooksLike(HttpContext context, ModuleManifest module, UnknownFaceGroups groups, FaceGallery gallery, FaceSampleStore samples,
        FaceReaders readers, Principal? who, Domain.Faces.UnknownGroup group)
    {
        IdentityStore identities = context.RequestServices.GetRequiredService<IdentityStore>();
        return groups.LooksLike(group, gallery, track => readers.MayReadSighting(who, track),
            person => identities.Get(person) is not null && Visible(context, module, samples, person)) is { } id ? identities.Get(id) : null;
    }

    private static bool Visible(HttpContext context, ModuleManifest module, FaceSampleStore samples, string identityId)
    {
        FaceReaders readers = Readers(context, module);
        Principal? who = context.Principal();
        if (readers.MayReadPerson(who, samples.Samples(identityId)))
        {
            return true;
        }

        string key = NamedOnReadableKey + module.Id;
        if (context.Items[key] is not IReadOnlySet<string> named)
        {
            named = readers.NamedOnReadable(who);
            context.Items[key] = named;
        }

        // A face naming the id shows only a person of this module: what a stopped delete left (no person) is shown by pictures alone, so a
        // manager of some cameras never finishes a delete that reaches faces on cameras he may not read.
        return named.Contains(identityId) && readers.IsPerson(identityId);
    }

    /// <summary>The request's item that keeps who is named on its user's readable cameras, per module (its id is appended).</summary>
    private const string NamedOnReadableKey = "namedOnReadable.";

    /// <summary>Which of a person's pictures the signed-in user may see (<see cref="FaceReaders.MayReadSample"/>).</summary>
    private static Func<FaceSample, bool> Shows(HttpContext context, ModuleManifest module)
    {
        FaceReaders readers = Readers(context, module);
        Principal? who = context.Principal();
        return sample => readers.MayReadSample(who, sample);
    }

    private static string User(HttpContext context) => context.SignedInUser()?.Name ?? "-";

    /// <summary>
    /// Audits a change about a person: the row refers to them by its target and holds <see cref="AuditTargets.Placeholder"/> where their
    /// name goes, read when the row is shown (<see cref="AuditRenderer"/>), so a deleted person is never named by the log.
    /// </summary>
    private static void RecordPerson(HttpContext context, string action, string identityId, string words) =>
        context.Record(context.Audit(action, words, target: AuditTargets.Identity(identityId)));

    /// <summary>A typed text in a person row's words (<see cref="AuditTargets.Plain"/>).</summary>
    private static string Typed(string? text) => AuditTargets.Plain(text);

    private static string SampleUrl(ModuleManifest module, string identityId, string sampleId) =>
        $"{module.ApiPrefix.TrimStart('/')}/identities/{Uri.EscapeDataString(identityId)}/samples/{Uri.EscapeDataString(sampleId)}/crop";

    private static FaceSampleModel SampleModel(ModuleManifest module, FaceSample sample) =>
        new(sample.Id, sample.Source, sample.Source == "sighting" ? sample.SourceObjectId : null, Math.Round(sample.Quality, 4), sample.AddedBy, sample.Added,
            SampleUrl(module, sample.IdentityId, sample.Id));

    private static IReadOnlyList<ModuleNamedRef> ListsOf(ModuleManifest module, ListStore lists, string identityId) =>
        [.. lists.ListsOf(identityId).Where(list => list.Module == module.Id).Select(list => new ModuleNamedRef(list.Id, list.Name))];

    /// <summary>A list with the count of the people on it the signed-in user is shown (<see cref="Visible"/>), never of those they may not see.</summary>
    private static FaceListModel ListModel(HttpContext context, ModuleManifest module, ListStore lists, FaceSampleStore samples, IdentityList list) =>
        new(list.Id, list.Name, lists.Members(list.Id).Count(member => Visible(context, module, samples, member.IdentityId)), list.RuleId,
            list.Cooldown is { } cooldown ? (int)cooldown.TotalSeconds : null);

    /// <summary>A list's person with the pictures the user may see (<paramref name="shows"/>): their count and the best one's address.</summary>
    private static FaceListMemberModel MemberModel(ModuleManifest module, FaceSampleStore samples, Identity identity, Func<FaceSample, bool> shows)
    {
        FaceSample[] gallery = [.. samples.Samples(identity.Id).Where(shows)];
        return new FaceListMemberModel(identity.Id, identity.Name ?? string.Empty, gallery.Length, gallery.Length > 0 ? SampleUrl(module, identity.Id, gallery[0].Id) : null);
    }

    private static FaceIdentitySummaryModel SummaryModel(ModuleManifest module, ListStore lists, FaceSampleStore samples, Identity identity,
        Func<FaceSample, bool> shows)
    {
        FaceSample[] gallery = [.. samples.Samples(identity.Id).Where(shows)];
        return new FaceIdentitySummaryModel(identity.Id, identity.Name ?? string.Empty, gallery.Length, ListsOf(module, lists, identity.Id),
            gallery.Length > 0 ? SampleUrl(module, identity.Id, gallery[0].Id) : null);
    }

    /// <summary>A person with the pictures the user may see, best first.</summary>
    private static FaceIdentityModel IdentityModel(ModuleManifest module, ListStore lists, FaceSampleStore samples, Identity identity, Func<FaceSample, bool> shows) =>
        new(identity.Id, identity.Name ?? string.Empty, ListsOf(module, lists, identity.Id),
            [.. samples.Samples(identity.Id).Where(shows).Select(sample => SampleModel(module, sample))], identity.Created);

    private static FieldError? NameProblem(string? name) =>
        name is null || name.Trim().Length == 0 || name.Trim().Length > MaxNameLength || name.Any(char.IsControl)
            ? new FieldError("name", string.Create(CultureInfo.InvariantCulture, $"Give it a name of 1 to {MaxNameLength} characters."))
            : null;

    private static FieldError NoGroupFace(string verb) => new("id", string.Create(CultureInfo.InvariantCulture,
        $"No face of this group is large enough (at least {Domain.Faces.FaceEnrolment.LeastSizePx} pixels high, or its camera's minimum face size if that is larger) and sharp and frontal enough to {verb}."));

    private static FieldError Incomparable() => new("id",
        "This person's samples are all of another face model, so this group's faces cannot be compared with them. Add a sample of this person first.");

    private static FieldError NoConfirmedPerson() => new("identityId", "Say whom to add to: the person this looks like.");

    private static FieldError NotAlike() => new("id",
        "No face of this group looks enough like this person to add. Its faces stay unknown; name them as a new person if they are someone else.");

    private static FieldError SplitFromThem(string? name) => new("id",
        $"These faces were split off from {(string.IsNullOrEmpty(name) ? "this person" : name)}, so they are not added to them. Name them as a new person if they are someone else.");

    private static FieldError AlreadyTheirs() => new("id", "Every face of this group that is fit to add is already this person's sample.");

    /// <summary>A sighting whose face may not be a sample, and why, in plain words (never a generic error).</summary>
    private static FieldError UnusableSighting(string path, Domain.Faces.EnrolVerdict? verdict) => new(path, FaceSampleCheckModel.Refusal(verdict));

    private static async Task<IResult> CreateList(HttpContext context, ModuleManifest module, ListStore lists, FaceSampleStore samples)
    {
        JsonBody.Read<SaveFaceListRequest> body = await JsonBody.ReadAsync<SaveFaceListRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (NameProblem(body.Value!.Name) is { } problem)
        {
            return Problems.Invalid(problem);
        }

        string name = body.Value.Name!.Trim();
        // The list's filter is made with it; its maker's subscription too, unless an API token made it.
        string? creator = context.SignedInUser()?.Id;
        if (lists.Create(module.Id, name, born: (connection, transaction, made) =>
                ListFilters.Make(connection, transaction, made, creator, creator is null ? [] : [creator])) is not { } list)
        {
            return Problems.Invalid(new FieldError("name", "A list of that name is there already."));
        }

        context.Record(AuditActions.ListChanged, $"{User(context)} made the list {name} of {module.Name}.");
        return Results.Created((string?)null, ListModel(context, module, lists, samples, list));
    }

    private static async Task<IResult> RenameList(HttpContext context, ModuleManifest module, ListStore lists, FaceSampleStore samples, string id)
    {
        JsonBody.Read<SaveFaceListRequest> body = await JsonBody.ReadAsync<SaveFaceListRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (lists.Get(id) is not { } list || list.Module != module.Id)
        {
            return Problems.Missing("The list");
        }

        if (NameProblem(body.Value!.Name) is { } problem)
        {
            return Problems.Invalid(problem);
        }

        string name = body.Value.Name!.Trim();
        DateTimeOffset now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        if (!lists.Update(id, name, list.Cooldown, list.RuleId, (connection, transaction, before) =>
                ListFilters.Rename(connection, transaction, before.RuleId, before.Name, name, now)))
        {
            return lists.Get(id) is null ? Problems.Missing("The list") : Problems.Invalid(new FieldError("name", "A list of that name is there already."));
        }

        if (name != list.Name)
        {
            context.Record(AuditActions.ListChanged, $"{User(context)} renamed the list {list.Name} of {module.Name} to {name}.");
        }

        return Results.Ok(ListModel(context, module, lists, samples, lists.Get(id)!));
    }

    /// <summary>A list's own break between pushes, or back to the module's setting; audited with both values.</summary>
    private static async Task<IResult> SaveCooldown(HttpContext context, ModuleManifest module, ListStore lists, FaceSampleStore samples, string id)
    {
        JsonBody.Read<SaveFaceListCooldownRequest> body = await JsonBody.ReadAsync<SaveFaceListCooldownRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (lists.Get(id) is not { } list || list.Module != module.Id)
        {
            return Problems.Missing("The list");
        }

        int? seconds = body.Value!.Seconds;
        if (seconds is { } asked && (asked < 0 || asked > SettingLimits.MaxFaceListCooldown.TotalSeconds))
        {
            return Problems.Invalid(new FieldError("seconds", string.Create(CultureInfo.InvariantCulture,
                $"Give a break of 0 to {(int)SettingLimits.MaxFaceListCooldown.TotalSeconds} seconds, or none to follow Bullseye's setting.")));
        }

        TimeSpan? cooldown = seconds is { } whole ? TimeSpan.FromSeconds(whole) : null;
        if (!lists.Update(id, list.Name, cooldown, list.RuleId))
        {
            return Problems.Missing("The list");
        }

        if (cooldown != list.Cooldown)
        {
            context.Record(AuditActions.ListChanged,
                $"{User(context)} changed the break of the list {list.Name} of {module.Name} from {BreakWords(list.Cooldown)} to {BreakWords(cooldown)}.");
        }

        return Results.Ok(ListModel(context, module, lists, samples, lists.Get(id)!));
    }

    /// <summary>A list's break as an audit row says it.</summary>
    private static string BreakWords(TimeSpan? cooldown) => cooldown switch
    {
        null => "Bullseye's setting",
        { TotalSeconds: 0 } => "none",
        { TotalSeconds: < 60 } short_ => string.Create(CultureInfo.InvariantCulture, $"{(int)short_.TotalSeconds} s"),
        { } span when span.TotalSeconds % 60 != 0 => string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalSeconds} s"),
        { } span => Notifications.NoticeTexts.Duration(span),
    };

    /// <summary>
    /// One face's picture (a face list's push carries its address, fetched by the device with the user's session): for whoever
    /// may read the module's people (<see cref="FaceReaders"/>) and see the recordings of its camera, with the camera's privacy masks laid
    /// over it as over a plate's.
    /// </summary>
    private static async Task<IResult> ReadCropAsync(HttpContext context, ModuleManifest module, FaceSightingStore sightings, EnrichmentCropStore crops, string id)
    {
        if (context.Principal() is not { } principal)
        {
            return Problems.NoSession();
        }

        if (sightings.Crop(module.Id, id) is not { } face)
        {
            return Problems.Missing("The face");
        }

        // A face of a camera whose recordings the user may not see is answered as the core answers that camera; then FaceReaders decides.
        if (Access.CameraRefusal(context, principal, AccessAction.ViewRecordings, null, face.CameraId, "The face") is { } refused)
        {
            return refused;
        }

        if (!Readers(context, module).MayRead(principal, face.CameraId))
        {
            return Problems.Missing("The face");
        }

        if (!EnrichmentCropStore.IsCrop(face.CropRef) || crops.PathOf(face.CropRef!) is not { } path)
        {
            return Problems.Missing("The picture");
        }

        context.Response.Headers.CacheControl = "private, no-cache";
        if (context.RequestServices.GetService<PrivacyMasks>() is not { } masks || masks.Revision(face.CameraId).Length == 0)
        {
            return Results.File(path, "image/jpeg");
        }

        // A camera with privacy masks: laid over the part of the frame the face was cut from; a face whose place is not known is not shown.
        if (context.RequestServices.GetRequiredService<EnrichmentStore>().WindowsOf(id).Crop is not { } window)
        {
            return Problems.Missing("The picture");
        }

        return await context.RequestServices.GetRequiredService<MaskedPictures>().GetAsync(face.CameraId, path, window, context.RequestAborted).ConfigureAwait(false) switch
        {
            MaskedPicture.AsKept kept => Results.File(kept.Path, "image/jpeg"),
            MaskedPicture.Masked made => Results.File(made.Jpeg, "image/jpeg"),
            MaskedPicture.Busy => FootageSearchApi.Busy(context),
            _ => Problems.Missing("The picture"),
        };
    }

    private static IResult DeleteList(HttpContext context, ModuleManifest module, ListStore lists, string id)
    {
        if (lists.Get(id) is not { } list || list.Module != module.Id)
        {
            return Problems.Missing("The list");
        }

        int members = lists.Members(id).Count;
        if (!lists.Delete(id, (connection, transaction, before) => ListFilters.Delete(connection, transaction, before.RuleId)))
        {
            return Problems.Missing("The list");
        }

        context.Record(AuditActions.ListChanged,
            string.Create(CultureInfo.InvariantCulture, $"{User(context)} deleted the list {list.Name} of {module.Name}, with its {members} people on it; the people stay."));
        return Results.NoContent();
    }

    private static async Task<IResult> AddMember(HttpContext context, ModuleManifest module, ListStore lists, IdentityStore identities, FaceSampleStore samples,
        FacePeople people, string id)
    {
        JsonBody.Read<AddFaceListMemberRequest> body = await JsonBody.ReadAsync<AddFaceListMemberRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (lists.Get(id) is not { } list || list.Module != module.Id)
        {
            return Problems.Missing("The list");
        }

        // A person the manager is not shown is answered as no such person: their name never comes back.
        if (body.Value!.IdentityId is not { } identityId || !people.IsPerson(identityId) || !Visible(context, module, samples, identityId))
        {
            return Problems.Invalid(new FieldError("identityId", "The person was not found."));
        }

        string user = User(context);
        if (!lists.AddMember(module.Id, id, identityId, user))
        {
            return Problems.Missing("The list");
        }

        RecordPerson(context, AuditActions.ListChanged, identityId, $"{Typed(user)} put {AuditTargets.Placeholder} on the list {Typed(list.Name)} of {Typed(module.Name)}.");
        return Results.Created((string?)null, MemberModel(module, samples, identities.Get(identityId)!, Shows(context, module)));
    }

    private static async Task<IResult> Enrol(HttpContext context, ModuleManifest module, IdentityStore identities, ListStore lists, FaceSampleStore samples,
        FaceGallery gallery)
    {
        JsonBody.Read<CreateFaceIdentityRequest> body = await JsonBody.ReadAsync<CreateFaceIdentityRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        CreateFaceIdentityRequest request = body.Value!;
        var errors = new List<FieldError>();
        if (NameProblem(request.Name) is { } nameProblem)
        {
            errors.Add(nameProblem);
        }

        // The sighting is checked before anyone is made: a refused enrolment leaves no person behind.
        if (request.SightingId is { } sightingId)
        {
            (Store.Enrichment? face, _, Domain.Faces.EnrolVerdict verdict, bool found) = gallery.Pick(sightingId);
            // A face from a camera the user may not read faces of is not theirs to enrol: as if it were not there.
            if (!found || !Readers(context, module).MayReadSighting(context.Principal(), sightingId))
            {
                errors.Add(new FieldError("sightingId", "The sighting was not found."));
            }
            else if (face is null)
            {
                errors.Add(UnusableSighting("sightingId", verdict));
            }
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        string name = request.Name!.Trim();
        string user = User(context);
        Identity identity = identities.Create(module.Id, Person, name, user);
        if (request.SightingId is { } from && gallery.AddFromSighting(identity.Id, from, user) is { Outcome: not EnrolOutcome.Added } refused)
        {
            // Its face went between the check and the copy (retention, a purge): nothing is kept of the person.
            identities.Delete(identity.Id);
            return Problems.Invalid(UnusableSighting("sightingId", refused.Verdict));
        }

        RecordPerson(context, AuditActions.IdentityChanged, identity.Id, request.SightingId is null
            ? $"{Typed(user)} enrolled {AuditTargets.Placeholder} of {Typed(module.Name)}, with no sample yet."
            : $"{Typed(user)} enrolled {AuditTargets.Placeholder} of {Typed(module.Name)} from a sighting.");
        return Results.Created((string?)null, IdentityModel(module, lists, samples, identities.Get(identity.Id)!, Shows(context, module)));
    }

    private static async Task<IResult> Rename(HttpContext context, ModuleManifest module, IdentityStore identities, ListStore lists, FaceSampleStore samples,
        FacePeople people, string id)
    {
        JsonBody.Read<SaveFaceIdentityRequest> body = await JsonBody.ReadAsync<SaveFaceIdentityRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        // A person the manager is not shown is answered as no such person, before anything is changed or audited.
        if (!people.IsPerson(id) || !Visible(context, module, samples, id))
        {
            return Problems.Missing("The person");
        }

        if (NameProblem(body.Value!.Name) is { } problem)
        {
            return Problems.Invalid(problem);
        }

        string name = body.Value.Name!.Trim();
        string? old = identities.Get(id)?.Name;
        if (old != name)
        {
            identities.Rename(id, name);
            // Neither name is written: the row shows the name the person has when it is read.
            RecordPerson(context, AuditActions.IdentityChanged, id, $"{Typed(User(context))} changed the name of {AuditTargets.Placeholder} of {Typed(module.Name)}.");
        }

        return Results.Ok(IdentityModel(module, lists, samples, identities.Get(id)!, Shows(context, module)));
    }

    /// <summary>
    /// Deletes a person and everything held for them (<see cref="IdentityDeletion"/>). A person, or what a stopped delete left of
    /// one, that the manager is not shown is answered as no such person; one whose data is on a camera whose faces the manager may not read
    /// is refused, since the delete takes the faces there; both before anything is deleted or audited. The audit's start and end rows name
    /// the manager.
    /// </summary>
    private static IResult DeletePerson(HttpContext context, ModuleManifest module, FaceSampleStore samples, IdentityDeletion deletion, string id, string? confirm)
    {
        if (!deletion.HasData(id) || !Visible(context, module, samples, id))
        {
            return Problems.Missing("The person");
        }

        if (!Readers(context, module).MayDeletePerson(context.Principal(), deletion.Cameras(id)))
        {
            return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden,
                "This person was seen on cameras whose recordings you may not watch, so you may not delete them");
        }

        if (!string.Equals(confirm, id, StringComparison.Ordinal))
        {
            return Problems.Invalid(new FieldError("confirm", "Confirm with the person's id."));
        }

        string user = User(context);
        return deletion.Delete(id, (action, description) => context.Audit(action, $"{Typed(user)} {description}"))
            ? Results.NoContent()
            : Problems.Missing("The person");
    }

    /// <summary>
    /// Merges the person <c>from</c> into the person <paramref name="id"/> (<see cref="IdentityMerge"/>), confirmed with the
    /// merged person's name (their id when they have none). Either one the manager is not shown is answered as no such person; data of either
    /// on a camera whose faces the manager may not read is refused, since the merge moves the faces there (the delete's rule, an upload
    /// needing every camera); a person merged into themselves is refused; all before anything is changed or audited. A person merged in
    /// with nothing left on any camera is shown to whoever is shown the person kept, so a merge cut short after their faces moved can be
    /// finished by whoever started it. A merge done before finds no such person and changes no row, only sweeping what a stop left in the
    /// merged person's id folder; a person whose delete has begun is no such person either.
    /// </summary>
    private static async Task<IResult> MergeAsync(HttpContext context, ModuleManifest module, IdentityStore identities, ListStore lists, FaceSampleStore samples,
        IdentityDeletion deletion, IdentityMerge merge, string id)
    {
        JsonBody.Read<MergeFaceIdentityRequest> body = await JsonBody.ReadAsync<MergeFaceIdentityRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (body.Value!.From is not { Length: > 0 } from)
        {
            return Problems.Invalid(new FieldError("from", "Give the person to merge in."));
        }

        // Only ids of the exact shape Bullseye makes, before any lookup or sweep: a case variant of an id is no person, and on a disk that
        // ignores case it would name that person's real folder (PR 511).
        if (!GlobalIds.IsCanonical(id) || !GlobalIds.IsCanonical(from))
        {
            return Problems.Missing("The person");
        }

        string user = User(context);
        if (!Readers(context, module).IsPerson(id) || !Visible(context, module, samples, id))
        {
            return Problems.Missing("The person");
        }

        if (identities.Get(from) is null)
        {
            // B gone, by a merge whose files a stop cut short: the run finds no one and sweeps what is left in B's id folder.
            merge.Merge(id, from, (action, description) => context.Audit(action, $"{Typed(user)} {description}"));
            return Problems.Missing("The person");
        }

        // B with nothing left on any camera (no sample, no face, no claim: a merge cut short after B's faces moved, or a person never seen)
        // is shown to whoever is shown A and may merge, so the manager who started the merge can finish it.
        IReadOnlyList<string?> fromCameras = deletion.Cameras(from);
        if (!Readers(context, module).IsPerson(from) || (fromCameras.Count > 0 && !Visible(context, module, samples, from)))
        {
            return Problems.Missing("The person");
        }

        if (string.Equals(id, from, StringComparison.Ordinal))
        {
            return Problems.Invalid(new FieldError("from", "A person cannot be merged into themselves."));
        }

        if (!Readers(context, module).MayDeletePerson(context.Principal(), deletion.Cameras(id).Concat(fromCameras)))
        {
            return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden,
                "One of these people was seen on cameras whose recordings you may not watch, so you may not merge them");
        }

        if (!string.Equals(body.Value.Confirm, identities.Get(from)?.Name is { Length: > 0 } fromName ? fromName : from, StringComparison.Ordinal))
        {
            return Problems.Invalid(new FieldError("confirm", "Confirm with the name of the person merged in."));
        }

        return merge.Merge(id, from, (action, description) => context.Audit(action, $"{Typed(user)} {description}")) switch
        {
            IdentityMergeOutcome.Merged => Results.Ok(IdentityModel(module, lists, samples, identities.Get(id)!, Shows(context, module))),
            IdentityMergeOutcome.Same => Problems.Invalid(new FieldError("from", "A person cannot be merged into themselves.")),
            _ => Problems.Missing("The person"),
        };
    }

    /// <summary>
    /// Add to person on one face: the sighting's best usable face added to the person the manager chose, through the gallery so its camera
    /// stays with it. Faces manage and the face's camera; audited (never in a log line); one at a time, and idempotent: a face already one
    /// of the person's samples answers with that sample (200), added and audited once. A face linked to someone else whom the manager is
    /// shown (its event names them with their word, or it is one of their samples) is never added silently: without <c>resolve</c> it is a
    /// 409 <see cref="Problems.FaceGroupLinked"/> naming them, as Add to list's (PR 469); <see cref="AddFaceSampleRequest.AddAnyway"/>
    /// adds it to the person chosen all the same. A face split off from the person's group earlier asks too (409
    /// <see cref="Problems.FaceSplitFrom"/>, until <c>confirmSplit</c>). The track is then decided again quietly, so its face names the
    /// person from then on (<see cref="AddSightingToPerson"/>).
    /// </summary>
    private static async Task<IResult> AddSample(HttpContext context, ModuleManifest module, IdentityStore identities, FaceSampleStore samples, FaceGallery gallery,
        FacePeople people, EventStore events, FaceGroupNaming naming, string id)
    {
        JsonBody.Read<AddFaceSampleRequest> body = await JsonBody.ReadAsync<AddFaceSampleRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        // A person the manager is not shown is answered as no such person, before anything is added or audited.
        if (!GlobalIds.IsCanonical(id) || !people.IsPerson(id) || !Visible(context, module, samples, id))
        {
            return Problems.Missing("The person");
        }

        AddFaceSampleRequest request = body.Value!;
        if (request.SightingId is not { } sightingId)
        {
            return Problems.Invalid(new FieldError("sightingId", "Give the sighting whose face to add."));
        }

        if (!GlobalIds.IsCanonical(sightingId))
        {
            return Problems.Invalid(new FieldError("sightingId", "The sighting was not found."));
        }

        if (request.Resolve is not (null or AddFaceSampleRequest.AddAnyway))
        {
            return Problems.Invalid(new FieldError("resolve", $"Give {AddFaceSampleRequest.AddAnyway} or nothing."));
        }

        if (!Readers(context, module).MayReadSighting(context.Principal(), sightingId))
        {
            return Problems.Invalid(new FieldError("sightingId", "The sighting was not found."));
        }

        string user = User(context);
        return await naming.AloneAsync(() =>
        {
            SightingAdd add = AddSightingToPerson(context, module, identities, samples, gallery, events, id, sightingId, request.Resolve, request.ConfirmSplit,
                request.ConfirmNotPerson, user);
            if (add.Refused is not null)
            {
                return add.Refused;
            }

            // Already theirs (a double submit, or a second press): answered with it, nothing added or audited again.
            if (!add.Added)
            {
                return Results.Ok(SampleModel(module, add.Sample!));
            }

            RecordPerson(context, AuditActions.IdentityChanged, id, $"{Typed(user)} added a sample to {AuditTargets.Placeholder} of {Typed(module.Name)} from a sighting.");
            Redecide(context, module, [sightingId]);
            return Results.Created((string?)null, SampleModel(module, add.Sample!));
        }, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>What adding a sighting's face to a person came to: the refusal to answer, or the sample and whether it was added now.</summary>
    private sealed record SightingAdd(IResult? Refused, FaceSample? Sample, bool Added);

    /// <summary>
    /// The add's own rule for one face and one person (Add to person; Move to… asks the same, <see cref="AskBeforeAdd"/>): a face already
    /// theirs is answered with its sample, nothing added; a face linked to someone else whom the manager is shown asks first (409
    /// <see cref="Problems.FaceGroupLinked"/>, until <paramref name="resolve"/> is <see cref="AddFaceSampleRequest.AddAnyway"/>); a face split
    /// off from the person's group earlier asks first too (409 <see cref="Problems.FaceSplitFrom"/>, until <paramref name="confirmSplit"/>),
    /// and so does a face said not to be them (409 <see cref="Problems.FaceNotPerson"/>, until <paramref name="confirmNotPerson"/>, which
    /// then takes back that Not); then the gallery takes its best usable face or says why not. Run inside the naming's one-at-a-time.
    /// </summary>
    private static SightingAdd AddSightingToPerson(HttpContext context, ModuleManifest module, IdentityStore identities, FaceSampleStore samples,
        FaceGallery gallery, EventStore events, string identityId, string sightingId, string? resolve, bool confirmSplit, bool confirmNotPerson,
        string user)
    {
        if (AskBeforeAdd(context, module, identities, samples, events, identityId, sightingId, resolve, confirmSplit, confirmNotPerson) is { } asked)
        {
            return asked;
        }

        EnrolResult result = gallery.AddFromSighting(identityId, sightingId, user);
        if (EnrolRefusal(result, "sightingId") is { } refused)
        {
            return new SightingAdd(refused, null, false);
        }

        // Asked and confirmed (or there was none): a Not for this person is taken back.
        context.RequestServices.GetRequiredService<FaceSightingStore>().ClearNotPerson(sightingId, identityId);
        return new SightingAdd(null, result.Sample, true);
    }

    /// <summary>The answer to an add the gallery refused, its face's field named <paramref name="field"/>; null when it added.</summary>
    private static IResult? EnrolRefusal(EnrolResult result, string field) => result.Outcome switch
    {
        EnrolOutcome.NoPerson => Problems.Missing("The person"),
        EnrolOutcome.NoSighting => Problems.Invalid(new FieldError(field, "The sighting was not found.")),
        EnrolOutcome.NoUsableFace => Problems.Invalid(UnusableSighting(field, result.Verdict)),
        EnrolOutcome.NotBetter => Problems.Invalid(new FieldError(field, string.Create(CultureInfo.InvariantCulture,
            $"This person has {FaceSampleStore.MostPerIdentity} samples, all at least as good as this face."))),
        _ => null,
    };

    /// <summary>
    /// What the add's rule says before anything is written: the face already theirs (its sample, nothing to add), or a question or
    /// refusal to answer with; null when the face may be added. <paramref name="besides"/> is never a link: the person a move takes the
    /// face off.
    /// </summary>
    private static SightingAdd? AskBeforeAdd(HttpContext context, ModuleManifest module, IdentityStore identities, FaceSampleStore samples,
        EventStore events, string identityId, string sightingId, string? resolve, bool confirmSplit, bool confirmNotPerson, string? besides = null)
    {
        if (samples.Samples(identityId).FirstOrDefault(sample => sample.SourceObjectId == sightingId) is { } held)
        {
            return new SightingAdd(null, held, false);
        }

        if (LinkedPerson(context, module, identities, samples, events, sightingId, besides) is { } linked && linked.Id != identityId && resolve is null)
        {
            return new SightingAdd(Problems.Of(StatusCodes.Status409Conflict, Problems.FaceGroupLinked, "This face looks like someone already enrolled",
                $"Add it to {linked.Name} or to the person chosen anyway.",
                extensions: new Dictionary<string, object?> { ["linkedPerson"] = new ModuleNamedRef(linked.Id, linked.Name ?? string.Empty) }), null, false);
        }

        FaceSightingStore sightings = context.RequestServices.GetRequiredService<FaceSightingStore>();
        if (!confirmSplit && SplitFrom(module, sightings, samples, sightingId, identityId) && identities.Get(identityId) is { } split)
        {
            return new SightingAdd(Problems.Of(StatusCodes.Status409Conflict, Problems.FaceSplitFrom, "This face was split off from this person earlier",
                $"It was split off from {split.Name}'s faces. Add it to them anyway?",
                extensions: new Dictionary<string, object?> { ["splitFrom"] = new ModuleNamedRef(split.Id, split.Name ?? string.Empty) }), null, false);
        }

        // Said not to be them (perhaps in another tab): never taken back silently.
        if (!confirmNotPerson && sightings.NotPeople(sightingId).Contains(identityId) && identities.Get(identityId) is { } not)
        {
            return new SightingAdd(Problems.Of(StatusCodes.Status409Conflict, Problems.FaceNotPerson, "This face was said not to be this person",
                $"You said this is not {not.Name}. Add anyway?",
                extensions: new Dictionary<string, object?> { ["notPerson"] = new ModuleNamedRef(not.Id, not.Name ?? string.Empty) }), null, false);
        }

        return null;
    }

    /// <summary>
    /// Whether the track was split off from the person's group earlier (PR 548): a track on the other side of one of its splits names them
    /// or gave them a sample.
    /// </summary>
    private static bool SplitFrom(ModuleManifest module, FaceSightingStore sightings, FaceSampleStore samples, string track, string identityId)
    {
        IReadOnlyList<FaceSightingStore.SplitRow> rows = sightings.Splits([track]);
        HashSet<(string Split, bool Apart)> sides = [.. rows.Where(row => row.ObjectId == track).Select(row => (row.SplitId, row.Apart))];
        HashSet<string> across = [.. rows.Where(row => row.ObjectId != track && sides.Contains((row.SplitId, !row.Apart))).Select(row => row.ObjectId)];
        return across.Count > 0
            && (samples.Samples(identityId).Any(sample => sample.SourceObjectId is { } source && across.Contains(source))
                || sightings.NamingObjects(identityId, module.Id).Any(across.Contains));
    }

    /// <summary>Decides the tracks again quietly, so their faces name whom they are samples of from then on and no list pushes for them.</summary>
    private static void Redecide(HttpContext context, ModuleManifest module, IEnumerable<string> tracks)
    {
        if (context.RequestServices.GetService<IReadOnlyList<Tier2.ITier2Results>>()?.OfType<FaceIngest>()
                .FirstOrDefault(ingest => ingest.ModuleId == module.Id) is { } decider)
        {
            foreach (string track in tracks)
            {
                decider.Redecide(track);
            }
        }
    }
}
