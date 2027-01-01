using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// The faces module's done jobs, through <see cref="ITier2Results"/> like the plate reads:
/// <list type="bullet">
/// <item>Each face crop of the answer is one <c>enrichments</c> row of kind <c>face</c> (its value as the AI host sent it: box, landmarks,
/// quality, <c>small</c>, and the middle tier's body check), its crop file (<see cref="FaceCropStore"/>), and its vector in
/// <c>embeddings</c> under the row's id, with the embedder's name and version. A crop without a vector is not kept. The row's confidence is
/// its best score against the enrolled galleries (0 for none), so the second pass is skipped once a crop reaches
/// <see cref="Domain.Settings.SettingPaths.FaceMatchThreshold"/>. A re-index replaces the object's faces.</item>
/// <item>Then the track is decided again from all its face crops so far, across its jobs (<see cref="MiddleTier"/>), against
/// <see cref="FaceIndex"/> (enrolled samples only) at the camera's <see cref="Domain.Settings.SettingPaths.FaceMatchThreshold"/>. The crops a name rests on carry the
/// person's id as their <c>search_key</c>; a suggestion or an unknown face carries none, so nothing keyed on it (unknown-face retention,
/// lists) takes a suggestion for a name.</item>
/// <item>The track has one event <c>server_analytics.face</c> (a decision-67 switch like every kind: off, the faces are kept and no event
/// is), made at its first face and rewritten when the decision changes. Its data: <c>objectId</c>, <c>enrichmentId</c> (the leading crop),
/// <c>model</c>, <c>modelVersion</c>, <c>lists</c> (always; empty unless named); when named, <c>identityId</c>, <c>name</c>,
/// <c>method</c>, <c>confidence</c>, <c>word</c> and <c>listIdentities</c>; when suggested, <c>suggestion</c> only (its identity, name,
/// confidence and method as JSON), never in <c>lists</c>, so a suggestion never alerts (the fusion rule). A re-index's or a found-later
/// track's lists are quiet.</item>
/// </list>
/// A crop under the recognition floor (<see cref="FaceClarity"/>) is stored like any other, but scores 0 and is never
/// scored for a name or a suggestion; a track whose crops are all under it has <c>unclear</c> in its event's data instead of
/// <c>unknownFace</c>, so no unknown-face filter fires on a hat or a blob.
/// Identity deletion (<see cref="IdentityDeletion"/>) finds suggested sightings by the event's <c>suggestion</c> too, not by the search key alone.
/// A person the track was said not to be (Not &lt;name&gt;, <see cref="FaceSightingStore.AddNotPerson"/>) is left out of the gallery for that
/// track on every decision, a re-index's and a catch-up's too; and a name keeps the sample it matched
/// (<see cref="FaceSightingStore.SetMatched"/>), so the screens can show it.
/// </summary>
public sealed class FaceIngest : ITier2Results
{
    /// <summary>The names of the face event's data beyond the plate reads' shared ones.</summary>
    public const string IdentityData = Domain.Filters.IdentityMatchCondition.DataKey, NameData = Domain.Filters.ListMatchCondition.NameKey, MethodData = Domain.Filters.ListMatchCondition.MethodKey,
        WordData = Domain.Filters.ListMatchCondition.WordKey, SuggestionData = "suggestion", UnknownData = Domain.Filters.UnknownFaceCondition.DataKey;

    /// <summary>
    /// The key of the face event's data that is <c>true</c> when every face of the track is under the recognition floor
    /// (<see cref="FaceClarity.LeastQuality"/>): the track is an unclear face, never an unknown one.
    /// </summary>
    public const string UnclearData = "unclear";

    /// <summary>The key of a face row's value that names the job it came from.</summary>
    public const string JobKey = StoredFace.JobKey;

    /// <summary>
    /// The key of a face row's value that is true when the camera's middle tier is set on but the AI host has no body re-ID model: the
    /// control host says so in its log once per camera.
    /// </summary>
    public const string ReidMissingKey = "reid_missing";

    /// <summary>The model library's task of the body re-ID model, named in that log line.</summary>
    private const string ReidTask = "reid";

    private readonly HashSet<string> _reidMissingSaid = new(StringComparer.Ordinal);

    /// <summary>True the first time a camera is found without the re-ID model it is set to use.</summary>
    private bool TellReidMissing(string camera)
    {
        lock (_reidMissingSaid)
        {
            return _reidMissingSaid.Add(camera);
        }
    }

    /// <summary>Every key of the event's data this ingest may write.</summary>
    private static readonly string[] Written =
    [
        EnrichmentIngest.ObjectData, EnrichmentIngest.EnrichmentData, EnrichmentIngest.ModelData, EnrichmentIngest.ModelVersionData,
        EnrichmentIngest.ListsData, EnrichmentIngest.ListIdentitiesData, EnrichmentIngest.ListsQuietData, EnrichmentIngest.ConfidenceData,
        IdentityData, NameData, MethodData, WordData, SuggestionData, UnknownData, UnclearData, FoundLater.Data, LateKept.Data,
    ];

    private readonly ModuleManifest _module;
    private readonly ModuleTier2 _tier2;
    private readonly FaceSightingStore _sightings;
    private readonly EnrichmentStore _enrichments;
    private readonly EmbeddingStore _embeddings;
    private readonly FaceCropStore _crops;
    private readonly ObjectStore _objects;
    private readonly EventStore _events;
    private readonly OpenEvents _open;
    private readonly SettingsStore _settings;
    private readonly FaceIndex _index;
    private readonly IdentityStore _identities;
    private readonly ListStore _lists;
    private readonly FaceCalibrationStore _calibration;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate;
    private readonly Dictionary<string, CameraEventRecording> _recording = new(StringComparer.Ordinal);

    /// <param name="module">The faces module: its manifest declares tier-2 work of kind <c>face</c>.</param>
    public FaceIngest(ModuleManifest module, FaceSightingStore sightings, EnrichmentStore enrichments, EmbeddingStore embeddings, FaceCropStore crops,
        ObjectStore objects, EventStore events, OpenEvents open, SettingsStore settings, FaceIndex index, IdentityStore identities, ListStore lists,
        FaceCalibrationStore calibration, TimeProvider time, ILoggerFactory loggers, FaceDecisionGate? gate = null)
    {
        _module = module ?? throw new ArgumentNullException(nameof(module));
        _tier2 = module.Tier2 ?? throw new ArgumentException("The module declares no tier-2 work.", nameof(module));
        _sightings = sightings ?? throw new ArgumentNullException(nameof(sightings));
        _enrichments = enrichments ?? throw new ArgumentNullException(nameof(enrichments));
        _embeddings = embeddings ?? throw new ArgumentNullException(nameof(embeddings));
        _crops = crops ?? throw new ArgumentNullException(nameof(crops));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _identities = identities ?? throw new ArgumentNullException(nameof(identities));
        _lists = lists ?? throw new ArgumentNullException(nameof(lists));
        _calibration = calibration ?? throw new ArgumentNullException(nameof(calibration));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = (loggers ?? throw new ArgumentNullException(nameof(loggers))).CreateLogger(ControlLog.AiCategory);
        _gate = (gate ?? new FaceDecisionGate()).Lock;
    }

    public string ModuleId => _module.Id;

    /// <summary>The event's message: who was seen is in its data, never in a message.</summary>
    public string Message => $"{_module.Name}: face";

    public void Accept(Tier2QueuedJob job, Wire.Tier2Reply reply)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(reply);
        if (job.ObjectId is not { } objectId || _objects.Find(objectId) is not { } row)
        {
            // Purged while the job ran: nothing of it is kept.
            return;
        }

        Wire.Enrichment[] faces = [.. reply.Enrichments.Where(read => read.Kind == _tier2.Kind && read.Vector.Count > 0)];
        if (faces.Length == 0)
        {
            return;
        }

        // A person the track was said not to be (Not <name>) is never scored for it: a re-index or a catch-up never names them again.
        IReadOnlyList<GalleryFace> gallery = Allowed(_index.Gallery(), _sightings.NotPeople(objectId));
        DateTimeOffset now = _time.GetUtcNow();
        var rows = new List<Store.Enrichment>(faces.Length);
        var vectors = new List<Embedding>(faces.Length);
        var written = new List<string>();
        try
        {
            for (int i = 0; i < faces.Length; i++)
            {
                Wire.Enrichment face = faces[i];
                string id = EnrichmentIngest.ReadIdOf(job.Id, i);
                string? crop = null;
                if (!face.CropJpeg.IsEmpty)
                {
                    crop = _crops.WriteSighting(row.CameraId, row.Start, id, face.CropJpeg.Span);
                    written.Add(crop);
                }

                string model = face.VectorModel is { Length: > 0 } vectorModel ? vectorModel : face.Model;
                string version = face.VectorModel is { Length: > 0 } ? face.VectorModelVersion : face.ModelVersion;
                // The job the crop came from: its body check holds within that job only (crops agree only within one).
                JsonObject value = StoredFace.Parse(face.ValueJson);
                value[JobKey] = job.Id;
                if (StoredFace.Flag(value, ReidMissingKey) && TellReidMissing(row.CameraId))
                {
                    ControlLog.FaceReidMissing(_logger, row.CameraId, ReidTask);
                }

                // An unclear crop scores 0: it never names, so it never skips the second pass either.
                FaceCrop matched = CropOf(id, StoredFace.Of(value), [.. face.Vector], model, version);
                double score = FaceClarity.IsClear(matched.Quality) && FaceMatcher.Scores(matched, gallery) is [{ } top, ..] ? top.Score : 0;
                rows.Add(new Store.Enrichment(id, objectId, _module.Id, _tier2.Kind, Tier2Tracks.Source, face.Model, face.ModelVersion,
                    value.ToJsonString(), Math.Round(score, 4), null, crop,
                    face.AtUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(face.AtUnixMs) : null, now,
                    EnrichmentWindows.Of(face.CropWindow, null).Text));
                vectors.Add(new Embedding(id, "object", objectId, _module.Id, FaceSightingStore.Kind, model, version, [.. face.Vector], now)
                {
                    Stream = reply.StreamRead is { Length: > 0 } stream ? stream : null,
                });
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _crops.Delete(written);
            ControlLog.EnrichmentNotStored(_logger, _module.Id, row.CameraId, error.GetType().Name);
            throw;
        }

        if (!_sightings.Write(objectId, rows, vectors, Tier2Classes.IsBackfill(job.Klass), out IReadOnlyList<string> gone))
        {
            // The object went while the crops were written: they go too.
            _crops.Delete(written);
            return;
        }

        _crops.Delete(gone);
        Decide(row, quiet: Tier2Classes.IsBackfill(job.Klass), gallery);
    }

    /// <summary>
    /// The faces' own rule for the second look (<see cref="MiddleTier.Settled"/>): skipped only for a track named on at least two crops whose
    /// lead could be a sample; a read's confidence alone never settles a track. False for a track that is gone or has no face kept.
    /// </summary>
    public bool? Settles(string objectId)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        if (_objects.Find(objectId) is not { } row)
        {
            return false;
        }

        lock (_gate)
        {
            (Store.Enrichment Face, StoredFace Stored, FaceCrop Crop)[] faces = Faces(row);
            if (faces.Length == 0)
            {
                return false;
            }

            // Without the people the track was said not to be, as every decision is: it is never settled on them.
            FaceDecision decision = MiddleTier.Decide([.. faces.Select(each => each.Crop)], Allowed(_index.Gallery(), _sightings.NotPeople(row.Id)),
                _settings.Resolve(row.CameraId).Settings.FaceMatchThreshold);
            return decision.IdentityId is { } who && IsPerson(who) && decision.Crops is [{ } first, ..]
                && faces.First(each => each.Face.Id == first) is var lead && MiddleTier.Settled(decision, lead.Stored.SizePx, lead.Stored.Quality);
        }
    }

    /// <summary>The track's kept faces of this module with a vector: each row, its stored value and the crop the matcher sees.</summary>
    private (Store.Enrichment Face, StoredFace Stored, FaceCrop Crop)[] Faces(ObjectRow row)
    {
        Dictionary<string, Embedding> vectors = _embeddings.ForOwner("object", row.Id, FaceSightingStore.Kind)
            .Where(vector => vector.Module == _module.Id)
            .ToDictionary(vector => vector.Id, StringComparer.Ordinal);
        return [.. _enrichments.ForObject(row.Id, _module.Id).Where(face => face.Kind == _tier2.Kind && vectors.ContainsKey(face.Id)).Select(face =>
        {
            StoredFace stored = StoredFace.Of(face.Value);
            Embedding vector = vectors[face.Id];
            return (face, stored, CropOf(face.Id, stored, vector.Vector, vector.Model, vector.ModelVersion));
        })];
    }

    /// <summary>
    /// Decides a track again against today's galleries, as a correction of the past: after a group of unknown faces was named, so its
    /// faces name the new person from then on. Its face event is only revised while it is still there, and the revision is quiet
    /// (<see cref="EventChange.Quiet"/>: no notice, e-mail or rule of any filter acts on it); a purged event is never made again. Nothing
    /// for a track that is gone or has no face kept.
    /// </summary>
    public void Redecide(string objectId)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        if (_objects.Find(objectId) is { } row)
        {
            Decide(row, quiet: true, _index.Gallery(), correction: true);
        }
    }

    /// <summary>The track's decision from all its faces so far, written to their search keys and to its event, under one lock.</summary>
    private void Decide(ObjectRow row, bool quiet, IReadOnlyList<GalleryFace> gallery, bool correction = false)
    {
        lock (_gate)
        {
            (Store.Enrichment Face, StoredFace Stored, FaceCrop Crop)[] kept = Faces(row);
            if (kept.Length == 0)
            {
                return;
            }

            Store.Enrichment[] faces = [.. kept.Select(each => each.Face)];
            FaceCrop[] crops = [.. kept.Select(each => each.Crop)];
            double threshold = _settings.Resolve(row.CameraId).Settings.FaceMatchThreshold;
            // Read under the gate, so a Not <name> said meanwhile is never lost to a decision made from before it.
            gallery = Allowed(gallery, _sightings.NotPeople(row.Id));
            FaceDecision decision = MiddleTier.Decide(crops, gallery, threshold);

            // The gallery was read when the job started: a person deleted since is no one (PR 486). Under the gate the delete
            // shares, so a delete either finds this name in its last pass or this decision finds the person gone.
            if (decision.IdentityId is { } who && !IsPerson(who))
            {
                decision = FaceDecision.Unknown;
            }

            bool named = decision.Outcome == FaceOutcome.Named;
            _sightings.SetNamed(row.Id, named ? decision.IdentityId : null, named ? decision.Crops : []);
            // The sample the name rests on, kept with the decision so the screens can show it.
            GalleryFace? matched = named ? FaceMatcher.BestMember(crops.Where(crop => decision.Crops.Contains(crop.Id)), gallery, decision.IdentityId!) : null;
            _sightings.SetMatched(row.Id, named ? decision.IdentityId : null, matched?.SampleId, _time.GetUtcNow());

            // The crop the event leads with: the one the decision rests on, else the best by quality.
            Store.Enrichment lead = decision.Crops is [{ } first, ..]
                ? faces.First(face => face.Id == first)
                : faces.Zip(crops).OrderByDescending(each => each.Second.Quality).ThenBy(each => each.First.Id, StringComparer.Ordinal).First().First;
            Event(row, decision, lead, quiet, threshold, correction, unclear: !crops.Any(crop => FaceClarity.IsClear(crop.Quality)));
        }
    }

    /// <param name="quiet">A correction, or old footage read again: its lists alert nobody, and it is no live change of the journal.</param>
    /// <param name="threshold">The camera's match threshold the decision was made at; the name's word is from it.</param>
    /// <param name="unclear">Every face of the track is under the recognition floor: an unclear face, never an unknown one.</param>
    private void Event(ObjectRow row, FaceDecision decision, Store.Enrichment lead, bool quiet, double threshold, bool correction, bool unclear)
    {
        (string source, string kind) = _tier2.EventParts;
        if (!Records(row.CameraId, source, kind))
        {
            return;
        }

        BoxEvent? track = row.EventId is { } eventId ? _events.Find(eventId) : null;
        bool foundLater = FoundLater.Of(track?.Data);
        bool lateKept = LateKept.Of(track?.Data);
        string id = EnrichmentIngest.EventIdOf(_module.Id, row.Id);
        BoxEvent? held = _events.Find(id);

        // A name the event already told that this decision changes or withdraws (a later look outvoted it) is a correction: told quietly,
        // its lists too, so no second push contradicts the first. Only a first name, or the same name again, may tell anyone.
        if (Overturns(held, decision))
        {
            correction = true;
            quiet = true;
        }

        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [EnrichmentIngest.ObjectData] = row.Id,
            [EnrichmentIngest.EnrichmentData] = lead.Id,
            [EnrichmentIngest.ModelData] = lead.Model,
            [EnrichmentIngest.ModelVersionData] = lead.ModelVersion,
            [EnrichmentIngest.ListsData] = "[]",
        };
        string? name = decision.IdentityId is { } who ? _identities.Get(who)?.Name : null;
        if (decision.Outcome == FaceOutcome.Named && decision.IdentityId is { } identity)
        {
            data[IdentityData] = identity;
            if (name is not null)
            {
                data[NameData] = name;
            }

            data[MethodData] = decision.Method!;
            data[EnrichmentIngest.ConfidenceData] = decision.Confidence.ToString("0.000", CultureInfo.InvariantCulture);

            // The word from the threshold: "high" only once it is calibrated. A name is at or above the threshold, so it
            // always has one.
            data[WordData] = ConfidenceWords.Of(decision.Confidence, threshold, _calibration.IsCalibrated(), _settings.ResolveGlobal().Settings.FaceHighMargin)
                ?? ConfidenceWords.Likely;
            string[] lists = [.. _lists.ListsOf(identity).Where(list => list.Module == _module.Id).Select(list => list.Id)];
            data[EnrichmentIngest.ListsData] = JsonSerializer.Serialize(lists);
            if (lists.Length > 0)
            {
                data[EnrichmentIngest.ListIdentitiesData] = JsonSerializer.Serialize(lists.ToDictionary(list => list, _ => identity, StringComparer.Ordinal));
            }
        }
        else if (unclear)
        {
            // Every face under the recognition floor: no unknown face, so no unknown-face filter fires on a hat or a blob.
            data[UnclearData] = "true";
        }
        else
        {
            // A face that names no one, a suggestion too (a suggestion is never a name): Search's Unknown faces.
            data[UnknownData] = "true";
        }

        if (decision.Outcome == FaceOutcome.Suggested && decision.IdentityId is { } suggested)
        {
            data[SuggestionData] = new JsonObject
            {
                ["identityId"] = suggested,
                ["name"] = name,
                ["confidence"] = Math.Round(decision.Confidence, 3),
                ["method"] = decision.Method,
            }.ToJsonString();
        }

        if (quiet || foundLater)
        {
            // On a list or not, named or not: a filter may name the person, or ask for unknown faces.
            data[EnrichmentIngest.ListsQuietData] = "true";
        }

        if (foundLater)
        {
            data[FoundLater.Data] = FoundLater.Yes;
        }

        if (lateKept)
        {
            data[LateKept.Data] = LateKept.Yes;
        }

        DateTimeOffset end = row.End ?? (lead.At is { } at && at > row.Start ? at : row.Start);
        var made = new BoxEvent(id, source, kind, row.CameraId, EventSeverity.Info, row.Start, end, Message, data);
        if (held is null)
        {
            // A correction of the past never makes or revives an event: one purged, or never recorded, stays so.
            if (!correction)
            {
                _open.Record(made, past: quiet);
            }

            return;
        }

        // A quiet event that names no one and whose quiet mark alone would go says nothing new: a face seen once more, unknown as after the
        // name was withdrawn. A name said again is news to whoever follows it, as its correction was told to no one.
        bool markAlone = !data.ContainsKey(IdentityData)
            && held.Data.TryGetValue(EnrichmentIngest.ListsQuietData, out string? mark)
            && Same(held.Data, new Dictionary<string, string>(data, StringComparer.Ordinal) { [EnrichmentIngest.ListsQuietData] = mark });
        if (!markAlone && !Same(held.Data, data))
        {
            _open.Revise(held, made with { EndUtc = held.EndUtc is { } heldEnd && heldEnd > end ? heldEnd : end }, quiet: correction, past: quiet);
        }
    }

    /// <summary>The gallery without the people a track was said not to be.</summary>
    private static IReadOnlyList<GalleryFace> Allowed(IReadOnlyList<GalleryFace> gallery, IReadOnlySet<string> notPeople) =>
        notPeople.Count == 0 ? gallery : [.. gallery.Where(face => !notPeople.Contains(face.IdentityId))];

    /// <summary>
    /// Whether the decision changes or withdraws a name the held event already carries: another person named, or none (a suggestion, an
    /// unknown or an unclear face). A first name, from unknown or a suggestion, and the same name again are not.
    /// </summary>
    private static bool Overturns(BoxEvent? held, FaceDecision decision) =>
        held?.Data.TryGetValue(IdentityData, out string? told) == true
        && !(decision.Outcome == FaceOutcome.Named && string.Equals(decision.IdentityId, told, StringComparison.Ordinal));

    /// <summary>Whether the id is a person of this module now: one deleted, or another module's identity, is not.</summary>
    private bool IsPerson(string identityId) => _identities.Get(identityId) is { Kind: "person" } person && person.Module == _module.Id;

    /// <summary>Whether the held event says what this decision says, on the keys this ingest writes only: a key another part adds is left out.</summary>
    private static bool Same(IReadOnlyDictionary<string, string> held, Dictionary<string, string> data) =>
        Written.Concat(data.Keys).Distinct(StringComparer.Ordinal)
            .All(key => held.GetValueOrDefault(key) == data.GetValueOrDefault(key));

    private bool Records(string camera, string source, string kind)
    {
        lock (_recording)
        {
            if (!_recording.TryGetValue(camera, out CameraEventRecording? recording))
            {
                recording = new CameraEventRecording(_settings, camera, _logger);
                _recording[camera] = recording;
            }

            return recording.Records(source, kind);
        }
    }

    /// <summary>A crop as the matcher sees it, from its stored value: its quality, <c>small</c> and the middle tier's body check.</summary>
    private static FaceCrop CropOf(string id, StoredFace face, IReadOnlyList<float> vector, string model, string version) =>
        new(id, vector, model, version, face.Quality)
        {
            Small = face.Small,
            Body = face.Body,
            BodyLinked = face.BodyLinked,
            Job = face.Job,
        };
}
