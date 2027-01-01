using Microsoft.AspNetCore.Mvc;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Every non-2xx answer of the API is an RFC 9457 problem with a type URI the web app branches
/// on. 401 means one thing only: there is no session. A camera that refuses its login and a
/// wrong password for this site are both 422, each with its own type.
/// <para>
/// No title, detail, hint or field message ever repeats a value the client sent: free-text
/// fields hold what people paste, and people paste passwords.
/// </para>
/// </summary>
public static class Problems
{
    public const string SessionRequired = "urn:bullseye:problem:session-required";
    public const string Forbidden = "urn:bullseye:problem:forbidden";
    public const string CrossOrigin = "urn:bullseye:problem:cross-origin";
    public const string SignInRefused = "urn:bullseye:problem:sign-in-refused";
    public const string TooManyAttempts = "urn:bullseye:problem:too-many-attempts";

    /// <summary>
    /// A request carried <c>Authorization: Bearer</c>: an access token that is not valid (or revoked, or expired), one whose maker is not
    /// an active administrator, or one sent to a route that takes none (401). The name is from when tokens were the mode's alone: programs
    /// may know it.
    /// </summary>
    public const string TokenRefused = "urn:bullseye:problem:mode-token-refused";

    /// <summary>A live access token was not given the right the route needs (403); <c>right</c> is that right's name on the wire.</summary>
    public const string TokenRightMissing = "urn:bullseye:problem:token-right-missing";

    /// <summary>
    /// A module that is not part of Bullseye may not do this, or not now (403, 409 or 429): <c>reason</c> says why, in one of the words of
    /// <see cref="ModuleRefusals"/>.
    /// </summary>
    public const string ModuleRefused = "urn:bullseye:problem:module-refused";

    /// <summary>
    /// A program's cursor is no place in the event journal (410): it is of another journal, from after a copy that was put back, or no cursor
    /// at all. <c>cursor</c> is one to go on from, once the program has read the list again.
    /// </summary>
    public const string CursorGone = "urn:bullseye:problem:cursor-gone";

    /// <summary>An access token has as many event streams open as it may (429); <c>Retry-After</c> says when to ask again.</summary>
    public const string TooManyStreams = "urn:bullseye:problem:too-many-streams";

    /// <summary>An access token has made as many requests in a minute as it may (429); <c>Retry-After</c> says when it may go on.</summary>
    public const string TooManyRequests = "urn:bullseye:problem:too-many-requests";

    /// <summary>Programs have as many pictures in the making as they may, or the encoder has no place for one more (429, with <c>Retry-After</c>).</summary>
    public const string TooManyPictures = "urn:bullseye:problem:too-many-pictures";

    public const string SetupDone = "urn:bullseye:problem:setup-done";

    /// <summary>The first-run setup came without the box's setup code, or with a wrong one (422, the field <c>setupCode</c>).</summary>
    public const string SetupCodeRefused = "urn:bullseye:problem:setup-code-refused";
    public const string Validation = "urn:bullseye:problem:validation";
    public const string NotFound = "urn:bullseye:problem:not-found";
    public const string CameraExists = "urn:bullseye:problem:camera-exists";
    public const string CameraLoginRefused = "urn:bullseye:problem:camera-login-refused";
    public const string CameraUnreachable = "urn:bullseye:problem:camera-unreachable";
    public const string AdoptionNotTested = "urn:bullseye:problem:adoption-not-tested";
    public const string MediaUnavailable = "urn:bullseye:problem:media-core-unavailable";

    /// <summary>
    /// 503: the recorder answers, and its index of the recordings is still being rebuilt after a restart, so a list of segments
    /// may be missing footage; with <c>Retry-After</c>. Not <see cref="MediaUnavailable"/>, which is a recorder that does not answer.
    /// </summary>
    public const string RecordingsIndexing = "urn:bullseye:problem:recordings-indexing";

    /// <summary>
    /// 503: <c>logs.sqlite</c> was refused at the start and is kept as it is (<c>Store.LogDatabase.Problem</c>), so what is kept in it
    /// (events, faces, background analysis, the audit log) cannot be read or changed until it is fixed. Health says why.
    /// </summary>
    public const string LogsOff = "urn:bullseye:problem:logs-off";

    /// <summary>
    /// 422: the camera answered ONVIF but did not take the stream settings asked of it (a SOAP fault), gave
    /// them in a form this box cannot read, or has no ONVIF to set them with. The detail is in this box's words.
    /// </summary>
    public const string CameraSettingsRefused = "urn:bullseye:problem:camera-settings-refused";

    /// <summary>429: a camera's stream settings were set a moment ago; with <c>Retry-After</c>.</summary>
    public const string TooManyChanges = "urn:bullseye:problem:too-many-changes";

    /// <summary>409: a change to this stream's settings is being made now; it is to be waited for, and the settings read again.</summary>
    public const string StreamBusy = "urn:bullseye:problem:stream-busy";

    /// <summary>
    /// 409: someone else, or a rule of higher priority, has the camera's PTZ now (the PTZ lock). The extensions say
    /// who in kind (<c>heldBy</c>: person, rule, autotrack, test, action or system) and for how many seconds at most (<c>retryAfterSeconds</c>).
    /// A request for the same camera while another PTZ action runs on it (a preset being saved, the self-test) is answered this way too.
    /// </summary>
    public const string PtzBusy = "urn:bullseye:problem:ptz-busy";

    /// <summary>409: a PTZ action that a stop or a newer action of the same person took over before it finished. Nothing failed.</summary>
    public const string PtzStopped = "urn:bullseye:problem:ptz-stopped";

    /// <summary>503: the camera's PTZ loop has ended and is being made again; try again in a moment.</summary>
    public const string PtzUnavailable = "urn:bullseye:problem:ptz-unavailable";

    /// <summary>422: the camera has no PTZ, or does not do what was asked of it (remove a preset, go home, take a position). The words say which.</summary>
    public const string PtzUnsupported = "urn:bullseye:problem:ptz-unsupported";

    /// <summary>422: the camera cannot be asked to save a preset: its PTZ test has not passed that, or the camera refused. The words say which.</summary>
    public const string PtzCannotSavePresets = "urn:bullseye:problem:ptz-cannot-save-presets";

    /// <summary>422: the camera answered a PTZ request with a fault, or in a form this box cannot read. The words are this box's.</summary>
    public const string PtzCameraRefused = "urn:bullseye:problem:ptz-camera-refused";

    /// <summary>
    /// 409: something uses the preset to be deleted (the home position, the move home after idle time). The <c>uses</c> extension lists
    /// each as <c>kind</c> and <c>description</c>; the request is made again with <c>force=true</c> to go on.
    /// </summary>
    public const string PtzPresetInUse = "urn:bullseye:problem:ptz-preset-in-use";

    /// <summary>
    /// 409: a new preset was asked for in a slot of the camera that already holds one. Nothing was written; saving this view over that preset is
    /// the preset's own Rewrite.
    /// </summary>
    public const string PtzSlotTaken = "urn:bullseye:problem:ptz-slot-taken";

    /// <summary>
    /// 409: no PTZ view calibration of this holder runs on the camera (never started, ended, or its lease ran out or was taken), or the axis clicked was not
    /// stepped first. The words say which.
    /// </summary>
    public const string PtzCalibrationNotStarted = "urn:bullseye:problem:ptz-calibration-not-started";

    /// <summary>422: the old middle of the picture moved the same way as the camera, so the axis is inverted; the words name the setting to turn on. Nothing is kept.</summary>
    public const string PtzCalibrationInverted = "urn:bullseye:problem:ptz-calibration-inverted";

    /// <summary>422: the calibration click was too near the middle, or the share it gives is out of range. Nothing is kept.</summary>
    public const string PtzCalibrationUnclear = "urn:bullseye:problem:ptz-calibration-unclear";

    /// <summary>422: a calibration step asked to turn one way, and the camera is at the end of its range that way. Nothing moved; turn the other way.</summary>
    public const string PtzCalibrationNoRoom = "urn:bullseye:problem:ptz-calibration-no-room";

    /// <summary>
    /// 409: the camera may not follow a target. The <c>reason</c> extension says why: <c>autotrack_off</c> (<c>autotrack.enabled</c> is off),
    /// <c>detection_off</c> (<c>detection.enabled</c> is off) or <c>no_ptz</c> (the camera has no PTZ that moves).
    /// </summary>
    public const string AutotrackOff = "urn:bullseye:problem:autotrack-off";

    /// <summary>422: a click to follow found no person or vehicle at the point, nor near it. Nothing moved.</summary>
    public const string AutotrackNothingThere = "urn:bullseye:problem:autotrack-nothing-there";

    /// <summary>503: the camera's follow cannot run now (its analysis is not running, or the box cannot follow yet). Nothing moved.</summary>
    public const string AutotrackUnavailable = "urn:bullseye:problem:autotrack-unavailable";

    /// <summary>409: the change would leave the box without an active admin (a demotion, a disabling or a deletion of the last one).</summary>
    public const string LastAdmin = "urn:bullseye:problem:last-admin";

    /// <summary>409: a built-in alert rule cannot be deleted; it can be switched off.</summary>
    public const string BuiltinRule = "urn:bullseye:problem:builtin-rule";

    /// <summary>409: the filter was made with a module's list, so it is renamed and deleted through that list; the rest of it is changed as any filter's is.</summary>
    public const string ModuleFilter = "urn:bullseye:problem:module-filter";

    /// <summary>409: a filter has a rule of this kind already; one per filter and kind.</summary>
    public const string RuleExists = "urn:bullseye:problem:rule-exists";

    /// <summary>409: the filter is still an alert rule or a feed view of the old routes; it is deleted there, for one release.</summary>
    public const string FilterInUse = "urn:bullseye:problem:filter-in-use";

    /// <summary>409 (PR 137): a rule acts box-wide, so it goes on a public filter only.</summary>
    public const string RulesPublicOnly = "urn:bullseye:problem:rules-public-only";

    /// <summary>409 (E2): an audience notifies others, so only a public filter has one.</summary>
    public const string AudiencePublicOnly = "urn:bullseye:problem:audience-public-only";

    /// <summary>429: as many filter previews as the box runs at once are running; with <c>Retry-After</c>.</summary>
    public const string TooManyPreviews = "urn:bullseye:problem:too-many-previews";

    /// <summary>429: a subscription's test asked for again too soon (the Notifications tab's "Send a test"); with <c>Retry-After</c>.</summary>
    public const string TooManyTests = "urn:bullseye:problem:too-many-tests";

    /// <summary>409: an admin asked to delete their own account.</summary>
    public const string CannotDeleteYourself = "urn:bullseye:problem:cannot-delete-yourself";

    /// <summary>403: the signed-in user must choose a new password before anything but the session routes answers.</summary>
    public const string PasswordChangeRequired = "urn:bullseye:problem:password-change-required";

    /// <summary>404: the invite is unknown, used or expired. One answer for all three, so nothing is learnt from which.</summary>
    public const string InviteNotValid = "urn:bullseye:problem:invite-not-valid";

    /// <summary>The type URI of a problem named by its last part.</summary>
    public static string Urn(string code) => "urn:bullseye:problem:" + code;

    public const string SettingsChanged = "urn:bullseye:problem:settings-changed";
    public const string SettingsUnreadable = "urn:bullseye:problem:settings-unreadable";

    /// <summary>
    /// 409: the save keeps something longer than the chosen jurisdiction preset suggests, or turns sound on against it. Nothing
    /// was saved; each field error names one setting. Sent again with <c>confirmBeyondPreset</c>, it is saved and audited.
    /// </summary>
    public const string BeyondPreset = "urn:bullseye:problem:beyond-preset";

    /// <summary>
    /// 400: the request came by a name that is not the box's (DNS rebinding): not an IP address,
    /// <c>localhost</c>, a local name or a name listed in <c>BULLSEYE_HOSTNAMES</c>. Every request
    /// is checked, the first-run setup included. The answer does not repeat the name.
    /// </summary>
    public const string UnknownHost = "urn:bullseye:problem:unknown-host";

    /// <summary>
    /// 403: behind a reverse proxy, the request came straight to the box's plain port from an
    /// address that is neither a listed proxy nor the box itself. Nothing is served off the proxy,
    /// so no password is typed into a page over plain HTTP.
    /// </summary>
    public const string NotThroughProxy = "urn:bullseye:problem:not-through-proxy";

    /// <summary>
    /// 422: every stream address of the camera holds a login where it cannot be taken out (a secret-named
    /// parameter that is no user or password name, a placeholder of the box's own, a raw @ after the host),
    /// so it cannot be adopted over ONVIF. The answer's <c>profiles</c> names the check each stream failed.
    /// The page offers to enter the stream addresses by hand.
    /// </summary>
    public const string CameraLoginInAddress = "urn:bullseye:problem:camera-login-in-address";

    /// <summary>
    /// 422: the camera answered ONVIF, but none of its profiles can be recorded. The answer's
    /// <c>profiles</c> lists each profile left out, with <c>token</c>, <c>reason</c> and a <c>detail</c> that
    /// names the check that failed and shows an address only by its shape (no value, no host); the page
    /// puts them under a "Details" disclosure.
    /// </summary>
    public const string CameraNoStream = "urn:bullseye:problem:camera-no-stream";

    /// <summary>
    /// 409: the camera's id was a deleted camera's whose recordings are still kept, and another
    /// confirmation took the next free id meanwhile, or a name given by hand makes that id.
    /// </summary>
    public const string CameraIdRetired = "urn:bullseye:problem:camera-id-retired";

    /// <summary>409: a deleted camera's footage was asked for, and the camera exists (or the recorder still runs it).</summary>
    public const string CameraNotDeleted = "urn:bullseye:problem:camera-not-deleted";

    /// <summary>503: a camera was removed with its footage, and some of the footage was not deleted yet; Storage per camera deletes the rest.</summary>
    public const string FootageNotDeleted = "urn:bullseye:problem:footage-not-deleted";

    /// <summary>
    /// 409: the media core previews as many cameras as it may at once (four), so this camera's stream test cannot run
    /// now. Another wizard is to be closed, or its adoption cancelled, and the test tried again.
    /// </summary>
    public const string PreviewsBusy = "urn:bullseye:problem:previews-busy";

    /// <summary>
    /// 422: the camera answers over HTTPS with a certificate the box does not trust. The
    /// <c>certificate</c> extension has what the box saw: its SHA-256 fingerprint, subject and validity.
    /// With <c>canTrust</c> true (trust on first use), the user may trust it after checking the
    /// fingerprint, by the found camera's id in <c>cameraId</c>; with false, the detail says why the
    /// camera cannot be added and the hints what can be changed.
    /// </summary>
    public const string CameraCertificateUntrusted = "urn:bullseye:problem:camera-certificate-untrusted";

    /// <summary>
    /// 409: the certificate to trust is not the one the box saw: the camera presented another one since
    /// the user was shown it, or none is waiting to be trusted. Nothing was trusted. The <c>certificate</c>
    /// extension, when present, has the one the box saw, to be shown and checked again.
    /// </summary>
    public const string CertificateNotShown = "urn:bullseye:problem:certificate-not-shown";

    /// <summary>409: a scan for cameras is running already; the box runs one at a time. It is to be waited for or cancelled.</summary>
    public const string ScanRunning = "urn:bullseye:problem:scan-running";

    /// <summary>409: a face coverage measurement's dense re-read is still going; a new one waits for it.</summary>
    public const string MeasureRunning = "urn:bullseye:problem:measure-running";

    /// <summary>
    /// 429: this session has as many recording files being read at once as it may (eight), with
    /// <c>Retry-After</c>. A player reads one or two; a page that opens files and never reads them is held to this.
    /// </summary>
    public const string TooManyRecordings = "urn:bullseye:problem:too-many-recordings";

    /// <summary>
    /// 415: a recording was asked for with its audio in a format the media core cannot make of it: a
    /// transcode it does not have yet, or <c>pass</c> of a codec no browser plays (G.726).
    /// </summary>
    public const string AudioFormatUnavailable = "urn:bullseye:problem:audio-format-unavailable";

    /// <summary>422: a test mail was asked for and no mail server is set up.</summary>
    public const string MailNotConfigured = "urn:bullseye:problem:mail-not-configured";

    /// <summary>422: the fragment of a moment is larger than a still may be made from (four mebibytes).</summary>
    public const string StillTooLarge = "urn:bullseye:problem:still-too-large";

    /// <summary>409: the segment holding the moment is still being written, so its picture is not ready yet.</summary>
    public const string StillNotYet = "urn:bullseye:problem:still-not-yet";

    /// <summary>503: the picture could not be made (the encoder failed or timed out). Recording is not affected.</summary>
    public const string StillUnavailable = "urn:bullseye:problem:still-unavailable";

    /// <summary>422: the address of a push subscription is not a known push service.</summary>
    public const string PushEndpointRefused = "urn:bullseye:problem:push-endpoint-refused";

    /// <summary>422: a case clip is shorter than a second or longer than six hours.</summary>
    public const string ClipTooLong = "urn:bullseye:problem:clip-too-long";

    /// <summary>422: the case holds as many clips as it may, or the box holds as many clips (or cases) as it may.</summary>
    public const string CaseFull = "urn:bullseye:problem:case-full";

    /// <summary>403 on a shared route: the link is unknown, has expired or was revoked. One answer for all three, so a link's fate is told to nobody.</summary>
    public const string ShareNotValid = "urn:bullseye:problem:share-not-valid";

    /// <summary>403 on a shared route: every device place of the link is taken, and this device is not one of them.</summary>
    public const string ShareViewersFull = "urn:bullseye:problem:share-viewers-full";

    /// <summary>
    /// 409: a sync of a camera's clock was asked while its <c>clock.sync</c> is Off. In that mode the box only reads the camera's clock and
    /// writes nothing to it; the clock setting is changed first.
    /// </summary>
    public const string ClockSyncOff = "urn:bullseye:problem:clock-sync-off";

    /// <summary>
    /// 409: a write to a module's API while the module is off on every camera, or its licence is not granted. Its reads
    /// and its delete-all route still answer: the data is kept until deleted. Also a search that asks a module's condition
    /// (plate text, a list, a person, unknown faces) while no module that offers it is on, with <c>errors</c> at that field.
    /// The <c>module</c> extension names the module.
    /// </summary>
    public const string ModuleOff = "urn:bullseye:problem:module-off";

    /// <summary>
    /// 409: accepting a calibrated face match threshold while none is proposed: too few reviewed matches, too few wrong ones, or no
    /// threshold within the setting's range keeps wrong matches under 1 in 100.
    /// </summary>
    public const string CalibrationNotProposed = "urn:bullseye:problem:calibration-not-proposed";

    /// <summary>
    /// 409: an accept named another threshold than the one proposed now (more reviews, or a threshold saved meanwhile): nothing was
    /// written; read the calibration again (PR 477).
    /// </summary>
    public const string CalibrationChanged = "urn:bullseye:problem:calibration-changed";

    /// <summary>
    /// 409: a group of unknown faces being named links to a person already enrolled whom the caller is shown. Its
    /// <c>linkedPerson</c> (<c>id</c>, <c>name</c>) is that person; the caller asks again with <c>resolve</c> <c>addToExisting</c> or
    /// <c>newPerson</c>.
    /// </summary>
    public const string FaceGroupLinked = "urn:bullseye:problem:face-group-linked";

    /// <summary>
    /// 409: a face being added to a person was split off from that person's group earlier (PR 548). Its
    /// <c>splitFrom</c> (<c>id</c>, <c>name</c>) is that person; the caller asks again with <c>confirmSplit</c> to add it all the same.
    /// </summary>
    public const string FaceSplitFrom = "urn:bullseye:problem:face-split-from";

    /// <summary>
    /// 409 (2026-12-02): a face being added to a person was said not to be them (Not &lt;name&gt;), perhaps in another tab. Its
    /// <c>notPerson</c> (<c>id</c>, <c>name</c>) is that person; the caller asks again with <c>confirmNotPerson</c> to add it all the same,
    /// which takes back the Not.
    /// </summary>
    public const string FaceNotPerson = "urn:bullseye:problem:face-not-person";

    /// <summary>
    /// 409: deleting a module's data while the module is on for any camera. Its data is deleted only while
    /// nothing writes it. The <c>module</c> extension names the module.
    /// </summary>
    public const string ModuleOn = "urn:bullseye:problem:module-on";

    /// <summary>
    /// 409 (PR 164): deleting the data of a failed module whose manifest names what another module has (its id, an own table, or
    /// anything it lost a clash over): deleting by it would delete that module's data. The <c>module</c> extension names the module.
    /// </summary>
    public const string ModuleDataShared = "urn:bullseye:problem:module-data-shared";

    /// <summary>
    /// 409: deleting a module's data that other modules' rows hang from (plates' reads of detection's objects) without
    /// naming how many go with it. The <c>dependents</c> extension lists them by module, what and how many; the request is sent again
    /// with <c>dependents</c> set to their total, so nothing is removed that the confirmation did not say.
    /// </summary>
    public const string ModuleDataDependents = "urn:bullseye:problem:module-data-dependents";

    /// <summary>
    /// 409, 413 or 422: the model library did not do what was asked. The <c>reason</c> extension says why, as a code the page
    /// says in its own words: <c>BuiltIn</c>, <c>NoSource</c>, <c>Present</c>, <c>HashDiffers</c>, <c>TooLarge</c>, <c>BadName</c>,
    /// <c>BadFamily</c>, <c>Taken</c>, <c>InUse</c>, <c>NotPending</c>, <c>NotFound</c> (not installed) or <c>NotRun</c>.
    /// </summary>
    public const string ModelLibrary = "urn:bullseye:problem:model-library";

    /// <summary>503: the AI host does not answer, so a model cannot be tested now, or an analysis replay cannot run.</summary>
    public const string AiUnavailable = "urn:bullseye:problem:ai-unavailable";

    /// <summary>422: an analysis replay's span is longer than <c>analysis.replay_max_seconds</c>; the <c>maxSeconds</c> extension says how long.</summary>
    public const string ReplayTooLong = "urn:bullseye:problem:replay-too-long";

    /// <summary>409: an analysis replay runs on the box already, one at a time; the <c>replayingUser</c> extension names whose.</summary>
    public const string ReplayBusy = "urn:bullseye:problem:replay-busy";

    /// <summary>409: System, Health was asked to dismiss an error; only a warning can be dismissed.</summary>
    public const string CannotDismissError = "urn:bullseye:problem:cannot-dismiss-error";

    /// <summary>
    /// 409: an update was not checked for or not asked. The <c>reason</c> extension says why: <c>check-off</c>
    /// (<c>updates.check</c> is off, so nothing is sent), <c>not-offered</c> (the target is not the release on offer), <c>manual-only</c>
    /// (a breaking release, another compose contract, or one past <c>minUpgradeFrom</c>), <c>updater-absent</c>, <c>busy</c> (an update
    /// is in hand), <c>pending</c> (a request waits for the updater) or <c>development-build</c> (a <c>0.0.0-*</c> build, updated by its
    /// own deploy).
    /// </summary>
    public const string Update = "urn:bullseye:problem:update";

    /// <summary>5xx: something failed on the server. Nothing about it is in the answer; the log has the type and the stack.</summary>
    public const string Internal = "urn:bullseye:problem:internal-error";

    public static IResult Of(
        int status,
        string type,
        string title,
        string? detail = null,
        IReadOnlyList<string>? hints = null,
        IReadOnlyList<FieldError>? errors = null,
        IReadOnlyDictionary<string, object?>? extensions = null)
    {
        var problem = new ProblemDetails { Status = status, Type = type, Title = title, Detail = detail };
        if (hints is not null)
        {
            problem.Extensions["hints"] = hints;
        }

        if (errors is not null)
        {
            problem.Extensions["errors"] = errors;
        }

        foreach ((string key, object? value) in extensions ?? new Dictionary<string, object?>())
        {
            problem.Extensions[key] = value;
        }

        return Results.Problem(problem);
    }

    /// <summary>422 <see cref="Validation"/> with one entry per refused field.</summary>
    public static IResult Invalid(params FieldError[] errors) =>
        Of(StatusCodes.Status422UnprocessableEntity, Validation, "The request cannot be used as it is", errors: errors);

    public static IResult Missing(string what) => Of(StatusCodes.Status404NotFound, NotFound, $"{what} was not found");

    /// <summary>401 <see cref="SessionRequired"/>: the one meaning of 401.</summary>
    public static IResult NoSession() => Of(StatusCodes.Status401Unauthorized, SessionRequired, "Sign in to go on");
}
