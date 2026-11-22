using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// Keeps the AI host at the box's analysis configuration (1d Task 12b). It wakes only when something it carries may have changed: a
/// settings save (the configuration holds the <c>detection.</c> and <c>analysis.</c> settings), a camera's zone list, a camera added or
/// removed, and the AI host reached again. Then it rebuilds the configuration, sets the supervisor's marker from it, and pushes it when it
/// differs from the last one pushed (a new version) or the AI host is new to it (the same version again). While nothing changes it does
/// nothing, and while no module has work for it (no camera on the detector, no camera with a module such as plates on, 1f D18) it
/// pushes nothing and the AI host is not dialled.
/// <para>
/// It also keeps the one watch of the AI host's results open, which is what notices the AI host coming and going, and hands each result
/// to <see cref="AnalysisResultsIngest"/> (Task 13): one stream, so no result is read twice and none is missed between two watchers.
/// </para>
/// </summary>
public sealed class AnalysisConfigurationPusher : BackgroundService
{
    private readonly IAiHost _ai;
    private readonly AnalysisResultsIngest _results;
    private readonly AnalysisSupervisorMarker _marker;
    private readonly SettingsStore _settings;
    private readonly ZoneStore _zones;
    private readonly CameraStore _cameras;
    private readonly PtzStore _ptz;
    private readonly ControlDatabase _database;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Library.ModelCatalogue? _catalogue;
    private readonly ModuleRegistry? _modules;

    /// <summary>Where a followed target's boxes and the watch's end go (1k): autotrack's loop, which must hear them from this one watch.</summary>
    public Autotrack.AutotrackSignals? Autotrack { get; init; }

    /// <summary>
    /// The model library (1d Task 18b): a model of it is named to the AI host only once its file is there, so the AI host never refuses a
    /// model whose file is still on its way. Without it, the model is named as the settings say.
    /// </summary>
    public Library.ModelLibrary? Models { get; init; }

    /// <summary>The cameras switched off away from home that are not fixed yet: still a PTZ camera to the AI host, away, until home. Each change is sent.</summary>
    public Ptz.PtzParking? Parking
    {
        get => _parking;
        init
        {
            _parking = value;
            if (value is not null)
            {
                value.Changed += Wake;
            }
        }
    }

    private readonly Ptz.PtzParking? _parking;

    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly SemaphoreSlim _pass = new(1, 1);
    private Wire.AnalysisConfiguration? _content;
    private long _version;
    private int _owed;
    private ApplyOutcome? _last;
    private ITimer? _retry;
    private TimeSpan _retryDelay = AiHostClient.FirstBackoff;

    public AnalysisConfigurationPusher(IAiHost ai, AnalysisResultsIngest results, AnalysisSupervisorMarker marker, SettingsStore settings, ZoneStore zones, CameraStore cameras, PtzStore ptz, ControlDatabase database, TimeProvider time, ILogger logger, ModuleRegistry? modules = null, Library.ModelCatalogue? catalogue = null)
    {
        _ai = ai ?? throw new ArgumentNullException(nameof(ai));
        _results = results ?? throw new ArgumentNullException(nameof(results));
        _marker = marker ?? throw new ArgumentNullException(nameof(marker));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _zones = zones ?? throw new ArgumentNullException(nameof(zones));
        _cameras = cameras ?? throw new ArgumentNullException(nameof(cameras));
        _ptz = ptz ?? throw new ArgumentNullException(nameof(ptz));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _modules = modules;
        _catalogue = catalogue;
        _settings.Changed += Wake;
        _zones.Changed += ZonesChanged;
        _cameras.Changed += Wake;
        _ai.Connected += Reconnected;
        _marker.ReplayChanged += Reconnected;
    }

    /// <summary>
    /// Sends the configuration again, as after the AI host came back: the model library's sync (1d Task 18b) calls it after it sent a model,
    /// so a model the AI host refused for want of its file loads now.
    /// </summary>
    public void Resend() => Reconnected();

    /// <summary>What the AI host said to the last configuration it took: the model and the cameras it refused. Null before the first.</summary>
    public ApplyOutcome? Last => Volatile.Read(ref _last);

    /// <summary>Rebuilds the configuration, sets the marker from it, and pushes it when it is due. One pass at a time.</summary>
    public async Task SyncOnceAsync(CancellationToken cancellation)
    {
        await _pass.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            AnalysisPlan plan = Build();

            // An analysis replay holds the AI host on a box where nothing else wants it: it still gets the box's configuration, so it
            // has a model in force (the replay runs on live's model and never loads one itself). The marker stays the replay's.
            bool replayOnly = !plan.NeedsAiHost && _marker.IsReplaying;
            if (!plan.NeedsAiHost && !replayOnly)
            {
                await LetGoAsync(plan, cancellation).ConfigureAwait(false);
                return;
            }

            _marker.Update(!replayOnly);

            Wire.AnalysisConfiguration content = AnalysisWire.ToWire(plan, version: 0);
            bool changed = _content is null || !_content.Equals(content);
            bool owed = Interlocked.Exchange(ref _owed, 0) == 1;
            if (!changed && !owed)
            {
                return;
            }

            if (changed)
            {
                NewVersion(content);
            }

            Wire.AnalysisConfiguration sending = content.Clone();
            sending.Version = _version;
            if (await HeldModelAsync(sending.Model, cancellation).ConfigureAwait(false) is { } running)
            {
                // Its file is not on the AI host yet: the model it runs stays named, and the library's sync pushes again once it is taken.
                sending.Model = running;
            }

            await PushAsync(sending, retry: true, limit: null, cancellation).ConfigureAwait(false);
        }
        finally
        {
            _pass.Release();
        }
    }

    /// <summary>
    /// The change to no work for the AI host (for the detector; 1f D18 for modules): one final
    /// configuration without cameras, under a new
    /// version, so that an AI host on another machine stops reading the feeds, then the marker goes, which closes the watch and drops the
    /// pooled connection. A local AI host gets the same push before the supervisor stops it: one way for both, and harmless. The final
    /// push is tried once; after it nothing dials.
    /// </summary>
    private async Task LetGoAsync(AnalysisPlan plan, CancellationToken cancellation)
    {
        CancelRetry();
        try
        {
            // A camera that had the detector or a module on: an AI host elsewhere stops reading its feed and refuses its tier-2 jobs.
            if (_content is { } previous && previous.Cameras.Any(camera => camera.Detector || camera.Modules.Count > 0))
            {
                var empty = new Wire.AnalysisConfiguration { SiteId = plan.SiteId, Model = plan.Model, HwDecode = plan.HardwareDecode };
                NewVersion(empty);
                Wire.AnalysisConfiguration sending = empty.Clone();
                sending.Version = _version;

                // It switches no model, so the short limit: a hung AI host must not hold the off edge for the model's wait.
                await PushAsync(sending, retry: false, AiHostClient.CallTimeout, cancellation).ConfigureAwait(false);
            }
        }
        finally
        {
            // Whatever the final push came to, the marker goes: no module has work.
            _marker.Update(false);
        }
    }

    /// <summary>
    /// The model the AI host runs, when <paramref name="model"/> is one of the library's that it has not been sent yet (or has under another
    /// file): naming it before its file is there makes the AI host refuse it. Null to name <paramref name="model"/>: no library, a model the
    /// library does not send (the image's own), the AI host not reached or running none, or the file already there.
    /// </summary>
    private async Task<string?> HeldModelAsync(string model, CancellationToken cancellation)
    {
        if (Models is not { } library || library.ToSend().FirstOrDefault(item => item.Name == model) is not { } item)
        {
            return null;
        }

        Wire.AiStatusReply? status;
        try
        {
            status = await _ai.StatusAsync(cancellation).ConfigureAwait(false);
        }
        catch (AiHostUnavailableException)
        {
            return null;
        }

        if (status is not { Model.Length: > 0 } || status.Model == model
            || status.SentModels.Any(sent => sent.Name == model && sent.Sha256 == item.Sha256))
        {
            return null;
        }

        return status.Model;
    }

    private void NewVersion(Wire.AnalysisConfiguration content)
    {
        // Grows with every change, and across restarts of the control host, which keeps no counter: the clock's milliseconds.
        _version = Math.Max(_version + 1, _time.GetUtcNow().ToUnixTimeMilliseconds());
        _content = content;
    }

    public override void Dispose()
    {
        _settings.Changed -= Wake;
        _zones.Changed -= ZonesChanged;
        _cameras.Changed -= Wake;
        _ai.Connected -= Reconnected;
        _marker.ReplayChanged -= Reconnected;
        CancelRetry();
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
            CancelRetry();
            await watching.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Keeps the watch open: one that faults or ends is opened again after the client's backoff, never left dead until shutdown.</summary>
    private async Task WatchAsync(CancellationToken cancellation)
    {
        TimeSpan backoff = AiHostClient.FirstBackoff;
        while (true)
        {
            string ended;
            try
            {
                await foreach (Wire.AnalysisResult result in _ai.WatchAsync(cancellation).ConfigureAwait(false))
                {
                    backoff = AiHostClient.FirstBackoff;
                    if (result.ResultCase == Wire.AnalysisResult.ResultOneofCase.Target)
                    {
                        // A followed target's box (1k D2) is autotrack's, not an event: handed to its camera's loop without waiting.
                        Autotrack?.RaiseTarget(result.Target);
                        continue;
                    }

                    // Stored as events, objects, links and best frames (Task 13), one at a time and in order; a result the log cannot
                    // take is logged by the ingest and let go, and the watch goes on.
                    _results.Apply(result);
                }

                ended = "end of the watch";
            }
            catch (Exception error) when (!cancellation.IsCancellationRequested)
            {
                ended = error.GetType().Name;
            }

            ControlLog.AiWatchFailed(_logger, ended, backoff.TotalSeconds);

            // Without the watch no box comes: every follow ends as the AI host gone (1k D9), and its camera goes back.
            Autotrack?.RaiseAiGone();
            await Task.Delay(backoff, _time, cancellation).ConfigureAwait(false);
            backoff = AiHostClient.NextBackoff(backoff);
        }
    }

    private async Task PushAsync(Wire.AnalysisConfiguration sending, bool retry, TimeSpan? limit, CancellationToken cancellation)
    {
        Wire.ApplyAnalysisReply reply;
        try
        {
            reply = await (limit is { } bound ? _ai.ApplyAsync(sending, bound, cancellation) : _ai.ApplyAsync(sending, cancellation)).ConfigureAwait(false);
        }
        catch (AiHostUnavailableException error)
        {
            ControlLog.AiConfigurationNotApplied(_logger, sending.Version, (error.InnerException ?? error).GetType().Name);
            if (retry)
            {
                // Owed: it goes with the next change, when the AI host is reached again, or after the backoff, whichever is first.
                Volatile.Write(ref _owed, 1);
                ArmRetry();
            }

            return;
        }

        CancelRetry();
        int detecting = sending.Cameras.Count(camera => camera.Detector);
        ControlLog.AiConfigurationApplied(_logger, reply.AppliedVersion, sending.Cameras.Count, detecting, sending.Model);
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

    /// <summary>A camera's analysis as it would be configured now, on the wire; null for a camera there is none of.</summary>
    public Bullseye.Contracts.Ai.CameraAnalysis? CameraOf(string cameraId) =>
        AnalysisWire.ToWire(Build(), version: 0).Cameras.FirstOrDefault(camera => camera.CameraId == cameraId);

    private AnalysisPlan Build()
    {
        StoredSettings stored = _settings.Snapshot();
        EffectiveSettings global = stored.ResolveGlobal().Settings;
        var cameras = new List<AnalysisCameraInput>();
        foreach (CameraRecord camera in _cameras.List())
        {
            EffectiveSettings settings = stored.Resolve(camera.Id).Settings;

            // Only the id goes on: the record's host, its device service and its streams' logins stay on this box.
            // PTZ controls switched off (ptz.enabled): fixed, so its zones never pause as away; once home, not while it is still going there or lost.
            bool ptz = _ptz.Capabilities(camera.Id)?.CanMove == true && (settings.PtzEnabled || Parking?.Holds(camera.Id) == true);
            IReadOnlyList<Zone> zones = settings.DetectionEnabled ? _zones.List(camera.Id) : [];
            cameras.Add(new AnalysisCameraInput(camera.Id, settings, ptz, zones));
        }

        // A module whose manifest failed, whose licence is not granted, or that is not available yet, is off everywhere: it neither starts
        // the AI host (1f D18) nor gets tier-2 jobs, which the AI host refuses.
        IReadOnlyList<ModuleManifest> modules = _modules is null ? [] : Working(_modules, _catalogue);
        return AnalysisConfigurationBuilder.Build(_database.SiteId(), global, cameras, modules);
    }

    /// <summary>
    /// The modules that may run: neither failed nor unlicensed, and available (the catalogue has a model of every task they name; a
    /// switch stored on before a module's models exist starts nothing). Only these start the AI host and get tier-2 jobs.
    /// </summary>
    internal static IReadOnlyList<ModuleManifest> Working(ModuleRegistry registry, Library.ModelCatalogue? catalogue = null) =>
        [.. registry.All.Where(module => !registry.IsFailed(module) && ModuleLicence.IsGranted(module.Id)
            && (catalogue is null || Modules.ModulesApi.ModelsCatalogued(catalogue, module)))];

    /// <summary>Wakes a pass after the backoff, which doubles from the client's first to its longest with every failure in a row.</summary>
    private void ArmRetry()
    {
        TimeSpan delay = _retryDelay;
        _retryDelay = AiHostClient.NextBackoff(delay);
        ITimer timer = _time.CreateTimer(_ => Reconnected(), null, delay, Timeout.InfiniteTimeSpan);
        Interlocked.Exchange(ref _retry, timer)?.Dispose();
    }

    private void CancelRetry()
    {
        Interlocked.Exchange(ref _retry, null)?.Dispose();
        _retryDelay = AiHostClient.FirstBackoff;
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
