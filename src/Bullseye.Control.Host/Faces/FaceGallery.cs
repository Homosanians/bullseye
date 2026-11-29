using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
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

/// <summary>An enrolment's outcome, with the sample when one was added and the least face height the camera asks for.</summary>
public sealed record EnrolResult(EnrolOutcome Outcome, FaceSample? Sample, int LeastSize);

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

    /// <summary>The face of the sighting that would be enrolled, with the least height its camera asks for; null face when none may be.</summary>
    public (Enrichment? Face, Embedding? Vector, int LeastSize, bool Found) Pick(string sightingId)
    {
        ArgumentNullException.ThrowIfNull(sightingId);
        if (objects.Find(sightingId) is not { } track)
        {
            return (null, null, FaceEnrolment.LeastSizePx, false);
        }

        int least = FaceEnrolment.LeastSize(settings.Resolve(track.CameraId).Settings.FaceMinSize);
        Dictionary<string, Embedding> vectors = embeddings.ForOwner("object", track.Id, FaceSightingStore.Kind)
            .Where(vector => vector.Module == module)
            .ToDictionary(vector => vector.Id, StringComparer.Ordinal);
        Enrichment[] faces = [.. enrichments.ForObject(track.Id, module).Where(face => face.Kind == FaceSightingStore.Kind && vectors.ContainsKey(face.Id))];
        if (faces.Length == 0)
        {
            return (null, null, least, false);
        }

        EnrolCandidate? best = FaceEnrolment.Best(faces.Where(face => face.CropRef is not null).Select(Candidate), least);
        Enrichment? picked = best is null ? null : faces.First(face => face.Id == best.Id);
        return (picked, picked is null ? null : vectors[picked.Id], least, true);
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
            return new EnrolResult(EnrolOutcome.NoPerson, null, FaceEnrolment.LeastSizePx);
        }

        (Enrichment? face, Embedding? vector, int least, bool found) = Pick(sightingId);
        if (!found)
        {
            return new EnrolResult(EnrolOutcome.NoSighting, null, least);
        }

        if (face is null || vector is null)
        {
            return new EnrolResult(EnrolOutcome.NoUsableFace, null, least);
        }

        // Its own copy, never the sighting's file: the sighting's crop follows its track, the sample's its person.
        DateTimeOffset now = time.GetUtcNow();
        if (crops.CopyToGallery(face.CropRef!, identityId, GlobalIds.New(now, Random), now) is not { } copy)
        {
            return new EnrolResult(EnrolOutcome.NoUsableFace, null, least);
        }

        // The camera it was seen on stays with the sample, so its picture keeps that camera's viewers once retention takes the track.
        FaceSample? sample = samples.Add(identityId, copy, "sighting", sightingId, Quality(face), vector.Model, vector.ModelVersion, vector.Vector, addedBy,
            objects.Find(sightingId)?.CameraId);
        return sample is null
            ? new EnrolResult(people.IsPerson(identityId) ? EnrolOutcome.NotBetter : EnrolOutcome.NoPerson, null, least)
            : new EnrolResult(EnrolOutcome.Added, sample, least);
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
            return new EnrolResult(EnrolOutcome.NoPerson, null, FaceEnrolment.LeastSizePx);
        }

        DateTimeOffset now = time.GetUtcNow();
        string copy = crops.WriteGallery(identityId, GlobalIds.New(now, Random), now, crop);
        FaceSample? sample = samples.Add(identityId, copy, "upload", null, quality, model, modelVersion, vector, addedBy);
        return sample is null
            ? new EnrolResult(people.IsPerson(identityId) ? EnrolOutcome.NotBetter : EnrolOutcome.NoPerson, null, FaceEnrolment.LeastSizePx)
            : new EnrolResult(EnrolOutcome.Added, sample, FaceEnrolment.LeastSizePx);
    }

    private static EnrolCandidate Candidate(Enrichment face)
    {
        JsonObject value = ValueOf(face.Value);
        return new EnrolCandidate(face.Id, (int)(Number(value, "size_px") ?? 0), Flag(value, "small"), Number(value, "quality") ?? 0);
    }

    private static double Quality(Enrichment face) => Number(ValueOf(face.Value), "quality") ?? 0;

    private static JsonObject ValueOf(string? json)
    {
        try
        {
            return JsonNode.Parse(string.IsNullOrEmpty(json) ? "{}" : json) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static double? Number(JsonObject value, string key) =>
        value[key] is JsonValue node && node.TryGetValue(out double number) && double.IsFinite(number) ? number : null;

    private static bool Flag(JsonObject value, string key) => value[key] is JsonValue node && node.TryGetValue(out bool flag) && flag;
}
