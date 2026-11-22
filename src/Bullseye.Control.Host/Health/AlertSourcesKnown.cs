using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Time;

namespace Bullseye.Control.Host.Health;

/// <summary>
/// Whether the source of a health alert has measured again since this process started, so that an alert missing now means the problem is
/// gone and not that nobody has looked yet. Each source refills on its own:
/// <list type="bullet">
/// <item>a camera's clock: once it was read (or set) since the start;</item>
/// <item>mail: once a mail went, or the mail server was changed, since the start;</item>
/// <item>a PTZ stop: once the camera answered a send since the start;</item>
/// <item>the AI load: once the sampler has had <see cref="AiLoadSettle"/> to see its window again;</item>
/// <item>a camera's events: once the subscription has had <see cref="EventPathsSettle"/> to fail again;</item>
/// <item>the AI host's refusals: once it answered a configuration push;</item>
/// <item>a deleted camera: nothing of it is measured any more, and none of its alerts can show, so they are gone;</item>
/// <item>everything else is read from the media core's status or the stores, which the media core's own settle covers.</item>
/// </list>
/// </summary>
public sealed class AlertSourcesKnown
{
    /// <summary>How long the AI load sampler takes to see its 10-minute window again, with room to spare.</summary>
    public static readonly TimeSpan AiLoadSettle = TimeSpan.FromMinutes(15);

    /// <summary>How long a camera's events take to be called failing again, with room to spare.</summary>
    public static readonly TimeSpan EventPathsSettle = CameraEventPaths.FailingAlertAfter + TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time;
    private readonly CameraClockWatch? _clocks;
    private readonly MailFailureAlerts? _mail;
    private readonly PtzRoundTrips? _ptz;
    private readonly Func<ApplyOutcome?> _analysis;
    private readonly Func<string, bool> _cameraExists;
    private readonly DateTimeOffset _startedUtc;
    private readonly long _started;

    /// <param name="cameraExists">Whether a camera is still configured; a deleted camera's alerts are known to be gone.</param>
    public AlertSourcesKnown(TimeProvider time, CameraClockWatch? clocks = null, MailFailureAlerts? mail = null, PtzRoundTrips? ptz = null, Func<ApplyOutcome?>? analysis = null, Func<string, bool>? cameraExists = null)
    {
        _cameraExists = cameraExists ?? (_ => true);
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
        _clocks = clocks;
        _mail = mail;
        _ptz = ptz;
        _analysis = analysis ?? (() => null);
        _startedUtc = time.GetUtcNow();
        _started = time.GetTimestamp();
    }

    /// <summary>True when an alert of <paramref name="kind"/> for <paramref name="cameraId"/> would show now if its problem still held.</summary>
    public bool Known(string kind, string? cameraId) => (cameraId is not null && !_cameraExists(cameraId)) || kind switch
    {
        AlertKinds.CameraClockDrift or AlertKinds.CameraClockRefused =>
            cameraId is not null && _clocks?.StatusOf(cameraId) is { } clock && (clock.MeasuredAt >= _startedUtc || clock.LastSetAt >= _startedUtc),
        AlertKinds.MailFailing => _mail?.SentSinceStart == true,
        AlertKinds.PtzStopFailing => cameraId is not null && _ptz?.Last(cameraId) is { } trip && trip.At >= _startedUtc,
        AlertKinds.AiModuleStuck or AlertKinds.AiModuleOverUsual => _time.GetElapsedTime(_started) >= AiLoadSettle,
        AlertKinds.CameraEventsFailing => _time.GetElapsedTime(_started) >= EventPathsSettle,
        AlertKinds.AiModelRefused => _analysis() is not null,
        _ => true,
    };
}
