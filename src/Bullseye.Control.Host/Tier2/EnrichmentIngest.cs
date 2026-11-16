using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
/// The reads of a module's done tier-2 job, by what its manifest declares (<see cref="ModuleTier2"/>; licence plates in 1f: D11, D12, Q4,
/// Q5), so the core names no module:
/// <list type="bullet">
/// <item>Each read of the module's kind is one <c>enrichments</c> row of the module: its model and version, and <c>low</c> in its value
/// when below the module's confidence setting (kept, never alerts). With <see cref="ModuleTier2.Text"/>, its <c>text</c> is normalized
/// and its folded form is the search key (<see cref="EnrichmentText"/>). Its crop is a file of the crop store; the job's best read also
/// keeps its context picture beside it. A re-index job replaces the object's reads (D15).</item>
/// <item>The track has one event of the module's <see cref="ModuleTier2.Event"/>, made by its first read and rewritten when a later pass
/// reads better (higher confidence). For a module that pools its frames (<see cref="ModuleTier2.ConsensusKey"/>) the event takes a job's
/// consensus read over its surer voted one, which is kept as the raw record and drives nothing, and a later consensus is the better read
/// unless it is of one frame and the held one of more. Its data is the read's <c>text</c> (with text), <c>confidence</c>, <c>lists</c> (the lists of the module
/// its text is on, by <see cref="ListMatcher"/>, with the identity that matched each in <c>listIdentities</c>; matched again on every better
/// read, a low read's included: the truth is recorded, and the notice path refuses a low one), <c>enrichmentId</c>, <c>objectId</c>, and
/// <c>low</c> when low. A read whose value's <see cref="ModuleTier2.CalibratedKey"/> (the module's manifest names it) is false, its reader
/// not yet calibrated, is stored and searchable at its own confidence and named on its lists as any read, and its event says so
/// (<see cref="Domain.Filters.FilterEvent.UncalibratedKey"/>): no read condition alerts on it (<see cref="Domain.Filters.ReadAlerting"/>). A re-index's lists are marked <c>listsQuiet</c>: old footage pushes no one. Its kind is a decision-67 switch like every kind: off, the reads are
/// kept and no event is.</item>
/// <item>Reads go with their object, and the event with its age, in the events purge: they follow event retention (Q5).</item>
/// </list>
/// A read's text never reaches a log line unredacted (<see cref="EnrichmentText.Redact"/>).
/// </summary>
public sealed class EnrichmentIngest : ITier2Results
{
    /// <summary>The names of the track event's data.</summary>
    public const string TextData = Domain.Filters.TextMatchCondition.DataKey, ConfidenceData = "confidence", ListsData = Domain.Filters.ListMatchCondition.DataKey,
        EnrichmentData = Domain.Filters.TextMatchCondition.ReadKey,
        ObjectData = Domain.Filters.FilterEvent.ObjectKey, LowData = "low", ModelData = "model", ModelVersionData = "modelVersion",
        ListIdentitiesData = Domain.Filters.ListMatchCondition.IdentitiesKey, ListsQuietData = Domain.Filters.ListMatchCondition.QuietKey,
        UncalibratedData = Domain.Filters.FilterEvent.UncalibratedKey;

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

    /// <summary>The module's lists a read is matched against (1f Task 14); null: no read is on a list.</summary>
    public ListStore? Lists { get; init; }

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
        List<(Wire.Enrichment Wire, string? Text, string Value)> reads = [];
        foreach (Wire.Enrichment read in reply.Enrichments)
        {
            if (read.Kind == _tier2.Kind && Parse(read.ValueJson, read.Confidence < least) is { } parsed)
            {
                reads.Add((read, parsed.Text, parsed.Value));
            }
        }

        if (reads.Count == 0)
        {
            return;
        }

        // The job's consensus read when it sent one (the most frames, a tie to the later), else its surest.
        int[] frames = [.. reads.Select(read => _tier2.ConsensusOf(read.Value))];
        int best = 0;
        for (int i = 1; i < reads.Count; i++)
        {
            if (frames.Any(count => count > 0) ? frames[i] >= frames[best] && frames[i] > 0 : reads[i].Wire.Confidence > reads[best].Wire.Confidence)
            {
                best = i;
            }
        }

        var rows = new List<Enrichment>(reads.Count);
        try
        {
            for (int i = 0; i < reads.Count; i++)
            {
                (Wire.Enrichment read, string? text, string value) = reads[i];
                string id = ReadIdOf(job.Id, i);
                string? crop = read.CropJpeg.IsEmpty
                    ? null
                    : _crops.Write(_module.Id, row.CameraId, row.Start, id, read.CropJpeg.Span, i == best ? read.ContextJpeg.Span : default);
                rows.Add(new Enrichment(id, objectId, _module.Id, _tier2.Kind, Tier2Tracks.Source, read.Model, read.ModelVersion, value,
                    read.Confidence, text is null ? null : EnrichmentText.Fold(text), crop,
                    read.AtUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(read.AtUnixMs) : null, _time.GetUtcNow(),
                    EnrichmentWindows.Of(read.CropWindow, i == best ? read.ContextWindow : null).Text));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _crops.Delete([.. rows.Select(each => each.CropRef).OfType<string>()]);
            ControlLog.EnrichmentNotStored(_logger, _module.Id, row.CameraId, error.GetType().Name);
            throw;
        }

        if (!StoreRows(job, objectId, rows))
        {
            return;
        }

        Enrichment chosen = rows[best];
        bool low = chosen.Confidence < least;
        if (_logger.IsEnabled(LogLevel.Information))
        {
            string redacted = reads[best].Text is { } text ? EnrichmentText.Redact(text) : "-";
            ControlLog.EnrichmentRead(_logger, _module.Id, redacted, row.CameraId, chosen.Confidence ?? 0, low ? " (low)" : string.Empty);
        }

        Event(row, chosen, reads[best].Text, low, reindex: job.Klass == Tier2Classes.Reindex, Uncalibrated(reads[best].Value), frames[best]);
    }

    /// <summary>Whether a read's value says its reader is not calibrated: the module's <see cref="ModuleTier2.CalibratedKey"/> is false in it.</summary>
    private bool Uncalibrated(string value) =>
        _tier2.CalibratedKey is { } key && JsonNode.Parse(value) is JsonObject read && read[key] is JsonValue flag && flag.TryGetValue(out bool calibrated) && !calibrated;

    /// <summary>Writes the rows: added, or for a re-index the object's reads replaced. False when the object is gone (its crops went with it).</summary>
    private bool StoreRows(Tier2QueuedJob job, string objectId, List<Enrichment> rows)
    {
        if (job.Klass == Tier2Classes.Reindex)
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
    /// is gone, and its list matches are marked quiet: a re-read of old footage alerts nobody. Better is, for a module that pools its frames,
    /// the later consensus read (the spike's S3: the second pass pools the first window's frames with its own), unless it is of one frame
    /// (<paramref name="frames"/>) and the held one of more: a lone frame never outranks a pooled read, however sure. A consensus read is
    /// better than a read that is none and never worse; else the surer read.
    /// </summary>
    private void Event(ObjectRow row, Enrichment read, string? text, bool low, bool reindex, bool uncalibrated, int frames)
    {
        lock (_eventGate)
        {
            EventLocked(row, read, text, low, reindex, uncalibrated, frames);
        }
    }

    /// <summary>How many frames the read an event names pooled (0 for none, or a read gone).</summary>
    private int HeldFrames(BoxEvent held, string objectId) =>
        _tier2.ConsensusKey is null || !held.Data.TryGetValue(EnrichmentData, out string? id)
            ? 0
            : _enrichments.ForObject(objectId, _module.Id).FirstOrDefault(each => each.Id == id) is { } read ? _tier2.ConsensusOf(read.Value) : 0;

    private void EventLocked(ObjectRow row, Enrichment read, string? text, bool low, bool reindex, bool uncalibrated, int frames)
    {
        (string source, string kind) = _tier2.EventParts;
        if (!Records(row.CameraId, source, kind))
        {
            return;
        }

        IReadOnlyList<ListMatch> matched = text is not null && Lists is not null ? ListMatcher.Match(text, Lists.Entries(_module.Id)) : [];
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
            if (reindex)
            {
                data[ListsQuietData] = "true";
            }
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
            _open.Record(made);
            return;
        }

        double heldConfidence = held.Data.TryGetValue(ConfidenceData, out string? value)
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : 0;
        int heldFrames = reindex ? 0 : HeldFrames(held, row.Id);
        bool better = frames > 0 || heldFrames > 0 ? frames > 0 && !(frames == 1 && heldFrames > 1) : (read.Confidence ?? 0) > heldConfidence;
        if (reindex || better)
        {
            // The better text is matched again: its lists replace the held ones.
            _open.Revise(held, made with { EndUtc = held.EndUtc is { } heldEnd && heldEnd > end ? heldEnd : end });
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
    private (string? Text, string Value)? Parse(string valueJson, bool low)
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

        value["low"] = low;
        return (text, value.ToJsonString());
    }
}
