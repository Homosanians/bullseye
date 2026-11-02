using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// Tier 0 from the camera's own events (1d Q5): on a camera with our detector on (<c>detection.enabled</c>) whose
/// <c>detection.wake</c> holds <c>camera_events</c>, the start of the camera's motion (<c>onvif_profile_t.motion</c>) or of one of its Profile
/// M objects wakes the detector until <see cref="Window"/> from now, renewed every <see cref="RenewEvery"/> while the event is open; with
/// <c>sound</c>, the start of its audio alarm does the same (<see cref="WakeFor"/>). An AI host that is not dialled is no error: nothing
/// is sent and nothing is retried but the next renewal. The settings are read again at each renewal, so turning either off stops it, and
/// renewals stop at <c>events.max_duration</c> even if the event's end never arrives.
/// </summary>
public sealed class CameraEventWake : IHostedService, IDisposable
{
    /// <summary>How long one wake keeps the detector on (the plan's tier-0 constant; no setting holds it).</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    /// <summary>How often a wake is renewed while its event is open: well within <see cref="Window"/>, so the detector never lapses.</summary>
    public static readonly TimeSpan RenewEvery = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan WarnEvery = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, ITimer> _open = new(StringComparer.Ordinal);
    private readonly IEventBus _bus;
    private readonly IAiHost _ai;
    private readonly SettingsStore _settings;
    private readonly CameraStore _cameras;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly PerCameraWarnings _warnings;
    private IDisposable? _subscription;

    public CameraEventWake(IEventBus bus, IAiHost ai, SettingsStore settings, CameraStore cameras, TimeProvider time, ILoggerFactory loggers)
    {
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _ai = ai ?? throw new ArgumentNullException(nameof(ai));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _cameras = cameras ?? throw new ArgumentNullException(nameof(cameras));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = (loggers ?? throw new ArgumentNullException(nameof(loggers))).CreateLogger(ControlLog.AiCategory);
        _warnings = new PerCameraWarnings(time, WarnEvery);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscription = _bus.Subscribe("detector-wake", (change, token) => new ValueTask(HandleAsync(change, token)));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _subscription?.Dispose();
        _subscription = null;
        lock (_gate)
        {
            foreach (ITimer timer in _open.Values)
            {
                timer.Dispose();
            }

            _open.Clear();
        }
    }

    /// <summary>Wakes the detector for a camera event that starts, and stops renewing for one that ends. The bus calls this; a test may too.</summary>
    public async Task HandleAsync(EventChange change, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(change);
        BoxEvent e = change.Event;
        if (e.CameraId is not { } camera || WakeFor(e.Source, e.Kind) is null)
        {
            return;
        }

        if (change.Phase == EventPhase.Ended)
        {
            lock (_gate)
            {
                if (_open.Remove(e.Id, out ITimer? timer))
                {
                    timer.Dispose();
                }
            }

            return;
        }

        if (change.Phase != EventPhase.Started || !Wakes(e))
        {
            return;
        }

        lock (_gate)
        {
            if (_open.ContainsKey(e.Id))
            {
                return;
            }

            _open[e.Id] = _time.CreateTimer(_ => _ = RenewAsync(e), null, RenewEvery, RenewEvery);
        }

        await SendAsync(e, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// The <c>detection.wake</c> value under which a camera event wakes the detector: <c>camera_events</c> for the kinds
    /// <see cref="CameraEventGate.IsCoveredByTheDetector"/> names, <c>sound</c> for the camera's audio alarm, none for any other. Under
    /// <c>always</c> none wakes it: the detector is running already.
    /// </summary>
    internal static string? WakeFor(string source, string kind) =>
        CameraEventGate.IsCoveredByTheDetector(source, kind) ? DetectorWake.CameraEvents
        : (source, kind) == (CameraEventSources.ProfileT, CameraEventKinds.AudioAlarm) ? DetectorWake.Sound
        : null;

    /// <summary>
    /// Whether the event's camera is still there, its detector on, taking the camera's word on motion, and the event open for less than
    /// <c>events.max_duration</c>, the cap at which the box ends an event itself. Never throws: a read that fails is a no, logged.
    /// </summary>
    private bool Wakes(BoxEvent e)
    {
        string camera = e.CameraId!;
        try
        {
            if (_cameras.Find(camera) is null)
            {
                return false;
            }

            EffectiveSettings settings = _settings.Resolve(camera).Settings;
            return settings.DetectionEnabled && WakeFor(e.Source, e.Kind) is { } wake && DetectorWake.Has(settings.DetectionWake, wake)
                && _time.GetUtcNow() - e.StartUtc < settings.MaxEventDuration;
        }
#pragma warning disable CA1031 // The bus and the timer await nothing of this: a read that fails is a no, logged here.
        catch (Exception error)
#pragma warning restore CA1031
        {
            if (_warnings.Due(camera))
            {
                ControlLog.DetectorWakeFailed(_logger, camera, error.GetType().Name);
            }

            return false;
        }
    }

    /// <summary>
    /// One renewal from the timer. It stops once <see cref="Wakes"/> says no (the camera removed, its detection or the camera's word turned
    /// off, the event at its cap: an end the bus dropped never keeps the detector awake), and a renewal that lands after the end sends nothing.
    /// </summary>
    private async Task RenewAsync(BoxEvent e)
    {
        bool renew = Wakes(e);
        lock (_gate)
        {
            if (!_open.ContainsKey(e.Id))
            {
                // Ended meanwhile: the timer was disposed while this tick was on its way.
                return;
            }

            if (!renew && _open.Remove(e.Id, out ITimer? timer))
            {
                timer.Dispose();
            }
        }

        if (renew)
        {
            await SendAsync(e, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>One wake; run on its own from the timer, so it catches and logs whatever it meets.</summary>
    private async Task SendAsync(BoxEvent e, CancellationToken cancellation)
    {
        string camera = e.CameraId!;
        try
        {
            await _ai.TriggerAsync(camera, _time.GetUtcNow() + Window, e.Source, e.Kind, cancellation).ConfigureAwait(false);
        }
        catch (AiHostUnavailableException)
        {
            // Not dialled, or not answering: the detector is not running for this camera, which is no fault of the event.
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Stopping.
        }
#pragma warning disable CA1031 // Nothing awaits a renewal: every failure is logged here, never left unobserved.
        catch (Exception error)
#pragma warning restore CA1031
        {
            if (_warnings.Due(camera))
            {
                ControlLog.DetectorWakeFailed(_logger, camera, error.GetType().Name);
            }
        }
    }
}
