using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>
/// Smart search's answers for a track (1g Task 6, D3, D4), through <see cref="ITier2Results"/> like the plate reads.
/// <para>
/// <b>What a job's answer holds</b> (the wire as Task 3 shaped it; the family is Task 4's): one <c>Enrichment</c> per crop the family kept
/// (the job's best k ≤ 3), of the module's tier-2 kind (<c>appearance</c>), with
/// <list type="bullet">
/// <item><c>vector</c>, <c>vector_model</c>, <c>vector_model_version</c>: the crop's own unit vector, never averaged with another's;</item>
/// <item><c>at_unix_ms</c>: the crop's moment on the sub stream's timeline;</item>
/// <item><c>model</c>, <c>model_version</c>: what made its attributes (the image model itself for zero-shot attributes);</item>
/// <item><c>value_json</c>: <c>{"attributes":{"&lt;attribute&gt;":{"&lt;value&gt;":&lt;probability&gt;, ...}, ...}}</c>, the crop's
/// probabilities;</item>
/// <item><c>confidence</c>: how good a crop it is; the job's best <see cref="CropsPerJob"/> by it are kept.</item>
/// </list>
/// The ingest takes the highest probability of each value over the crops itself, so it holds whether or not the family reduced them.
/// </para>
/// <para>
/// <b>What a job stores</b>:
/// <list type="bullet">
/// <item>one <c>embeddings</c> row per crop (owner <c>object</c>, kind <c>image</c>), dated by the crop's moment, never by when it was
/// stored (the module's vector-days setting sweeps by it); with up to 3 per job a track holds up to 12, and the index scores it by its best;</item>
/// <item>one <c>enrichments</c> row per value at or above <see cref="Floor"/> that the vocabulary names for the object's label, kind
/// <see cref="AttributeKind"/>, search key <c>&lt;attribute&gt;:&lt;value&gt;</c>, at its best crop's probability and moment, with that crop's model
/// and version.</item>
/// </list>
/// Ids are digests of the job and the crop or value, so a job tried again writes nothing twice. A re-index replaces the object's rows and
/// vectors of the module (1f D15), the direction made again from the path.
/// </para>
/// <para>
/// <b>The direction</b> is written once, when the track ends (<see cref="ITrackListener"/>, off the ingest's lock), from its paths
/// (<see cref="Direction"/>): model <see cref="DirectionModel"/>, version <see cref="DirectionModelVersion"/>, probability 1, source <see cref="Tier2Tracks.TrackSource"/> (no job's answer, so it never stands in for one at the track's end).
/// </para>
/// <para>
/// <b>The appearance event</b> (D4): one per track, <see cref="EnrichmentIngest.EventIdOf"/>, made from all of the object's attribute rows:
/// the best value of each attribute at or above the camera's value of the module's confidence setting (its tier-2 <c>minConfidence</c>). Its data: <see cref="ObjectData"/>,
/// <see cref="LabelData"/>, <see cref="AttributesData"/> (a JSON object of attribute to value), <see cref="AttributeConfidencesData"/> (each
/// value's probability, what a filter's least confidence reads in memory), <see cref="EnrichmentsData"/> (a JSON array of
/// the rows named) and <see cref="ConfidenceData"/> (the surest model value's). It is rewritten whenever what it names changes. No value
/// at the bar and no crop vector: no event, so no card that says nothing (a track with vectors has one, for a sentence to match); one made already is emptied (a re-index that found nothing), so it never names a
/// row that is gone. Its kind is a decision-67 switch like every kind.
/// </para>
/// <para>
/// <b>A scene job</b> (no object; 1g Task 7, D7, D8), queued by the <see cref="SceneScheduler"/>: its one <see cref="SceneKind"/>
/// enrichment's vector makes a scene row in <see cref="Scenes"/>, or extends the camera's latest scene of the same model and version
/// when the two are the same still picture by the model's <see cref="SceneExtendOf"/>. <see cref="SceneChanged"/> is told each scene
/// added or extended.
/// </para>
/// </summary>
public sealed class AppearanceIngest : BackgroundService, ITier2Results, ITrackListener
{
    /// <summary>The tier-2 kind whose answers this ingest stores: a module whose manifest's <c>tier2.kind</c> is it gets this ingest.</summary>
    public const string Tier2Kind = "appearance";

    /// <summary>The kind of the attribute rows (D3).</summary>
    public const string AttributeKind = "attribute";

    /// <summary>The kind of the crops' vectors.</summary>
    public const string VectorKind = SceneStore.VectorKind;

    /// <summary>The most crops of one job kept (k, Task 1).</summary>
    public const int CropsPerJob = 3;

    /// <summary>The least probability of a value kept (Task 1); a value below the camera's min confidence is kept but names nothing.</summary>
    public const double Floor = 0.2;

    /// <summary>The direction's maker: the box path, not a model.</summary>
    public const string DirectionModel = "box_path", DirectionModelVersion = "1";

    /// <summary>The names of the appearance event's data: those the filters' <c>attribute</c> condition reads are its own (1g Task 9).</summary>
    public const string ObjectData = EnrichmentIngest.ObjectData, LabelData = "label", AttributesData = AttributeCondition.DataKey,
        AttributeConfidencesData = AttributeCondition.ConfidencesKey, EnrichmentsData = AttributeCondition.RowsKey, ConfidenceData = EnrichmentIngest.ConfidenceData;

    /// <summary>The kind of a scene job's one enrichment: the whole frame's vector, value <c>{}</c>.</summary>
    public const string SceneKind = "scene";

    private const string OwnerKind = "object";

    private const string SceneOwnerKind = "scene";

    private readonly ModuleManifest _module;
    private readonly ModuleTier2 _tier2;
    private readonly EnrichmentStore _enrichments;
    private readonly ObjectStore _objects;
    private readonly EventStore _events;
    private readonly OpenEvents _open;
    private readonly SettingsStore? _settings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Lock _eventGate = new();
    private readonly Dictionary<string, CameraEventRecording> _recording = new(StringComparer.Ordinal);
    private readonly Channel<ObjectRow> _ended = Channel.CreateUnbounded<ObjectRow>(new UnboundedChannelOptions { SingleReader = true });

    /// <param name="module">Smart search's manifest: a module whose manifest declares tier-2 work.</param>
    public AppearanceIngest(ModuleManifest module, EnrichmentStore enrichments, ObjectStore objects, EventStore events,
        OpenEvents open, SettingsStore? settings, TimeProvider time, ILoggerFactory loggers)
    {
        _module = module ?? throw new ArgumentNullException(nameof(module));
        _tier2 = module.Tier2 ?? throw new ArgumentException("The module declares no tier-2 work.", nameof(module));
        _enrichments = enrichments ?? throw new ArgumentNullException(nameof(enrichments));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _settings = settings;
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = (loggers ?? throw new ArgumentNullException(nameof(loggers))).CreateLogger(ControlLog.AiCategory);
    }

    public string ModuleId => _module.Id;

    /// <summary>The module's figure of the scenes extended (a counter, its manifest's metrics), read by the AI load.</summary>
    public const string ScenesExtendedFigure = "scenes_extended";

    private long _scenesExtended;

    /// <summary>The scenes a still picture extended since the start: the running total of <see cref="ScenesExtendedFigure"/>.</summary>
    public long ScenesExtended => Interlocked.Read(ref _scenesExtended);

    /// <summary>The module's reads are its attribute rows (D3), not rows of its tier-2 kind.</summary>
    public string? ReadKind => AttributeKind;

    /// <summary>
    /// An object's answer replaced its rows even when it found nothing (D18: re-index replaces); a scene moment's only when it held a
    /// scene vector. Either is let go, and counted unchanged, when made with masks the camera no longer has.
    /// </summary>
    public bool ReadAgain(Tier2QueuedJob job, Wire.Tier2Reply reply)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(reply);
        if (MaskRevision?.Invoke(job.CameraId) is { } current && current != reply.MaskRevision)
        {
            return false;
        }

        return job.ObjectId is not null || SceneRead(reply) is not null;
    }

    /// <summary>A scene job's one scene enrichment with a vector; null when the answer holds none.</summary>
    private static Wire.Enrichment? SceneRead(Wire.Tier2Reply reply) =>
        reply.Enrichments.FirstOrDefault(read => read.Kind == SceneKind && read.Vector.Count > 0 && read.VectorModel.Length > 0);

    /// <summary>Whether the module is on for a camera, by camera and module id (the enqueuer's word). Without it, the module's switch alone.</summary>
    public Func<string, string, bool>? ModuleOn { get; init; }

    /// <summary>The vector index the crops' vectors are read into once stored (D12); none when null.</summary>
    public VectorSearch? Index { get; init; }

    /// <summary>Where the module's scenes are stored (D7, D9). Without it, a scene job's answer is let go.</summary>
    public SceneStore? Scenes { get; init; }

    /// <summary>Where the camera's last scene's vector is read, for D8's extend-or-new. Without it, a scene never extends.</summary>
    public EmbeddingStore? Embeddings { get; init; }

    /// <summary>What made each scene job (the scene scheduler's word); a job it does not know is stored as an interval scene.</summary>
    public SceneJobOrigins? SceneOrigins { get; init; }

    /// <summary>
    /// The cosine at or above which a new scene extends the camera's last one, by image model and version: the model catalogue's
    /// <c>sceneExtend</c> (D8, amended). Null for a model it gives none: such scenes never extend.
    /// </summary>
    public Func<string, string, double?>? SceneExtendOf { get; init; }

    /// <summary>
    /// The camera's privacy masks' revision now, by camera (1g Task 11). An answer whose frames were masked with another (its reply's
    /// <c>mask_revision</c>; the masks changed while the job ran) is let go: what a mask drawn later removes is never written after it.
    /// Without it, every answer is taken.
    /// </summary>
    public Func<string, string>? MaskRevision { get; init; }

    /// <summary>
    /// Told the id of every scene added or extended, after it is written (so the vector index can take it in, Task 8). Must be quick and
    /// must not throw.
    /// </summary>
    public Action<string>? SceneChanged { get; init; }

    /// <summary>
    /// Raised with the camera and the mask revision of every object answer stored (1g Task 11), so the mask change handling can tell an
    /// object made with masks it has not handled. Must be quick and must not throw.
    /// </summary>
    public event Action<string, string>? ObjectAnswerWritten;

    /// <summary>
    /// What <see cref="SceneChanged"/> is in the host: the scene's rows read into the vector index again (D12), so a scene added, or
    /// extended over a longer span, is found across it. The scene is stored: a failure is logged, as the objects' refresh is, and never
    /// fails the job.
    /// </summary>
    public static Action<string> RefreshScene(VectorSearch? index, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        return sceneId =>
        {
            try
            {
                index?.Refresh(SceneOwnerKind, [sceneId]);
            }
#pragma warning disable CA1031 // The scene is stored: the index's failure is logged and the index catches up when it is next built.
            catch (Exception error)
#pragma warning restore CA1031
            {
                ControlLog.VectorIndexNotRefreshed(logger, error.GetType().Name);
            }
        };
    }

    /// <summary>The event's message: what it names is in its data.</summary>
    public string Message => $"{_module.Name}: seen";

    /// <summary>The id of an object's appearance event: <see cref="EnrichmentIngest.EventIdOf"/>.</summary>
    public static string EventIdOf(string moduleId, string objectId) => EnrichmentIngest.EventIdOf(moduleId, objectId);

    public void Accept(Tier2QueuedJob job, Wire.Tier2Reply reply)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(reply);
        if (MaskRevision?.Invoke(job.CameraId) is { } current && current != reply.MaskRevision)
        {
            // Made with masks the camera no longer has: the mask change has removed (or will remove) what they let through.
            ControlLog.AnswerOfOtherMasksLetGo(_logger, _module.Id, job.CameraId);
            return;
        }

        if (job.ObjectId is null)
        {
            Scene(job, reply);
            return;
        }

        if (job.ObjectId is not { } objectId || _objects.Find(objectId) is not { } row)
        {
            // Purged while the job ran: nothing of it is kept.
            return;
        }

        DateTimeOffset jobMoment = job.Moments.Count > 0 ? job.Moments[0] : job.From;
        var crops = reply.Enrichments
            .Select((read, index) => (Read: read, Index: index, At: read.AtUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(read.AtUnixMs) : jobMoment))
            .Where(crop => crop.Read.Kind == _tier2.Kind)
            .OrderByDescending(crop => crop.Read.Confidence).ThenBy(crop => crop.At).ThenBy(crop => crop.Index)
            .Take(CropsPerJob)
            .ToList();
        bool reindex = job.Klass == Tier2Classes.Reindex;
        if (crops.Count == 0 && !reindex)
        {
            // Nothing to add. A re-index still replaces: what the old model said is cleared.
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        var vectors = new List<Embedding>(crops.Count);
        var best = new Dictionary<string, (string Attribute, string Value, double P, DateTimeOffset At, string Model, string Version)>(StringComparer.Ordinal);
        for (int i = 0; i < crops.Count; i++)
        {
            (Wire.Enrichment read, _, DateTimeOffset at) = crops[i];
            if (read.Vector.Count > 0 && read.VectorModel.Length > 0)
            {
                vectors.Add(new Embedding(IdOf(job.Id, "vector:" + i.ToString(CultureInfo.InvariantCulture)), OwnerKind, objectId, _module.Id, VectorKind,
                    read.VectorModel, read.VectorModelVersion, [.. read.Vector], at));
            }

            foreach ((string attribute, string value, double p) in Probabilities(read.ValueJson))
            {
                if (p < Floor || p > 1 || attribute == Vocabulary.Direction || !Vocabulary.Knows(row.Label, attribute, value))
                {
                    continue;
                }

                string key = Vocabulary.KeyOf(attribute, value);
                if (!best.TryGetValue(key, out var held) || p > held.P)
                {
                    best[key] = (attribute, value, p, at, read.Model, read.ModelVersion);
                }
            }
        }

        List<Enrichment> rows = [.. best.OrderBy(each => each.Key, StringComparer.Ordinal).Select(each => new Enrichment(
            IdOf(job.Id, each.Key), objectId, _module.Id, AttributeKind, Tier2Tracks.Source, each.Value.Model, each.Value.Version,
            ValueOf(each.Value.Attribute, each.Value.Value), each.Value.P, each.Key, null, each.Value.At, now))];

        if (reindex && DirectionRow(row, now) is { } direction)
        {
            rows.Add(direction);
        }

        // Rows and vectors in one transaction, the object's presence checked in it: false when it went while the answer was on its way.
        if (!_enrichments.WriteAnswer(objectId, _module.Id, AttributeKind, rows, VectorKind, vectors, replace: reindex))
        {
            return;
        }

        // A re-index replaced the object's vectors: the index reads them again either way. The answer is stored: a failure here never
        // fails the job or has it tried again.
        try
        {
            Index?.Refresh(OwnerKind, [objectId]);
        }
#pragma warning disable CA1031 // see the comment above
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.VectorIndexNotRefreshed(_logger, error.GetType().Name);
        }

        if (MasksChangedSince(job.CameraId, reply, out _))
        {
            // The masks changed while this was written, after the check above: the mask change may have looked before it was there.
            Clear(objectId);
            return;
        }

        ObjectAnswerWritten?.Invoke(job.CameraId, reply.MaskRevision);

        Event(row, reindex);
    }

    /// <summary>
    /// Whether the camera's masks are no longer those the answer was made with, read again after it was written. A mask change forgets
    /// the old masks before it is handled, so a write that still reads the old revision here is seen by the handling; one that reads the
    /// new revision undoes itself, whichever comes first.
    /// </summary>
    private bool MasksChangedSince(string cameraId, Wire.Tier2Reply reply, out string current)
    {
        current = MaskRevision?.Invoke(cameraId) ?? reply.MaskRevision;
        if (current == reply.MaskRevision)
        {
            return false;
        }

        ControlLog.AnswerOfOtherMasksLetGo(_logger, _module.Id, cameraId);
        return true;
    }

    /// <summary>Deletes the camera's scenes of other masks than its current ones, written while the masks changed, and the index drops them.</summary>
    private void DropScenesOfOtherMasks(SceneStore scenes, string cameraId, string current)
    {
        IReadOnlyList<Scene> gone = scenes.DeleteOtherMasks(cameraId, current);
        if (gone.Count == 0)
        {
            return;
        }

        try
        {
            Index?.Remove(SceneOwnerKind, [.. gone.Select(scene => scene.Id)]);
        }
#pragma warning disable CA1031 // The scenes are gone: the index's failure is logged and the index catches up when it is next built.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.VectorIndexNotRefreshed(_logger, error.GetType().Name);
        }
    }

    /// <summary>
    /// Deletes the object's rows and vectors of the module, the index drops them, and its appearance event is emptied, so it names
    /// nothing that is gone (1g Task 11: the object lay under a mask drawn later). False when the object is gone.
    /// </summary>
    public bool Clear(string objectId)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        if (_objects.Find(objectId) is not { } row || !_enrichments.WriteAnswer(objectId, _module.Id, AttributeKind, [], VectorKind, [], replace: true))
        {
            return false;
        }

        try
        {
            Index?.Remove(OwnerKind, [objectId]);
        }
#pragma warning disable CA1031 // The rows are gone: the index's failure is logged and the index catches up when it is next built.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.VectorIndexNotRefreshed(_logger, error.GetType().Name);
        }

        Event(row, reindex: true, clearing: true);
        return true;
    }

    /// <summary>
    /// A walked moment's answer was written (D18): the camera's interval scenes made before the job was queued (before its run started)
    /// that start in the moment's slot, [moment, moment + interval) and before the camera's newest scene then (its live moment), go with
    /// their vectors, and the index drops them. Scenes of events,
    /// motion or a picture change stay, with their event links.
    /// </summary>
    private void ReplaceWalked(SceneStore scenes, Tier2QueuedJob job)
    {
        if (job.Moments.Count == 0 || IntervalOf(job.CameraId) is not { } interval || interval <= TimeSpan.Zero)
        {
            return;
        }

        // The slot ends at the camera's live moment as it was when the run started (its newest scene then): the walk stopped before it,
        // and a live scene the slot would reach is never taken.
        DateTimeOffset moment = job.Moments[0];
        DateTimeOffset end = moment + interval;
        if (scenes.NewestStart(job.CameraId, job.Enqueued) is { } live && live < end)
        {
            end = live;
        }

        if (end <= moment)
        {
            return;
        }

        IReadOnlyList<string> gone = scenes.DeleteIntervalScenesIn(job.CameraId, moment, end, job.Enqueued);
        if (gone.Count == 0)
        {
            return;
        }

        try
        {
            Index?.Remove(SceneOwnerKind, gone);
        }
#pragma warning disable CA1031 // The scenes are gone: the index's failure is logged and the index catches up when it is next built.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.VectorIndexNotRefreshed(_logger, error.GetType().Name);
        }
    }

    /// <summary>The camera's settings, as the module reads them.</summary>
    private EffectiveSettings SettingsOf(string cameraId) => _settings?.Resolve(cameraId).Settings ?? BuiltInDefaults.Settings;

    /// <summary>The module's scene interval on the camera; null for a module without scenes.</summary>
    private TimeSpan? IntervalOf(string cameraId) =>
        _module.Scenes is { } block ? SceneScheduler.IntervalOf(block, SettingsOf(cameraId)) : null;

    /// <summary>
    /// A scene job's answer (D7, D8): its one <see cref="SceneKind"/> enrichment, the whole frame's vector. For an interval or change
    /// scene only (an event's or a motion episode's is always its own row), when the camera's latest scene at or before the moment, of
    /// the same model and version, ended no longer ago than the module's reach (<see cref="SceneScheduler.ExtendReachOf"/>: never across a
    /// gap that was not read) and has a vector whose cosine with it reaches the model's <see cref="SceneExtendOf"/>, that scene's end moves
    /// to this moment and nothing else is written; otherwise a new scene and its vector are written, with what made the job, the job's
    /// wall time and the revision of the masks its frame was masked with (the reply's); a scene of other masks is never extended. The
    /// scene's id is a digest of the job's, so a job tried again writes nothing twice.
    /// <para>
    /// A walked moment of a re-index (D18) extends only an interval scene its own run made (made after the job was queued), so it never
    /// reaches into a slot still to be read; once written, it replaces the slot's older interval scenes (<see cref="ReplaceWalked"/>).
    /// </para>
    /// </summary>
    private void Scene(Tier2QueuedJob job, Wire.Tier2Reply reply)
    {
        if (Scenes is not { } scenes || SceneRead(reply) is not { } read)
        {
            return;
        }

        bool walked = job.Klass == Tier2Classes.Reindex;
        DateTimeOffset at = read.AtUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(read.AtUnixMs) : job.Moments.Count > 0 ? job.Moments[0] : job.From;
        float[] vector = [.. read.Vector];
        string model = read.VectorModel, version = read.VectorModelVersion;
        SceneOrigin origin = SceneOrigins?.Find(job.Id) ?? new SceneOrigin(SceneTriggers.Interval, null);
        // Only a timer's or a change's scene may be absorbed (the spike: extend takes the false change triggers); an event's or a
        // motion episode's is always a row of its own, so its trigger and event are kept.
        bool mayExtend = origin.Trigger is SceneTriggers.Interval or SceneTriggers.Change;
        TimeSpan reach = _module.Scenes is { } block ? SceneScheduler.ExtendReachOf(block, SettingsOf(job.CameraId)) : TimeSpan.Zero;
        if (mayExtend && reach > TimeSpan.Zero && scenes.Latest(job.CameraId, model, version, at) is { } latest
            && latest.To >= at - reach && latest.MaskRevision == reply.MaskRevision
            && (!walked || (latest.Trigger == SceneTriggers.Interval && latest.Created >= job.Enqueued))
            && SceneExtendOf?.Invoke(model, version) is { } least
            && Embeddings?.ForOwner(SceneOwnerKind, latest.Id, VectorKind) is [{ } previous, ..]
            && SceneExtend.Extends(previous.Vector, vector, least))
        {
            if (scenes.Extend(latest.Id, at))
            {
                Interlocked.Increment(ref _scenesExtended);
                SceneOrigins?.Forget(job.Id);
                SceneChanged?.Invoke(latest.Id);
            }
        }
        else
        {
            var scene = new Scene(IdOf(job.Id, "scene"), job.CameraId, at, at, origin.Trigger, origin.EventId, reply.MaskRevision,
                (long)Math.Round(Math.Max(0, reply.WallSeconds) * 1000), model, version, _time.GetUtcNow());
            if (scenes.Add(scene, vector))
            {
                SceneChanged?.Invoke(scene.Id);
            }

            SceneOrigins?.Forget(job.Id);
        }

        if (walked)
        {
            ReplaceWalked(scenes, job);
        }

        if (MasksChangedSince(job.CameraId, reply, out string masks))
        {
            DropScenesOfOtherMasks(scenes, job.CameraId, masks);
        }
    }

    /// <summary>Takes an ended track for its direction; never blocks and never throws (called under the results ingest's lock).</summary>
    public void Stored(ObjectRow stored, string phase)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (phase == "ended" && Tier2Tracks.Wanted(_tier2, stored.Label, stored.Weak))
        {
            _ended.Writer.TryWrite(stored);
        }
    }

    /// <summary>Writes the direction of every ended track handed over so far, in order; returns how many it looked at.</summary>
    public int ProcessPending()
    {
        int done = 0;
        while (_ended.Reader.TryRead(out ObjectRow? ended))
        {
            try
            {
                Ended(ended);
            }
            catch (Exception error) when (error is SqliteException or IOException)
            {
                ControlLog.EnrichmentNotStored(_logger, _module.Id, ended.CameraId, error.GetType().Name);
            }

            done++;
        }

        return done;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await _ended.Reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
            {
                ProcessPending();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private void Ended(ObjectRow ended)
    {
        bool on = ModuleOn is { } moduleOn
            ? moduleOn(ended.CameraId, _module.Id)
            : ModuleState.IsOnIn(_module, _settings?.Resolve(ended.CameraId).Settings ?? BuiltInDefaults.Settings);
        if (!on || _objects.Find(ended.Id) is not { } row || DirectionRow(row, _time.GetUtcNow()) is not { } direction)
        {
            return;
        }

        if (_enrichments.AddAll([direction]))
        {
            Event(row, reindex: false);
        }
    }

    /// <summary>The track's direction as an attribute row, once it has ended; null while it is open or when its paths tell no way.</summary>
    private Enrichment? DirectionRow(ObjectRow row, DateTimeOffset now)
    {
        if (row.End is not { } end || Direction.Of(row.BoxPath, row.GroundPointPath) is not { } way)
        {
            return null;
        }

        string key = Vocabulary.KeyOf(Vocabulary.Direction, way);
        return new Enrichment(IdOf(row.Id, Vocabulary.Direction), row.Id, _module.Id, AttributeKind, Tier2Tracks.TrackSource, DirectionModel, DirectionModelVersion,
            ValueOf(Vocabulary.Direction, way), 1, key, null, end, now);
    }

    /// <summary>
    /// Makes the track's event from its attribute rows, or rewrites it when what it names changed: the read and the write under one lock,
    /// so of two answers at once the later read sees both. A re-index always rewrites it.
    /// </summary>
    private void Event(ObjectRow row, bool reindex, bool clearing = false)
    {
        lock (_eventGate)
        {
            EventLocked(row, reindex, clearing);
        }
    }

    private void EventLocked(ObjectRow row, bool reindex, bool clearing)
    {
        (string source, string kind) = _tier2.EventParts;
        // Clearing empties an event made before its kind was switched off: what it names is gone either way.
        if (!clearing && !Records(row.CameraId, source, kind))
        {
            return;
        }

        double least = Tier2Enqueuer.LeastConfidence(_tier2, _settings?.Resolve(row.CameraId).Settings ?? BuiltInDefaults.Settings);
        var chosen = new SortedDictionary<string, (string Value, Enrichment Row)>(StringComparer.Ordinal);
        foreach (Enrichment each in _enrichments.ForObject(row.Id, _module.Id))
        {
            if (each.Kind != AttributeKind || each.Confidence is not { } p || p < least || Parts(each.Value) is not { } parts)
            {
                continue;
            }

            if (!chosen.TryGetValue(parts.Attribute, out var held) || p > held.Row.Confidence
                || (p == held.Row.Confidence && string.CompareOrdinal(each.Id, held.Row.Id) < 0))
            {
                chosen[parts.Attribute] = (parts.Value, each);
            }
        }

        if (!chosen.Keys.Any(attribute => attribute != Vocabulary.Direction))
        {
            // The direction alone is no model's finding: without a model-made value at the bar there is nothing to name.
            chosen.Clear();
        }

        string id = EventIdOf(_module.Id, row.Id);
        BoxEvent? existing = _events.Find(id);
        if (chosen.Count == 0 && existing is null && !_enrichments.HasVectors(row.Id, _module.Id, VectorKind))
        {
            // Nothing at the bar, no crop's vector and no event yet: no card that says nothing (a direction alone is none). A track with
            // vectors gets its event even with no value at the bar, so a filter's describes condition has a read to pass (1g Task 9). One
            // already made is emptied below (a re-index that found nothing), so it never names rows that are gone.
            return;
        }

        double confidence = chosen.Count == 0
            ? 0
            : chosen.Where(each => each.Key != Vocabulary.Direction).Max(each => each.Value.Row.Confidence ?? 0);
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ObjectData] = row.Id,
            [LabelData] = row.Label,
            [AttributesData] = JsonSerializer.Serialize(chosen.ToDictionary(each => each.Key, each => each.Value.Value, StringComparer.Ordinal)),
            [AttributeConfidencesData] = JsonSerializer.Serialize(chosen.ToDictionary(each => each.Key, each => each.Value.Row.Confidence ?? 0, StringComparer.Ordinal)),
            [EnrichmentsData] = JsonSerializer.Serialize(chosen.Values.Select(each => each.Row.Id)),
            [ConfidenceData] = confidence.ToString("0.000", CultureInfo.InvariantCulture),
        };

        DateTimeOffset latest = chosen.Values.Select(each => each.Row.At ?? row.Start).DefaultIfEmpty(row.Start).Max();
        DateTimeOffset end = row.End ?? (latest > row.Start ? latest : row.Start);
        var made = new BoxEvent(id, source, kind, row.CameraId, EventSeverity.Info, row.Start, end, Message, data);
        if (existing is not { } held2)
        {
            _open.Record(made);
            return;
        }

        bool changed = data.Any(each => !held2.Data.TryGetValue(each.Key, out string? was) || was != each.Value);
        if (reindex || changed)
        {
            _open.Revise(held2, made with { EndUtc = held2.EndUtc is { } heldEnd && heldEnd > end ? heldEnd : end });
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

    /// <summary>A stored row's value: <c>{"attribute":…,"value":…}</c>.</summary>
    private static string ValueOf(string attribute, string value) => JsonSerializer.Serialize(new { attribute, value });

    private static (string Attribute, string Value)? Parts(string valueJson)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(valueJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("attribute", out JsonElement attribute) && attribute.ValueKind == JsonValueKind.String
                && document.RootElement.TryGetProperty("value", out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? (attribute.GetString()!, value.GetString()!)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A crop's probabilities, from its <c>value_json</c>; none when it is not the shape the type's summary names.</summary>
    private static List<(string Attribute, string Value, double P)> Probabilities(string valueJson)
    {
        var found = new List<(string, string, double)>();
        try
        {
            using JsonDocument document = JsonDocument.Parse(string.IsNullOrEmpty(valueJson) ? "{}" : valueJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("attributes", out JsonElement attributes) || attributes.ValueKind != JsonValueKind.Object)
            {
                return found;
            }

            foreach (JsonProperty attribute in attributes.EnumerateObject())
            {
                if (attribute.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                foreach (JsonProperty value in attribute.Value.EnumerateObject())
                {
                    if (value.Value.ValueKind == JsonValueKind.Number && value.Value.TryGetDouble(out double p) && double.IsFinite(p))
                    {
                        found.Add((attribute.Name, value.Name, p));
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return found;
    }

    /// <summary>A row's id: the seed id's time prefix and a digest of it and <paramref name="part"/>, the same each time it is asked.</summary>
    private static string IdOf(string seed, string part)
    {
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seed + ":" + part)));
        string prefix = seed.Length >= 12 ? seed[..12] : seed;
        return prefix + digest[..(GlobalIds.Length - prefix.Length)];
    }
}
