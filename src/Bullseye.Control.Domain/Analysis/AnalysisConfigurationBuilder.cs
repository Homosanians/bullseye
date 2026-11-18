using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Analysis;

/// <summary>One camera as the builder takes it: its effective settings, whether it has PTZ, and its zones.</summary>
public sealed record AnalysisCameraInput(string CameraId, EffectiveSettings Settings, bool Ptz, IReadOnlyList<Zone> Zones);

/// <summary>
/// What the AI host is told to do (1d D20): the box's site id, model and decoder, and each camera by its id. It has no field for a
/// camera's address, login or name, nor for a path on this box's disk: the AI host may run on another machine and never
/// connects to a camera.
/// </summary>
public sealed record AnalysisPlan(string SiteId, string Model, string HardwareDecode, IReadOnlyList<CameraAnalysisPlan> Cameras)
{
    /// <summary>True when any camera uses the detector.</summary>
    public bool AnyDetector => Cameras.Any(camera => camera.Detector);

    /// <summary>
    /// True while any module has work for the AI host (1f D18): a camera on the detector, or a camera with a module switched on, such as
    /// plates, whose tier-2 jobs the AI host runs with detection off everywhere. Then, and only then, the AI host runs and is dialled
    ///. The tier-2 queue's jobs and a running re-index join this with the queue (1f Task 9).
    /// </summary>
    public bool NeedsAiHost => Cameras.Any(camera => camera.Detector || camera.ModulesOn.Count > 0);
}

/// <summary>
/// One camera's analysis. <paramref name="Wake"/> is <c>detection.wake</c> as stored (<see cref="DetectorWake"/>); <paramref name="MeasureMotion"/>
/// says the box measures its motion: it wakes the detector, or, under always, its motion events are recorded.
/// <paramref name="MinBoxHeight"/> is a percent of the picture's height, 0 to 30, as the AI host takes it. <paramref name="WeakFloor"/> is
/// <c>detection.weak_floor</c> when <c>detection.keep_weak</c> is on, and 0 when it is off: the AI host then keeps nothing weak (F7).
/// <paramref name="MotionLookbackSeconds"/> is <c>detection.motion_lookback_seconds</c>: the seconds before a server-motion wake the
/// detector also looks at, 0 off. <paramref name="RecheckSkipped"/> is <c>detection.recheck_skipped</c>: the AI host reports what the detector had no time for.
/// </summary>
public sealed record CameraAnalysisPlan(
    string CameraId,
    bool Detector,
    IReadOnlyList<string> Wake,
    bool MeasureMotion,
    int MotionSensitivity,
    int MotionEventSensitivity,
    int RateFps,
    IReadOnlyList<string> Labels,
    double MinScore,
    double MinBoxHeight,
    bool Ptz,
    bool PtzAwayAlerts,
    IReadOnlyList<ZoneAnalysisPlan> Zones,
    double WeakFloor = 0,
    IReadOnlyList<string>? Modules = null,
    double MotionLookbackSeconds = 0,
    bool RecheckSkipped = false)
{
    /// <summary>The modules switched on for the camera, by manifest id (1f): the AI host runs tier-2 jobs only for these.</summary>
    public IReadOnlyList<string> ModulesOn => Modules ?? [];

    /// <summary>The <c>motion_source</c> an AI host from before <c>detection.wake</c> takes (<see cref="DetectorWake.LegacyMotionSource"/>).</summary>
    public string MotionSource => DetectorWake.LegacyMotionSource(Wake);
}

/// <summary>
/// A zone as the AI host takes it: its kind's name, its corners and its labels, and its own minimum height in percent, 0 for the camera's.
/// A zone's schedule, name and colour stay on the box: the control host applies the schedule to what comes back.
/// </summary>
public sealed record ZoneAnalysisPlan(string Id, string Kind, IReadOnlyList<ZonePoint> Points, IReadOnlyList<string> Labels, double MinBoxHeight);

/// <summary>From the effective settings of each camera and its zones to the <see cref="AnalysisPlan"/>. Pure.</summary>
public static class AnalysisConfigurationBuilder
{
    /// <param name="siteId">The box's site id, which the AI host puts in its track ids.</param>
    /// <param name="global">The global settings: the decoder and the model are the box's, once.</param>
    /// <param name="cameras">Every camera of the box, each with its effective settings.</param>
    /// <param name="modules">The modules' manifests (the working ones): each camera lists those switched on for it, read by their switch paths.</param>
    public static AnalysisPlan Build(string siteId, EffectiveSettings global, IEnumerable<AnalysisCameraInput> cameras, IReadOnlyList<ModuleManifest>? modules = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(siteId);
        ArgumentNullException.ThrowIfNull(global);
        ArgumentNullException.ThrowIfNull(cameras);
        return new AnalysisPlan(
            siteId,
            global.DetectionModel,
            (string)SettingsCodec.ValueOf(global, SettingPaths.HardwareDecode)!,
            [.. cameras.Select(camera => Camera(camera, modules ?? []))]);
    }

    private static CameraAnalysisPlan Camera(AnalysisCameraInput camera, IReadOnlyList<ModuleManifest> modules)
    {
        EffectiveSettings settings = camera.Settings;
        bool detector = settings.DetectionEnabled;
        return new CameraAnalysisPlan(
            camera.CameraId,
            detector,
            settings.DetectionWake,
            MeasuresMotion(settings),
            settings.MotionSensitivity,
            settings.MotionEventSensitivity,
            settings.DetectionRateFps,
            settings.DetectionLabels,
            settings.DetectionMinScore,
            settings.DetectionMinBoxHeight,
            camera.Ptz,
            settings.PtzAwayAlerts,

            // A camera off the detector needs no zones: nothing of it is analysed.
            // A privacy mask hides at display only: detection sees under it, so the AI host never hears of it.
            detector ? [.. camera.Zones.Where(zone => zone.Kind != ZoneKind.PrivacyMask).Select(Zone)] : [],
            settings.DetectionKeepWeak ? settings.DetectionWeakFloor : 0,
            [.. modules.Where(module => ModuleState.IsOnIn(module, settings)).Select(module => module.Id).Order(StringComparer.Ordinal)],
            settings.MotionLookbackSeconds,
            detector && settings.DetectionRecheckSkipped);
    }

    /// <summary>
    /// Whether the box measures its own motion on the camera: when motion wakes the detector, or under always when its motion events
    /// (<c>events.record.server_motion.motion</c>) are recorded. Otherwise nothing would use it, and it costs a decode of every frame.
    /// </summary>
    private static bool MeasuresMotion(EffectiveSettings settings) =>
        DetectorWake.Has(settings.DetectionWake, DetectorWake.Motion)
        || (DetectorWake.Has(settings.DetectionWake, DetectorWake.Always) && settings.RecordsEvent(EventRecordPaths.ServerMotion));

    /// <summary>A zone as the AI host takes it: labels only for an object mask, the labels it hides (a zone's are day one's, of no use there).</summary>
    private static ZoneAnalysisPlan Zone(Zone zone) =>
        new(zone.Id, WireKind(zone.Kind), zone.Points, zone.Kind == ZoneKind.ObjectMask ? zone.Labels : [], zone.MinBoxHeight ?? 0);

    /// <summary>
    /// A kind's name on the wire to the AI host: still the names from before a project decision (<c>alert</c> for a zone, <c>exclude</c> for an
    /// object mask), because the AI host may run on a separate box upgraded later, and one from before a project decision refuses any other
    /// name. Such a host hides every label in an object mask whatever its labels; this release's reads both names and the labels. Switch
    /// to <see cref="ZoneRules.NameOf"/> once no AI host older than this release is supported.
    /// </summary>
    public static string WireKind(ZoneKind kind) => kind switch
    {
        ZoneKind.Zone => "alert",
        ZoneKind.ObjectMask => "exclude",
        _ => ZoneRules.NameOf(kind),
    };
}
