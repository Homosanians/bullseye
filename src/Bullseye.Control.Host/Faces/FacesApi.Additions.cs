using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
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
/// Add to person on a group of unknown faces: the person chosen, and <paramref name="Resolve"/>, the answer to a group linked to someone
/// else (<see cref="AddFaceSampleRequest.AddAnyway"/>).
/// </summary>
public sealed record AddFaceGroupToPersonRequest(string? IdentityId, string? Resolve = null);

/// <summary>
/// The face found in an uploaded photo, held for its save (1h Q6): its <paramref name="Token"/>, its crop as a <c>data:</c> address for the
/// preview (the crop Bullseye keeps, its metadata stripped), its height in pixels and its quality. Never its vector.
/// </summary>
public sealed record FacePhotoCheckModel(string Token, string Crop, int SizePx, double Quality);

/// <summary>Saves a previewed photo's face: to the person <paramref name="IdentityId"/>, or as a new person named <paramref name="Name"/>; one of the two.</summary>
public sealed record EnrolFacePhotoRequest(string? Token, string? IdentityId, string? Name);

/// <summary>Add to person on a group, and enrolling from an uploaded photo (the faces docs' two gaps; 1h Q6).</summary>
public static partial class FacesApi
{
    private static void MapPeopleAdditions(RouteGroupBuilder group, ModuleManifest module, string name)
    {
        group.MapPost("unknown-groups/{id}/samples", (string id, HttpContext context, IdentityStore identities, ListStore lists, FaceSampleStore samples,
                FaceGallery gallery, FaceSightingStore sightings, SettingsStore settings, TimeProvider time, FacePeople people, FaceGroupNaming naming) =>
                AddGroupToPersonAsync(context, module, identities, lists, samples, gallery,
                    new UnknownFaceGroups(module, sightings, settings, time, context.RequestServices.GetService<UnknownFaceGroupLimits>(), samples), people, naming, time, id))
            .WithName($"Add{name}UnknownGroupToPerson").ManagesFaces(module).TakesJson<AddFaceGroupToPersonRequest>()
            .Produces<FaceGroupEnrolledModel>().ProducesProblem(StatusCodes.Status404NotFound).Writes();

        // Not JSON: the form's pixels (FacePhotos), so the route states no JSON body.
        group.MapPost("photos/check", (HttpContext context, SettingsStore settings, FacePhotoHolds holds) => CheckPhotoAsync(context, module, settings, holds))
            .WithName($"Check{name}Photo").ManagesFaces(module)
            .Produces<FacePhotoCheckModel>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status408RequestTimeout)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable).Writes();

        group.MapPost("photos/enrol", (HttpContext context, IdentityStore identities, ListStore lists, FaceSampleStore samples, FaceGallery gallery,
                FacePeople people, FacePhotoHolds holds, FaceGroupNaming naming) => EnrolPhotoAsync(context, module, identities, lists, samples, gallery, people, holds, naming))
            .WithName($"Enrol{name}Photo").ManagesFaces(module).TakesJson<EnrolFacePhotoRequest>()
            .Produces<FaceIdentityModel>().Produces<FaceIdentityModel>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).Writes();
    }

    /// <summary>
    /// Add to person on a group of unknown faces: its faces that agree with the person chosen and with each other
    /// (<see cref="UnknownFaceGroups.Enrolment"/>, at most <see cref="UnknownFaceGroups.SamplesFromGroup"/>, each the best usable face of its
    /// track, on a camera the manager may read) added to the person chosen, as naming a group adds them, the rest counted, its tracks then
    /// decided again so the group goes. Audited once; the same request again by the same manager answers with the same person. A group
    /// linked to someone else whom the manager is shown asks first (409, as naming does); <see cref="AddFaceSampleRequest.AddAnyway"/>
    /// adds it to the person chosen all the same. A group or a person the manager is not shown is answered as not there.
    /// </summary>
    private static async Task<IResult> AddGroupToPersonAsync(HttpContext context, ModuleManifest module, IdentityStore identities, ListStore lists,
        FaceSampleStore samples, FaceGallery gallery, UnknownFaceGroups groups, FacePeople people, FaceGroupNaming naming, TimeProvider time, string id)
    {
        JsonBody.Read<AddFaceGroupToPersonRequest> body = await JsonBody.ReadAsync<AddFaceGroupToPersonRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        AddFaceGroupToPersonRequest request = body.Value!;
        if (request.Resolve is not (null or AddFaceSampleRequest.AddAnyway))
        {
            return Problems.Invalid(new FieldError("resolve", $"Give {AddFaceSampleRequest.AddAnyway} or nothing."));
        }

        if (!GlobalIds.IsCanonical(id))
        {
            return Problems.Missing("The group");
        }

        // A person the manager is not shown is answered as no such person: their name never comes back.
        if (request.IdentityId is not { } identityId || !GlobalIds.IsCanonical(identityId) || !people.IsPerson(identityId)
            || !Visible(context, module, samples, identityId))
        {
            return Problems.Invalid(new FieldError("identityId", "The person was not found."));
        }

        FaceReaders readers = Readers(context, module);
        Principal? who = context.Principal();
        string user = User(context);
        string requestKey = string.Join('\u001f', "group-to-person", context.SignedInUser()?.Id ?? string.Empty, id, identityId, request.Resolve ?? string.Empty);
        return await naming.AloneAsync(() =>
        {
            DateTimeOffset now = time.GetUtcNow();
            if (naming.NamedAs(requestKey, now) is { } held && identities.Get(held.IdentityId) is { } before)
            {
                return Visible(context, module, samples, before.Id)
                    ? Results.Ok(FaceGroupEnrolledModel.Of(IdentityModel(module, lists, samples, before, Shows(context, module)), held.Enrolled, held.LeftOut))
                    : Problems.Missing("The group");
            }

            if (groups.Groups(who, readers).Groups.FirstOrDefault(each => each.Id == id) is not { } chosen)
            {
                return Problems.Missing("The group");
            }

            // A group split off from this person is never added to them, however alike its faces (PR 548 re-review).
            if (chosen.SplitFrom.Contains(identityId))
            {
                return Problems.Invalid(SplitFromThem(identities.Get(identityId)?.Name));
            }

            // Only faces that agree with each other are added, anchored on the person chosen; a group with none fit to add is refused at
            // once, before anyone is asked about a link.
            GroupEnrolment plan = groups.AddTo(chosen, gallery, track => readers.MayReadSighting(who, track), identityId);
            if (plan.Usable == 0)
            {
                return Problems.Invalid(plan.Theirs > 0 ? AlreadyTheirs() : NoGroupFace("add"));
            }

            // Refused before anyone is asked about a link: "Add to the person chosen anyway" is offered only when it
            // would add a face.
            if (plan.Tracks.Count == 0)
            {
                return Problems.Invalid(plan.Incomparable ? Incomparable() : NotAlike());
            }

            // Whom it looks like by the same rule, so "Add to them" would add a face too.
            if (request.Resolve is null && LooksLike(context, module, groups, gallery, samples, readers, who, chosen) is { } linked && linked.Id != identityId)
            {
                return Problems.Of(StatusCodes.Status409Conflict, Problems.FaceGroupLinked, "This group looks like someone already enrolled",
                    $"Add its faces to {linked.Name} or to the person chosen anyway.",
                    extensions: new Dictionary<string, object?> { ["linkedPerson"] = new ModuleNamedRef(linked.Id, linked.Name ?? string.Empty) });
            }

            string[] tracks = [.. chosen.Faces.Select(face => face.ObjectId).Distinct(StringComparer.Ordinal)];
            int added = plan.Tracks.Count(track => gallery.AddFromSighting(identityId, track, user).Outcome == EnrolOutcome.Added);
            if (added == 0)
            {
                return Problems.Invalid(NoGroupFace("add"));
            }

            RecordPerson(context, AuditActions.IdentityChanged, identityId, FaceGroupNaming.AddedWords(Typed(user), Typed(module.Name), added, plan.LeftOut));
            // The faces left out stay unknown: never decided again here, so the person chosen never names them.
            Redecide(context, module, tracks.Except(plan.LeftOutTracks, StringComparer.Ordinal));
            naming.Remember(requestKey, identityId, created: false, now, added, plan.LeftOut);
            return Results.Ok(FaceGroupEnrolledModel.Of(IdentityModel(module, lists, samples, identities.Get(identityId)!, Shows(context, module)), added, plan.LeftOut));
        }, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// The preview of an uploaded photo (1h Q6): its pixels (<see cref="FacePhotos.ReadAsync"/>) through the AI host's faces detector and
    /// embedder. Refused unless the photo holds exactly one face, at least the global <see cref="Domain.Settings.SettingPaths.FaceMinSize"/>
    /// high (and the 80 px floor) and sharp and frontal enough (<see cref="FaceEnrolment"/>), with the reason in words. The face is held
    /// in memory for its save (<see cref="FacePhotoHolds"/>); nothing is written or audited here. Faces manage on every camera (<see cref="FaceReaders.MayUpload"/>),
    /// checked before the form is read.
    /// </summary>
    private static async Task<IResult> CheckPhotoAsync(HttpContext context, ModuleManifest module, SettingsStore settings, FacePhotoHolds holds)
    {
        if (!Readers(context, module).MayUpload(context.Principal()))
        {
            return UploadRefused();
        }

        // One photo at a time: its pixels are the most a request holds, so a second waits its turn rather than doubling them; only a
        // while, then it is told Bullseye is busy.
        if (!await holds.ReadAlone.WaitAsync(holds.WaitFor, context.RequestAborted).ConfigureAwait(false))
        {
            return Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.AiUnavailable, "Bullseye is busy reading another photo",
                "Try the photo again in a moment.");
        }

        try
        {
            return await CheckPhotoAloneAsync(context, module, settings, holds).ConfigureAwait(false);
        }
        finally
        {
            holds.ReadAlone.Release();
        }
    }

    private static async Task<IResult> CheckPhotoAloneAsync(HttpContext context, ModuleManifest module, SettingsStore settings, FacePhotoHolds holds)
    {
        // The form arrives within a deadline, so a slow upload never holds the turn for long.
        using var arriving = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        arriving.CancelAfter(holds.ReadFor);
        FacePhotoPixels? pixels;
        IResult? problem;
        try
        {
            (pixels, problem) = await FacePhotos.ReadAsync(context, arriving.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (arriving.IsCancellationRequested && !context.RequestAborted.IsCancellationRequested)
        {
            return Problems.Of(StatusCodes.Status408RequestTimeout, Problems.Validation, "The photo took too long to arrive",
                "Try it again, or a smaller photo.");
        }

        if (problem is not null)
        {
            return problem;
        }

        if ((context.RequestServices.GetService<ITier2Runner>() ?? context.RequestServices.GetService<IAiHost>() as ITier2Runner) is not { } worker)
        {
            return AiAnswersNot();
        }

        FacePhotoReply reply;
        try
        {
            reply = await worker.ReadFacePhotoAsync(
                new FacePhotoRequest { Module = module.Id, Width = pixels!.Width, Height = pixels.Height, Bgr = Google.Protobuf.UnsafeByteOperations.UnsafeWrap(pixels.Bgr) },
                context.RequestAborted).ConfigureAwait(false);
        }
        catch (AiHostUnavailableException)
        {
            return AiAnswersNot();
        }

        if (reply.Refused.Length > 0)
        {
            return reply.Refused is "busy" or "module_failed"
                ? Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.AiUnavailable, "Face recognition is busy", "Try the photo again in a moment.")
                : AiAnswersNot();
        }

        if (reply.Faces != 1)
        {
            return Problems.Invalid(new FieldError("photo", reply.Faces == 0
                ? "No face was found in this photo."
                : string.Create(CultureInfo.InvariantCulture, $"This photo holds {reply.Faces} faces. Give a photo of one person alone.")));
        }

        (int sizePx, double quality) = SizeAndQuality(reply.ValueJson);
        int least = FaceEnrolment.LeastSize(settings.Snapshot().ResolveGlobal().Settings.FaceMinSize);
        if (sizePx < least)
        {
            return Problems.Invalid(new FieldError("photo", string.Create(CultureInfo.InvariantCulture,
                $"The face is {sizePx} pixels high. A sample needs a face at least {least} pixels high: give a closer or larger photo.")));
        }

        if (!FaceEnrolment.Eligible(new EnrolCandidate("photo", sizePx, false, quality), least))
        {
            return Problems.Invalid(new FieldError("photo", "The face is not sharp or frontal enough. Give a sharp photo of the face from the front."));
        }

        if (FacePhotos.StripMetadata(reply.CropJpeg.Span) is not { } crop || reply.Vector.Count == 0 || reply.Model.Length == 0)
        {
            return AiAnswersNot();
        }

        string token = holds.Hold(context.SignedInUser()?.Id ?? string.Empty, module.Id, crop, reply.Vector, reply.Model, reply.ModelVersion, quality, sizePx);
        return Results.Ok(new FacePhotoCheckModel(token, "data:image/jpeg;base64," + Convert.ToBase64String(crop), sizePx, Math.Round(quality, 4)));
    }

    /// <summary>
    /// Saves a previewed photo's face (1h Q6): as a sample of the person chosen (200), or of a new person by that name (201), source
    /// <c>upload</c> and no camera, its crop the one file written. Audited. Only the manager who uploaded it, within
    /// <see cref="FacePhotoHolds.HeldFor"/>, may save it; another's or an old one is not there (404). The 20-sample cap applies: a face no
    /// better than a full gallery's worst is refused, and a new person whose face is refused is not kept.
    /// <para>
    /// A photo is saved once (PR 512 review): the save keeps only its outcome, never the crop or the vector. The same save again answers the
    /// same while its person is there and shown; once they are deleted, merged away or no longer shown it is 404, and a save to anyone else
    /// is 409. So a deleted person's face never comes back from a token.
    /// </para>
    /// </summary>
    private static async Task<IResult> EnrolPhotoAsync(HttpContext context, ModuleManifest module, IdentityStore identities, ListStore lists,
        FaceSampleStore samples, FaceGallery gallery, FacePeople people, FacePhotoHolds holds, FaceGroupNaming naming)
    {
        if (!Readers(context, module).MayUpload(context.Principal()))
        {
            return UploadRefused();
        }

        JsonBody.Read<EnrolFacePhotoRequest> body = await JsonBody.ReadAsync<EnrolFacePhotoRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        EnrolFacePhotoRequest request = body.Value!;
        if (holds.Get(request.Token, context.SignedInUser()?.Id ?? string.Empty, module.Id) is not { } held)
        {
            return Problems.Missing("The photo");
        }

        if ((request.IdentityId is null) == (request.Name is null))
        {
            return Problems.Invalid(new FieldError("identityId", "Give the person to add the face to, or a name for a new person."));
        }

        if (request.Name is not null && NameProblem(request.Name) is { } nameProblem)
        {
            return Problems.Invalid(nameProblem);
        }

        string user = User(context);
        return await naming.AloneAsync(() =>
        {
            if (held.Saved is { } saved)
            {
                if (!people.IsPerson(saved.IdentityId) || !Visible(context, module, samples, saved.IdentityId))
                {
                    return Problems.Missing("The photo");
                }

                bool same = saved.Created
                    ? request.Name is { } asked && asked.Trim() == saved.Name
                    : request.IdentityId == saved.IdentityId;
                if (!same)
                {
                    return Problems.Of(StatusCodes.Status409Conflict, Problems.Validation, "This photo was saved already",
                        "Its face is a sample of the person it was saved to. Check the photo again to add it to someone else.");
                }

                FaceIdentityModel again = IdentityModel(module, lists, samples, identities.Get(saved.IdentityId)!, Shows(context, module));
                return saved.Created ? Results.Created((string?)null, again) : Results.Ok(again);
            }

            if (held.Crop is not { } crop || held.Vector is not { } vector)
            {
                return Problems.Missing("The photo");
            }

            bool creating = request.Name is not null;
            if (!creating && (!GlobalIds.IsCanonical(request.IdentityId) || !people.IsPerson(request.IdentityId!)
                || !Visible(context, module, samples, request.IdentityId!)))
            {
                return Problems.Invalid(new FieldError("identityId", "The person was not found."));
            }

            string identityId = creating ? identities.Create(module.Id, Person, request.Name!.Trim(), user).Id : request.IdentityId!;
            EnrolResult result = gallery.AddFromPhoto(identityId, crop, held.Quality, held.Model, held.ModelVersion, vector, user);
            if (result.Outcome != EnrolOutcome.Added)
            {
                if (creating)
                {
                    identities.Delete(identityId);
                }

                return result.Outcome == EnrolOutcome.NotBetter
                    ? Problems.Invalid(new FieldError("photo", string.Create(CultureInfo.InvariantCulture,
                        $"This person has {FaceSampleStore.MostPerIdentity} samples, all at least as good as this face.")))
                    : Problems.Invalid(new FieldError("identityId", "The person was not found."));
            }

            // Saved first: whatever fails after this, the crop and the vector are gone from the hold and never added twice.
            held.Save(new FacePhotoSaved(identityId, creating, creating ? request.Name!.Trim() : null));
            RecordPerson(context, AuditActions.IdentityChanged, identityId, creating
                ? $"{Typed(user)} enrolled {AuditTargets.Placeholder} of {Typed(module.Name)} from an uploaded photo."
                : $"{Typed(user)} added a sample to {AuditTargets.Placeholder} of {Typed(module.Name)} from an uploaded photo.");
            FaceIdentityModel model = IdentityModel(module, lists, samples, identities.Get(identityId)!, Shows(context, module));
            return creating ? Results.Created((string?)null, model) : Results.Ok(model);
        }, context.RequestAborted).ConfigureAwait(false);
    }

    private static IResult UploadRefused() => Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden,
        "A photo has no camera, so enrolling from one needs face recognition at manage and the recordings of every camera");

    private static IResult AiAnswersNot() => Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.AiUnavailable, "The AI host does not answer",
        "A photo is read by the AI host's face recognition, which runs while face recognition is on for a camera.");

    /// <summary>A face's height and quality from its value as the AI host writes it; 0 for what is not there.</summary>
    private static (int SizePx, double Quality) SizeAndQuality(string json)
    {
        try
        {
            JsonObject value = JsonNode.Parse(string.IsNullOrEmpty(json) ? "{}" : json) as JsonObject ?? [];
            int size = value["size_px"] is JsonValue px && px.TryGetValue(out double h) && double.IsFinite(h) ? (int)h : 0;
            double quality = value["quality"] is JsonValue q && q.TryGetValue(out double score) && double.IsFinite(score) ? score : 0;
            return (size, quality);
        }
        catch (JsonException)
        {
            return (0, 0);
        }
    }
}
