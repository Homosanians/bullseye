using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// The reads of a module's done tier-2 job, by what its manifest declares (<see cref="ModuleTier2"/>; licence
/// plates first), so the core names no module:
/// <list type="bullet">
/// <item>Each read of the module's kind is one <c>enrichments</c> row of the module: its model and version, and <c>low</c> in its value
/// when below the module's confidence setting (kept, never alerts). With <see cref="ModuleTier2.Text"/>, its <c>text</c> is normalized
/// and its folded form is the search key (<see cref="EnrichmentText"/>). Its crop is a file of the crop store; the job's best read also
/// keeps its context picture beside it. A re-index job replaces the object's reads.</item>
/// <item>The track has one event of the module's <see cref="ModuleTier2.Event"/>, made by its first read and rewritten when a later pass
/// reads better (higher confidence). For a module that pools its frames (<see cref="ModuleTier2.ConsensusKey"/>) the event takes a job's
/// consensus read over its surer voted one, which is kept as the raw record and drives nothing; of two consensus reads one not low wins,
/// then the one of more frames, a tie to the later. A read whose value says it fitted no format (its manifest's <see cref="ModuleTier2.UnfittedKey"/> true) is
/// low whatever its confidence. Its data is the read's <c>text</c> (with text), <c>confidence</c>, <c>lists</c> (the lists of the module
/// its text is on, by <see cref="ListMatcher"/>, with the identity that matched each in <c>listIdentities</c>, and the known identity the text is, on a list or not, in <c>identityId</c>; matched again on every better
/// read, a low read's included: the truth is recorded, and the notice path refuses a low one), <c>enrichmentId</c>, <c>objectId</c>, and
/// <c>low</c> when low. A read whose value's <see cref="ModuleTier2.CalibratedKey"/> (the module's manifest names it) is false, its reader
/// not yet calibrated, is stored and searchable at its own confidence and named on its lists as any read, and its event says so
/// (<see cref="Domain.Filters.FilterEvent.UncalibratedKey"/>): no read condition alerts on it (<see cref="Domain.Filters.ReadAlerting"/>). A re-index's read is marked <c>listsQuiet</c>, on a list or not: old footage pushes no one. Its kind is a decision-67 switch like every kind: off, the reads are
/// kept and no event is.</item>
/// <item>Reads go with their object, and the event with its age, in the events purge: they follow event retention.</item>
/// </list>
/// A read's text never reaches a log line unredacted (<see cref="EnrichmentText.Redact"/>).
/// </summary>
public sealed class EnrichmentIngest : ITier2Results
{
    /// <summary>The names of the track event's data.</summary>
    public const string TextData = Domain.Filters.TextMatchCondition.DataKey, ConfidenceData = "confidence", ListsData = Domain.Filters.ListMatchCondition.DataKey,
        EnrichmentData = Domain.Filters.TextMatchCondition.ReadKey,
        ObjectData = Domain.Filters.FilterEvent.ObjectKey, LowData = Domain.Filters.FilterEvent.LowKey, ModelData = "model", ModelVersionData = "modelVersion",
        ListIdentitiesData = Domain.Filters.ListMatchCondition.IdentitiesKey, ListsQuietData = Domain.Filters.ListMatchCondition.QuietKey,
        UncalibratedData = Domain.Filters.FilterEvent.UncalibratedKey, IdentityData = Domain.Filters.IdentityMatchCondition.DataKey;

    private readonly ModuleManifest _module;
    private readonly ModuleTier2 _tier2;
    private readonly EnrichmentStore _enrichments;
    private readonly EnrichmentCropStore _crops;
    private readonly ObjectStore _objects;
    private readonly EventStore _events;
    private readonly OpenEvents _open;
    private readonly SettingsStore? _settings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Lock _eventGate = new();
    private readonly Dictionary<string, CameraEventRecording> _recording = new(StringComparer.Ordinal);

    /// <param name="module">A module whose manifest declares tier-2 work.</param>
    public EnrichmentIngest(ModuleManifest module, EnrichmentStore enrichments, EnrichmentCropStore crops, ObjectStore objects, EventStore events, OpenEvents open,
        SettingsStore? settings, TimeProvider time, ILoggerFactory loggers)
    {
        _module = module ?? throw new ArgumentNullException(nameof(module));
        _tier2 = module.Tier2 ?? throw new ArgumentException("The module declares no tier-2 work.", nameof(module));
        _enrichments = enrichments ?? throw new ArgumentNullException(nameof(enrichments));
        _crops = crops ?? throw new ArgumentNullException(nameof(crops));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _settings = settings;
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = (loggers ?? throw new ArgumentNullException(nameof(loggers))).CreateLogger(ControlLog.AiCategory);
    }

    public string ModuleId => _module.Id;

    /// <summary>The module's lists a read is matched against; null: no read is on a list.</summary>
    public ListStore? Lists { get; init; }

    /// <summary>The module's known identities a read with a text is matched against, on a list or not; null: no read names one.</summary>
    public IdentityStore? Identities { get; init; }

    /// <summary>
    /// The static places a module with <see cref="ModuleTier2.StaticPlaces"/> learns from its reads (plates precision, stage 1); null: none
    /// are learned. Each read of a done job read from the main stream teaches its crop window: one that fitted a format blocks its place for
    /// good, and the job's chosen read, when it fitted none, is a sighting of its track there.
    /// </summary>
    public StaticPlaceStore? Places { get; init; }

    /// <summary>The event's message: a read's text is in its data, never in a message.</summary>
    public string Message => $"{_module.Name}: read";

    /// <summary>
    /// The id of an object's event of a module: the object's start prefix and a digest of the module and object ids, so a later pass finds
    /// the same event.
    /// </summary>
    public static string EventIdOf(string moduleId, string objectId)
    {
        ArgumentException.ThrowIfNullOrEmpty(moduleId);
        ArgumentException.ThrowIfNullOrEmpty(objectId);
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(moduleId + ":" + objectId)));
        string prefix = objectId.Length >= 12 ? objectId[..12] : objectId;
        return prefix + digest[..(GlobalIds.Length - prefix.Length)];
    }

    /// <summary>
    /// The id of a job's read: the job's time prefix and a digest of the job id and the read's place in the answer, so a job tried again
    /// writes the same rows and crops, never a second copy.
    /// </summary>
    public static string ReadIdOf(string jobId, int index)
    {
        ArgumentException.ThrowIfNullOrEmpty(jobId);
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{jobId}:{index}"))));
        string prefix = jobId.Length >= 12 ? jobId[..12] : jobId;
        return prefix + digest[..(GlobalIds.Length - prefix.Length)];
    }

    public void Accept(Tier2QueuedJob job, Wire.Tier2Reply reply)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(reply);
        if (job.ObjectId is not { } objectId || _objects.Find(objectId) is not { } row)
        {
            // Purged while the job ran: nothing of it is kept.
            return;
        }

        double least = Tier2Enqueuer.LeastConfidence(_tier2, _settings?.Resolve(row.CameraId).Settings ?? BuiltInDefaults.Settings);
        List<(Wire.Enrichment Wire, string? Text, string Value, bool Low)> reads = [];
        foreach (Wire.Enrichment read in reply.Enrichments)
        {
            if (read.Kind == _tier2.Kind && Parse(read.ValueJson, read.Confidence < least) is { } parsed)
            {
                reads.Add((read, parsed.Text, parsed.Value, parsed.Low));
            }
        }

        if (reads.Count == 0)
        {
            return;
        }

        // The job's consensus read when it sent one (the most frames, a tie to the later). Without one (a module that pools nothing, a CTC
        // reader's vote, a pooled read that was junk) the surest read leads, as before the consensus.
        int[] frames = [.. reads.Select(read => _tier2.ConsensusOf(read.Value))];
        int best = 0;
        for (int i = 1; i < reads.Count; i++)
        {
            if (frames.Any(count => count > 0) ? frames[i] >= frames[best] && frames[i] > 0 : reads[i].Wire.Confidence > reads[best].Wire.Confidence)
            {
                best = i;
            }
        }

        // Reads of one picture (the plates' vote and its consensus) share one crop file: a job stores each picture once, with the context
        // beside it when the read the event names is one of them.
        int[] owner = [.. Enumerable.Range(0, reads.Count).Select(i => Enumerable.Range(0, i + 1).First(j => SamePicture(reads[j].Wire, reads[i].Wire)))];
        var rows = new List<Enrichment>(reads.Count);
        try
        {
            var written = new Dictionary<int, string?>();
            for (int i = 0; i < reads.Count; i++)
            {
                (Wire.Enrichment read, string? text, string value, _) = reads[i];
                string id = ReadIdOf(job.Id, i);
                if (!written.TryGetValue(owner[i], out string? crop))
                {
                    bool context = owner[i] == owner[best];
                    crop = read.CropJpeg.IsEmpty
                        ? null
                        : _crops.Write(_module.Id, row.CameraId, row.Start, id, read.CropJpeg.Span, context ? reads[best].Wire.ContextJpeg.Span : default);
                    written[owner[i]] = crop;
                }

                rows.Add(new Enrichment(id, objectId, _module.Id, _tier2.Kind, Tier2Tracks.Source, read.Model, read.ModelVersion, value,
                    read.Confidence, text is null ? null : EnrichmentText.Fold(text), crop,
                    read.AtUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(read.AtUnixMs) : null, _time.GetUtcNow(),
                    EnrichmentWindows.Of(read.CropWindow, owner[i] == owner[best] ? reads[best].Wire.ContextWindow : null).Text));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _crops.Delete([.. rows.Select(each => each.CropRef).OfType<string>().Distinct()]);
            ControlLog.EnrichmentNotStored(_logger, _module.Id, row.CameraId, error.GetType().Name);
            throw;
        }

        if (!StoreRows(job, objectId, rows))
        {
            return;
        }

        try
        {
            Learn(row, objectId, reply.StreamRead, reads.Select(read => read.Wire).ToList(), best);
        }
        catch (Microsoft.Data.Sqlite.SqliteException error)
        {
            // The reads are stored: a place not learned from this job is learned from the next ones.
            ControlLog.StaticPlacesNotLearned(_logger, error.GetType().Name);
        }
        Enrichment chosen = rows[best];
        bool low = reads[best].Low;
        if (_logger.IsEnabled(LogLevel.Information))
        {
            string redacted = reads[best].Text is { } text ? EnrichmentText.Redact(text) : "-";
            ControlLog.EnrichmentRead(_logger, _module.Id, redacted, row.CameraId, chosen.Confidence ?? 0, low ? " (low)" : string.Empty);
        }

        // A read of a detection found later is as old as it is: its event says so too, and tells no one and keeps no footage.
        BoxEvent? track = row.EventId is { } eventId ? _events.Find(eventId) : null;
        bool foundLater = FoundLater.Of(track?.Data);

        // A read of a track kept late (reported only as it ended) is kept as the track is: its footage as any event's, its list matches as any read's, but it
        // tells no one and takes no critical urgency, as its track does not.
        bool lateKept = LateKept.Of(track?.Data);
        Event(row, chosen, reads[best].Text, low, reindex: Tier2Classes.IsBackfill(job.Klass), Uncalibrated(reads[best].Value), frames[best], foundLater, lateKept);
    }

    /// <summary>
    /// What a job's reads teach the camera's static places (<see cref="StaticPlaces"/>): every read that fitted a format blocks the place
    /// of its crop window first, then the chosen read (<paramref name="best"/>), when it fitted none, is the track's sighting of its place.
    /// A read of the sub stream teaches nothing: its fractions are of another picture. A sighting carries the vehicle's box at its moment, so a
    /// car parked in one spot never teaches a place however many tracks its stay splits into.
    /// </summary>
    private void Learn(ObjectRow row, string objectId, string streamRead, List<Wire.Enrichment> reads, int best)
    {
        if (Places is null || !_tier2.StaticPlaces)
        {
            return;
        }

        foreach (Wire.Enrichment read in reads)
        {
            if (StaticPlaces.Of(Fitted(read.ValueJson), streamRead, read.CropWindow) == StaticLesson.Block)
            {
                Places.Blocked(_module.Id, row.CameraId, StaticPlaces.Box(read.CropWindow)!.Value, MomentOf(read));
            }
        }

        Wire.Enrichment chosen = reads[best];
        if (StaticPlaces.Of(Fitted(chosen.ValueJson), streamRead, chosen.CropWindow) == StaticLesson.Sight)
        {
            DateTimeOffset at = MomentOf(chosen);
            Places.Sighted(_module.Id, row.CameraId, StaticPlaces.Box(chosen.CropWindow)!.Value, objectId, at, StaticPlaces.ObjectBoxAt(row.BoxPath, row.Start, at));
        }
    }

    /// <summary>
    /// Whether a read counts as fitted for the learned places: it fitted a format and the module is sure of it. An unsure read (a plate
    /// only its levelled read fitted) is no proof of a real plate, so it neither blocks nor un-learns a place, and is sighted as on-screen
    /// text would be.
    /// </summary>
    private bool Fitted(string value) => !_tier2.Unfitted(value) && !_tier2.Unsure(value);

    /// <summary>A read's moment, or now for a read without one.</summary>
    private DateTimeOffset MomentOf(Wire.Enrichment read) => read.AtUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(read.AtUnixMs) : _time.GetUtcNow();

    /// <summary>Whether two reads of a job show one picture: the same moment and the same crop.</summary>
    private static bool SamePicture(Wire.Enrichment one, Wire.Enrichment other) =>
        one.AtUnixMs == other.AtUnixMs && one.CropJpeg.Span.SequenceEqual(other.CropJpeg.Span) && one.CropWindow.SequenceEqual(other.CropWindow);

    /// <summary>Whether a read's value says its reader is not calibrated: the module's <see cref="ModuleTier2.CalibratedKey"/> is false in it.</summary>
    private bool Uncalibrated(string value) =>
        _tier2.CalibratedKey is { } key && JsonNode.Parse(value) is JsonObject read && read[key] is JsonValue flag && flag.TryGetValue(out bool calibrated) && !calibrated;

    /// <summary>Writes the rows: added, or for a re-index the object's reads replaced. False when the object is gone (its crops went with it).</summary>
    private bool StoreRows(Tier2QueuedJob job, string objectId, List<Enrichment> rows)
    {
        if (Tier2Classes.IsBackfill(job.Klass))
        {
            IReadOnlyList<string> gone = _enrichments.Replace(objectId, _module.Id, _tier2.Kind, rows);
            _crops.Delete(gone);
            return _objects.Find(objectId) is not null;
        }

        // One transaction, rows already there left as they are: a job tried again stores nothing twice. The object gone: its crops go.
        return _enrichments.AddAll(rows);
    }

    /// <summary>
    /// Makes the track's event, or rewrites it when this read is better than the one it holds: the read and the write under one lock, so
    /// of two answers at once the better one stays. A re-index (<paramref name="reindex"/>) always rewrites it, since the read it named
    /// is gone, and it is marked quiet: a re-read of old footage alerts nobody, and is no live change of the journal. Better is, for a module that pools its frames,
    /// a consensus read over a read that is none (never the other way); of two consensus reads, one that is not low (sure, and of a format)
    /// over a low one, then the one of more frames (<paramref name="frames"/>), a tie to the later. So a smaller, lower or unknown-format
    /// consensus never replaces a better one. Without consensus reads, the surer read.
    /// </summary>
    private void Event(ObjectRow row, Enrichment read, string? text, bool low, bool reindex, bool uncalibrated, int frames, bool foundLater, bool lateKept)
    {
        lock (_eventGate)
        {
            EventLocked(row, read, text, low, reindex, uncalibrated, frames, foundLater, lateKept);
        }
    }

    /// <summary>How many frames the read an event names pooled (0 for none, or a read gone).</summary>
    private int HeldFrames(BoxEvent held, string objectId) =>
        _tier2.ConsensusKey is null || !held.Data.TryGetValue(EnrichmentData, out string? id)
            ? 0
            : _enrichments.ForObject(objectId, _module.Id).FirstOrDefault(each => each.Id == id) is { } read ? _tier2.ConsensusOf(read.Value) : 0;

    private void EventLocked(ObjectRow row, Enrichment read, string? text, bool low, bool reindex, bool uncalibrated, int frames, bool foundLater, bool lateKept)
    {
        (string source, string kind) = _tier2.EventParts;
        if (!Records(row.CameraId, source, kind))
        {
            return;
        }

        // Whose it is, first: a list's wildcard never takes the read of one whose very plate is known, on that list, another or none.
        IReadOnlyList<ListEntry> entries = text is not null && Lists is not null ? Lists.Entries(_module.Id) : [];
        bool names = _module.Identities is not null && Identities is not null;
        IReadOnlyList<string> whose = ListMatcher.Whose(text, text is not null && names ? Identities!.TextsOf(_module) : entries.Select(entry => (entry.IdentityId, entry.Text)));
        IReadOnlyList<ListMatch> matched = ListMatcher.Match(whose, entries);
        string? known = names && whose is [var first, ..] ? first : null;
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ConfidenceData] = (read.Confidence ?? 0).ToString("0.000", CultureInfo.InvariantCulture),
            [ListsData] = JsonSerializer.Serialize(matched.Select(match => match.ListId)),
            [EnrichmentData] = read.Id,
            [ObjectData] = row.Id,
            [ModelData] = read.Model,
            [ModelVersionData] = read.ModelVersion,
        };
        if (text is not null)
        {
            data[TextData] = text;
        }

        if (matched.Count > 0)
        {
            data[ListIdentitiesData] = JsonSerializer.Serialize(matched.ToDictionary(match => match.ListId, match => match.IdentityId, StringComparer.Ordinal));
        }

        if (known is not null)
        {
            // The id alone: what tells of it reads the name of the moment, so a rename is followed and a deleted one is not named.
            data[IdentityData] = known;
        }

        if (reindex || foundLater)
        {
            // Whoever's it is, and no one's too: a filter may ask for the text itself.
            data[ListsQuietData] = "true";
        }

        if (foundLater)
        {
            data[FoundLater.Data] = FoundLater.Yes;
        }

        if (lateKept)
        {
            // Not quiet: the lists' footage keeping applies as to any read; the mark alone keeps it from notices and critical urgency.
            data[LateKept.Data] = LateKept.Yes;
        }

        if (low)
        {
            data[LowData] = "true";
        }

        if (uncalibrated)
        {
            data[UncalibratedData] = "true";
        }

        string id = EventIdOf(_module.Id, row.Id);
        DateTimeOffset end = row.End ?? (read.At is { } at && at > row.Start ? at : row.Start);
        var made = new BoxEvent(id, source, kind, row.CameraId, EventSeverity.Info, row.Start, end, Message, data);
        if (_events.Find(id) is not { } held)
        {
            _open.Record(made, past: reindex);
            return;
        }

        double heldConfidence = held.Data.TryGetValue(ConfidenceData, out string? value)
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : 0;
        int heldFrames = reindex ? 0 : HeldFrames(held, row.Id);
        bool heldLow = held.Data.GetValueOrDefault(LowData) == "true";
        bool better = frames > 0 || heldFrames > 0
            ? frames > 0 && (heldFrames == 0 || (!low, frames).CompareTo((!heldLow, heldFrames)) >= 0)
            : (read.Confidence ?? 0) > heldConfidence;
        if (reindex || better)
        {
            // The better text is matched again: its lists replace the held ones.
            _open.Revise(held, made with { EndUtc = held.EndUtc is { } heldEnd && heldEnd > end ? heldEnd : end }, past: reindex);
        }
    }

    private bool Records(string camera, string source, string kind)
    {
        lock (_gate)
        {
            if (!_recording.TryGetValue(camera, out CameraEventRecording? recording))
            {
                recording = new CameraEventRecording(_settings, camera, _logger);
                _recording[camera] = recording;
            }

            return recording.Records(source, kind);
        }
    }

    /// <summary>
    /// The read's value as stored: the module's JSON with <c>low</c> set and, for a module with text, its text normalized. Null when it is
    /// not a JSON object, or a module with text sent none.
    /// </summary>
    private (string? Text, string Value, bool Low)? Parse(string valueJson, bool low)
    {
        JsonObject value;
        try
        {
            if (JsonNode.Parse(string.IsNullOrEmpty(valueJson) ? "{}" : valueJson) is not JsonObject parsed)
            {
                return null;
            }

            value = parsed;
        }
        catch (JsonException)
        {
            return null;
        }

        string? text = null;
        if (_tier2.Text)
        {
            text = EnrichmentText.Normalize(value["text"] is JsonValue raw && raw.TryGetValue(out string? s) ? s : null);
            if (text.Length == 0)
            {
                return null;
            }

            value["text"] = text;
        }

        // A read that fitted no format, or one the module is not sure of, is low at its own confidence: it is kept and searchable, and never alerts.
        low |= _tier2.Unfitted(value) || _tier2.Unsure(value);
        value["low"] = low;
        return (text, value.ToJsonString(), low);
    }
}
