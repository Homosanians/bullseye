using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Bullseye.Control.Host.Faces;

/// <summary>Not &lt;name&gt;: the person this sighting is not.</summary>
public sealed record NotFacePersonRequest(string? IdentityId);

/// <summary>
/// Move to…: the sighting taken off <paramref name="From"/> and given to <paramref name="IdentityId"/>, someone enrolled, or to a new person
/// named <paramref name="Name"/>. <paramref name="Resolve"/>, <paramref name="ConfirmSplit"/> and <paramref name="ConfirmNotPerson"/> answer
/// the add's own questions, as <see cref="AddFaceSampleRequest"/>'s do; a new person that looks like someone answers with
/// <see cref="NameFaceGroupRequest.NewPerson"/> or <see cref="NameFaceGroupRequest.AddToExisting"/> and that person in <paramref name="IdentityId"/>.
/// </summary>
public sealed record MoveFaceSightingRequest(string? From, string? IdentityId = null, string? Name = null, string? Resolve = null, bool ConfirmSplit = false,
    bool ConfirmNotPerson = false);

/// <summary>The sighting as it is after a correction, for the screen to put in its row's place; null when it has no face event to list.</summary>
public sealed record FaceSightingAnswer(FaceSightingModel? Sighting);

public static partial class FacesApi
{
    /// <summary>
    /// Correcting a face in place, faces manage and the face's camera, audited, one at a time with every other naming,
    /// and never deleting a face, a sample or an event:
    /// <list type="bullet">
    /// <item><c>sightings/{id}/not-person</c>: the track is not this person. A negative is kept (<see cref="FaceSightingStore.AddNotPerson"/>)
    /// and the track decided again, so it names them no more and no re-index, catch-up or group's Identify names it as them again. The same
    /// request again changes and audits nothing.</item>
    /// <item><c>sightings/{id}/move</c>: Not &lt;from&gt; and an add to someone else by the add's own rule (<see cref="AddSightingToPerson"/>:
    /// its questions, refusals and the face's fitness), or a new person made from the face. Refused, nothing is written.</item>
    /// </list>
    /// Both answer with the sighting as it is now. A face the manager may not read, or a person they are not shown, is answered as not there.
    /// </summary>
    private static void MapCorrections(RouteGroupBuilder group, ModuleManifest module, string name)
    {
        group.MapPost("sightings/{id}/not-person", (string id, HttpContext context, IdentityStore identities, ListStore lists, FaceSampleStore samples,
                FaceGallery gallery, FaceSightingStore sightings, CameraStore cameras, FacePeople people, FaceGroupNaming naming, TimeProvider time) =>
                NotPersonAsync(context, module, new Corrections(identities, lists, samples, gallery, sightings, cameras, people), naming, time, id))
            .WithName($"Not{name}SightingPerson").ManagesFaces(module).TakesJson<NotFacePersonRequest>()
            .Produces<FaceSightingAnswer>().ProducesProblem(StatusCodes.Status404NotFound).Writes();

        group.MapPost("sightings/{id}/move", (string id, HttpContext context, IdentityStore identities, ListStore lists, FaceSampleStore samples,
                FaceGallery gallery, FaceSightingStore sightings, CameraStore cameras, FacePeople people, EventStore events, FaceGroupNaming naming,
                TimeProvider time) =>
                MoveAsync(context, module, new Corrections(identities, lists, samples, gallery, sightings, cameras, people), events, naming, time, id))
            .WithName($"Move{name}Sighting").ManagesFaces(module).TakesJson<MoveFaceSightingRequest>()
            .Produces<FaceSightingAnswer>().ProducesProblem(StatusCodes.Status404NotFound).Writes();
    }

    /// <summary>The stores a correction reads and writes, gathered once per request.</summary>
    private sealed record Corrections(IdentityStore Identities, ListStore Lists, FaceSampleStore Samples, FaceGallery Gallery, FaceSightingStore Sightings,
        CameraStore Cameras, FacePeople People);

    private static async Task<IResult> NotPersonAsync(HttpContext context, ModuleManifest module, Corrections stores, FaceGroupNaming naming, TimeProvider time,
        string id)
    {
        JsonBody.Read<NotFacePersonRequest> body = await JsonBody.ReadAsync<NotFacePersonRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (!GlobalIds.IsCanonical(id) || !Readers(context, module).MayReadSighting(context.Principal(), id))
        {
            return Problems.Missing("The face");
        }

        if (!Shown(context, module, stores, body.Value!.IdentityId))
        {
            return Problems.Missing("The person");
        }

        string identityId = body.Value.IdentityId!;
        string user = User(context);
        return await naming.AloneAsync(() =>
        {
            if (stores.Sightings.AddNotPerson(id, identityId, time.GetUtcNow()))
            {
                RecordPerson(context, AuditActions.IdentityChanged, identityId,
                    $"{Typed(user)} said a face is not {AuditTargets.Placeholder} of {Typed(module.Name)}.");
            }

            Redecide(context, module, [id]);
            return Results.Ok(new FaceSightingAnswer(SightingOf(context, module, stores, id)));
        }, context.RequestAborted).ConfigureAwait(false);
    }

    private static async Task<IResult> MoveAsync(HttpContext context, ModuleManifest module, Corrections stores, EventStore events, FaceGroupNaming naming,
        TimeProvider time, string id)
    {
        JsonBody.Read<MoveFaceSightingRequest> body = await JsonBody.ReadAsync<MoveFaceSightingRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (!GlobalIds.IsCanonical(id) || !Readers(context, module).MayReadSighting(context.Principal(), id))
        {
            return Problems.Missing("The face");
        }

        MoveFaceSightingRequest request = body.Value!;
        bool toNew = request.Name is not null && request.Resolve != NameFaceGroupRequest.AddToExisting;
        if (!Shown(context, module, stores, request.From) || (!toNew && !Shown(context, module, stores, request.IdentityId)))
        {
            return Problems.Missing("The person");
        }

        if (toNew && NameProblem(request.Name) is { } nameProblem)
        {
            return Problems.Invalid(nameProblem);
        }

        if (request.Resolve is not (null or AddFaceSampleRequest.AddAnyway or NameFaceGroupRequest.NewPerson or NameFaceGroupRequest.AddToExisting))
        {
            return Problems.Invalid(new FieldError("resolve", "Give addAnyway, newPerson, addToExisting or nothing."));
        }

        string from = request.From!;
        if (!toNew && request.IdentityId == from)
        {
            return Problems.Invalid(new FieldError("identityId", "Choose someone else to move the face to."));
        }

        string user = User(context);
        return await naming.AloneAsync(() =>
        {
            // Every question and refusal first, before anything is written.
            Identity? made = null;
            bool held = false;
            if (toNew)
            {
                // A new person needs a face fit to be a sample, checked before anyone is made; a face that looks like someone else asks first.
                if (stores.Gallery.Pick(id) is { Face: null } unusable)
                {
                    return Problems.Invalid(UnusableSighting("id", unusable.Verdict));
                }

                if (request.Resolve is null && LinkedPerson(context, module, stores.Identities, stores.Samples, events, id, besides: from) is { } linked)
                {
                    return Problems.Of(StatusCodes.Status409Conflict, Problems.FaceGroupLinked, "This face looks like someone already enrolled",
                        $"Add it to {linked.Name} or make a new person.",
                        extensions: new Dictionary<string, object?> { ["linkedPerson"] = new ModuleNamedRef(linked.Id, linked.Name ?? string.Empty) });
                }

                made = stores.Identities.Unsaved(module.Id, Person, request.Name!.Trim(), user);
            }
            else if (AskBeforeAdd(context, module, stores.Identities, stores.Samples, events, request.IdentityId!, id,
                request.Resolve == AddFaceSampleRequest.AddAnyway ? request.Resolve : null, request.ConfirmSplit, request.ConfirmNotPerson, besides: from)
                is { } asked)
            {
                if (asked.Refused is not null)
                {
                    return asked.Refused;
                }

                held = true;
            }

            // Then one change, all or nothing: the person made, the face added to them, the face taken out of the samples of the person it
            // is moved off (a sample of theirs cut from this track would name it as them again), and the negative; the decision after it.
            string to = made?.Id ?? request.IdentityId!;
            bool negated = false;
            EnrolResult moved = stores.Gallery.MoveFromSighting(from, to, made, id, held, user,
                () => negated = stores.Sightings.AddNotPerson(id, from, time.GetUtcNow(), movedTo: to));
            if (EnrolRefusal(moved, toNew ? "id" : "sightingId") is { } refused)
            {
                return refused;
            }

            if (made is not null)
            {
                RecordPerson(context, AuditActions.IdentityChanged, to, $"{Typed(user)} enrolled {AuditTargets.Placeholder} of {Typed(module.Name)} from a face.");
            }
            else if (!held)
            {
                RecordPerson(context, AuditActions.IdentityChanged, to, $"{Typed(user)} added a sample to {AuditTargets.Placeholder} of {Typed(module.Name)} from a sighting.");
            }

            if (negated)
            {
                RecordPerson(context, AuditActions.IdentityChanged, from, $"{Typed(user)} said a face is not {AuditTargets.Placeholder} of {Typed(module.Name)}.");
            }

            Redecide(context, module, [id]);
            return Results.Ok(new FaceSightingAnswer(SightingOf(context, module, stores, id)));
        }, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>Whether the id is a person of this module the manager is shown; a person they are not shown is answered as no such person.</summary>
    private static bool Shown(HttpContext context, ModuleManifest module, Corrections stores, string? identityId) =>
        identityId is { } person && GlobalIds.IsCanonical(person) && stores.People.IsPerson(person) && Visible(context, module, stores.Samples, person);

    /// <summary>The track's sighting as Recent sightings lists it now, for the user.</summary>
    private static FaceSightingModel? SightingOf(HttpContext context, ModuleManifest module, Corrections stores, string id) =>
        new FaceSightings(module, stores.Sightings, stores.Identities, stores.Lists, stores.Cameras, stores.Gallery, stores.Samples)
            .Page(context.Principal(), Readers(context, module), new FaceSightingsQuery(null, null, null, null, null, false, null, [id])).Items is [{ } sighting, ..] ? sighting : null;
}
