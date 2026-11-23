using System.Globalization;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Health;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Media.Domain;

namespace Bullseye.Control.Host.Health;

/// <summary>
/// <c>recording_gaps</c>: a camera that records always and misses more of its expected recording than <c>health.lost_minutes_per_hour</c>
/// within the last hour, checked once a minute against the media core's coverage.
/// <list type="bullet">
/// <item><b>Expected:</b> from the latest of an hour ago, the camera's creation, the last change of its recording mode or streams this watch
/// saw, the media core's start, and the end of the camera's last problem that counted its lost footage (read from the log, so a restart forgets none); up to now, the fragment being written counted as recorded.
/// Missing is where no recorded stream has footage.</item>
/// <item><b>Held back:</b> nothing opens while the camera has a problem open that already counts its missing recorded footage (offline, the
/// recorded stream down, dropping or in low quality only); a stream that is not recorded being down holds nothing.</item>
/// <item><b>Merged and told:</b> it clears through the same rule as the stream problems (<see cref="HealthData.ClearedAt"/>, ended there once
/// clear for <c>health.merge_within</c>), and is told as it opens, since gaps are never grouped.</item>
/// </list>
/// A camera set to record otherwise than always, or deleted, has its open gaps ended without a recovery notice.
/// </summary>
public sealed class RecordingGapsWatch : BackgroundService
{
    /// <summary>How often the watch looks.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>The rolling window the missing minutes are counted in.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly IMediaCore _media;
    private readonly CameraStore _cameras;
    private readonly SettingsStore _settings;
    private readonly OpenEvents _events;
    private readonly EventStore _log;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>What each camera recorded at the last pass, and when this watch saw it change.</summary>
    private readonly Dictionary<string, (RecordingMode Mode, RecordedStreams Streams, DateTimeOffset? ChangedAt)> _seen = new(StringComparer.Ordinal);

    /// <summary>The camera's newest events read to find its last problem's end: the last hour's, many times over.</summary>
    private const int RecentEvents = 200;

    /// <summary>The kinds that can count a camera's missing recorded footage as their lost seconds (<see cref="CountsRecorded"/>).</summary>
    private static readonly string[] CountingKinds =
        [SystemEventKinds.CameraOffline, SystemEventKinds.CameraStreamDown, SystemEventKinds.CameraStreamFlapping, SystemEventKinds.RecordingDegraded];

    public RecordingGapsWatch(IMediaCore media, CameraStore cameras, SettingsStore settings, OpenEvents events, EventStore log, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _media = media;
        _cameras = cameras;
        _settings = settings;
        _events = events;
        _log = log;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
    }

    public override void Dispose()
    {
        _gate.Dispose();
        base.Dispose();
    }

    /// <summary>One look at every camera. Passes run one at a time; the loop calls this, and a test may too.</summary>
    internal async Task PassAsync(CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            DateTimeOffset now = _time.GetUtcNow();
            long started;
            try
            {
                started = (await _media.GetStatusAsync(cancellation).ConfigureAwait(false)).StartedUnixMs;
            }
            catch (MediaUnavailableException)
            {
                // The recorder not answering is its own problem; nothing is measured meanwhile.
                return;
            }

            StoredSettings stored = _settings.Snapshot();
            IReadOnlyList<CameraRecord> cameras = _cameras.List();
            var present = cameras.Select(camera => camera.Id).ToHashSet(StringComparer.Ordinal);
            foreach ((string key, BoxEvent open) in _events.OpenOf(EventSources.System, SystemEventKinds.RecordingGaps))
            {
                if (open.CameraId is { } gone && !present.Contains(gone))
                {
                    EndNotExpected(open, key);
                }
            }

            foreach (string gone in _seen.Keys.Where(id => !present.Contains(id)).ToList())
            {
                _seen.Remove(gone);
            }

            foreach (CameraRecord camera in cameras)
            {
                EffectiveSettings settings = stored.Resolve(camera.Id).Settings;
                await JudgeAsync(camera, settings, now, started, cancellation).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        using var timer = new PeriodicTimer(Interval, _time);
        do
        {
            try
            {
                await PassAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A pass that fails must not end the watch: the next one looks again.
            catch (Exception error)
#pragma warning restore CA1031
            {
                ControlLog.RecordingGapsWatchFailed(_logger, error.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private static DateTimeOffset Latest(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;

    private static string RoleName(StreamRole role) => role == StreamRole.Sub ? "sub" : "main";

    private static int CountOf(BoxEvent e) =>
        int.TryParse(e.Data.GetValueOrDefault(HealthData.Count), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) ? count : 1;

    private static DateTimeOffset? ClearedAt(BoxEvent e) =>
        long.TryParse(e.Data.GetValueOrDefault(HealthData.ClearedAt), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : null;

    private async Task JudgeAsync(CameraRecord camera, EffectiveSettings settings, DateTimeOffset now, long startedUnixMs, CancellationToken cancellation)
    {
        // A change of what the camera records starts what is expected of it afresh: the first look is no change.
        DateTimeOffset? changedAt = _seen.TryGetValue(camera.Id, out var seen)
            ? seen.Mode != settings.Mode || seen.Streams != settings.Streams ? now : seen.ChangedAt
            : null;
        _seen[camera.Id] = (settings.Mode, settings.Streams, changedAt);

        (string Key, BoxEvent Event)? gaps = _events.OpenOf(EventSources.System, SystemEventKinds.RecordingGaps)
            .Where(item => item.Event.CameraId == camera.Id)
            .Select(item => ((string Key, BoxEvent Event)?)item)
            .FirstOrDefault();
        if (settings.Mode != RecordingMode.Always)
        {
            if (gaps is { } quiet)
            {
                EndNotExpected(quiet.Event, quiet.Key);
            }

            return;
        }

        DateTimeOffset? lastEnd = CountingProblems(camera.Id, settings.Streams, now - Window, out bool holding);
        if (holding)
        {
            return;
        }

        StreamRole[] recorded = [.. new[] { StreamRole.Main, StreamRole.Sub }.Where(role => settings.Streams.Includes(role))];
        if (recorded.Length == 0)
        {
            return;
        }

        DateTimeOffset from = Latest(now - Window, camera.CreatedUtc);
        if (changedAt is { } changed)
        {
            from = Latest(from, changed);
        }

        if (startedUnixMs > 0)
        {
            from = Latest(from, DateTimeOffset.FromUnixTimeMilliseconds(startedUnixMs));
        }

        if (lastEnd is { } ended)
        {
            from = Latest(from, ended);
        }

        long missing = 0;
        if (now > from)
        {
            List<(StreamRole Role, IReadOnlyList<(DateTimeOffset, DateTimeOffset)> Ranges)> coverage;
            try
            {
                coverage = await CameraHealthApi.CoverageAsync(_media, camera.Id, from, now, cancellation).ConfigureAwait(false);
            }
            catch (MediaUnavailableException)
            {
                return;
            }

            CameraHealthSummary summary = HealthSpans.Build(from, now, RecordingMode.Always, settings.Streams, coverage, []);
            missing = (long)Math.Round(summary.Spans.Where(span => span.State == HealthSpans.Gap).Sum(span => (span.To - span.From).TotalSeconds));
        }

        string key = RoleName(recorded[0]);
        bool over = missing >= settings.LostMinutesPerHour * 60L;
        if (gaps is not { } open)
        {
            if (over)
            {
                Open(camera, key, missing, now);
            }

            return;
        }

        if (over)
        {
            _events.Note(EventSources.System, SystemEventKinds.RecordingGaps, camera.Id, open.Key, HealthData.LostSeconds, missing.ToString(CultureInfo.InvariantCulture));
            if (ClearedAt(open.Event) is not null)
            {
                // Back within the merge window: the same problem, once more.
                _events.Note(EventSources.System, SystemEventKinds.RecordingGaps, camera.Id, open.Key, HealthData.ClearedAt, string.Empty);
                _events.Mark(EventSources.System, SystemEventKinds.RecordingGaps, camera.Id, open.Key, new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [HealthData.Count] = (CountOf(open.Event) + 1).ToString(CultureInfo.InvariantCulture),
                });
            }

            return;
        }

        if (ClearedAt(open.Event) is not { } clearedAt)
        {
            _events.Note(EventSources.System, SystemEventKinds.RecordingGaps, camera.Id, open.Key, HealthData.ClearedAt, now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        }
        else if (now - clearedAt >= settings.MergeWithin)
        {
            _events.Close(EventSources.System, SystemEventKinds.RecordingGaps, camera.Id, open.Key, clearedAt);
            ControlLog.HealthProblemEnded(_logger, camera.Id, SystemEventKinds.RecordingGaps, "recovered");
        }
    }

    /// <summary>
    /// When the camera's last problem that already counts its missing recorded footage ended, read from the event log so a restart of this
    /// process forgets nothing: each kind that can count footage is read on its own, so a burst of the camera's other events never pushes
    /// that end off the page. A problem that has cleared and waits out its merge window counts as ended where it cleared.
    /// <paramref name="holding"/> is true while one is open and not cleared, as the open events say: a row the log still has open (an end
    /// that failed to be written) never holds the watch back.
    /// </summary>
    private DateTimeOffset? CountingProblems(string cameraId, RecordedStreams streams, DateTimeOffset since, out bool holding)
    {
        DateTimeOffset? lastEnd = null;
        foreach (string kind in CountingKinds)
        {
            foreach (BoxEvent e in _log.List(new EventQuery(null, null, EventSources.System, kind, cameraId, null, RecentEvents)))
            {
                if (CountsRecorded(e, streams) && (e.EndUtc ?? ClearedAt(e)) is { } at && at > since && (lastEnd is not { } known || at > known))
                {
                    lastEnd = at;
                }
            }
        }

        holding = CountingKinds
            .SelectMany(kind => _events.OpenOf(EventSources.System, kind))
            .Select(item => item.Event)
            .Any(e => e.CameraId == cameraId && CountsRecorded(e, streams) && ClearedAt(e) is null);
        return lastEnd;
    }

    /// <summary>
    /// A problem that already counts the camera's missing recorded footage as its lost seconds: offline or the recorded stream down (errors),
    /// or a recorded stream dropping or in low quality only. A stream that is not recorded being down or dropping counts none.
    /// </summary>
    private static bool CountsRecorded(BoxEvent e, RecordedStreams streams) => e.Kind switch
    {
        SystemEventKinds.RecordingGaps => false,
        SystemEventKinds.CameraOffline => true,
        SystemEventKinds.CameraStreamDown => e.Severity == EventSeverity.Error,
        SystemEventKinds.CameraStreamFlapping or SystemEventKinds.RecordingDegraded =>
            streams.Includes(e.Data.GetValueOrDefault(HealthData.Role) == "sub" ? StreamRole.Sub : StreamRole.Main),
        _ => false,
    };

    private void Open(CameraRecord camera, string key, long missing, DateTimeOffset now)
    {
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [HealthData.Count] = "1",
            [HealthData.LostSeconds] = missing.ToString(CultureInfo.InvariantCulture),
            [HealthData.Role] = key,
            [HealthData.Recorded] = key,
        };
        _events.Ensure(EventSources.System, SystemEventKinds.RecordingGaps, camera.Id, key, EventSeverity.Warning,
            $"Part of the last hour of {camera.Name} was not recorded.", startUtc: now, data: data);
        ControlLog.HealthProblemStarted(_logger, camera.Id, SystemEventKinds.RecordingGaps);

        // Gaps are never grouped: told at once.
        _events.Mark(EventSources.System, SystemEventKinds.RecordingGaps, camera.Id, key, new Dictionary<string, string>(StringComparer.Ordinal) { [HealthData.Told] = HealthData.Yes });
    }

    private void EndNotExpected(BoxEvent e, string key)
    {
        _events.Mark(EventSources.System, e.Kind, e.CameraId, key, new Dictionary<string, string>(StringComparer.Ordinal) { [HealthData.EndedBecause] = HealthData.NotExpected });
        _events.Close(EventSources.System, e.Kind, e.CameraId, key);
        ControlLog.HealthProblemEnded(_logger, e.CameraId ?? string.Empty, e.Kind, HealthData.NotExpected);
    }
}
