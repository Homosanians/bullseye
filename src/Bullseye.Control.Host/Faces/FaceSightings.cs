using System.Globalization;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;

namespace Bullseye.Control.Host.Faces;

/// <summary>A middle-tier suggestion as the screen shows it: never a name (1h D5).</summary>
public sealed record FaceSuggestionModel(ModuleNamedRef Identity, double Confidence);

/// <summary>
/// One face sighting (1h D6): a person track's face result. <paramref name="Identity"/>, <paramref name="Confidence"/> and
/// <paramref name="Word"/> are all set or all null; <paramref name="Method"/> is <c>face</c> or <c>face_crops_body</c>. Its id is the track's.
/// <paramref name="Sample"/>: whether its face may become a person's sample, and why not, by the add endpoint's own rule.
/// <paramref name="Quality"/> is the quality of the face it is shown by (null when that face is gone); <paramref name="Unclear"/> why that
/// face is under the recognition floor (<c>small</c>, <c>blurred</c>, <c>turned</c>, <c>unsure</c> or <c>low_quality</c>), or
/// <c>gone</c> when it is no longer kept; null when it is clear. An unclear sighting names and suggests no one.
/// </summary>
/// <remarks>
/// <paramref name="MatchedSample"/>: the person's sample a name matched, kept with the decision; null for a sighting that
/// names no one, one decided before the sample was kept, or a sample since removed or one the user may not see. <paramref name="HeldAsSample"/>
/// (2026-12-02): the person it names keeps a sample cut from this track, which a Move to someone else takes off them.
/// </remarks>
public sealed record FaceSightingModel(string Id, string ObjectId, string Camera, DateTimeOffset At, ModuleNamedRef? Identity,
    IReadOnlyList<ModuleNamedRef> Lists, string Method, double? Confidence, string? Word, FaceSuggestionModel? Suggestion, string CropUrl,
    FaceSampleCheckModel Sample, double? Quality = null, string? Unclear = null, FaceMatchedSampleModel? MatchedSample = null,
    bool HeldAsSample = false);

/// <summary>The sample a named sighting matched: its id and its picture.</summary>
public sealed record FaceMatchedSampleModel(string Id, string CropUrl);

/// <summary>A page of sightings, newest first, and the cursor of the next page (null at the end).</summary>
public sealed record FaceSightingsPage(IReadOnlyList<FaceSightingModel> Items, string? Next);

/// <summary>
/// What a sightings page is asked for; every field optional. <paramref name="Objects"/> (1h Task 13): the faces of these tracks only, a page
/// of results' claims, in one page with no cursor.
/// </summary>
public sealed record FaceSightingsQuery(string? Camera, DateTimeOffset? From, DateTimeOffset? To, string? Identity, string? List, bool Unknown, string? Cursor,
    IReadOnlyList<string>? Objects = null);

/// <summary>
/// The Faces screen's Recent sightings (1h Task 12): the module's face events, one per track, newest first, read only from the cameras
/// whose recordings the user may watch (<see cref="FaceReaders"/>) and only while the track's faces are kept.
/// <list type="bullet">
/// <item><b>Bounded:</b> a page reads at most <see cref="ScanPerCamera"/> rows of <c>events_by_camera_type</c> per watched camera, merges
/// them by id (an event's id starts with its track's start, so it sorts by time) and keeps only rows below the highest point any camera's
/// read stopped at, so nothing between pages is skipped or repeated. A page may come back short with a cursor when most rows read were
/// filtered out; the next page goes on from there.</item>
/// <item><b>Naming rules:</b> a sighting names a person only when its event carries the person, a method, a score and a word, and the
/// person is still enrolled (<see cref="FaceIngest"/> writes them only for a large face at or above the threshold); anything else is
/// unknown. A suggestion is its own field, never the name, and is dropped once its person is gone.</item>
/// <item><b>Unclear faces:</b> the face a sighting is shown by is judged against the recognition floor (<see cref="FaceClarity"/>) each
/// time it is listed; under it, or gone, the sighting names and suggests no one and is not an unknown face either: it is unclear, with its
/// quality and the reason, or <c>gone</c> with no quality when the face is no longer kept. So names stored before the floor drop off at once, and nothing is deleted or rewritten.</item>
/// </list>
/// </summary>
public sealed class FaceSightings(ModuleManifest module, FaceSightingStore store, IdentityStore identities, ListStore lists, CameraStore cameras,
    FaceGallery gallery, FaceSampleStore? samples = null)
{
    /// <summary>The most sightings a page holds.</summary>
    public const int PageSize = 50;

    /// <summary>The most events read of one camera for one page.</summary>
    public const int ScanPerCamera = 4 * PageSize;

    private const string Person = "person";
    private static readonly string[] Methods = [MiddleTier.FaceMethod, MiddleTier.CropsAndBodyMethod];
    private static readonly string[] Words = [ConfidenceWords.Likely, ConfidenceWords.High];

    /// <summary>A page of what <paramref name="who"/> may see.</summary>
    public FaceSightingsPage Page(Principal? who, FaceReaders readers, FaceSightingsQuery query)
    {
        ArgumentNullException.ThrowIfNull(readers);
        ArgumentNullException.ThrowIfNull(query);
        (string source, string kind) = module.Tier2!.EventParts;
        FaceSightingModel? Shown(FaceSightingStore.FaceEventRow row) => Model(row, who, readers);
        if (query.Objects is { } objects)
        {
            // A page of results' tracks (Search, the feed): their face events by id, each on a camera the user may read faces of.
            string[] ids = [.. objects.Distinct(StringComparer.Ordinal).Select(objectId => EnrichmentIngest.EventIdOf(module.Id, objectId))];
            return new FaceSightingsPage([.. store.EventsByIds(ids, source, kind, module.Id)
                .Where(row => row.HasFace && readers.MayRead(who, row.CameraId) && (query.Camera is null || row.CameraId == query.Camera))
                .Select(Shown).OfType<FaceSightingModel>().Where(model => Wanted(model, query))], null);
        }

        string[] watched = [.. cameras.List().Select(camera => camera.Id)
            .Where(camera => query.Camera is null || camera == query.Camera)
            .Where(camera => readers.MayRead(who, camera))];
        string? floor = query.From is { } from ? GlobalIds.Prefix(from) : null;
        string? below = Lowest(query.Cursor, query.To is { } to ? GlobalIds.Prefix(to) : null);

        var read = new List<FaceSightingStore.FaceEventRow>();
        string? stop = null;
        foreach (string camera in watched)
        {
            IReadOnlyList<FaceSightingStore.FaceEventRow> rows = store.Events(camera, source, kind, module.Id, below, floor, ScanPerCamera);
            read.AddRange(rows);
            // A camera read to its budget was not read below its last row: nothing under that point is certain on this page.
            if (rows.Count == ScanPerCamera && (stop is null || string.CompareOrdinal(rows[^1].Id, stop) > 0))
            {
                stop = rows[^1].Id;
            }
        }

        FaceSightingStore.FaceEventRow[] certain = [.. read
            .Where(row => stop is null || string.CompareOrdinal(row.Id, stop) >= 0)
            .OrderByDescending(row => row.Id, StringComparer.Ordinal)];
        var items = new List<FaceSightingModel>();
        string? last = null;
        foreach (FaceSightingStore.FaceEventRow row in certain)
        {
            if (items.Count == PageSize)
            {
                return new FaceSightingsPage(items, last);
            }

            last = row.Id;
            if (row.HasFace && Shown(row) is { } model && Wanted(model, query))
            {
                items.Add(model);
            }
        }

        return new FaceSightingsPage(items, stop);
    }

    /// <summary>The event id under which a track's face event is kept, and its lead face's row id; null when there is none.</summary>
    public (string CameraId, string EnrichmentId)? LeadFace(string objectId, EventStore events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return events.Find(EnrichmentIngest.EventIdOf(module.Id, objectId)) is { CameraId: { } camera } face
            && face.Data.GetValueOrDefault(EnrichmentIngest.EnrichmentData) is { Length: > 0 } lead
                ? (camera, lead)
                : null;
    }

    private static string? Lowest(string? a, string? b) =>
        a is null ? b : b is null ? a : string.CompareOrdinal(a, b) <= 0 ? a : b;

    private static bool Wanted(FaceSightingModel model, FaceSightingsQuery query) =>
        (query.Identity is null || model.Identity?.Id == query.Identity)
        && (query.List is null || model.Lists.Any(list => list.Id == query.List))
        && (!query.Unknown || (model.Identity is null && model.Unclear is null));

    private FaceSightingModel? Model(FaceSightingStore.FaceEventRow row, Principal? who, FaceReaders readers)
    {
        Dictionary<string, string> data;
        try
        {
            data = JsonSerializer.Deserialize<Dictionary<string, string>>(row.Data) ?? [];
        }
        catch (JsonException)
        {
            return null;
        }

        if (data.GetValueOrDefault(EnrichmentIngest.ObjectData) is not { Length: > 0 } objectId)
        {
            return null;
        }

        // The face it is shown by, and a name rests on, judged again whenever it is listed: a name stored before the recognition floor on
        // a face under it is shown as an unclear face, its event and rows left as they are.
        StoredFace? lead = row.LeadValue is null ? null : StoredFace.Of(row.LeadValue);
        FaceUnclear? unclear = lead is null ? FaceUnclear.Gone : lead.Unclear;
        string? method = data.GetValueOrDefault(FaceIngest.MethodData);
        ModuleNamedRef? named = null;
        double? confidence = null;
        string? word = data.GetValueOrDefault(FaceIngest.WordData);
        if (unclear is null && data.GetValueOrDefault(FaceIngest.IdentityData) is { Length: > 0 } identityId && Methods.Contains(method) && Words.Contains(word)
            && double.TryParse(data.GetValueOrDefault(EnrichmentIngest.ConfidenceData), NumberStyles.Float, CultureInfo.InvariantCulture, out double score)
            && Enrolled(identityId) is { } person)
        {
            named = person;
            confidence = Math.Round(score, 4);
        }
        else
        {
            word = null;
        }

        // The named person's samples, read once: the sample the name matched, and whether one was cut from this track.
        IReadOnlyList<FaceSample>? theirs = named is null ? null : samples?.Samples(named.Id);
        FaceSuggestionModel? suggestion = named is null && unclear is null ? Suggestion(data.GetValueOrDefault(FaceIngest.SuggestionData), ref method) : null;
        IReadOnlyList<ModuleNamedRef> on = named is null
            ? []
            : [.. lists.ListsOf(named.Id).Where(list => list.Module == module.Id).Select(list => new ModuleNamedRef(list.Id, list.Name))];
        return new FaceSightingModel(objectId, objectId, row.CameraId, row.Start, named, on, WireMethod(named is null && suggestion is null ? null : method),
            confidence, word, suggestion, $"{module.ApiPrefix.TrimStart('/')}/sightings/{Uri.EscapeDataString(objectId)}/crop",
            FaceSampleCheckModel.Of(gallery.Check(objectId)), lead is null ? null : Math.Round(lead.Quality, 4),
            unclear is { } reason ? StoredFace.Code(reason) : null, named is null ? null : Matched(theirs, row.MatchedSampleId, who, readers),
            theirs?.Any(sample => sample.SourceObjectId == objectId) == true);
    }

    /// <summary>The sample a name matched, while it is still that person's and the user may see it; else null.</summary>
    private FaceMatchedSampleModel? Matched(IReadOnlyList<FaceSample>? theirs, string? sampleId, Principal? who, FaceReaders readers) =>
        sampleId is not null && theirs?.FirstOrDefault(sample => sample.Id == sampleId) is { } found && readers.MayReadSample(who, found)
            ? new FaceMatchedSampleModel(found.Id,
                $"{module.ApiPrefix.TrimStart('/')}/identities/{Uri.EscapeDataString(found.IdentityId)}/samples/{Uri.EscapeDataString(found.Id)}/crop")
            : null;

    /// <summary>The suggestion of an event's data, with its method, when it is whole and its person still enrolled; else null.</summary>
    private FaceSuggestionModel? Suggestion(string? json, ref string? method)
    {
        if (json is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("identityId", out JsonElement id) && id.ValueKind == JsonValueKind.String && Enrolled(id.GetString()!) is { } person
                && root.TryGetProperty("confidence", out JsonElement score) && score.ValueKind == JsonValueKind.Number
                && root.TryGetProperty("method", out JsonElement how) && how.ValueKind == JsonValueKind.String && Methods.Contains(how.GetString()))
            {
                method = how.GetString();
                return new FaceSuggestionModel(person, Math.Round(score.GetDouble(), 4));
            }
        }
        catch (JsonException)
        {
            // A suggestion that cannot be read suggests no one.
        }

        return null;
    }

    private ModuleNamedRef? Enrolled(string identityId) =>
        identities.Get(identityId) is { Kind: Person } person && person.Module == module.Id ? new ModuleNamedRef(person.Id, person.Name ?? string.Empty) : null;

    /// <summary>The method as the web contract names it.</summary>
    private static string WireMethod(string? method) => method == MiddleTier.CropsAndBodyMethod ? "face_crops_body" : "face";
}
