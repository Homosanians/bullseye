using System.Net;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Autotrack;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// Every log line of the control host's own code. No method takes a password, a session or
/// known-browser token, a camera login, a request body, or the name typed at a sign-in that
/// failed (people type passwords into that field). The client's address may be logged. The one secret printed is the first-run
/// setup code, by <see cref="SetupCodeMade"/> only, once at start: the box's log is where its owner finds it.
/// </summary>
internal static partial class ControlLog
{
    /// <summary>The category of the API's lines.</summary>
    public const string ApiCategory = "Bullseye.Control.Api";

    /// <summary>The category of the start-up lines.</summary>
    public const string HostCategory = "Bullseye.Control.Host";

    [LoggerMessage(Level = LogLevel.Information, Message = "Control plane {ProductVersion} starting: data in {DataDirectory}, keys in {KeyDirectory}, media core at {MediaCore}")]
    public static partial void Starting(ILogger logger, string productVersion, string dataDirectory, string keyDirectory, string mediaCore);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The control plane did not stop in order: a part of it failed to stop, or took longer than the {Seconds} s it has. Longest: {Longest}")]
    public static partial void StopNotInOrder(ILogger logger, double seconds, string longest, Exception? error);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The control plane cannot start: {Problem}")]
    public static partial void CannotStart(ILogger logger, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Path} may be read by other users of this machine; make it readable by the control plane's user only")]
    public static partial void OpenToOthers(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The update token cannot be written to {Path}: {Problem}. The update gate gets no answer, so an update would not begin")]
    public static partial void UpdateTokenNotWritten(ILogger logger, string path, string problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "The first admin account {User} was made {How}")]
    public static partial void FirstAdmin(ILogger logger, string user, string how);

    [LoggerMessage(Level = LogLevel.Error, Message = "The first admin account was not made: {Problem}")]
    public static partial void FirstAdminRefused(ILogger logger, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Bullseye has no account yet. First-run setup code: {Code}. Type it on the first-run screen to make the admin account; a new code is made at each start until then")]
    public static partial void SetupCodeMade(ILogger logger, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Bullseye has no account yet. The first-run setup code is the one {Variable} sets; it is not printed")]
    public static partial void SetupCodePreset(ILogger logger, string variable);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The setup code {Variable} sets is shorter than {Length} letters and digits, so it is easier to guess than one the box makes. It is used all the same; set a longer one, or leave {Variable} unset on a real installation")]
    public static partial void SetupCodePresetWeak(ILogger logger, string variable, int length);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A first-run setup from {Source} was refused: the setup code was missing or wrong. The code is in the line \"First-run setup code\" this log printed at start, or is the one BULLSEYE_SETUP_CODE sets")]
    public static partial void SetupCodeRefused(ILogger logger, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A first-run setup from {Source} was turned away for {RetryAfterSeconds} s: too many wrong setup codes")]
    public static partial void SetupTurnedAway(ILogger logger, IPAddress? source, int retryAfterSeconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Variable} is still set, but an account exists, so it changes nothing. Remove it from the environment: it is a password kept in clear beside the installation")]
    public static partial void AdminPasswordStillSet(ILogger logger, string variable);

    [LoggerMessage(Level = LogLevel.Information, Message = "The stored settings set a number of days for footage and no retention strategy: the strategy is kept at fixed days, so the limit keeps applying (change it in Settings, Retention)")]
    public static partial void RetentionKeptOnDays(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "{User} signed in from {Source}")]
    public static partial void SignedIn(ILogger logger, string user, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A sign-in from {Source} was refused: wrong user name or password")]
    public static partial void SignInRefused(ILogger logger, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A sign-in from {Source} was turned away for {RetryAfterSeconds} s: too many wrong passwords, or every password check was busy")]
    public static partial void SignInTurnedAway(ILogger logger, IPAddress? source, int retryAfterSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "{User} signed out")]
    public static partial void SignedOut(ILogger logger, string user);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An access token from {Source} was refused {Method} {Route}: no token can be used there")]
    public static partial void TokenElsewhere(ILogger logger, IPAddress? source, string method, string route);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An access token from {Source} was not valid")]
    public static partial void TokenNotValid(ILogger logger, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Access tokens from {Source} were turned away for {RetryAfterSeconds} s: too many that were not valid")]
    public static partial void TokenTurnedAway(ILogger logger, IPAddress? source, int retryAfterSeconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The access token {TokenId} from {Source} was refused {Method} {Route}: {Why}")]
    public static partial void TokenDenied(ILogger logger, string tokenId, IPAddress? source, string method, string route, string why);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The added module {ModuleId} from {Source} was refused {Method} {Route}: {Why}")]
    public static partial void ModuleDenied(ILogger logger, string moduleId, IPAddress? source, string method, string route, string why);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{UserId} was denied {Action} on camera {Camera}: {Reason}")]
    public static partial void AccessDenied(ILogger logger, string userId, AccessAction action, string camera, AccessReason reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{UserId} was denied the feature {Feature} at {Level}: {Reason}")]
    public static partial void FeatureDenied(ILogger logger, string userId, string feature, string level, AccessReason reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notifications: {UserId} was not told of {Trigger}: they do not view the feature {Feature}")]
    public static partial void NoticeSkippedForFeature(ILogger logger, string userId, string trigger, string feature);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A {Method} request to {Path} from {Source} was refused: it did not come from this site (origin {Origin}, fetch site {FetchSite})")]
    public static partial void CrossOrigin(ILogger logger, string method, PathString path, IPAddress? source, string origin, string fetchSite);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A {Method} request to {Path} had no session: {Reason}")]
    public static partial void SessionMissing(ILogger logger, string method, PathString path, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "A {Method} request to {Path} had no live session: {Reason} (user {UserId}, last used {IdleFor} ago, opened {Age} ago; sign out after inactivity {IdleLimit}, longest session {Longest})")]
    public static partial void SessionRefused(ILogger logger, string method, PathString path, string reason, string userId, string idleFor, string age, string idleLimit, string longest);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A {Method} request from {Source} was refused: it came by a name that is not the box's address, localhost, a local name or one listed in BULLSEYE_HOSTNAMES")]
    public static partial void UnknownHost(ILogger logger, string method, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A {Method} request from {Source} was refused: behind a reverse proxy, only the listed proxies and the box itself are served")]
    public static partial void NotThroughProxy(ILogger logger, string method, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A listed proxy sends X-Forwarded-Proto or X-Forwarded-Host but no X-Forwarded-For: every browser behind it counts as the proxy's address to the sign-in throttle. Have the proxy set X-Forwarded-For. Said once")]
    public static partial void ProxySendsNoForwardedFor(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "BULLSEYE_TRUSTED_PROXIES lists the wide network {Network}: everyone in it may claim any client address. List the proxy's own address or a small network")]
    public static partial void WideTrustedNetwork(ILogger logger, string network);

    [LoggerMessage(Level = LogLevel.Information, Message = "Serving HTTPS on port {HttpsPort}, and on port {HttpPort} a redirect to HTTPS on port {PublicHttpsPort}")]
    public static partial void ListeningDirect(ILogger logger, int httpsPort, int httpPort, int publicHttpsPort);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Serving HTTPS on port {HttpsPort}, and to the local network plain HTTP on port {HttpPort} (BULLSEYE_PLAIN_HTTP=1): passwords and video cross the network in clear there. Anyone else on that port is sent to HTTPS on port {PublicHttpsPort}")]
    public static partial void ListeningWithPlainHttp(ILogger logger, int httpsPort, int httpPort, int publicHttpsPort);

    [LoggerMessage(Level = LogLevel.Information, Message = "Serving plain HTTP on port {HttpPort} behind a reverse proxy; forwarded headers are believed from {TrustedProxies} only; base path {BasePath}")]
    public static partial void ListeningBehindProxy(ILogger logger, int httpPort, string trustedProxies, string basePath);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Behind a reverse proxy with no name in BULLSEYE_HOSTNAMES: only requests by an IP address, localhost or a local name are taken. List the public name the proxy serves the box by")]
    public static partial void ProxyWithoutHostnames(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "HTTPS certificate {Thumbprint} ({Source}), valid until {NotAfter:O}")]
    public static partial void Certificate(ILogger logger, string thumbprint, string source, DateTime notAfter);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The HTTPS certificate {Thumbprint} from BULLSEYE_TLS_CERT ends {NotAfter:O}: browsers refuse it after that. Replace the files and restart")]
    public static partial void CertificateEndsSoon(ILogger logger, string thumbprint, DateTime notAfter);

    [LoggerMessage(Level = LogLevel.Information, Message = "The HTTPS certificate was made by the server without a certificate authority; it is replaced by one issued by the server's local CA {Authority}, which phones can install (Settings › Network)")]
    public static partial void CertificateReissued(ILogger logger, string authority);

    [LoggerMessage(Level = LogLevel.Information, Message = "Local CA {Authority} ({FileName} in the key directory), valid until {NotAfter:O}, SHA-256 fingerprint {Fingerprint}: compare it with the one a phone shows before installing the CA")]
    public static partial void LocalAuthorityInUse(ILogger logger, string authority, string fileName, DateTime notAfter, string fingerprint);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The HTTPS certificate was issued by an earlier local CA whose file is gone; a new local CA {Authority} was made and issued a new certificate. Every phone has to install the new CA (Settings › Network). To keep the old one, stop the server and restore local-ca.pfx and tls.pfx from a backup")]
    public static partial void LocalAuthorityReplaced(ILogger logger, string authority);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The local CA {Authority} ends {NotAfter:O}; the server does not start after that. Before then, remove local-ca.pfx from the key directory and restart to make a new one, and install it on every phone")]
    public static partial void LocalAuthorityEndsSoon(ILogger logger, string authority, DateTime notAfter);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Name} is left out of the HTTPS certificate: the server's local CA issues only for private addresses and the names local, lan, home.arpa, internal and localhost. For a public name, put a reverse proxy with a certificate for it in front of the server (BULLSEYE_PROXY=1)")]
    public static partial void CertificateNameLeftOut(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "A request to {Route} from {Source} could not be read and was refused with {Status} ({Reason})")]
    public static partial void BadRequest(ILogger logger, string route, IPAddress? source, int status, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "A request to {Route} failed with {ExceptionTypes} (trace {TraceId}); the messages are left out, they may quote what was sent. Stack: {Stack}")]
    public static partial void RequestFailed(ILogger logger, string route, string exceptionTypes, string traceId, string stack);

    [LoggerMessage(Level = LogLevel.Information, Message = "A request body to {Path} from {Source} was refused: {Reason}")]
    public static partial void BodyRefused(ILogger logger, PathString path, IPAddress? source, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "A request body to {Path} from the added module {ModuleId} was refused: {Reason} ({LeftOut} more of these since the last such line)")]
    public static partial void ModuleBodyRefused(ILogger logger, string moduleId, string path, string reason, int leftOut);

    /// <summary>The category of the media link's lines.</summary>
    public const string MediaCategory = "Bullseye.Control.Media";

    [LoggerMessage(Level = LogLevel.Information, Message = "The media core answers: it runs configuration version {Version}, contract revision {Revision}")]
    public static partial void MediaCoreReachable(ILogger logger, long version, int revision);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The media core does not answer: {Reason} It records from its saved configuration; live view, playback and changes wait")]
    public static partial void MediaCoreUnreachable(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Configuration version {Version} with {Cameras} camera(s) pushed to the media core ({Outcome}): {Started} started, {Stopped} stopped, {Restarted} restarted, {Refused} camera(s) refused")]
    public static partial void ConfigurationPushed(ILogger logger, long version, int cameras, string outcome, int started, int stopped, int restarted, int refused);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Configuration version {Version} was not applied: the media core runs version {Runs}, which is newer")]
    public static partial void ConfigurationOlder(ILogger logger, long version, long runs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera} was refused by the media core in configuration version {Version}: {Reason}")]
    public static partial void CameraRefused(ILogger logger, string camera, long version, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "The footage {Cameras} camera(s)' counted events protect ({Ranges} range(s)) was refused whole by the media core, which keeps the set it holds; it is sent again when the set changes: {Reason}")]
    public static partial void EventFootageRefused(ILogger logger, int cameras, int ranges, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "The footage counted events protect was over the cap of {Cap} range(s): the smallest gaps were merged into {Ranges} range(s), which keeps more footage, never less")]
    public static partial void EventFootageCoarsened(ILogger logger, int cap, int ranges);

    [LoggerMessage(Level = LogLevel.Error, Message = "The footage counted events protect could not be built or sent ({ExceptionTypes}); the media core keeps the set it holds, and it is tried again: {Stack}")]
    public static partial void EventFootageFailed(ILogger logger, string exceptionTypes, string stack);

    [LoggerMessage(Level = LogLevel.Error, Message = "Configuration version {Version} was refused whole by the media core, which goes on with what it runs: {Reason}")]
    public static partial void ConfigurationRefused(ILogger logger, long version, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The media core runs configuration version {Runs}, newer than this database's {Database}: the database was restored from a backup or made anew. Its cameras and settings are pushed as version {Version} and replace what the media core runs; footage on disk stays")]
    public static partial void DatabaseBehindMediaCore(ILogger logger, long runs, long database, long version);

    [LoggerMessage(Level = LogLevel.Error, Message = "The media core runs configuration version {Runs}, newer than this database's {Database}, and the database's configuration would stop {Cameras} camera(s) it records (another control plane pushing: {AnotherControlPlane}). Nothing is pushed until an admin confirms the replacement with POST api/v1/media/replace")]
    public static partial void ReplacementHeld(ILogger logger, long runs, long database, int cameras, bool anotherControlPlane);

    [LoggerMessage(Level = LogLevel.Information, Message = "The replacement held since the media core ran version {Runs} is no longer held: the database's configuration stops no camera the media core runs")]
    public static partial void ReplacementReleased(ILogger logger, long runs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{User} confirmed at {At} that this database's configuration replaces version {Runs} that the media core runs; {Cameras} camera(s) it records will stop")]
    public static partial void ReplacementConfirmed(ILogger logger, string user, DateTimeOffset at, long runs, int cameras);

    [LoggerMessage(Level = LogLevel.Error, Message = "A pass of the media link failed with {ExceptionTypes}; it is tried again. The messages are left out, they may name the media core's address. Stack: {Stack}")]
    public static partial void MediaLinkFailed(ILogger logger, string exceptionTypes, string stack);

    [LoggerMessage(Level = LogLevel.Information, Message = "The id {Camera} of a deleted camera is free again: the media core holds no footage under it")]
    public static partial void RetiredIdReleased(ILogger logger, string camera);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} was deleted by {User}; its footage stays until retention removes it")]
    public static partial void CameraDeleted(ILogger logger, string camera, string user);

    [LoggerMessage(Level = LogLevel.Information, Message = "A deleted camera's footage was deleted: {Segments} segment(s), {Bytes} bytes; {Kept} segment(s) kept for cases, {Failures} left for a retry")]
    public static partial void DeletedCameraFootageDeleted(ILogger logger, int segments, long bytes, int kept, int failures);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A deleted camera's footage deletion was stopped midway: {Segments} segment(s), {Bytes} bytes deleted so far")]
    public static partial void DeletedCameraFootageStopped(ILogger logger, int segments, long bytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A deleted camera's footage deletion was stopped midway; what was deleted so far could not be read")]
    public static partial void DeletedCameraFootageStoppedUnknown(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} was renamed by {User}")]
    public static partial void CameraRenamed(ILogger logger, string camera, string user);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} was given a new login by {User}")]
    public static partial void CameraLoginReplaced(ILogger logger, string camera, string user);

    // PTZ. The audit: who did what to which camera, and what came of it. No address, login, preset name or word of a camera's.
    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ {Action} on device {Id} by {User}: {Outcome}")]
    public static partial void PtzAction(ILogger logger, string action, string id, string user, string outcome);

    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ test of device {Id}: move {CanMove}, position {CanReportPosition}, absolute {CanAbsolute}, save {CanSave}, remove {CanRemove}, home {HomeWorks}, diagonal {CanMoveDiagonally}")]
    public static partial void PtzSelfTested(ILogger logger, string id, bool canMove, bool canReportPosition, bool canAbsolute, bool canSave, bool canRemove, bool homeWorks, bool canMoveDiagonally);

    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ device {Id} not seen arriving: sent to pan {Pan} tilt {Tilt} zoom {Zoom}, last seen at pan {NowPan} tilt {NowTilt} zoom {NowZoom}, moving {Moving}")]
    public static partial void PtzNotArrived(ILogger logger, string id, double? pan, double? tilt, double? zoom, double? nowPan, double? nowTilt, double? nowZoom, bool moving);

    [LoggerMessage(Level = LogLevel.Warning, Message = "PTZ test of device {Id}: the camera refused a call: {Refusal}")]
    public static partial void PtzSelfTestRefused(ILogger logger, string id, string refusal);

    [LoggerMessage(Level = LogLevel.Debug, Message = "PTZ node of device {Id} read again in the background (has PTZ: {HasPtz}, changed: {Changed})")]
    public static partial void PtzNodeRefreshed(ILogger logger, string id, bool hasPtz, bool changed);

    [LoggerMessage(Level = LogLevel.Debug, Message = "PTZ node of device {Id} could not be read again in the background: {Reason}")]
    public static partial void PtzNodeRefreshFailed(ILogger logger, string id, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Id} was sent home after idle time (took it: {Ok}, seen there: {Verified})")]
    public static partial void PtzReturnedHome(ILogger logger, string id, bool ok, bool verified);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A stop could not be sent to device {Id}: {Problem}")]
    public static partial void PtzStopFailed(ILogger logger, string id, string problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Id} was stopped after {Tries} tries")]
    public static partial void PtzStopRecovered(ILogger logger, string id, int tries);

    // PR 257: the line that closes a run of failed stops which a preset travel or a step took the place of (the camera answered it, so the stop is not sent).
    [LoggerMessage(Level = LogLevel.Information, Message = "The stop that failed for device {Id} ({Tries} tries) is no longer needed: the camera answered a newer move")]
    public static partial void PtzStopSuperseded(ILogger logger, string id, int tries);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Id} was not sent home after idle time: {Problem}")]
    public static partial void PtzReturnHomeFailed(ILogger logger, string id, string problem);

    // How long each PTZ send took, so that a slow camera is seen before it is guessed at. The device id and a number of milliseconds, nothing else.
    [LoggerMessage(Level = LogLevel.Debug, Message = "PTZ {Kind} sent to device {Id} in {Milliseconds} ms")]
    public static partial void PtzSent(ILogger logger, string id, string kind, long milliseconds);

    // The exact velocity sent and the space it was named in (an ONVIF URI, never an address), so that a camera that goes the wrong way can be shown what it was told.
    // PTZ taps (2026-10-27): with the kind of request (a held move or a pulse) and the camera's timeout, at Information, so that a camera that still jumps on
    // a tap shows what it was sent without turning on debug logging. At Information only for the first send of a move and a turn (a
    // joystick sends several a second, a hold refreshes every two seconds); the same move again is at Debug.
    // PTZ timeouts (2026-10-29): the length asked (when the box stops it) and the timeout the camera was told, which is rounded up to whole seconds.
    [LoggerMessage(Message = "PTZ ContinuousMove ({Kind}) for device {Id}: pan {Pan} tilt {Tilt} zoom {Zoom} in {Space}, for {LengthMs} ms, camera timeout {TimeoutMs} ms")]
    public static partial void PtzVelocitySent(ILogger logger, LogLevel level, string kind, string id, double pan, double tilt, double zoom, string space, long lengthMs, long timeoutMs);

    // The one-axis brief (some cameras do not turn on a diagonal move): a held move with pan and tilt both, sent on its larger axis only. At Information for the first of a direction, at Debug again (a joystick
    // sends several a second), as PtzVelocitySent.
    [LoggerMessage(Message = "PTZ held move for device {Id} sent on one axis, as the camera moves on one axis at a time: pan {Pan} tilt {Tilt} asked, pan {SentPan} tilt {SentTilt} sent")]
    public static partial void PtzMoveOneAxis(ILogger logger, LogLevel level, string id, double pan, double tilt, double sentPan, double sentTilt);

    // The same for a relative or an absolute move (a step, a click to move): the translation or position sent and its space. At Information
    // (click to move misses on a Dahua): one line a click, so a click shows the mode it went by without turning on debug logging.
    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ {Kind} move for device {Id}: pan {Pan} tilt {Tilt} zoom {Zoom} in {Space}")]
    public static partial void PtzStepSent(ILogger logger, string id, string kind, double? pan, double? tilt, double? zoom, string space);

    // Click to move's fallback chain (2026-11-15): a pulse sent, and what a checked move was seen to do and by what.
    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ pulse for device {Id}: pan {Pan} tilt {Tilt} for {Milliseconds} ms")]
    public static partial void PtzPulseSent(ILogger logger, string id, double pan, double tilt, long milliseconds);

    // 2026-11-16: a camera that holds a click's move for seconds (the fence camera) is given up on and the move counts as sent.
    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ {Kind} move of device {Id} not answered in {Milliseconds} ms: counted as sent")]
    public static partial void PtzMoveUnanswered(ILogger logger, string id, string kind, long milliseconds);

    // 2026-11-18: a step neither answered nor seen to turn is cancelled, which closes its connection, so that the camera can serve what comes next.
    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ step of device {Id} given up on after {Milliseconds} ms: no answer and no turn seen")]
    public static partial void PtzStepAbandoned(ILogger logger, string id, long milliseconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ {Kind} move of device {Id} checked by its {SeenBy}: {Verdict}")]
    public static partial void PtzStepChecked(ILogger logger, string id, string kind, string seenBy, string verdict);

    // The PTZ view calibration: the step sent on one axis (the position and the amount after clamping), and the share measured and kept.
    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ calibration step for device {Id}: {Axis} to {Target}, sent {Amount}")]
    public static partial void PtzCalibrationStepSent(ILogger logger, string id, string axis, double target, double amount);

    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ calibration step for device {Id}: {Axis} commanded {Commanded}, reached {Reached} (reported by the camera: {Reported})")]
    public static partial void PtzCalibrationStepReached(ILogger logger, string id, string axis, double commanded, double reached, bool reported);

    // The calibration's lease ran out with no end (the page was closed): the camera is put back at the start, or why not.
    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ calibration of device {Id} ran out: camera {Outcome}")]
    public static partial void PtzCalibrationReturned(ILogger logger, string id, string outcome);

    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ calibration of device {Id}: {Axis} share {Share}")]
    public static partial void PtzCalibrated(ILogger logger, string id, string axis, double share);

    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ response of device {Id}: step delay {StepDelayMs} ms, step time {StepTimeMs} ms, pan speeds {PanSteps}, tilt speeds {TiltSteps}, continuous pan {PanContinuous}, continuous tilt {TiltContinuous}")]
    public static partial void PtzResponseMeasured(ILogger logger, string id, int? stepDelayMs, int? stepTimeMs, int panSteps, int tiltSteps, bool panContinuous, bool tiltContinuous);

    [LoggerMessage(Level = LogLevel.Warning, Message = "PTZ response measurement of device {Id}: {Problem}")]
    public static partial void PtzResponseProblem(ILogger logger, string id, string problem);

    // Autotrack: a follow's start and end at Information, with what started it and why it ended.
    [LoggerMessage(Level = LogLevel.Information, Message = "Autotrack started on device {Id}: track {TrackId} ({Label}), started by {StartedBy}, moving in {Mode}")]
    public static partial void AutotrackStarted(ILogger logger, string id, string trackId, string label, string startedBy, string mode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Autotrack on device {Id} moves in pulses from now: its steps were seen not to turn it")]
    public static partial void AutotrackPulses(ILogger logger, string id);

    // Every autotrack command (2026-11-16): what it aimed at and why, so a drift can be read from the box's log. Shares of the picture. Information for a
    // changed command, Debug for the same one sent again; the caller gives the level.
    [LoggerMessage(Message = "Autotrack on device {Id} sends {Command} in {Mode}: aim {AimX:F3},{AimY:F3}, box {Left:F3},{Top:F3} {Width:F3}x{Height:F3}, velocity {PaceRight:F3},{PaceUp:F3}, planned {PlannedRight:F3},{PlannedUp:F3}, capped {Capped}")]
    public static partial void AutotrackMove(
        ILogger logger, LogLevel level, string id, AutotrackCommand command, AutotrackMoveKind mode, double aimX, double aimY, double left, double top, double width, double height, double paceRight, double paceUp, double plannedRight, double plannedUp, bool capped);

    [LoggerMessage(Message = "Autotrack on device {Id} sends {Command}")]
    public static partial void AutotrackCommandSent(ILogger logger, LogLevel level, string id, AutotrackCommand command);

    // 2026-11-22 (Dune): an axis held at an end of its range sends no move that way, so it shows here once a follow, with where the camera was read.
    [LoggerMessage(Level = LogLevel.Information, Message = "Autotrack on device {Id} holds its {Axis} at the {End} end of its range, read at {At:F3}: no move that way for {Seconds} s")]
    public static partial void AutotrackEndHeld(ILogger logger, string id, string axis, string end, double at, long seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Autotrack on device {Id} saw its pan cross its seam: it turns all the way round, and no pan end is learnt on it")]
    public static partial void AutotrackPanWraps(ILogger logger, string id);

    [LoggerMessage(Level = LogLevel.Information, Message = "Autotrack ended on device {Id}: track {TrackId}, reason {Reason}, {Retakes} retakes, after {Seconds} s")]
    public static partial void AutotrackEnded(ILogger logger, string id, string trackId, string reason, int retakes, long seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Autotrack on device {Id} took track {TrackId} for the lost track {LostTrackId}")]
    public static partial void AutotrackRetook(ILogger logger, string id, string lostTrackId, string trackId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Autotrack on device {Id}: a command failed ({Problem}: {Title})")]
    public static partial void AutotrackCommandFailed(ILogger logger, string id, string problem, string title);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Autotrack on device {Id}: the image motion of a command was not sent to the AI host ({Why})")]
    public static partial void AutotrackMotionNotSent(ILogger logger, string id, string why);

    [LoggerMessage(Level = LogLevel.Information, Message = "Autotrack on device {Id} stops the camera before it goes back ({Reason})")]
    public static partial void AutotrackStopping(ILogger logger, string id, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A listener of autotrack on device {Id} failed ({ErrorType})")]
    public static partial void AutotrackListenerFailed(ILogger logger, string id, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Autotrack's loop on device {Id} failed ({ErrorType}); the follow ends")]
    public static partial void AutotrackFailed(ILogger logger, string id, string errorType);

    // Each firing of a filter's follow rule, once per track and outcome: what it came to (started, skipped and why).
    [LoggerMessage(Level = LogLevel.Information, Message = "Autotrack rule of filter {FilterId} on device {Id}: track {TrackId} ({Label}) {Outcome}")]
    public static partial void AutotrackRuleFired(ILogger logger, string id, string filterId, string trackId, string label, string outcome);

    [LoggerMessage(Level = LogLevel.Information, Message = "Autotrack rule of filter {FilterId} on device {Id}: track {TrackId} ({Label}) skipped, already following track {FollowedTrackId}")]
    public static partial void AutotrackRuleKept(ILogger logger, string id, string filterId, string trackId, string label, string followedTrackId);

    // autotrack.prefer_people: a filter's follow of a vehicle moved to a person who came into view.
    [LoggerMessage(Level = LogLevel.Information, Message = "Autotrack on device {Id} moved from track {FromTrackId} ({FromLabel}) to track {TrackId} ({Label}): a person first")]
    public static partial void AutotrackSwitched(ILogger logger, string id, string fromTrackId, string fromLabel, string trackId, string label);

    // The page's measurement from the picture, so that a refused one can be told from the box's log (2026-10-30: why a Dahua's pan was refused was not): what it measured for a
    // click, and why it refused one. Numbers the API checked and a reason from its fixed list only; nothing else the page writes.
    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ calibration of device {Id} measured from the picture: {Axis} stage {Stage}, middle moved dx {Dx} dy {Dy} (whole picture dx {CoarseDx} dy {CoarseDy}), confidence {Confidence}, turned {Direction}")]
    public static partial void PtzCalibrationMeasuredFromPicture(ILogger logger, string id, string axis, int stage, string direction, double dx, double dy, double? coarseDx, double? coarseDy, double confidence);

    [LoggerMessage(Level = LogLevel.Information, Message = "PTZ calibration of device {Id}: measurement from the picture refused, {Axis} stage {Stage}, {Reason} (dx {Dx} dy {Dy}, confidence {Confidence}, turned {Direction})")]
    public static partial void PtzCalibrationRefusedFromPicture(ILogger logger, string id, string axis, int stage, string direction, string reason, double? dx, double? dy, double? confidence);

    // Where the time of one move went, from the request to the camera's answer.
    [LoggerMessage(Level = LogLevel.Debug, Message = "PTZ move of device {Id}: prepare {Prepare} ms, queue {Queue} ms, send {Send} ms, sent {Sent}")]
    public static partial void PtzMoveTimed(ILogger logger, string id, long prepare, long queue, long send, bool sent);

    // Stream tuning. The changes are the user's numbers and the two codec names, never a camera's words.
    [LoggerMessage(Level = LogLevel.Information, Message = "Stream {Role} of {Kind} {Id} was tuned by {User}: {Changes}; {Differences} not taken as asked; restart expected: {Restart}")]
    public static partial void StreamTuned(ILogger logger, string role, string kind, string id, string user, string changes, int differences, bool restart);

    [LoggerMessage(Level = LogLevel.Information, Message = "Tuning stream {Role} of {Kind} {Id} for {User} did not go through: {Failure}")]
    public static partial void StreamTuneRefused(ILogger logger, string role, string kind, string id, string user, Bullseye.Control.Host.Adoption.TuneFailure failure);

    // A camera's audio over ONVIF. Encodings, states and counts only, never a camera's words.
    [LoggerMessage(Level = LogLevel.Information, Message = "The audio of camera {Camera} was read: input {HasInput}; {Streams}")]
    public static partial void AudioRead(ILogger logger, string camera, bool hasInput, string streams);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The audio of camera {Camera} could not be read: {Failure}")]
    public static partial void AudioReadFailed(ILogger logger, string camera, Bullseye.Control.Host.Adoption.TuneFailure failure);

    // The talk check: counts and this box's own words only, never what a camera answered.
    [LoggerMessage(Level = LogLevel.Information, Message = "The talk check of camera {Camera}: {Answered} of {Probes} stream probes answered, {Reads} talk profile reads; {Result}")]
    public static partial void TalkChecked(ILogger logger, string camera, int answered, int probes, int reads, string result);

    [LoggerMessage(Level = LogLevel.Information, Message = "The talk check of camera {Camera} was cut short; its audio was read, and talk stays as it was until the next refresh")]
    public static partial void TalkCheckCut(ILogger logger, string camera);

    // The wanted camera settings: the box's own codec names only, never what a camera answered.
    [LoggerMessage(Level = LogLevel.Information, Message = "The {Role} stream {Kind} of camera {Camera} was set to the wanted {Codec}; {Differences} not taken as asked; restart expected: {Restart}")]
    public static partial void WantedCodecSet(ILogger logger, string camera, string role, string kind, string codec, int differences, bool restart);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Setting the {Role} stream {Kind} of camera {Camera} to the wanted {Codec} did not go through: {Failure}")]
    public static partial void WantedCodecRefused(ILogger logger, string camera, string role, string kind, string codec, Bullseye.Control.Host.Adoption.TuneFailure failure);

    [LoggerMessage(Level = LogLevel.Information, Message = "The {Role} stream of camera {Camera} offers none of the wanted {Kind} codecs; it is left as it is")]
    public static partial void WantedCodecNoneOffered(ILogger logger, string camera, string role, string kind);

    [LoggerMessage(Level = LogLevel.Information, Message = "The {Role} stream of camera {Camera} keeps the video codec set by hand ({Codec}); the wanted codecs leave it alone")]
    public static partial void WantedCodecKeptByHand(ILogger logger, string camera, string role, string codec);

    [LoggerMessage(Level = LogLevel.Information, Message = "The {Role} stream audio of camera {Camera} was set by {User}: {Changes}; {Differences} not taken as asked; restart expected: {Restart}")]
    public static partial void AudioEncoderSet(ILogger logger, string camera, string role, string user, string changes, int differences, bool restart);

    [LoggerMessage(Level = LogLevel.Information, Message = "Setting the {Role} stream audio of camera {Camera} for {User} did not go through: {Failure}")]
    public static partial void AudioEncoderRefused(ILogger logger, string camera, string role, string user, Bullseye.Control.Host.Adoption.TuneFailure failure);

    // The adoption wizard. No line takes a name, an address, a user name or a body: names and
    // addresses are free text people paste into, and an address may hold what works like a password.
    public const string AdoptionCategory = "Bullseye.Control.Adoption";

    [LoggerMessage(Level = LogLevel.Information, Message = "Adoption {Adoption} began, by {How}")]
    public static partial void AdoptionBegun(ILogger logger, string adoption, string how);

    [LoggerMessage(Level = LogLevel.Information, Message = "Adoption {Adoption} was forgotten with its login: {Reason}")]
    public static partial void AdoptionForgotten(ILogger logger, string adoption, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Adoption {Adoption} was tested: {Connected} of {Streams} stream(s) delivered a picture, passed {Passed}")]
    public static partial void AdoptionTested(ILogger logger, string adoption, bool passed, int connected, int streams);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera} presented the HTTPS certificate {Presented}, not the trusted {Trusted}; it is not used until a user trusts the new one")]
    public static partial void CameraCertificateChanged(ILogger logger, string camera, string presented, string trusted);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera} presented the HTTPS certificate {Presented}, which this box does not trust (certificate trust: {Trust})")]
    public static partial void CameraCertificateUntrusted(ILogger logger, string camera, string presented, Bullseye.Control.Domain.Settings.CameraTlsTrust trust);

    [LoggerMessage(Level = LogLevel.Information, Message = "A camera being added presented the HTTPS certificate {Presented}, which this box does not trust yet (certificate trust: {Trust})")]
    public static partial void NewCameraCertificateUntrusted(ILogger logger, string presented, Bullseye.Control.Domain.Settings.CameraTlsTrust trust);

    [LoggerMessage(Level = LogLevel.Information, Message = "{User} trusted the HTTPS certificate {Fingerprint} of {Camera}")]
    public static partial void CertificateTrusted(ILogger logger, string user, string fingerprint, string camera);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} presents its trusted HTTPS certificate {Fingerprint} again")]
    public static partial void CameraCertificateBack(ILogger logger, string camera, string fingerprint);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera}: the HTTPS certificate it presented could not be written ({Problem})")]
    public static partial void CameraCertificateFlushFailed(ILogger logger, string camera, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The certificates of the HTTPS cameras could not be checked: {Problem}")]
    public static partial void CertificateWatchFailed(ILogger logger, string problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} was adopted (adoption {Adoption}); recording starts")]
    public static partial void CameraAdopted(ILogger logger, string camera, string adoption);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The media core was not told to stop preview {Preview}; it ends by itself with its lifetime")]
    public static partial void PreviewNotStopped(ILogger logger, string preview);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A request from {Source} asked the wizard to reach an address that is not on a local network; it was refused")]
    public static partial void CameraAddressRefused(ILogger logger, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Information, Message = "Discovery found {Found} device(s); {Listed} listed, {Refused} not on a local network or not usable, {Adopted} already devices")]
    public static partial void DiscoveryListed(ILogger logger, int found, int listed, int refused, int adopted);

    [LoggerMessage(Level = LogLevel.Information, Message = "A probe found no ONVIF answer on {Ports} port(s)")]
    public static partial void ProbeFoundNothing(ILogger logger, int ports);

    [LoggerMessage(Level = LogLevel.Information, Message = "A {Kind} scan began: {Total} step(s)")]
    public static partial void ScanStarted(ILogger logger, Bullseye.Control.Host.Adoption.ScanKind kind, long total);

    [LoggerMessage(Level = LogLevel.Information, Message = "A {Kind} scan ended {State}; {Found} camera(s) found")]
    public static partial void ScanEnded(ILogger logger, Bullseye.Control.Host.Adoption.ScanKind kind, Bullseye.Control.Host.Adoption.ScanState state, int found);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A {Kind} scan stopped on an error: {Error}")]
    public static partial void ScanFailed(ILogger logger, Bullseye.Control.Host.Adoption.ScanKind kind, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "A camera login was refused by the camera (adoption not begun): {Failure}")]
    public static partial void CameraLoginRefused(ILogger logger, Bullseye.Control.Onvif.OnvifFailure failure);

    [LoggerMessage(Level = LogLevel.Information, Message = "A camera could not be read (adoption not begun): {Failure}")]
    public static partial void CameraNotRead(ILogger logger, Bullseye.Control.Onvif.OnvifFailure failure);

    /// <summary>Names the check that failed. Every argument is box text or made harmless: no value, no host, no reply text.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "A camera could not be read (adoption not begun): {Failure} ({ExceptionType}, fault {FaultCode}, HTTP {HttpStatus}); the check that failed: {Check}")]
    public static partial void CameraNotReadBecause(ILogger logger, Bullseye.Control.Onvif.OnvifFailure failure, string exceptionType, string faultCode, string httpStatus, string check);

    [LoggerMessage(Level = LogLevel.Information, Message = "A camera profile was not offered ({Reason}): {Detail}")]
    public static partial void ProfileNotOffered(ILogger logger, Bullseye.Control.Onvif.ProfileSkip reason, string detail);

    [LoggerMessage(Level = LogLevel.Information, Message = "The global settings were changed by {User} to revision {Revision}: {Settings} (pushed to the media core: {Pushed})")]
    public static partial void GlobalSettingsChanged(ILogger logger, string user, long revision, string settings, bool pushed);

    [LoggerMessage(Level = LogLevel.Information, Message = "The settings of camera {Camera} were changed by {User} to revision {Revision}: {Settings} (pushed to the media core: {Pushed})")]
    public static partial void CameraSettingsChanged(ILogger logger, string camera, string user, long revision, string settings, bool pushed);

    // The video relay. No line holds a ticket, a cookie or a byte of video.

    [LoggerMessage(Level = LogLevel.Error, Message = "{Path} did not hold a media ticket key; it was moved to {SetAside} and a new key was made. Tickets signed with the old key are refused until they expire")]
    public static partial void TicketKeySetAside(ILogger logger, string path, string setAside);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Path} did not hold the key of the event cursors; it was moved to {SetAside} and a new key was made. Programs that read events with a cursor given before read their list again")]
    public static partial void CursorKeySetAside(ILogger logger, string path, string setAside);

    [LoggerMessage(Level = LogLevel.Error, Message = "The key of the event cursors, {Path}, could not be read or made: {Problem} A key held in memory is used until the next start; programs that read events with a cursor given under another key read their list again")]
    public static partial void CursorKeyUnusable(ILogger logger, string path, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The media core refused a media ticket; {Path} was read again (the key changed: {Changed})")]
    public static partial void TicketKeyReloaded(ILogger logger, string path, bool changed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The media core refused a media ticket and {Path} could not be read again: {Problem}")]
    public static partial void TicketKeyUnreadable(ILogger logger, string path, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The media core refused the relay's ticket for {Kind} of {Camera}/{Stream}; the browser was told the recorder does not answer")]
    public static partial void TicketRefused(ILogger logger, string kind, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Information, Message = "{User} started {Kind} of {Camera}/{Stream}")]
    public static partial void VideoStarted(ILogger logger, string user, string kind, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Kind} of {Camera}/{Stream} ended: {End}, close code {Code}")]
    public static partial void VideoEnded(ILogger logger, string kind, string camera, string stream, Bullseye.Control.Host.Media.RelayEnd end, int code);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Kind} of {Camera}/{Stream} was not opened: the media core answered {Status}")]
    public static partial void VideoRefused(ILogger logger, string kind, string camera, string stream, int status);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Recording {Camera}/{Stream}/{Start} answered {Status} to {User}")]
    public static partial void RecordingServed(ILogger logger, string camera, string stream, long start, int status, string user);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recording {Camera}/{Stream}/{Start} broke off while it was relayed: the media core's answer could not be read to its end")]
    public static partial void RecordingBroken(ILogger logger, string camera, string stream, long start);

    [LoggerMessage(Level = LogLevel.Information, Message = "A session asked for more than {Limit} recordings at once; one was refused")]
    public static partial void RecordingsBusy(ILogger logger, int limit);

    // Users and invites. The file's other lines carry no event ids, so these carry none either.
    // No line here holds a password, an invite token or an e-mail address.
    [LoggerMessage(Level = LogLevel.Warning, Message = "The stored {Which} scope of user {UserId} cannot be read; the user is given no cameras until an admin sets it again")]
    public static partial void DamagedScope(ILogger logger, string userId, string which);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Admin} made user {UserId} ({Level}, {Status})")]
    public static partial void UserCreated(ILogger logger, string admin, string userId, string level, string status);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Admin} changed user {UserId}; their sessions ended: {SessionsEnded}")]
    public static partial void UserChanged(ILogger logger, string admin, string userId, bool sessionsEnded);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Admin} deleted user {UserId}")]
    public static partial void UserDeleted(ILogger logger, string admin, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Admin} made a new invite for user {UserId}")]
    public static partial void InviteIssued(ILogger logger, string admin, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Admin} set a new password for user {UserId}, to be changed at the next sign-in")]
    public static partial void PasswordSetByAdmin(ILogger logger, string admin, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "{User} accepted an invite from {Source}")]
    public static partial void InviteAccepted(ILogger logger, string user, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An invite from {Source} was not valid: unknown, used or expired")]
    public static partial void InviteRefused(ILogger logger, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Invite attempts from {Source} were turned away for {RetryAfterSeconds} s: too many that were not valid")]
    public static partial void InviteTurnedAway(ILogger logger, IPAddress? source, int retryAfterSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "{User} changed their password from {Source}")]
    public static partial void PasswordChanged(ILogger logger, string user, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A password change from {Source} was refused: the current password was wrong")]
    public static partial void PasswordChangeRefused(ILogger logger, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Information, Message = "{UserId} asked for {Method} {Path} and must change their password first")]
    public static partial void PasswordChangeRequired(ILogger logger, string userId, string method, PathString path);

    // The event log, the event bus and the audit writer. This file sets no event
    // ids on any line, so none is set here either. No line holds an
    // address, a token or a camera's login; a camera is named by its id.

    [LoggerMessage(Level = LogLevel.Error, Message = "{Path} is not in use: {Reason}. It is kept as it is; events, faces, background analysis and the audit log are off until it is fixed. System, Health says how")]
    public static partial void LogsRefused(ILogger logger, string path, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The old copy {Path} of the logs database (version {Version}) could not be deleted ({Error}); it stays")]
    public static partial void LogsCopyNotDeleted(ILogger logger, string path, int version, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The event subscriber {Subscriber} cannot keep up: its queue of {Queue} is full and its oldest changes are dropped ({Dropped} in this run)")]
    public static partial void EventSubscriberFull(ILogger logger, string subscriber, long dropped, int queue);

    [LoggerMessage(Level = LogLevel.Error, Message = "The event subscriber {Subscriber} failed on a change ({ErrorType}); it goes on with the next")]
    public static partial void EventSubscriberFailed(ILogger logger, string subscriber, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "An event ({Source}, {Kind}) could not be written to the event log ({ErrorType}); it is held and published all the same")]
    public static partial void EventNotWritten(ILogger logger, string source, string kind, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera} has a health problem ({Kind}): an event was started")]
    public static partial void HealthProblemStarted(ILogger logger, string camera, string kind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} health problem ({Kind}) ended: {Why}")]
    public static partial void HealthProblemEnded(ILogger logger, string camera, string kind, string why);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Health: no fresh status from the recorder for {Seconds} s; no camera is judged until one is read, and none is told")]
    public static partial void HealthStatusStale(ILogger logger, int seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Health: a fresh status from the recorder was read; cameras are judged again")]
    public static partial void HealthStatusFresh(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The health pass ran late, {Seconds} s after the one before; cameras are judged on the newest status read only, and the delay does not count as silence")]
    public static partial void HealthPassLate(ILogger logger, int seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "The health pass runs on time again")]
    public static partial void HealthPassOnTime(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "The recorder process has not answered for {Seconds} s: one event was started for it, and no camera is judged until it answers")]
    public static partial void RecorderUnreachableEvent(ILogger logger, int seconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "The recorder has given no fresh status for {Seconds} s: one event was started for it, and no camera is judged until a fresh status is read")]
    public static partial void RecorderStaleEvent(ILogger logger, int seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "The recorder process answers again: its event ended, and every camera has a fresh offline delay")]
    public static partial void RecorderAnswersAgain(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recorded that Bullseye was down from {Start} to {End} ({Reason})")]
    public static partial void OutageRecorded(ILogger logger, DateTimeOffset start, DateTimeOffset end, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The recorder's outages could not be acknowledged ({ErrorType}); they are taken again at a later pass")]
    public static partial void OutagesNotAcknowledged(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The system event watch failed on a pass ({ErrorType}); it tries again at the next")]
    public static partial void SystemEventWatchFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The recording gaps watch failed on a pass ({ErrorType}); it tries again at the next")]
    public static partial void RecordingGapsWatchFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The audit queue of {Queue} is full: {Dropped} entries have been dropped so far")]
    public static partial void AuditDropped(ILogger logger, long dropped, int queue);

    [LoggerMessage(Level = LogLevel.Error, Message = "A batch of {Count} audit entries could not be written ({ErrorType}); the batch is lost")]
    public static partial void AuditNotWritten(ILogger logger, int count, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "The {Log} log was purged: {Removed} rows removed (older than {Days} days, or beyond {Cap} rows)")]
    public static partial void LogPurged(ILogger logger, string log, int removed, int days, int cap);

    [LoggerMessage(Level = LogLevel.Error, Message = "The {Log} log could not be purged ({ErrorType}); it is tried again tomorrow")]
    public static partial void LogPurgeFailed(ILogger logger, string log, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "{User} opened the event stream")]
    public static partial void EventStreamOpened(ILogger logger, string user);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The program {ProgramId} asks too often: more than {Limit} requests in a minute")]
    public static partial void ProgramAsksTooOften(ILogger logger, string programId, int limit);

    [LoggerMessage(Level = LogLevel.Information, Message = "The program {ProgramId} opened a stream of events")]
    public static partial void ProgramStreamOpened(ILogger logger, string programId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A program's stream of events was closed: the events could not be read ({Error})")]
    public static partial void ProgramStreamFailed(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "The added module {Source} opened its channel ({LeftOut} more times since the last such line)")]
    public static partial void ModuleChannelOpened(ILogger logger, string source, int leftOut);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The channel of the added module {Source} was closed: where the module stands could not be read ({Error}; {LeftOut} more times since the last such line)")]
    public static partial void ModuleChannelFailed(ILogger logger, string source, string error, int leftOut);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The channel of the added module {Source} ended: {End}, close code {Code}")]
    public static partial void ModuleChannelEnded(ILogger logger, string source, string end, int code);

    [LoggerMessage(Level = LogLevel.Debug, Message = "An event stream ended: {End}, close code {Code}")]
    public static partial void EventStreamEnded(ILogger logger, string end, int code);

    // The notification core. This file sets no event ids on any
    // line, so none is set here either. No line holds a user's name or address (a user is named by id), a notice's text, or the text of an exception
    // or of a channel's answer; a camera is named by its id ("-" for none).

    [LoggerMessage(Level = LogLevel.Debug, Message = "A {Trigger} notice for camera {Camera} was taken by the {Channel} channel (try {Attempt})")]
    public static partial void NotificationSent(ILogger logger, string channel, string trigger, string camera, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Channel} channel did not take a {Trigger} notice for camera {Camera} (try {Attempt}); it is tried again in {Minutes} min")]
    public static partial void NotificationWillRetry(ILogger logger, string channel, string trigger, string camera, int attempt, int minutes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A {Trigger} notice for camera {Camera} was given up on by the {Channel} channel after {Attempts} tries")]
    public static partial void NotificationGivenUp(ILogger logger, string channel, string trigger, string camera, int attempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Channel} channel failed while sending for camera {Camera} ({ErrorType}); this counts as a try")]
    public static partial void NotificationChannelThrew(ILogger logger, string channel, string camera, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} notifications left by the last run were set aside: a send that was cut off is not repeated, and a retry over an hour old is too late")]
    public static partial void NotificationsSetAside(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "A pass over the notifications that are due failed ({ErrorType}); it tries again in 30 s")]
    public static partial void NotificationPassFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A user has had {Limit} notifications in an hour: the rest are held back, and one summary was sent in place of them")]
    public static partial void NotificationCapReached(ILogger logger, int limit);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} notifications were held back by a user's hourly limit before this one went out")]
    public static partial void NotificationsHeldOverCap(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} sent themselves a test notification by {Channel}: {Outcome}")]
    public static partial void NotificationTested(ILogger logger, string userId, string channel, string outcome);

    // Cases (this file sets no event ids). A case and a clip are named by id, never by title or
    // note, and no line holds a camera's address.

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} made case {CaseId}")]
    public static partial void CaseCreated(ILogger logger, string userId, string caseId);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} deleted case {CaseId} and the {Clips} clips it held; their footage is no longer kept for it")]
    public static partial void CaseDeleted(ILogger logger, string userId, string caseId, int clips);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} added clip {ClipId} of camera {Camera} ({Stream}) to case {CaseId}")]
    public static partial void ClipAdded(ILogger logger, string userId, string caseId, string clipId, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} removed clip {ClipId} from case {CaseId}")]
    public static partial void ClipRemoved(ILogger logger, string userId, string caseId, string clipId);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} moved clip {ClipId} of case {CaseId}")]
    public static partial void ClipMoved(ILogger logger, string userId, string caseId, string clipId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A clip of case {CaseId} was refused: the recorder cannot keep locked footage (contract revision {Revision}, reachable {Reachable})")]
    public static partial void ClipRefusedNoLocks(ILogger logger, string caseId, int revision, bool reachable);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} started the download of case {CaseId}: {Clips} clips")]
    public static partial void CaseDownloadStarted(ILogger logger, string userId, string caseId, int clips);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The download of case {CaseId} stopped ({ErrorType}); the archive was cut off and is not whole")]
    public static partial void CaseDownloadBroken(ILogger logger, string caseId, string errorType);

    // Camera events by PullPoint. No line here holds an address, a login, a topic or a notification: a camera is named by its id,
    // and a failure by the name of its kind, never by a camera's own words.
    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} events: a PullPoint subscription is open")]
    public static partial void CameraEventsSubscribed(ILogger logger, string camera);

    // Why the events failed: the step, the kind and the reason are Bullseye's own words; the fault code is the camera's, cut down to harmless
    // characters (StreamAddressShape.Code), or "none". Never the fault's text, an address or a login.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera} events failed while {Step} ({Failure}, camera fault code {FaultCode}): {Reason} A new subscription is tried in {RetrySeconds} s")]
    public static partial void CameraEventsFailed(ILogger logger, string camera, string step, string failure, string faultCode, string reason, int retrySeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} events failed again while {Step} ({Failure}, camera fault code {FaultCode}): {Reason} A new subscription is tried in {RetrySeconds} s")]
    public static partial void CameraEventsStillFailing(ILogger logger, string camera, string step, string failure, string faultCode, string reason, int retrySeconds);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Camera {Camera} named more than {Limit} event keys at once; {Count} pulses were not folded and were dropped")]
    public static partial void CameraEventsPulsesRefused(ILogger logger, string camera, int count, int limit);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Camera {Camera} events: pull {Pull} of the subscription asked {AskedSeconds} s and answered in {HeldSeconds} s with {Count} messages")]
    public static partial void CameraEventsPullHeld(ILogger logger, string camera, int pull, int askedSeconds, int heldSeconds, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera} events: pull {Pull} of the subscription, {SinceSubscribedSeconds} s after it opened and {SinceRenewedSeconds} s after its last renewal, asked {AskedSeconds} s and had no answer in {WaitedSeconds} s (limit {LimitSeconds} s)")]
    public static partial void CameraEventsPullTimedOut(ILogger logger, string camera, int pull, int sinceSubscribedSeconds, int sinceRenewedSeconds, int askedSeconds, int waitedSeconds, int limitSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} events: the renewal {SinceSubscribedSeconds} s after the subscription opened and {SinceRenewedSeconds} s after the last answered one had no answer in {WaitedSeconds} s; the subscription has {LeftSeconds} s left, and the renewal is tried again in {RetrySeconds} s")]
    public static partial void CameraEventsRenewMissed(ILogger logger, string camera, int sinceSubscribedSeconds, int sinceRenewedSeconds, int waitedSeconds, int leftSeconds, int retrySeconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera} events: the synchronization after subscribing had no answer in {WaitedSeconds} s; pulling anyway")]
    public static partial void CameraEventsSynchronizeTimedOut(ILogger logger, string camera, int waitedSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} events are coming in again")]
    public static partial void CameraEventsRecovered(ILogger logger, string camera);

    // Camera events by Basic Notification. EventIds 4370-4379 are this task's block; like the file's other lines, these carry none.
    // No line holds a subscription's id, the consumer address or a body.
    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} events: a Basic Notification subscription is open and its first notification came in")]
    public static partial void CameraEventsBasicSubscribed(ILogger logger, string camera);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera} took a Basic Notification subscription and posted nothing within {Seconds} s: it cannot reach the server")]
    public static partial void CameraEventsBasicUnheard(ILogger logger, string camera, int seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} events: the box reaches the camera by another address now; the Basic Notification subscription is made again")]
    public static partial void CameraEventsBasicRerouted(ILogger logger, string camera);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A camera notification from {Source} was refused with {Status} ({Reason})")]
    public static partial void CameraNotificationRefused(ILogger logger, IPAddress? source, int status, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} sends no events the box can take: {Reason}; it is looked at again in {RecheckHours} h")]
    public static partial void CameraEventsNone(ILogger logger, string camera, string reason, int recheckHours);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Camera {Camera} sent {Count} messages that could not be read; they were dropped")]
    public static partial void CameraEventsUnreadable(ILogger logger, string camera, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera} event types switched off cannot be read from the settings ({Failure}); every event type is recorded until they can")]
    public static partial void CameraEventRecordingUnreadable(ILogger logger, string camera, string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera} sent an event type that is not recorded, and it could not be noted for the event types list ({Failure})")]
    public static partial void CameraSeenKindUnwritable(ILogger logger, string camera, string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera events are taken from {Limit} cameras at most; {Skipped} cameras are left without")]
    public static partial void CameraEventLoopsCapped(ILogger logger, int limit, int skipped);

    [LoggerMessage(Level = LogLevel.Error, Message = "The camera event watch failed on a pass ({ErrorType}); it tries again at the next")]
    public static partial void CameraEventWatchFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} events: {Count} events left open by an earlier run were ended")]
    public static partial void CameraEventsStaleEnded(ILogger logger, string camera, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} events: a {Kind} event open for {Seconds} seconds was ended by the longest-event limit; a new one starts at the camera's next detection or after it says it ended")]
    public static partial void CameraEventCapped(ILogger logger, string camera, string kind, int seconds);

    // The network page.
    [LoggerMessage(Level = LogLevel.Information, Message = "The connectivity check ran: {Failed} of {Total} targets did not answer")]
    public static partial void NetworkChecked(ILogger logger, int failed, int total);

    // The e-mail channel. No line here holds the password, an address, a user name, a text or a server's reply: only the
    // kind of failure and the host the admin chose.
    [LoggerMessage(Level = LogLevel.Warning, Message = "A mail could not be sent through {Host}: {Failure}")]
    public static partial void MailSendFailed(ILogger logger, string host, string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mail has failed {Count} times in a row (last: {Failure}); the mail-failing alert is raised")]
    public static partial void MailFailingRaised(ILogger logger, int count, string failure);

    [LoggerMessage(Level = LogLevel.Information, Message = "A mail went again; the mail-failing alert ended")]
    public static partial void MailFailingCleared(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Admin} {Change} the mail server settings")]
    public static partial void MailSettingsChanged(ILogger logger, string admin, string change);

    [LoggerMessage(Level = LogLevel.Information, Message = "An invite for user {UserId} was mailed: {Mailed}")]
    public static partial void InviteMailed(ILogger logger, string userId, bool mailed);

    // Push. Never the address of a device, its keys or the payload; the service's host suffix and the device's id only.
    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} added push device {SubscriptionId} ({Service})")]
    public static partial void PushDeviceAdded(ILogger logger, string userId, string subscriptionId, string service);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} removed push device {SubscriptionId}")]
    public static partial void PushDeviceRemoved(ILogger logger, string userId, string subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "User {UserId} offered a push address that is not a known push service; it was refused")]
    public static partial void PushEndpointRefused(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Push device {SubscriptionId} holds an address that is not a known push service; nothing is sent to it")]
    public static partial void PushEndpointNotAllowed(ILogger logger, string subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The push service ({Service}) answered {Status} for device {SubscriptionId}")]
    public static partial void PushRefused(ILogger logger, string subscriptionId, string service, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The push service ({Service}) answered {Status} for device {SubscriptionId}, reason {Reason}")]
    public static partial void PushRefusedWithReason(ILogger logger, string subscriptionId, string service, int status, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The push service ({Service}) did not answer for device {SubscriptionId} ({ErrorType})")]
    public static partial void PushUnreachable(ILogger logger, string subscriptionId, string service, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Push device {SubscriptionId} ({Service}) is gone and was removed")]
    public static partial void PushDeviceGone(ILogger logger, string subscriptionId, string service);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Variable} is set: push is also sent to {Hosts}. This is for tests only")]
    public static partial void PushExtraHostsEnabled(ILogger logger, string variable, string hosts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Push device {SubscriptionId} ({Service}) was removed after {Failures} refusals in a row")]
    public static partial void PushDevicePruned(ILogger logger, string subscriptionId, string service, int failures);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sending push to device {SubscriptionId} failed ({ErrorType})")]
    public static partial void PushSenderThrew(ILogger logger, string subscriptionId, string errorType);

    // The box's time and the cameras' clocks (event ids 4330 to 4349 are this task's; none is set, as above). A camera is named by its id,
    // and no line holds an address, a login or a word of a camera's own: a failure is said by its kind.
    [LoggerMessage(Level = LogLevel.Warning, Message = "The box could not ask its NTP server for the time ({ErrorType})")]
    public static partial void NtpQueryFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Camera {Camera}: the clock was set in mode {Mode}, the time zone taken as {ZoneTakenAs}")]
    public static partial void CameraClockSet(ILogger logger, string camera, Domain.Settings.ClockSyncMode mode, string zoneTakenAs);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Camera {Camera}: the clock is {OffsetSeconds:F1} s from the box's")]
    public static partial void CameraClockMeasured(ILogger logger, string camera, double offsetSeconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera}: the clock is {OffsetSeconds:F1} s from the box's, more than {LimitSeconds:F0} s")]
    public static partial void CameraClockDrifting(ILogger logger, string camera, double offsetSeconds, double limitSeconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera}: the camera refused a change of its clock ({Reason})")]
    public static partial void CameraClockRefused(ILogger logger, string camera, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera}: the clock is within {LimitSeconds:F0} s of the box's again")]
    public static partial void CameraClockInSync(ILogger logger, string camera, double limitSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera}: the clock was set once when the camera was adopted: {Outcome}")]
    public static partial void CameraClockAtAdoption(ILogger logger, string camera, string outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera}: the camera went quiet after {Sets} sets of its clock in a row, so the box stopped setting it and only reads it")]
    public static partial void CameraClockSetsStopped(ILogger logger, string camera, int sets);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera}: looking at the clock failed ({ErrorType})")]
    public static partial void CameraClockPassFailed(ILogger logger, string camera, string errorType);

    // Search stills. This file sets no event ids on any line. A line names the
    // camera and stream, a size or a count; ffmpeg's own text is never logged, because it can hold a path.
    [LoggerMessage(Level = LogLevel.Debug, Message = "Still of {Camera}/{Stream} served from {Source} ({Bytes} bytes) for {User}")]
    public static partial void StillServed(ILogger logger, string camera, string stream, string source, int bytes, string user);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Still of {Camera}/{Stream} was not made: the media core's answer could not be used")]
    public static partial void StillMediaAnswerOdd(ILogger logger, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stills: {Limit} stills of one session are in the making at once; another was turned away")]
    public static partial void StillsBusy(ILogger logger, int limit);

    [LoggerMessage(Level = LogLevel.Information, Message = "Keyframes: {Limit} keyframe answers of one session are under way at once; another was turned away")]
    public static partial void KeyframesBusy(ILogger logger, int limit);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Keyframes of {Camera}/{Stream} served: {Moments} moments, {Bytes} bytes in {Milliseconds} ms, for {User}")]
    public static partial void KeyframesServed(ILogger logger, string camera, string stream, int moments, long bytes, long milliseconds, string user);

    [LoggerMessage(Level = LogLevel.Information, Message = "The still encoder runs {Runs} at a time and {Waiting} more wait; another was turned away")]
    public static partial void StillEncoderBusy(ILogger logger, int runs, int waiting);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffmpeg could not be started for a still ({ErrorType})")]
    public static partial void StillEncoderNotStarted(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffmpeg took more than {Seconds} s to make a still and was stopped")]
    public static partial void StillEncoderTimedOut(ILogger logger, int seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffmpeg made no still: exit code {ExitCode}, {ErrorBytes} bytes on its error output")]
    public static partial void StillEncoderFailed(ILogger logger, int exitCode, int errorBytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffmpeg could not burn the privacy masks into an export: exit code {ExitCode}, {ErrorBytes} bytes on its error output")]
    public static partial void ClipMaskFailed(ILogger logger, int exitCode, int errorBytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffmpeg made no still: {PictureBytes} bytes on its output that are not a picture, {ErrorBytes} bytes on its error output")]
    public static partial void StillEncoderNoFrame(ILogger logger, int pictureBytes, int errorBytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A still could not be kept in the cache ({ErrorType})")]
    public static partial void StillNotCached(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} stills of footage that has expired were deleted")]
    public static partial void StillsSwept(ILogger logger, int count);

    // Footage days. Counts and timings only, never the dates asked for.
    [LoggerMessage(Level = LogLevel.Debug, Message = "The footage days of {Camera} were answered: {Days} days in {Milliseconds} ms")]
    public static partial void FootageDaysServed(ILogger logger, string camera, int days, long milliseconds);

    // The objects and review items made from Profile M events. Counts and timings only, never
    // an event, an object, a camera or a time.
    [LoggerMessage(Message = "Objects: the catch-up read {Events} Profile M events and repaired {Repaired} objects in {Milliseconds} ms")]
    public static partial void ObjectsCaughtUp(ILogger logger, LogLevel level, int events, int repaired, long milliseconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Objects: the catch-up stopped after {Events} events ({ErrorType}); it runs again at its next turn")]
    public static partial void ObjectsNotCaughtUp(ILogger logger, int events, string errorType);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Objects: {Count} objects with no update for {Minutes} min were ended at their last update")]
    public static partial void ObjectsEndedIdle(ILogger logger, int count, int minutes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Objects: the idle rule could not run ({ErrorType}); it runs again at its next turn")]
    public static partial void ObjectsNotSwept(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Objects: an event change was not applied to its object ({ErrorType}); the next catch-up repairs it")]
    public static partial void ObjectChangeNotApplied(ILogger logger, string errorType);

    // The event player's clip download. The camera by its id; never the span asked for.
    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} started the download of a clip of {Camera} ({Stream}): {Segments} segments")]
    public static partial void ClipDownloadStarted(ILogger logger, string userId, string camera, string stream, int segments);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The download of a clip of {Camera} stopped ({ErrorType}); the file was cut off and is not whole")]
    public static partial void ClipDownloadBroken(ILogger logger, string camera, string errorType);

    // The camera by its id; the gap is a length, never the times asked for.
    [LoggerMessage(Level = LogLevel.Warning, Message = "A clip of {Camera} ({Stream}) ends about {ShortSeconds} s before the end asked for: the camera's picture settings changed there, so the {Segments} segments from it on are not in the file")]
    public static partial void ClipEndedEarly(ILogger logger, string camera, string stream, long shortSeconds, int segments);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A clip of {Camera} holds the video track only: {Tracks} other tracks of the recording were left out")]
    public static partial void ClipTracksLeftOut(ILogger logger, string camera, int tracks);

    // Share links. A link by its id in hex, never its token or its address; a device by nothing at all.
    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} shared case {CaseId} by link {ShareId}: {Viewers} devices, until {Expires}")]
    public static partial void ShareCreated(ILogger logger, string userId, string caseId, string shareId, int viewers, DateTimeOffset expires);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} revoked link {ShareId} of case {CaseId}")]
    public static partial void ShareRevoked(ILogger logger, string userId, string caseId, string shareId);

    [LoggerMessage(Level = LogLevel.Information, Message = "A shared request from {Source} was refused: {Reason}")]
    public static partial void ShareRefused(ILogger logger, string source, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source} had {Refusals} shared requests refused in {Window} minutes; it is answered 429 for {Block} minutes")]
    public static partial void ShareGuessingStopped(ILogger logger, string source, int refusals, int window, int block);

    [LoggerMessage(Level = LogLevel.Information, Message = "Link {ShareId} started the download of case {CaseId}: {Clips} clips")]
    public static partial void SharedDownloadStarted(ILogger logger, string shareId, string caseId, int clips);

    [LoggerMessage(Level = LogLevel.Information, Message = "Old share links were purged: {Removed} removed (ended more than 30 days ago)")]
    public static partial void SharesPurged(ILogger logger, int removed);

    [LoggerMessage(Level = LogLevel.Error, Message = "Old share links could not be purged ({ErrorType}); it is tried again tomorrow")]
    public static partial void SharesPurgeFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "The zones of {Camera} were replaced: {Zones} zones, {Points} points")]
    public static partial void ZonesSaved(ILogger logger, string camera, int zones, int points);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Zone {ZoneId} of {Camera} could not be read and is left out; saving the camera's zones again replaces it")]
    public static partial void ZoneUnreadable(ILogger logger, string camera, string zoneId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The snapshot of {Camera} has no closed sub-stream segment to be made from")]
    public static partial void SnapshotNoClosedSegment(ILogger logger, string camera);

    /// <summary>The category of the link to the AI host.</summary>
    public const string AiCategory = "Bullseye.Control.Ai";

    [LoggerMessage(Level = LogLevel.Information, Message = "The AI host is linked: start {StartId}")]
    public static partial void AiHostLinked(ILogger logger, string startId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The link to the AI host was lost ({ErrorType}); it is dialled again in {RetrySeconds} s")]
    public static partial void AiHostLost(ILogger logger, string errorType, double retrySeconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI host was refused: {Reason}")]
    public static partial void AiHostRefused(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Analysis configuration version {Version} was applied by the AI host: {Cameras} cameras, {Detecting} with the detector, model {Model}")]
    public static partial void AiConfigurationApplied(ILogger logger, long version, int cameras, int detecting, string model);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI host could not take analysis configuration version {Version} ({ErrorType}); it is sent again when the AI host is back")]
    public static partial void AiConfigurationNotApplied(ILogger logger, long version, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI host refused the analysis settings of {Camera} in configuration version {Version}")]
    public static partial void AiCameraRefused(ILogger logger, string camera, long version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI host refused the model {Model}, or did not load it in time; it keeps the model it had")]
    public static partial void AiModelRefused(ILogger logger, string model);

    [LoggerMessage(Level = LogLevel.Information, Message = "The AI host is wanted: {Wanted} (a camera uses the detector)")]
    public static partial void AiHostWanted(ILogger logger, bool wanted);

    [LoggerMessage(Level = LogLevel.Error, Message = "The AI host's marker {Path} could not be changed ({ErrorType}); the supervisor keeps it as it is")]
    public static partial void AiMarkerFailed(ILogger logger, string path, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The watch of the AI host's results stopped ({ErrorType}); it is opened again in {RetrySeconds} s")]
    public static partial void AiWatchFailed(ILogger logger, string errorType, double retrySeconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "The analysis configuration could not be built ({ErrorType}); it is tried again with the next change")]
    public static partial void AiConfigurationFailed(ILogger logger, string errorType);

    // The PTZ home state the AI host is told. Moving and still are not logged: a joystick would flood the log.
    [LoggerMessage(Level = LogLevel.Information, Message = "The AI host was told PTZ camera {Camera} is {Where}")]
    public static partial void PtzHomeChanged(ILogger logger, string camera, string where);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The PTZ state of {Camera} could not be sent to the AI host ({ErrorType}); it goes with the next change or reconnection")]
    public static partial void PtzHomeSendFailed(ILogger logger, string camera, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "A pass of the PTZ home state failed ({ErrorType}); it runs again with the next change or poll")]
    public static partial void PtzHomePassFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A PTZ command to {Camera} could not be noted for the AI host ({ErrorType}); the command went, and this is logged once a minute at most")]
    public static partial void PtzHomeReportFailed(ILogger logger, string camera, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} results of the AI host could not be stored since the last warning, the latest for {Camera} ({ErrorType}); they are let go")]
    public static partial void AnalysisResultsNotStored(ILogger logger, int count, string camera, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} results of the AI host since the last warning, the latest for {Camera}, named a start id that is not a global id; they are let go")]
    public static partial void AiStartIdMalformed(ILogger logger, int count, string camera);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI host's start could not be checked after it was reached again ({ErrorType}); the next track's id tells it")]
    public static partial void AiStartNotChecked(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A track change of the AI host for {Camera} was not taken: no camera, no label, a phase it does not know, a track id of another site, or a late result of an older start")]
    public static partial void AnalysisTrackRefused(ILogger logger, string camera);

    [LoggerMessage(Level = LogLevel.Information, Message = "The AI host's start {StartId} was seen: {Ended} open objects of an older start were ended")]
    public static partial void AiHostStartSeen(ILogger logger, string startId, int ended);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A best frame could not be deleted ({ErrorType}); it goes with its day's folder once that day's footage is gone, or with the cap")]
    public static partial void BestFrameNotDeleted(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "The best frames went over their cap of {CapMiB} MiB: the oldest {Days} days and {Files} files of the newest were deleted")]
    public static partial void BestFramesCapped(ILogger logger, int days, int files, long capMiB);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The best frames of {Camera} could not be swept ({ErrorType}); the next sweep tries again")]
    public static partial void BestFramesNotSwept(ILogger logger, string camera, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The smart search scenes and vectors of {Camera} could not be swept ({ErrorType}); the next sweep tries again")]
    public static partial void ScenesNotSwept(ILogger logger, string camera, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The vector index could not read an object's stored vectors again ({ErrorType}); the object may be missing from vector search until the index is next built")]
    public static partial void VectorIndexNotRefreshed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "A {Module} answer on {Camera} was made with privacy masks the camera no longer has; it was let go")]
    public static partial void AnswerOfOtherMasksLetGo(ILogger logger, string module, string camera);

    [LoggerMessage(Level = LogLevel.Information, Message = "Privacy masks changed on {Camera}: {Scenes} scenes and {Objects} objects made under them were removed; re-index queued: {Reindex}")]
    public static partial void MaskChangeHandled(ILogger logger, string camera, int scenes, int objects, bool reindex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "What the module made under the privacy masks of {Camera} could not be removed ({ErrorType}); it is tried again shortly")]
    public static partial void MaskChangeNotHandled(ILogger logger, string camera, string errorType);

    // The alert rule and the camera events that wake the detector.
    [LoggerMessage(Level = LogLevel.Information, Message = "The detector's {Label} on {Camera} alerted in zone {Zone}")]
    public static partial void DetectorAlerted(ILogger logger, string camera, string label, string zone);

    [LoggerMessage(Level = LogLevel.Information, Message = "The detector's {Label} on {Camera} matched alert rule {Rule} ({Trigger})")]
    public static partial void AlertRuleMatched(ILogger logger, string camera, string label, string rule, string trigger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Alert rules, day one: {Rules} rules made from {Zones} alert zones, {Rows} matrix rows written")]
    public static partial void AlertRulesDayOne(ILogger logger, int rules, int zones, int rows);

    [LoggerMessage(Level = LogLevel.Error, Message = "Alert rules, day one, failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void AlertRulesDayOneFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Filters: {Rules} alert rules and {Views} feed views became filters, {Places} places made")]
    public static partial void FiltersMigrated(ILogger logger, int rules, int views, int places);

    [LoggerMessage(Level = LogLevel.Error, Message = "Filters: the copy of alert rules and feed views failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void FiltersMigrationFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Filters: {Filters} filters made from alert rules got the facts they lacked (dwell, moving, first step, counted)")]
    public static partial void FiltersBackfilled(ILogger logger, int filters);

    [LoggerMessage(Level = LogLevel.Error, Message = "Filters: the backfill of facts into the rule filters failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void FiltersBackfillFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notifications: {Made} subscriptions made from the matrix, {SystemFilters} system filters, {ArmedOnly} that used to notify only while armed, {Pending} rules left for the filters sync")]
    public static partial void SubscriptionsMade(ILogger logger, int made, int systemFilters, int armedOnly, int pending);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifications: making the subscriptions from the matrix failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void SubscriptionsFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notifications: the quiet hours of {Users} users' subscriptions moved to their delivery settings")]
    public static partial void QuietHoursMoved(ILogger logger, int users);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notifications: user {UserId} had {Count} different quiet hours on their subscriptions; their delivery settings keep the strictest, every hour any of them was quiet")]
    public static partial void QuietHoursMerged(ILogger logger, string userId, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifications: moving the subscriptions' quiet hours failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void QuietHoursFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifications: the delivery step {StepId} of {ModuleId} failed ({ErrorType}); the notice is planned without it")]
    public static partial void DeliveryStepFailed(ILogger logger, string moduleId, string stepId, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifications: the delivery step {StepId} of module {ModuleId} failed {Count} times in a row; it is cut off until the next start, and the module shows as failed")]
    public static partial void DeliveryStepCutOff(ILogger logger, string moduleId, string stepId, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notifications: the delivery step {StepId} of module {ModuleId} is not declared in its manifest; it never runs")]
    public static partial void DeliveryStepRefused(ILogger logger, string moduleId, string stepId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notifications: user {UserId}'s channels for each level set from their subscriptions: {Levels}; {Overrides} subscriptions keep their own channels")]
    public static partial void DeliveryChannelsSet(ILogger logger, string userId, string levels, int overrides);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notifications: the subscriptions' channels moved to {Users} users' channels for each level, {Overrides} overrides kept")]
    public static partial void DeliveryChannelsMoved(ILogger logger, int users, int overrides);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifications: moving the subscriptions' channels failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void DeliveryChannelsFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notifications: one urgency on the filter: {Rules} priority rules became urgency rules ({Dropped} doubles dropped), {Subscriptions} subscriptions given a nudge, {Nudged} of them louder or quieter than their filter")]
    public static partial void UrgencyMoved(ILogger logger, int rules, int dropped, int subscriptions, int nudged);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifications: moving the urgency to the filters failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void UrgencyFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notifications: removed {Filters} system filters of the detector that could never notify, with {Subscriptions} subscriptions and {Places} places")]
    public static partial void RetiredFiltersRemoved(ILogger logger, int filters, int subscriptions, int places);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifications: removing the system filters that could never notify failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void RetiredFiltersFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifications: the system filters that could never notify were removed, but writing its audit entry failed ({ErrorType})")]
    public static partial void RetiredFiltersAuditFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notifications: made {Filters} system filters for camera and recording health, and {Subscriptions} admin subscriptions to them")]
    public static partial void HealthFiltersMade(ILogger logger, int filters, int subscriptions);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifications: making the health system filters failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void HealthFiltersFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifications: the health system filters were made, but writing its audit entry failed ({ErrorType})")]
    public static partial void HealthFiltersAuditFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notifications: took back {Subscriptions} admin push subscriptions the quieter health defaults no longer make")]
    public static partial void QuietHealthPushesTaken(ILogger logger, int subscriptions);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifications: taking back the old health push subscriptions failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void QuietHealthPushesFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Lists: {Count} lists without a filter were given one")]
    public static partial void ListFiltersMade(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Lists: giving the lists without a filter theirs failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void ListFiltersFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Lists: {Count} watch-list entries saved before the script look-alikes were given their new search key")]
    public static partial void MemberKeysRekeyed(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Lists: giving the older watch-list entries their new search keys failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void MemberKeysRekeyFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notifications: user {UserId} changed their delivery settings ({Fields})")]
    public static partial void DeliverySettingsChanged(ILogger logger, string userId, string fields);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notifications: user {UserId} named push device {DeviceId}")]
    public static partial void PushDeviceRenamed(ILogger logger, string userId, string deviceId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notifications: the subscriptions were made, but the audit of the rules that pushed only while armed failed ({ErrorType})")]
    public static partial void SubscriptionsAuditFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Filters: {Made} rules made from the alert rules, {Muted} off by a mute (always 0), {Pending} alert rules left for the filters sync")]
    public static partial void FilterRulesMade(ILogger logger, int made, int muted, int pending);

    [LoggerMessage(Level = LogLevel.Error, Message = "Filters: making the rules from the alert rules failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void FilterRulesFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Filters: the switch's re-run synced {Rules} alert rules, removed {Gone} filters of rules gone, cleared {MuteOffs} rule offs from mutes and wrote {Subscriptions} subscriptions; notices and rules now go through the filters")]
    public static partial void SwitchoverMade(ILogger logger, int rules, int gone, int muteOffs, int subscriptions);

    [LoggerMessage(Level = LogLevel.Error, Message = "Filters: the switch's re-run failed ({ErrorType}); nothing was changed, the box stays on today's paths, and the next start tries again")]
    public static partial void SwitchoverFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Filters: the switch's re-run made {Count} feed views with a rule or priority list their owners' filters, the lists dropped with a note on each")]
    public static partial void SwitchoverViewsMapped(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notifications: the admins' armed-only notice failed on {Channel} ({ErrorType}); it is not sent again")]
    public static partial void ArmedOnlyNoticeFailed(ILogger logger, string channel, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Filters: the feed view {View} has a rule or priority list that no filter condition says yet; it is left for the filters sync (F5)")]
    public static partial void FilterViewPending(ILogger logger, string view);

    [LoggerMessage(Level = LogLevel.Information, Message = "The zone {Zone} of {Camera} had {Corners} corners and was simplified to 24")]
    public static partial void ZonePointsSimplified(ILogger logger, string camera, string zone, int corners);

    [LoggerMessage(Level = LogLevel.Error, Message = "Simplifying the zones of more than 24 points failed ({ErrorType}); nothing was changed, and the next start tries again")]
    public static partial void ZonePointsFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A camera event of {Camera} could not wake its detector ({ErrorType}); the event's next renewal tries again, and this is logged once a minute at most for each camera")]
    public static partial void DetectorWakeFailed(ILogger logger, string camera, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Alert rule {RuleId} was {Change}")]
    public static partial void AlertRuleChanged(ILogger logger, string ruleId, string change);

    [LoggerMessage(Level = LogLevel.Information, Message = "Filter {FilterId}: {Change}")]
    public static partial void FilterChanged(ILogger logger, string filterId, string change);

    [LoggerMessage(Level = LogLevel.Information, Message = "A filter preview took {ElapsedMs} ms and found {Matches} events; capped: {Capped}")]
    public static partial void FilterPreviewed(ILogger logger, long elapsedMs, int matches, bool capped);

    [LoggerMessage(Level = LogLevel.Information, Message = "A rule preview took {ElapsedMs} ms and found {Matches} matches; estimated: {Estimated}")]
    public static partial void RulePreviewed(ILogger logger, long elapsedMs, int matches, bool estimated);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} wakes of a detector for a stays rule since the last warning, the latest for {Camera}, were not sent ({ErrorType}); the object's next change asks again")]
    public static partial void StaysWakeFailed(ILogger logger, int count, string camera, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A listener of the recording state of {Camera} failed; the others were told")]
    public static partial void RecordingListenerFailed(ILogger logger, string camera, Exception error);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} tier-2 jobs that were running when the control host stopped are queued again")]
    public static partial void Tier2Requeued(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The tier-2 queue could not be read or written ({ErrorType}); the next pass tries again")]
    public static partial void Tier2PassFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera}: the main stream is {OffsetMs} ms behind the sub stream (good to {ResolutionMs} ms)")]
    public static partial void StreamOffsetMeasured(ILogger logger, string camera, long offsetMs, long resolutionMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera}: the offset between its streams moved {DriftMs} ms since the last measurement, more than {ThresholdMs} ms")]
    public static partial void StreamOffsetDrifted(ILogger logger, string camera, long driftMs, long thresholdMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "The second look at skipped moments waits, {Waiting} jobs queued and none running: {Reason}")]
    public static partial void RecheckWaits(ILogger logger, int waiting, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The media core does not open the recordings of {Camera} to the AI host yet: its tier-2 work ({Module} {Klass}) waits for the read grant, counting no attempt, and goes on once a configuration push brings it")]
    public static partial void Tier2WaitsForReadGrant(ILogger logger, string camera, string module, string klass);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The read-grant key was not rotated at the start ({ErrorType}); the key in use is kept")]
    public static partial void ReadGrantKeyNotRotated(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The read-grant key could not be read or made ({ErrorType}); tier-2 jobs are refused their recorded reads until the key directory is fixed and the server restarted")]
    public static partial void ReadGrantKeyUnreadable(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A crop file could not be listed or deleted ({ErrorType}); the next sweep tries again")]
    public static partial void CropNotDeleted(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The crop files were not swept ({ErrorType}); the next sweep tries again")]
    public static partial void CropsNotSwept(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A job's reads taught no static place ({ErrorType}); the reads are stored, and the next jobs teach it")]
    public static partial void StaticPlacesNotLearned(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The static places a job used were not refreshed ({ErrorType}); the next hit refreshes them")]
    public static partial void StaticPlacesNotRefreshed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The static places were not aged out ({ErrorType}); the next sweep tries again")]
    public static partial void StaticPlacesNotAged(ILogger logger, string errorType);

    // Face retention logs counts only: never a camera, an object, a person or a crop.
    [LoggerMessage(Level = LogLevel.Information, Message = "Face retention deleted {UnknownRows} rows of unknown faces and {Vectors} face vectors")]
    public static partial void FaceRetentionSwept(ILogger logger, int unknownRows, int vectors);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Face retention did not finish on {Failed} cameras ({ErrorType}); the next sweep tries again")]
    public static partial void FaceRetentionFailed(ILogger logger, int failed, string errorType);

    // A body matching measurement that failed logs its error's type and message only: never a camera, a track or a person.
    [LoggerMessage(Level = LogLevel.Warning, Message = "A body matching measurement failed ({ErrorType}: {ErrorMessage}); another may be started")]
    public static partial void BodyMatchingFailed(ILogger logger, string errorType, string errorMessage);

    // A pending delete of a person finished later logs counts only: never the person, their id or a crop.
    [LoggerMessage(Level = LogLevel.Information, Message = "Finished {Count} pending deletes of people")]
    public static partial void IdentityDeletesResumed(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pending delete of a person did not finish ({ErrorType}); it is tried again")]
    public static partial void IdentityDeleteNotResumed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "A pending delete of a person has finished after failing")]
    public static partial void IdentityDeleteRecovered(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A delete of a person is still pending after {Tries} tries: a reader keeps its database log busy; it is tried again every minute")]
    public static partial void IdentityDeleteStillPending(ILogger logger, int tries);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Face retention skipped this sweep: the wall clock moved ahead of the time that passed; the next sweep goes by the clock as it is then")]
    public static partial void FaceRetentionClockJumped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Module {Module} read {Text} on {Camera} at {Confidence:0.00}{Low}")]
    public static partial void EnrichmentRead(ILogger logger, string module, string text, string camera, double confidence, string low);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A read of module {Module} on {Camera} was not stored ({ErrorType}); the job is tried again")]
    public static partial void EnrichmentNotStored(ILogger logger, string module, string camera, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A tier-2 job for a track on {Camera} was not queued ({ErrorType}); the track's next pass asks again")]
    public static partial void Tier2JobNotQueued(ILogger logger, string camera, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "A pass of the scene scheduler failed ({ErrorType}); the next pass tries again")]
    public static partial void ScenePassFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A listener of new review items on {Camera} failed ({ErrorType}: {Error}); the item is stored")]
    public static partial void ReviewItemListenerFailed(ILogger logger, string camera, string errorType, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The module {Module} queues no tier-2 jobs: the model library lacks its models ({Tasks}); install them and its jobs resume")]
    public static partial void Tier2ModelsMissing(ILogger logger, string module, string tasks);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The middle tier is on for camera {Camera}, but the body re-ID model ({Task}) is not installed: faces there are matched one by one until it is")]
    public static partial void FaceReidMissing(ILogger logger, string camera, string task);

    [LoggerMessage(Level = LogLevel.Information, Message = "Tier-2 job {JobId} of module {Module} on {Camera} goes without its track's path ({Reason}): the AI host searches the whole frame")]
    public static partial void Tier2JobWithoutPath(ILogger logger, string jobId, string module, string camera, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "The mode is now {Mode} ({Reason})")]
    public static partial void ModeChanged(ILogger logger, string mode, Bullseye.Control.Domain.Settings.ActiveModeReason reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "The mode clock failed to work the mode out ({ErrorType}); it tries again at the next hour")]
    public static partial void ModeClockFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The Mode changed system filter could not be made ({ErrorType}); the next start tries again")]
    public static partial void ModeFilterFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The system filter for an access token about to expire could not be made ({ErrorType}); the next start tries again")]
    public static partial void TokenExpiryFilterFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notifications: made the system filter for access tokens about to expire, and {Subscriptions} admin subscriptions to it")]
    public static partial void TokenExpiryFilterMade(ILogger logger, int subscriptions);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifications: the system filter for access tokens about to expire was made, but writing its audit entry failed ({ErrorType})")]
    public static partial void TokenExpiryFilterAuditFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "A listener for a change of the access tokens failed ({ErrorType}); the change is made all the same")]
    public static partial void TokenListenerFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The added module {Number} has to be allowed again, and that could not be written ({ErrorType}); it may do nothing until it is")]
    public static partial void ModuleAskAgainNotWritten(ILogger logger, long number, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "A listener for a change of the added modules failed ({ErrorType}); the change is made all the same")]
    public static partial void ModuleListenerFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Keys of added modules ended, but writing that to the audit log failed ({ErrorType}); they are ended all the same")]
    public static partial void ModuleKeyEndNotLogged(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Column} stored for the added module {Number} can no longer be read; the module goes on without it, and no other module is touched")]
    public static partial void AddedModuleUnreadable(ILogger logger, long number, string column);

    [LoggerMessage(Level = LogLevel.Error, Message = "The access token expiry watch failed on a pass ({ErrorType}); it tries again at the next")]
    public static partial void TokenExpiryWatchFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The event journal is older than the one that ran here last: it was put back from a copy, or it is new. It has another name now, and programs that follow the events read them anew")]
    public static partial void EventJournalRenamed(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The mark of the event journal in the control database is not a number. The journal has another name now, and programs that follow the events read them anew")]
    public static partial void EventJournalMarkUnreadable(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The event journal may be older than the one that ran here last, and could not be given another name ({ErrorType}); it is tried again at the next start. Until then a program that follows the events may miss some")]
    public static partial void EventJournalNotRenamed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The last number of the event journal could not be marked in the control database ({ErrorType}); it is tried again each hour and at the next start")]
    public static partial void EventJournalNotMarked(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The numbers of the event journal could not go ahead at this start ({ErrorType}); if the last run lost writes, a program that follows the events may miss some")]
    public static partial void EventJournalNotAhead(ILogger logger, string errorType);
}
