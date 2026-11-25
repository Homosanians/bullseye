using System.Security.Cryptography;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// The far-back queue of <c>detection.recheck_skipped</c>: keeps the spans the AI host reports for the cameras that ask, and trickles them, newest first, into
/// the tier-2 queue as <see cref="Tier2Classes.Recheck"/> jobs, which go after everything else. Every span is looked at: busy moments are the ones with tracks, and what is already known
/// is told apart on the results. With no camera asking it does nothing but drop what was left.
/// </summary>
public sealed class RecheckSweep : BackgroundService
{
    /// <summary>How often a pass looks at what waits.</summary>
    public static readonly TimeSpan PassEvery = TimeSpan.FromSeconds(30);

    /// <summary>How long after its end a span is left alone: the recording is being written, and the tracks around it are still open.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(2);

    /// <summary>What is read either side of a span: the tracker needs a few looks to confirm what it sees.</summary>
    public static readonly TimeSpan Padding = TimeSpan.FromSeconds(2);

    /// <summary>The most jobs waiting at once.</summary>
    public const int QueueTarget = 8;

    private readonly RecheckStore _store;
    private readonly Tier2JobStore _queue;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public RecheckSweep(RecheckStore store, Tier2JobStore queue, TimeProvider time, ILoggerFactory loggers)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = (loggers ?? throw new ArgumentNullException(nameof(loggers))).CreateLogger(ControlLog.AiCategory);
    }

    /// <summary>The cameras whose skipped frames are looked at again: the option on and the detector on. Without it, none.</summary>
    public Func<IReadOnlyList<string>>? Cameras { get; init; }

    /// <summary>The clock the passes are paced by.</summary>
    public TimeProvider Pace { get; init; } = TimeProvider.System;

    /// <summary>A span the AI host reported: kept when its camera still asks for it.</summary>
    public void Take(Wire.ShedInterval span)
    {
        ArgumentNullException.ThrowIfNull(span);
        if (span.CameraId.Length > 0 && span.ToUnixMs >= span.FromUnixMs && (Cameras?.Invoke() ?? []).Contains(span.CameraId, StringComparer.Ordinal))
        {
            _store.Add(span.CameraId, DateTimeOffset.FromUnixTimeMilliseconds(span.FromUnixMs), DateTimeOffset.FromUnixTimeMilliseconds(span.ToUnixMs), span.Frames, span.CutBefore, span.CutAfter, span.Away);
        }
    }

    /// <summary>One look: what no camera asks for any more goes, and the queue is topped up once half of it has gone.</summary>
    public void Pass()
    {
        IReadOnlyList<string> cameras = Cameras?.Invoke() ?? [];
        if (cameras.Count == 0 && !_store.Any() && _queue.CountOf(ModuleTableRules.Core, Tier2Classes.Recheck) == 0)
        {
            // The option is off and nothing is left of it: two reads, nothing written.
            return;
        }

        _queue.DeleteOutside(Tier2Classes.Recheck, cameras);
        _store.Tidy(cameras);
        if (cameras.Count == 0)
        {
            return;
        }

        int waiting = _queue.CountOf(ModuleTableRules.Core, Tier2Classes.Recheck);
        if (waiting > QueueTarget / 2)
        {
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        var picked = new List<SkippedSpan>();
        var jobs = new List<Tier2NewJob>();
        foreach (SkippedSpan span in _store.Due(cameras, now - Settle, QueueTarget - waiting))
        {
            // A side a PTZ camera was away on is not read past the span; a span of one moment there still has a window.
            DateTimeOffset from = span.CutBefore ? span.From : span.From - Padding, to = span.CutAfter ? span.To.AddMilliseconds(1) : span.To + Padding;
            picked.Add(span);
            jobs.Add(new Tier2NewJob(null, span.CameraId, ModuleTableRules.Core, Tier2Classes.Recheck, from, to, []) { Turn = jobs.Count });
        }

        IReadOnlyList<Tier2QueuedJob> made = _queue.EnqueueAll(jobs);
        for (int i = 0; i < made.Count; i++)
        {
            _store.Queued(picked[i].Id, made[i].Id);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    Pass();
                }
                catch (Exception error) when (error is SqliteException or IOException)
                {
                    ControlLog.Tier2PassFailed(_logger, error.GetType().Name);
                }

                await Task.Delay(PassEvery, Pace, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}

/// <summary>
/// What a second look found becomes detections (<c>detection.recheck_skipped</c>). A track that matches none the camera has, by time and box, is stored as a normal detection with its true
/// times, the stream it was read from and <see cref="FoundLater.Data"/> in its event. It is written to the log directly and never published: no notice, no rule, no autotrack, no scene; and
/// its event protects no footage. Smart search describes it as it describes anything undescribed, through the catch-up.
/// </summary>
public sealed class RecheckResults
{
    /// <summary>The most tracks of a camera a span is compared with.</summary>
    public const int MostTracks = 500;

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private readonly RecheckStore _store;
    private readonly Tier2JobStore _queue;
    private readonly LogDatabase _database;
    private readonly EventStore _events;
    private readonly ObjectStore _objects;
    private readonly BestFrameStore _frames;
    private readonly SettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public RecheckResults(RecheckStore store, Tier2JobStore queue, LogDatabase database, EventStore events, ObjectStore objects, BestFrameStore frames, SettingsStore settings, TimeProvider time, ILoggerFactory loggers)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _frames = frames ?? throw new ArgumentNullException(nameof(frames));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = (loggers ?? throw new ArgumentNullException(nameof(loggers))).CreateLogger(ControlLog.AiCategory);
    }

    /// <summary>Hears of tracks added to a camera's past, so they are described soon. None: they wait for its daily look.</summary>
    public CatchUpSweep? CatchUp { get; init; }

    /// <summary>Whether any camera has the option on. Without it, one has.</summary>
    public Func<bool>? Active { get; init; }

    /// <summary>What waits and what came of it; null while the option is off everywhere or there is nothing to say.</summary>
    public RecheckStatus? Status()
    {
        if (Active?.Invoke() == false)
        {
            return null;
        }

        RecheckStatus status = _store.Status();
        return status is { Waiting: 0, Looked: 0, Found: 0, FootageGone: 0, TooMany: 0, Failed: 0 } ? null : status;
    }

    /// <summary>A job left the queue: its span is done with.</summary>
    public void Settled(Tier2QueuedJob job, string outcome)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Klass == Tier2Classes.Recheck)
        {
            _store.Settled(job.Id, job.CameraId, outcome);
        }
    }

    /// <summary>Stores what a done job found. A job the option took away meanwhile is let go; a job run twice finds its own tracks and adds nothing.</summary>
    public void Accept(Tier2QueuedJob job, Wire.Tier2Reply reply)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.Found.Count == 0 || !_queue.Exists(job.Id))
        {
            return;
        }

        var recording = new CameraEventRecording(_settings, job.CameraId, _logger);
        int made = 0;
        foreach (Wire.TrackChange track in reply.Found)
        {
            if (track.CameraId == job.CameraId && track.Label.Length > 0 && track.EndUnixMs >= track.StartUnixMs
                && recording.Records(AnalysisSources.ServerAnalytics, track.Label) && !Known(track))
            {
                Store(track, reply.StreamRead);
                made++;
            }
        }

        if (made > 0)
        {
            _store.Count(job.CameraId, RecheckStore.Found, made);
            CatchUp?.TracksAdded(job.CameraId);
        }
    }

    /// <summary>
    /// Lets go of what a job's earlier runs stored: the detections it made, by its own track ids (<c>recheck:</c> and the job's id), on its camera, and only
    /// those; the job then goes again from its start. Asked again, it finds nothing more. Returns how many went.
    /// </summary>
    public int Discard(Tier2QueuedJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        string prefix = $"recheck:{job.Id}:";
        var events = new List<string>();
        using (SqliteConnection connection = _database.Connect())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT event_id FROM objects
                WHERE camera_id = $camera AND source = $source AND event_id IS NOT NULL AND substr(track_id, 1, length($prefix)) = $prefix;
                """;
            command.Parameters.AddWithValue("$camera", job.CameraId);
            command.Parameters.AddWithValue("$source", AnalysisSources.ServerAnalytics);
            command.Parameters.AddWithValue("$prefix", prefix);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                events.Add(reader.GetString(0));
            }
        }

        int gone = _events.Delete(events);
        if (gone > 0)
        {
            _store.Uncount(job.CameraId, RecheckStore.Found, gone);
        }

        return gone;
    }

    private bool Known(Wire.TrackChange track)
    {
        DateTimeOffset start = DateTimeOffset.FromUnixTimeMilliseconds(track.StartUnixMs), end = DateTimeOffset.FromUnixTimeMilliseconds(track.EndUnixMs);
        byte[] path = track.BoxPath.ToByteArray();
        return _objects.DetectorAround(track.CameraId, start - FoundLater.SameMoment, end + FoundLater.SameMoment, MostTracks)
            .Any(other => FoundLater.SameClass(other.Label, track.Label) && FoundLater.SameObject(path, start, other.BoxPath, other.Start));
    }

    private void Store(Wire.TrackChange track, string stream)
    {
        DateTimeOffset start = DateTimeOffset.FromUnixTimeMilliseconds(track.StartUnixMs), end = DateTimeOffset.FromUnixTimeMilliseconds(track.EndUnixMs);
        string id = GlobalIds.New(start, Random);
        string[] zones = [.. track.Zones.Select(visit => visit.ZoneId).Concat(track.EnteredNow).Where(zone => zone.Length > 0).Distinct(StringComparer.Ordinal)];
        var e = new BoxEvent(
            GlobalIds.New(start, Random), AnalysisSources.ServerAnalytics, track.Label, track.CameraId, EventSeverity.Info, start, end,
            $"Detector: {CameraEventKinds.PlainWords(track.Label)}",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [AnalysisResultsIngest.ModelData] = track.Model,
                [AnalysisResultsIngest.ModelVersionData] = track.ModelVersion,
                [FoundLater.Data] = FoundLater.Yes,
            });
        var row = new ObjectRow(id, track.CameraId, AnalysisSources.ServerAnalytics, track.Label, track.SubLabel.Length > 0 ? track.SubLabel : null,
            start, end, ObjectStore.EndedByEvent, track.MaxScore > 0 ? track.MaxScore : null, track.TrackId, e.Id, null, _time.GetUtcNow(),
            BoxPath: track.BoxPath.ToByteArray(), GroundPointPath: track.GroundPointPath.ToByteArray(), ZonesEntered: zones,
            Stream: stream.Length > 0 ? stream : AnalysisResultsIngest.DetectorStream, Model: track.Model, ModelVersion: track.ModelVersion);
        if (!track.BestFrameJpeg.IsEmpty)
        {
            row = row with
            {
                BestFrameRef = BestFrameStore.ReferenceOf(track.CameraId, id, start),
                BestFrameAt = track.BestFrameAtUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(track.BestFrameAtUnixMs) : start,
            };
            _frames.Write(track.CameraId, id, start, track.BestFrameJpeg.Span);
        }

        // The event and its object together: one without the other is never left behind.
        ObjectRow stored = _database.Write((connection, transaction) =>
        {
            _events.InsertIn(connection, transaction, e);
            return _objects.PlaceQuietly(connection, transaction, row);
        });
        _objects.LinkSameMoment(stored);
    }
}
