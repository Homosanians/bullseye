using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Faces;

/// <summary>What one face retention sweep deleted: face rows and vectors of unknown faces, vectors of unnamed faces, and how many cameras did not finish.</summary>
public readonly record struct FaceSweepResult(int UnknownRows, int Vectors, int CamerasFailed, bool ClockJumped = false);

/// <summary>
/// Face retention (1h Task 8). Every <see cref="Every"/>, the first time <see cref="FirstRunAfter"/> after the start, per camera with that
/// camera's resolved settings, read at each run:
/// <list type="bullet">
/// <item><c>analysis.unknown_face_days</c>: the face crops and vectors of objects none of whose faces named a person, once all of them
/// are that old. 0 takes them at the next sweep, once they are <see cref="Grace"/> old (a face is named just after it is written);
/// indefinitely keeps them.</item>
/// <item><see cref="SettingPaths.FaceEmbeddingDays"/>: the face vectors of such objects, their crops left to the row above. 0 keeps them as
/// long as their objects.</item>
/// </list>
/// The cameras are every stored camera and every camera an object with face data names; one no longer stored follows the global values.
/// Face recognition being off on a camera does not stop its retention. Never deleted: an enrolled person's samples (their vectors and
/// crops are <see cref="FaceSampleStore"/>'s), a sighting that named a person (a person's delete takes those), the events and objects,
/// other modules' rows and files, the faces of objects a case holds (by its clip's event, or its clip's span on that camera; open or
/// closed, since a delete cannot be undone), and any file outside the faces folder. Each camera's rows go in one transaction and the
/// files after it commits; a file left by a failure is no row's any more, so the crop sweep takes it, and a camera that failed is swept
/// again at the next run. Logs counts only.
/// </summary>
public sealed class FaceRetentionSweep(FaceSightingStore sightings, FaceSampleStore samples, SettingsStore settings, CameraStore cameras, CaseStore cases,
    TimeProvider time, ILoggerFactory loggers) : IHostedService, IDisposable
{
    public static readonly TimeSpan FirstRunAfter = TimeSpan.FromMinutes(10);

    /// <summary>How often the sweep runs: hourly, so that 0 days means within the hour.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    /// <summary>How old an unknown face must be before 0 days takes it: far longer than a face job's write and its naming.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(10);

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.AiCategory);
    /// <summary>How far the wall clock may run ahead of the time measured between two sweeps before a sweep is skipped.</summary>
    public static readonly TimeSpan ClockSlack = TimeSpan.FromMinutes(5);

    private readonly Lock _running = new();
    private DateTimeOffset? _lastWall;
    private long _lastStamp;
    private ITimer? _timer;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _timer = time.CreateTimer(_ => Tick(), null, FirstRunAfter, Every);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer?.Dispose();
        return Task.CompletedTask;
    }

    public void Dispose() => _timer?.Dispose();

    /// <summary>
    /// What the timer runs: one sweep, and any failure it did not expect logged once, by its type, never thrown (a throw on a timer
    /// thread would end the process). The next tick tries again.
    /// </summary>
    internal void Tick()
    {
        try
        {
            SweepNow();
        }
#pragma warning disable CA1031 // A timer callback must not throw: whatever went wrong is logged and the next tick tries again.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.FaceRetentionFailed(_logger, 1, error.GetType().Name);
        }
    }

    /// <summary>One sweep, the one the timer runs; a test runs it without waiting. Two never run at once.</summary>
    public FaceSweepResult SweepNow()
    {
        lock (_running)
        {
            // A wall clock that leapt ahead of the time that really passed since the last sweep (a bad NTP step, a clock set by hand)
            // would age faces early: that tick deletes nothing, and the next one goes by the clock as it is then.
            DateTimeOffset wall = time.GetUtcNow();
            long stamp = time.GetTimestamp();
            bool jumped = _lastWall is { } lastWall && wall - lastWall - time.GetElapsedTime(_lastStamp, stamp) > ClockSlack;
            _lastWall = wall;
            _lastStamp = stamp;
            if (jumped)
            {
                ControlLog.FaceRetentionClockJumped(_logger);
                return new FaceSweepResult(0, 0, 0, ClockJumped: true);
            }

            int unknownRows = 0;
            int vectors = 0;
            int failed = 0;
            string? errorType = null;
            try
            {
                StoredSettings snapshot = settings.Snapshot();
                HashSet<string> stored = [.. cameras.List().Select(camera => camera.Id)];
                SortedSet<string> all = new(stored, StringComparer.Ordinal);
                all.UnionWith(sightings.Cameras());
                FaceHolds holds = Holds();
                DateTimeOffset now = time.GetUtcNow();
                foreach (string camera in all)
                {
                    EffectiveSettings own = (stored.Contains(camera) ? snapshot.Resolve(camera) : snapshot.ResolveGlobal()).Settings;
                    try
                    {
                        if (UnknownCutoff(own.UnknownFaceRetention, now) is { } unknownBefore)
                        {
                            unknownRows += sightings.SweepUnknown(camera, unknownBefore, holds);
                        }

                        if (VectorCutoff(own.FaceEmbeddingDays, now) is { } vectorsBefore)
                        {
                            vectors += sightings.SweepVectors(camera, vectorsBefore, holds);
                        }
                    }
                    catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
                    {
                        failed++;
                        errorType = error.GetType().Name;
                    }
                }
            }
            catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
            {
                failed++;
                errorType = error.GetType().Name;
            }

            if (unknownRows > 0 || vectors > 0)
            {
                ControlLog.FaceRetentionSwept(_logger, unknownRows, vectors);
            }

            if (failed > 0)
            {
                ControlLog.FaceRetentionFailed(_logger, failed, errorType!);
            }

            return new FaceSweepResult(unknownRows, vectors, failed);
        }
    }

    /// <summary>The cutoff of unknown faces: none when kept indefinitely; 0 days is now less <see cref="Grace"/>.</summary>
    public static DateTimeOffset? UnknownCutoff(UnknownFaceRetention retention, DateTimeOffset now) =>
        retention.IsIndefinite || retention.Days < 0 ? null : now - TimeSpan.FromDays(retention.Days) - (retention.Days == 0 ? Grace : TimeSpan.Zero);

    /// <summary>The cutoff of face vectors: none at 0, which keeps them as long as their objects.</summary>
    public static DateTimeOffset? VectorCutoff(int days, DateTimeOffset now) => days <= 0 ? null : now - TimeSpan.FromDays(days);

    /// <summary>What no sweep deletes, read from the control database: every case's clips, and every sample's crop.</summary>
    private FaceHolds Holds()
    {
        IReadOnlyList<ClipRecord> clips = cases.AllClips();
        return new FaceHolds(
            [.. clips.Where(clip => clip.EventId is not null).Select(clip => clip.EventId!).Distinct(StringComparer.Ordinal)],
            [.. clips.Select(clip => new HeldSpan(clip.CameraId, clip.StartUtc, clip.EndUtc))],
            samples.CropRefs());
    }
}
