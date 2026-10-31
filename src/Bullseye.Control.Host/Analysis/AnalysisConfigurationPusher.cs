using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// Keeps the AI host at the box's analysis configuration (1d Task 12b). It wakes only when something it carries may have changed: a
/// settings save (the configuration holds the <c>detection.</c> and <c>analysis.</c> settings), a camera's zone list, a camera added or
/// removed, and the AI host reached again. Then it rebuilds the configuration, sets the supervisor's marker from it, and pushes it when it
/// differs from the last one pushed (a new version) or the AI host is new to it (the same version again). While nothing changes it does
/// nothing, and while no camera uses the detector it pushes nothing and the AI host is not dialled.
/// <para>
/// It also keeps the watch of the AI host's results open, which is what notices the AI host coming and going. Storing the results is
/// Task 13's; until then they are read and let go.
/// </para>
/// </summary>
public sealed class AnalysisConfigurationPusher : BackgroundService
{
    private readonly IAiHost _ai;
    private readonly AnalysisSupervisorMarker _marker;
    private readonly SettingsStore _settings;
    private readonly ZoneStore _zones;
    private readonly CameraStore _cameras;
    private readonly PtzStore _ptz;
    private readonly ControlDatabase _database;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly SemaphoreSlim _pass = new(1, 1);
    private Wire.AnalysisConfiguration? _content;
    private long _version;
    private int _owed;
    private ApplyOutcome? _last;

    public AnalysisConfigurationPusher(IAiHost ai, AnalysisSupervisorMarker marker, SettingsStore settings, ZoneStore zones, CameraStore cameras, PtzStore ptz, ControlDatabase database, TimeProvider time, ILogger logger)
    {
        _ai = ai ?? throw new ArgumentNullException(nameof(ai));
        _marker = marker ?? throw new ArgumentNullException(nameof(marker));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _zones = zones ?? throw new ArgumentNullException(nameof(zones));
        _cameras = cameras ?? throw new ArgumentNullException(nameof(cameras));
        _ptz = ptz ?? throw new ArgumentNullException(nameof(ptz));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _settings.Changed += Wake;
        _zones.Changed += ZonesChanged;
        _cameras.Changed += Wake;
        _ai.Connected += Reconnected;
    }

    /// <summary>What the AI host said to the last configuration it took: the model and the cameras it refused. Null before the first.</summary>
    public ApplyOutcome? Last => Volatile.Read(ref _last);

    /// <summary>Rebuilds the configuration, sets the marker from it, and pushes it when it is due. One pass at a time.</summary>
    public async Task SyncOnceAsync(CancellationToken cancellation)
    {
        await _pass.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            AnalysisPlan plan = Build();
            _marker.Update(plan.AnyDetector);
            if (!plan.AnyDetector)
            {
                return;
            }

            Wire.AnalysisConfiguration content = AnalysisWire.ToWire(plan, version: 0);
            bool changed = _content is null || !_content.Equals(content);
            bool owed = Interlocked.Exchange(ref _owed, 0) == 1;
            if (!changed && !owed)
            {
                return;
            }

            if (changed)
            {
                // Grows with every change, and across restarts of the control host, which keeps no counter: the clock's milliseconds.
                _version = Math.Max(_version + 1, _time.GetUtcNow().ToUnixTimeMilliseconds());
                _content = content;
            }

            Wire.AnalysisConfiguration sending = content.Clone();
            sending.Version = _version;
            await PushAsync(sending, plan, cancellation).ConfigureAwait(false);
        }
        finally
        {
            _pass.Release();
        }
    }

    public override void Dispose()
    {
        _settings.Changed -= Wake;
        _zones.Changed -= ZonesChanged;
        _cameras.Changed -= Wake;
        _ai.Connected -= Reconnected;
        _wake.Dispose();
        _pass.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Task watching = WatchAsync(stoppingToken);
        try
        {
            while (true)
            {
                try
                {
                    await SyncOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    ControlLog.AiConfigurationFailed(_logger, error.GetType().Name);
                }

                await _wake.WaitAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        finally
        {
            await watching.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task WatchAsync(CancellationToken cancellation)
    {
        await foreach (Wire.AnalysisResult _ in _ai.WatchAsync(cancellation).ConfigureAwait(false))
        {
            // Task 13 stores them as events and objects.
        }
    }

    private async Task PushAsync(Wire.AnalysisConfiguration sending, AnalysisPlan plan, CancellationToken cancellation)
    {
        Wire.ApplyAnalysisReply reply;
        try
        {
            reply = await _ai.ApplyAsync(sending, cancellation).ConfigureAwait(false);
        }
        catch (AiHostUnavailableException error)
        {
            // Owed: it goes with the next change or when the AI host is reached again.
            Volatile.Write(ref _owed, 1);
            ControlLog.AiConfigurationNotApplied(_logger, sending.Version, (error.InnerException ?? error).GetType().Name);
            return;
        }

        int detecting = plan.Cameras.Count(camera => camera.Detector);
        ControlLog.AiConfigurationApplied(_logger, reply.AppliedVersion, plan.Cameras.Count, detecting, plan.Model);
        foreach (string camera in reply.RefusedCameras)
        {
            ControlLog.AiCameraRefused(_logger, camera, sending.Version);
        }

        if (reply.RefusedModel.Length > 0)
        {
            ControlLog.AiModelRefused(_logger, reply.RefusedModel);
        }

        Volatile.Write(ref _last, new ApplyOutcome(reply.AppliedVersion, reply.RefusedModel.Length > 0 ? reply.RefusedModel : null, [.. reply.RefusedCameras]));
    }

    private AnalysisPlan Build()
    {
        StoredSettings stored = _settings.Snapshot();
        EffectiveSettings global = stored.ResolveGlobal().Settings;
        var cameras = new List<AnalysisCameraInput>();
        foreach (CameraRecord camera in _cameras.List())
        {
            EffectiveSettings settings = stored.Resolve(camera.Id).Settings;

            // Only the id goes on: the record's host, its device service and its streams' logins stay on this box.
            bool ptz = _ptz.Capabilities(camera.Id)?.CanMove == true;
            IReadOnlyList<Zone> zones = settings.DetectionEnabled ? _zones.List(camera.Id) : [];
            cameras.Add(new AnalysisCameraInput(camera.Id, settings, ptz, zones));
        }

        return AnalysisConfigurationBuilder.Build(_database.SiteId(), global, cameras);
    }

    private void ZonesChanged(string cameraId) => Wake();

    private void Reconnected()
    {
        Volatile.Write(ref _owed, 1);
        Wake();
    }

    private void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0)
            {
                _wake.Release();
            }
        }
        catch (Exception error) when (error is SemaphoreFullException or ObjectDisposedException)
        {
            // Already awake, or stopped.
        }
    }
}

/// <summary>What the AI host said to a configuration: the version in force, the model it refused (or did not load in time), the cameras it refused.</summary>
public sealed record ApplyOutcome(long AppliedVersion, string? RefusedModel, IReadOnlyList<string> RefusedCameras);
