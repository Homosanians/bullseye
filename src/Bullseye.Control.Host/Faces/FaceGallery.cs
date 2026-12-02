using System.Security.Cryptography;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Host.Store;
using Bullseye.Security;

namespace Bullseye.Control.Host.Faces;

/// <summary>What adding a sighting's face to a person came to.</summary>
public enum EnrolOutcome
{
    /// <summary>The face is the person's sample now.</summary>
    Added,

    /// <summary>No person of the module has that id.</summary>
    NoPerson,

    /// <summary>No track has that id, or it has no face kept.</summary>
    NoSighting,

    /// <summary>The track has no face at least <see cref="FaceEnrolment.LeastSize"/> high that passes quality, or its picture is gone.</summary>
    NoUsableFace,

    /// <summary>The person has <see cref="FaceSampleStore.MostPerIdentity"/> samples, all at least as good.</summary>
    NotBetter,
}

/// <summary>An enrolment's outcome, with the sample when one was added and, for a sighting, its verdict (why no face may be a sample, and the least height).</summary>
public sealed record EnrolResult(EnrolOutcome Outcome, FaceSample? Sample, EnrolVerdict? Verdict);

/// <summary>
/// Adds a sighting's face to a person's gallery (1h Task 7, D8). A sighting is a person track: its id is the track's object id, so it is
/// known whether or not the face event was recorded, and a sample's <c>source_object_id</c> names it. Of the track's faces
/// with a vector, the best that may be a sample (<see cref="FaceEnrolment"/>: at least 80 px and the camera's <see cref="Domain.Settings.SettingPaths.FaceMinSize"/>, not
/// small, quality at least the floor) becomes it: its crop copied into the gallery as a file of its own, its vector and model kept with it.
/// Nothing is logged: a person's name never meets their face in a log line.
/// </summary>
public sealed class FaceGallery(string module, FacePeople people, FaceSampleStore samples, ObjectStore objects, EnrichmentStore enrichments,
    EmbeddingStore embeddings, SettingsStore settings, FaceCropStore crops, TimeProvider time)
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>
    /// Whether the sighting's face may be a sample and, when none may, why: the one rule <see cref="Pick"/> and so the add endpoints follow,
    /// so a screen never offers an add Bullseye refuses.
    /// </summary>
    public EnrolVerdict Check(string sightingId)
    {
        ArgumentNullException.ThrowIfNull(sightingId);
        return Gather(sightingId) is { } faces ? FaceEnrolment.Verdict(faces.Candidates, faces.MinSize) : NoFace;
    }

    /// <summary>The face of the sighting that would be enrolled, with the sighting's verdict; null face when none may be.</summary>
    public (Enrichment? Face, Embedding? Vector, EnrolVerdict Verdict, bool Found) Pick(string sightingId)
    {
        ArgumentNullException.ThrowIfNull(sightingId);
        if (Gather(sightingId) is not { } faces)
        {
            return (null, null, NoFace, false);
        }

        EnrolVerdict verdict = FaceEnrolment.Verdict(faces.Candidates, faces.MinSize);
        if (faces.Faces.Length == 0)
        {
            return (null, null, verdict, false);
        }

        EnrolCandidate? best = FaceEnrolment.Best(faces.Candidates, faces.MinSize);
        Enrichment? picked = best is null ? null : faces.Faces.First(face => face.Id == best.Id);
        return (picked, picked is null ? null : faces.Vectors[picked.Id], verdict, true);
    }

    private static EnrolVerdict NoFace => new(EnrolBlock.NoFace, null, FaceEnrolment.LeastSizePx);

    /// <summary>
    /// The track's faces with a vector of this module, those of them whose picture is kept as enrolment's candidates, and its camera's
    /// <see cref="Domain.Settings.SettingPaths.FaceMinSize"/>; null when there is no such track.
    /// </summary>
    private (Enrichment[] Faces, EnrolCandidate[] Candidates, Dictionary<string, Embedding> Vectors, int MinSize)? Gather(string sightingId)
    {
        if (objects.Find(sightingId) is not { } track)
        {
            return null;
        }

        int minSize = settings.Resolve(track.CameraId).Settings.FaceMinSize;
        Dictionary<string, Embedding> vectors = embeddings.ForOwner("object", track.Id, FaceSightingStore.Kind)
            .Where(vector => vector.Module == module)
            .ToDictionary(vector => vector.Id, StringComparer.Ordinal);
        Enrichment[] faces = [.. enrichments.ForObject(track.Id, module).Where(face => face.Kind == FaceSightingStore.Kind && vectors.ContainsKey(face.Id))];
        return (faces, [.. faces.Where(face => face.CropRef is not null).Select(Candidate)], vectors, minSize);
    }

    /// <summary>
    /// The face of the sighting that would be enrolled, as the group agreement compares it (<see cref="FaceAgreement"/>), with its camera's
    /// match threshold (the matcher's own rule); null when none may be.
    /// </summary>
    public AgreeingCandidate? Enrolable(string sightingId)
    {
        (Enrichment? face, Embedding? vector, _, _) = Pick(sightingId);
        if (face is null || vector is null)
        {
            return null;
        }

        double? threshold = objects.Find(sightingId) is { } track ? settings.Resolve(track.CameraId).Settings.FaceMatchThreshold : null;
        return new AgreeingCandidate(sightingId, vector.Vector, vector.Model, vector.ModelVersion, Quality(face), threshold);
    }

    /// <summary>Adds the sighting's best usable face to the person.</summary>
    public EnrolResult AddFromSighting(string identityId, string sightingId, string addedBy)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        ArgumentNullException.ThrowIfNull(addedBy);
        if (!people.IsPerson(identityId))
        {
            return new EnrolResult(EnrolOutcome.NoPerson, null, null);
        }

        Picked picked = Cut(identityId, sightingId, addedBy);
        if (picked.Sample is not { } cut)
        {
            return picked.Refusal;
        }

        FaceSample? sample = samples.Add(cut.IdentityId, cut.CropRef, cut.Source, cut.SourceObjectId, cut.Quality, cut.Model, cut.ModelVersion, cut.Vector,
            cut.AddedBy, cut.CameraId);
        return sample is null
            ? new EnrolResult(people.IsPerson(identityId) ? EnrolOutcome.NotBetter : EnrolOutcome.NoPerson, null, picked.Verdict)
            : new EnrolResult(EnrolOutcome.Added, sample, picked.Verdict);
    }

    /// <summary>
    /// Move to… (2026-12-02): the sighting's face taken off <paramref name="fromId"/> and given to <paramref name="toId"/>, as one change
    /// (<see cref="FaceSampleStore.Move"/>): <paramref name="newPerson"/> made first when given; the face added by <see cref="AddFromSighting"/>'s
    /// rule, or none when <paramref name="held"/> (they have it already); <paramref name="fromId"/>'s samples cut from the track removed; and
    /// <paramref name="alongside"/> run before it commits. A refusal writes nothing.
    /// </summary>
    public EnrolResult MoveFromSighting(string fromId, string toId, Identity? newPerson, string sightingId, bool held, string addedBy, Action alongside)
    {
        ArgumentNullException.ThrowIfNull(fromId);
        ArgumentNullException.ThrowIfNull(toId);
        ArgumentNullException.ThrowIfNull(addedBy);
        if (newPerson is null && !people.IsPerson(toId))
        {
            return new EnrolResult(EnrolOutcome.NoPerson, null, null);
        }

        Picked? picked = held ? null : Cut(toId, sightingId, addedBy);
        if (picked is { Sample: null })
        {
            return picked.Refusal;
        }

        return samples.Move(fromId, sightingId, picked?.Sample, newPerson, alongside)
            ? new EnrolResult(EnrolOutcome.Added, picked?.Sample, picked?.Verdict)
            : new EnrolResult(newPerson is null && !people.IsPerson(toId) ? EnrolOutcome.NoPerson : EnrolOutcome.NotBetter, null, picked?.Verdict);
    }

    /// <summary>The sighting's face cut as a sample not yet written, or none and why (<see cref="Refusal"/>), with the sighting's verdict.</summary>
    private sealed record Picked(FaceSample? Sample, EnrolVerdict Verdict, bool Found)
    {
        public EnrolResult Refusal => new(Found ? EnrolOutcome.NoUsableFace : EnrolOutcome.NoSighting, null, Verdict);
    }

    /// <summary>
    /// The sighting's best usable face as a sample of the person, not yet written, its crop copied into the gallery as a file of its own;
    /// none when the sighting has no usable face, its picture is gone, or there is no such sighting.
    /// </summary>
    private Picked Cut(string identityId, string sightingId, string addedBy)
    {
        (Enrichment? face, Embedding? vector, EnrolVerdict verdict, bool found) = Pick(sightingId);
        if (face is null || vector is null)
        {
            return new Picked(null, verdict, found);
        }

        // Its own copy, never the sighting's file: the sighting's crop follows its track, the sample's its person.
        DateTimeOffset now = time.GetUtcNow();
        if (crops.CopyToGallery(face.CropRef!, identityId, GlobalIds.New(now, Random), now) is not { } copy)
        {
            return new Picked(null, verdict with { Block = EnrolBlock.NoFace, SizePx = null }, Found: true);
        }

        // The camera it was seen on stays with the sample, so its picture keeps that camera's viewers once retention takes the track.
        return new Picked(samples.Unsaved(identityId, copy, "sighting", sightingId, Quality(face), vector.Model, vector.ModelVersion, vector.Vector, addedBy,
            objects.Find(sightingId)?.CameraId), verdict, Found: true);
    }

    /// <summary>
    /// Adds a face from an uploaded photo to the person (1h Q6): its crop written into the gallery as a file of its own, its vector and model
    /// kept with it, source <c>upload</c> and no camera. The 20-sample cap and its lowest-quality rule are the store's, as for a sighting:
    /// <see cref="EnrolOutcome.NotBetter"/> when the person has 20 at least as good, and then no file is left.
    /// </summary>
    public EnrolResult AddFromPhoto(string identityId, ReadOnlySpan<byte> crop, double quality, string model, string modelVersion, IReadOnlyList<float> vector,
        string addedBy)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        ArgumentNullException.ThrowIfNull(addedBy);
        if (!people.IsPerson(identityId))
        {
            return new EnrolResult(EnrolOutcome.NoPerson, null, null);
        }

        DateTimeOffset now = time.GetUtcNow();
        string copy = crops.WriteGallery(identityId, GlobalIds.New(now, Random), now, crop);
        FaceSample? sample = samples.Add(identityId, copy, "upload", null, quality, model, modelVersion, vector, addedBy);
        return sample is null
            ? new EnrolResult(people.IsPerson(identityId) ? EnrolOutcome.NotBetter : EnrolOutcome.NoPerson, null, null)
            : new EnrolResult(EnrolOutcome.Added, sample, null);
    }

    private static EnrolCandidate Candidate(Enrichment face)
    {
        StoredFace stored = StoredFace.Of(face.Value);
        return new EnrolCandidate(face.Id, stored.SizePx, stored.Small, stored.Quality);
    }

    private static double Quality(Enrichment face) => StoredFace.Of(face.Value).Quality;
}
