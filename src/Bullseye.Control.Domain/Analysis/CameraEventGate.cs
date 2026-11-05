using Bullseye.Control.Domain.Events;

namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// Which camera events may alert through the matrix (1d Q6). On a camera with our detector on, our detector's zones make the
/// alerts about objects and motion, so the camera's own reports of them stop alerting: the object kinds of <c>onvif_profile_m</c> (person,
/// vehicle, face, plate) and the motion of <c>onvif_profile_t</c>. Everything our detector cannot confirm keeps the 1b matrix: tamper, audio
/// alarms and wired inputs. The camera's line crossing and intrusion keep it too: they are rules the user set on the
/// camera, a line or an area of its own, not plain object detections that our zones replace. The events stay recorded and searchable
/// either way; only their alert is gated.
/// </summary>
public static class CameraEventGate
{
    /// <summary>
    /// Whether a camera event may alert through the matrix. On a camera with our detector on: object kinds of onvif_profile_m and motion of
    /// onvif_profile_t do not (Q6); every other kind does. With the detector off: all do (1b). Our own sources (server_analytics,
    /// server_motion) never alert through this gate: only <see cref="AlertRule"/> makes their alerts.
    /// </summary>
    public static bool MayAlert(string source, string kind, bool detectorOn)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(kind);
        if (source is AnalysisSources.ServerAnalytics or AnalysisSources.ServerMotion)
        {
            return false;
        }

        return !detectorOn || !IsCoveredByTheDetector(source, kind);
    }

    /// <summary>
    /// True for a camera event our detector covers: a Profile M object (person, vehicle, face, plate) or Profile T motion. The same kinds wake
    /// the detector of a camera whose <c>detection.wake</c> holds <c>camera_events</c> (Q5).
    /// </summary>
    public static bool IsCoveredByTheDetector(string source, string kind) => Covered.Contains((source, kind));

    /// <summary>The camera events our detector covers, each source and kind (<see cref="IsCoveredByTheDetector"/>), for a query to name.</summary>
    public static IReadOnlyList<(string Source, string Kind)> Covered { get; } =
    [
        (CameraEventSources.ProfileT, CameraEventKinds.Motion),
        (CameraEventSources.ProfileM, CameraEventKinds.Person),
        (CameraEventSources.ProfileM, CameraEventKinds.Vehicle),
        (CameraEventSources.ProfileM, CameraEventKinds.Face),
        (CameraEventSources.ProfileM, CameraEventKinds.Plate),
    ];
}
