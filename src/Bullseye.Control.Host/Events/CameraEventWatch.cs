using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Security;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// Takes the events of every ONVIF camera into the event log. It runs one supervised <see cref="CameraEventLoop"/> for each
/// camera that has an ONVIF address, looking at the list of cameras every <see cref="CameraEventOptions.ScanEvery"/>: a loop is
/// started for a new camera, restarted when the camera's address, name, make or login changes, and ended, with the camera's open
/// events, when the camera is deleted. At most <see cref="CameraEventOptions.MaxLoops"/> loops run; a camera beyond that is told it has
/// no events and the cap is logged.
/// <para>
/// This watch does not look at the recorder: whether the media core answers changes the camera-offline events only. Camera events
/// go on while it does not (D6).
/// </para>
/// </summary>
public sealed class CameraEventWatch : BackgroundService
{
    private readonly CameraStore _cameras;
    private readonly OpenEvents _events;
    private readonly CameraEventsConnect _connect;
    private readonly TopicMap _map;
    private readonly ICameraClockOffsets _offsets;
    private readonly CameraEventPaths _paths;
    private readonly CameraEventOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Counter<long> _received;
    private readonly Counter<long> _dropped;
    private readonly Counter<long> _notRecorded;
    private readonly Func<string, string, string, bool> _records;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Running> _running = new(StringComparer.Ordinal);
    private readonly List<Task> _retiring = [];
    private bool _capLogged;
    private CancellationToken _stopping;

    public CameraEventWatch(
        CameraStore cameras,
        OpenEvents events,
        CameraEventsConnect connect,
        TopicMap map,
        ICameraClockOffsets offsets,
        CameraEventPaths paths,
        CameraEventOptions options,
        TimeProvider time,
        ILoggerFactory loggers,
        Meter meter,
        SettingsStore? settings = null)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(connect);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(offsets);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        ArgumentNullException.ThrowIfNull(meter);
        _cameras = cameras;
        _events = events;
        _connect = connect;
        _map = map;
        _offsets = offsets;
        _paths = paths;
        _options = options;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
        _received = meter.CreateCounter<long>("bullseye.control.camera_events.received", "{event}", "Notifications from cameras that became or changed an event.");
        _dropped = meter.CreateCounter<long>("bullseye.control.camera_events.dropped", "{message}", "Notifications from cameras that could not be read and were dropped.");
        _notRecorded = meter.CreateCounter<long>("bullseye.control.camera_events.not_recorded", "{event}", "Camera events of a kind switched off in the settings, which made no event.");

        // Read at each event that would start, so a change applies at once; without the settings (a test) every kind is recorded.
        _records = settings is null ? (_, _, _) => true : (cameraId, source, kind) => Records(settings, cameraId, source, kind);
    }

    // Settings that cannot be read are no reason to lose an event: the kind is recorded.
    private static bool Records(SettingsStore settings, string cameraId, string source, string kind)
    {
        try
        {
            return settings.Resolve(cameraId).Settings.RecordsEvent(source, kind);
        }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            return true;
        }
    }

    /// <summary>How many loops run now.</summary>
    public int RunningLoops
    {
        get
        {
            lock (_gate)
            {
                return _running.Count;
            }
        }
    }

    /// <summary>
    /// One look at the cameras: starts, restarts and ends loops. Returns at once; the loops run on their own. Passes run one at a time;
    /// the host calls this every <see cref="CameraEventOptions.ScanEvery"/>, and a test may too.
    /// </summary>
    public void Pass()
    {
        IReadOnlyList<CameraRecord> cameras = _cameras.List();
        lock (_gate)
        {
            var wanted = new Dictionary<string, (CameraRecord Camera, string Fingerprint)>(StringComparer.Ordinal);
            foreach (CameraRecord camera in cameras)
            {
                if (camera.DeviceService is null)
                {
                    _paths.None(camera.Id, "This camera was added by its stream addresses, so it sends no events.");
                    continue;
                }

                string? fingerprint = FingerprintOf(camera);
                if (fingerprint is null)
                {
                    _paths.None(camera.Id, "The camera's login cannot be opened. Give it again in the camera's settings.");
                    continue;
                }

                wanted[camera.Id] = (camera, fingerprint);
            }

            foreach ((string id, Running running) in _running.ToList())
            {
                bool gone = !wanted.TryGetValue(id, out (CameraRecord Camera, string Fingerprint) now);
                if (!gone && now.Fingerprint == running.Fingerprint)
                {
                    continue;
                }

                _running.Remove(id);
                Retire(running, id, closeEvents: cameras.All(camera => camera.Id != id));
                if (gone && cameras.All(camera => camera.Id != id))
                {
                    _paths.Forget(id);
                }
            }

            int skipped = 0;
            foreach ((string id, (CameraRecord camera, string fingerprint)) in wanted.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (_running.ContainsKey(id))
                {
                    continue;
                }

                if (_running.Count >= _options.MaxLoops)
                {
                    skipped++;
                    _paths.None(id, "This server takes events from a limited number of cameras, and this one is beyond it.");
                    continue;
                }

                _running[id] = Start(camera, fingerprint);
            }

            if (skipped > 0 && !_capLogged)
            {
                _capLogged = true;
                ControlLog.CameraEventLoopsCapped(_logger, _options.MaxLoops, skipped);
            }
            else if (skipped == 0)
            {
                _capLogged = false;
            }

            // A camera that is gone has no path to show.
            HashSet<string> ids = [.. cameras.Select(camera => camera.Id)];
            foreach (string id in _paths.Known().Where(id => !ids.Contains(id)).ToList())
            {
                _paths.Forget(id);
            }
        }
    }

    /// <summary>Completes when every loop that was ended by a pass has finished, for a test.</summary>
    internal Task RetiredAsync()
    {
        lock (_gate)
        {
            return Task.WhenAll(_retiring);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the host's start, like the other watches: nothing here may delay the listener.
        await Task.Yield();
        _stopping = stoppingToken;
        using var timer = new PeriodicTimer(_options.ScanEvery, _time);
        try
        {
            do
            {
                try
                {
                    Pass();
                }
#pragma warning disable CA1031 // A pass that fails must not end the watch: the next one looks again.
                catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    ControlLog.CameraEventWatchFailed(_logger, error.GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
        finally
        {
            await StopLoopsAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Ends every loop and waits, for a short while, for each to let its subscription go.</summary>
    public async Task StopLoopsAsync()
    {
        List<Task> tasks;
        lock (_gate)
        {
            foreach (Running running in _running.Values)
            {
                running.Stop.Cancel();
            }

            tasks = [.. _running.Values.Select(running => running.Task), .. _retiring];
            _running.Clear();
        }

        // Each loop lets its subscription go in a few seconds at most; a camera that does not answer is not waited for longer.
        await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(_options.UnsubscribeLimit + TimeSpan.FromSeconds(2), _time)).ConfigureAwait(false);
    }

    private Running Start(CameraRecord camera, string fingerprint)
    {
        var stop = CancellationTokenSource.CreateLinkedTokenSource(_stopping);
        var loop = new CameraEventLoop(
            camera,
            _connect,
            () => TargetOf(camera),
            _map,
            _offsets,
            _events,
            _paths,
            _options,
            _time,
            _logger,
            _received,
            _dropped,
            (source, kind) => _records(camera.Id, source, kind),
            _notRecorded);
        Task task = Task.Run(() => RunObservedAsync(loop, stop.Token), CancellationToken.None);
        return new Running(fingerprint, stop, task);
    }

    // A loop catches a camera's faults itself; one that ends by anything else is logged here and not left unobserved.
    private async Task RunObservedAsync(CameraEventLoop loop, CancellationToken stopping)
    {
        try
        {
            await loop.RunAsync(stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
#pragma warning disable CA1031 // The loop is over either way; its fault is logged by type and not rethrown into the thread pool.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.CameraEventWatchFailed(_logger, error.GetType().Name);
        }
    }

    private void Retire(Running running, string cameraId, bool closeEvents)
    {
        running.Stop.Cancel();
        Task finished = running.Task.ContinueWith(
            _ =>
            {
                try
                {
                    running.Stop.Dispose();
                    if (closeEvents)
                    {
                        CameraEventLoop.CloseAll(_events, cameraId);
                    }
                }
#pragma warning disable CA1031 // Observed and logged by type; a camera's retirement must not fault the task that stop waits for.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    ControlLog.CameraEventWatchFailed(_logger, error.GetType().Name);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        _retiring.RemoveAll(task => task.IsCompleted);
        _retiring.Add(finished);
    }

    // The camera's login is read when a connection is made, never kept: a login given again is used by the next attempt.
    private CameraEventTarget? TargetOf(CameraRecord camera)
    {
        try
        {
            CameraSecret secret = _cameras.Secret(camera.Id);
            return camera.DeviceService is { } service ? new CameraEventTarget(service, secret.UserName, secret.Password) : null;
        }
        catch (Exception error) when (error is SecretBoxException or KeyNotFoundException)
        {
            return null;
        }
    }

    // Tells a camera from itself after a change that needs a new loop, without keeping the login in the clear. Null when the login cannot be opened.
    private string? FingerprintOf(CameraRecord camera)
    {
        try
        {
            CameraSecret secret = _cameras.Secret(camera.Id);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{camera.DeviceService}\n{camera.Name}\n{camera.Manufacturer}\n{secret.UserName}\n{secret.Password}")));
        }
        catch (Exception error) when (error is SecretBoxException or KeyNotFoundException)
        {
            return null;
        }
    }

    private sealed record Running(string Fingerprint, CancellationTokenSource Stop, Task Task);
}
