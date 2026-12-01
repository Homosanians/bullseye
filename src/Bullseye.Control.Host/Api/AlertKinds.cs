namespace Bullseye.Control.Host.Api;

/// <summary>
/// The stable names an alert of <c>GET health</c> is known by: the control plane's own, and the
/// media core's that this release knows (the media core's set grows: a kind not listed here is
/// passed on as it came, and the web app shows its message under a generic label). The web app
/// maps each to a short label; its list is <c>ALERT_KINDS</c> in <c>web/src/api/types.ts</c>, and a
/// test keeps the two the same.
/// </summary>
public static class AlertKinds
{
    // ----- Raised by the control plane -----

    /// <summary>Error: the media core does not answer. Recording may go on from its saved configuration.</summary>
    public const string MediaCoreUnreachable = "media-core-unreachable";

    /// <summary>Error, for a camera: its login cannot be opened (the key file is not the one it was sealed with); it has to be entered again. The recorder keeps it running as it runs.</summary>
    public const string CameraNeedsLogin = "camera-needs-login";

    /// <summary>Error, for a camera: the media core refused its settings, and runs older ones or none. The message has the media core's reason.</summary>
    public const string CameraRefused = "camera-refused";

    /// <summary>Error, for a camera: the media core runs the control plane's version and still has nothing of this camera.</summary>
    public const string CameraNotRecorded = "camera-not-recorded";

    /// <summary>Error: the media core refused the whole configuration and goes on with what it runs. The message has its reason.</summary>
    public const string ConfigurationRefused = "configuration-refused";

    /// <summary>
    /// Error: the media core runs a newer configuration than the database knows, and the database's would
    /// stop cameras it records, or another control plane pushes to it. Nothing is pushed until an admin
    /// confirms with <c>POST api/v1/media/replace</c>.
    /// </summary>
    public const string ConfigurationReplacementHeld = "configuration-replacement-held";

    /// <summary>Warning: the media core ran a newer configuration than the database knew; the database's replaced it, stopping nothing. Until the control plane restarts.</summary>
    public const string DatabaseBehindMediaCore = "database-behind-media-core";

    /// <summary>Warning: part of the stored settings cannot be read (made by hand or damaged); the rest is used.</summary>
    public const string SettingsUnreadable = "settings-unreadable";

    /// <summary>Warning, for a camera: part of its stored record cannot be read; it is shown without that part.</summary>
    public const string CameraRecordDamaged = "camera-record-damaged";

    /// <summary>Warning: the space limit holds fewer days of footage than the retention asks for (when the media core does not say so itself).</summary>
    public const string RetentionTargetNotMet = "retention-target-not-met";

    /// <summary>
    /// Warning, for a camera: its HTTPS certificate is not the one a user trusted (or not one the box
    /// trusts), so its ONVIF service is not connected to until a user trusts the new one.
    /// Recording over RTSP goes on.
    /// </summary>
    public const string CameraCertificateChanged = "camera-certificate-changed";

    /// <summary>Warning, for a camera: stopping its PTZ has failed for a minute, so it may be left moving. Bullseye keeps trying; the alert ends with the first stop that is sent.</summary>
    public const string PtzStopFailing = "ptz-stop-failing";

    /// <summary>
    /// Warning, for a camera: its certificate is refused because of the setting, not because it changed:
    /// "Require a trusted certificate" accepts only one from an authority this box trusts, and the camera
    /// presents another (its own pinned one, or one never trusted). Fixed by switching the setting or
    /// giving the camera a trusted certificate; trusting the certificate again would change nothing.
    /// </summary>
    public const string CameraCertificateUntrusted = "camera-certificate-untrusted";

    /// <summary>Warning: three mails in a row could not be sent. It ends with the next mail that goes, or when the mail server settings change.</summary>
    public const string MailFailing = "mail-failing";

    /// <summary>
    /// Warning: the AI host refused the detector model, or did not load it in time, and keeps the model it had; the message names the model and
    /// the cameras with detection on. For a camera: the AI host refused that camera's analysis settings. Raised from the AI host's answer to the
    /// last configuration push, and ends with the next push it takes whole (the admin has to know).
    /// </summary>
    public const string AiModelRefused = "ai-model-refused";

    /// <summary>
    /// Error: an AI module has a job that outlived its time limit and has not returned (a native call that does not come back), so it
    /// refuses every job; since when the AI host saw it. Ends when the work returns. AI load, 2026-11-15.
    /// </summary>
    public const string AiModuleStuck = "ai-module-stuck";

    /// <summary>
    /// Warning: an AI module's (or the detector's) CPU and accelerator load over the last 10 minutes is more than 3 times its usual (the
    /// 95th percentile of the day before them, at least half the day measured) and over a tenth of a core. Ends once its last 5 minutes are
    /// under 2 times the usual. AI load, 2026-11-15.
    /// </summary>
    public const string AiModuleOverUsual = "ai-module-over-usual";

    /// <summary>
    /// Error: <c>logs.sqlite</c> was refused at the start (a newer release wrote it, it cannot be read, or its migration failed) and is
    /// kept as it is; events, faces, background analysis and the audit log are off until the next start finds it usable. The message
    /// has the reason.
    /// </summary>
    public const string LogsDatabaseRefused = "logs-database-refused";
    /// <summary>
    /// Warning: an open case holds clips, and the recorder is older than the contract that can keep locked footage, so it ignores the
    /// lock and retention may delete the footage of those clips. Update the recorder.
    /// </summary>
    public const string CaseLocksUnsupported = "case-locks-unsupported";

    /// <summary>
    /// Warning, for a camera: its clock is more than 5 s from the box's, so the times in its own events are off by that much. It names the
    /// camera and the offset in plain units (<see cref="Time.ClockWords"/>), or says the clock is not set when it is more than a year out, and ends when the
    /// offset is 5 s or less. A health alert only: no notification is sent.
    /// </summary>
    public const string CameraClockDrift = "camera-clock-drift";

    /// <summary>
    /// Warning, for a camera: it refused the box's change of its time, its time zone or its NTP server. It names the camera and says which,
    /// in the box's words. Ends when the camera takes a set, or its clock setting is Off.
    /// </summary>
    public const string CameraClockRefused = "camera-clock-refused";

    /// <summary>
    /// Warning, for a camera: it had a working event subscription, lost it, and the box could not make a new one for 5 minutes (Tasks 35 and 36).
    /// A camera that never had one raises nothing; its panel says it sends no events. Ends with the next good pull.
    /// </summary>
    public const string CameraEventsFailing = "camera-events-failing";

    /// <summary>Error, for a camera: it is unreachable, no stream has received for its <c>health.stream_down_after</c> (the same moment the <c>camera_offline</c> system event opens). The Devices page shows the same camera as unreachable.</summary>
    public const string CameraOffline = "camera-offline";

    /// <summary>Warning, for a camera: it was sending video since the host started and has stopped, within <c>health.stream_down_after</c>. A camera that never connected is only connecting and raises nothing until the delay passes.</summary>
    public const string CameraReconnecting = "camera-reconnecting";

    /// <summary>For a camera, from its open <c>camera_stream_down</c> event: an error when nothing of it is recorded, a warning for a stream that is not recorded.</summary>
    public const string CameraStreamDown = "camera-stream-down";

    /// <summary>Warning, for a camera, from its open <c>camera_stream_flapping</c> event: a stream keeps dropping.</summary>
    public const string CameraStreamFlapping = "camera-stream-flapping";

    /// <summary>Warning, for a camera, from its open <c>recording_degraded</c> event: low quality only.</summary>
    public const string RecordingDegraded = "recording-degraded";

    /// <summary>Warning, for a camera, from its open <c>recording_gaps</c> event: more of its expected recording is missing than the setting allows.</summary>
    public const string RecordingGaps = "recording-gaps";

    /// <summary>Error, for the box, from an open <c>cameras_down_together</c> event: several cameras lost their streams at once.</summary>
    public const string CamerasDownTogether = "cameras-down-together";

    // ----- Raised by the media core (media_core.proto, Alert.kind) and passed on -----

    public const string DiskTooSlow = "disk-too-slow";

    public const string StorageFailing = "storage-failing";

    public const string StreamStopped = "stream-stopped";

    public const string FilesystemUnreadable = "filesystem-unreadable";

    public const string IndexRebuilt = "index-rebuilt";

    public const string RetentionPolicyInvalid = "retention-policy-invalid";

    public const string RetentionLimitNotMet = "retention-limit-not-met";

    public const string RetentionLockedExceedsLimit = "retention-locked-exceeds-limit";

    public const string RetentionLimitUnreachable = "retention-limit-unreachable";

    public const string RetentionDeleteFailed = "retention-delete-failed";

    /// <summary>Error: the configuration the media core saved could not be read at its start, so it records nothing until the control plane's push.</summary>
    public const string SavedConfigurationUnreadable = "saved-configuration-unreadable";

    /// <summary>Warning, for a camera when it is known: a row of the recorder's index makes no sense, so footage it concerns is not deleted.</summary>
    public const string IndexRowInvalid = "index-row-invalid";

    /// <summary>Warning: the recorder runs the newest settings but could not save them, so it would start with older ones.</summary>
    public const string ConfigurationNotSaved = "configuration-not-saved";

    /// <summary>Warning, for a camera: its frames are larger than the write-queue budget can hold, so they are dropped; a configuration problem, not the disk.</summary>
    public const string WriteQueueBudgetTooSmall = "write-queue-budget-too-small";

    /// <summary>Warning: the recorder cannot read the whole recordings location, so its index does not account for everything there.</summary>
    public const string IndexIncomplete = "index-incomplete";

    /// <summary>Warning: the recorder records as before but cannot feed the AI host: the analysis feed's socket cannot be made, or the AI host's key cannot be used (Phase 1d).</summary>
    public const string AnalysisFeedUnavailable = "analysis-feed-unavailable";

    /// <summary>
    /// Info, for a camera: under the automatic (space) retention, the estimated low quality history of the camera is under a day.
    /// Raised below one day, cleared above one and a half.
    /// </summary>
    public const string RetentionShortHistory = "retention-short-history";

    /// <summary>
    /// Info, for a camera: its media clock runs at the wrong rate (cheap firmware whose timestamps advance at half the speed of real
    /// time), and the media core corrects its timestamps, or stamps frames by their arrival when the rate keeps changing. Nothing is
    /// wrong with the recording from then on; the first minute or two, before the rate was measured, were stamped at the wrong rate.
    /// It stays on the camera's health while the correction lasts, but is no open problem: it is never kept as a
    /// system event with a span (<see cref="Health.HealthAlertEvents.Skipped"/>); <see cref="Health.ClockRateEntries"/> logs one
    /// finished information entry per camera and stream instead.
    /// </summary>
    public const string CameraClockRateCorrected = "camera-clock-rate-corrected";

    /// <summary>
    /// Warning, for a camera, under either strategy: event footage its mode protects (younger than its stream's event
    /// days, or within its share of the space) went for space, because nothing else was left to give up. The message says, stream by
    /// stream, how far its event footage reaches and, in days mode, by how much it is short.
    /// </summary>
    public const string RetentionEventTargetNotMet = "retention-event-target-not-met";

    /// <summary>The media core's kinds this release knows: the list in the comment of <c>Alert.kind</c> in <c>media_core.proto</c>.</summary>
    public static IReadOnlyList<string> MediaCore { get; } =
    [
        DiskTooSlow, StorageFailing, StreamStopped, FilesystemUnreadable, IndexRebuilt, RetentionPolicyInvalid,
        RetentionLimitNotMet, RetentionLockedExceedsLimit, RetentionLimitUnreachable, RetentionDeleteFailed,
        SavedConfigurationUnreadable, IndexRowInvalid, ConfigurationNotSaved, WriteQueueBudgetTooSmall, IndexIncomplete, AnalysisFeedUnavailable, RetentionShortHistory, CameraClockRateCorrected,
        RetentionEventTargetNotMet,
    ];

    /// <summary>Every kind listed above, in the order above.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        MediaCoreUnreachable, CameraNeedsLogin, CameraRefused, CameraNotRecorded, ConfigurationRefused, ConfigurationReplacementHeld,
        DatabaseBehindMediaCore, SettingsUnreadable, CameraRecordDamaged, RetentionTargetNotMet, CameraCertificateChanged, CameraCertificateUntrusted, PtzStopFailing, CaseLocksUnsupported, CameraClockDrift, CameraClockRefused, CameraEventsFailing, CameraOffline, CameraReconnecting,
        CameraStreamDown, CameraStreamFlapping, RecordingDegraded, RecordingGaps, CamerasDownTogether,
        DiskTooSlow, StorageFailing, StreamStopped, FilesystemUnreadable, IndexRebuilt, RetentionPolicyInvalid,
        RetentionLimitNotMet, RetentionLockedExceedsLimit, RetentionLimitUnreachable, RetentionDeleteFailed,
        SavedConfigurationUnreadable, IndexRowInvalid, ConfigurationNotSaved, WriteQueueBudgetTooSmall, IndexIncomplete, AnalysisFeedUnavailable, RetentionShortHistory, CameraClockRateCorrected,
        RetentionEventTargetNotMet, MailFailing, AiModelRefused, AiModuleStuck, AiModuleOverUsual, LogsDatabaseRefused,
    ];
}
