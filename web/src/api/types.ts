/*
 * API shapes used by the web UI.
 *
 * These are the shapes of the control plane's API. The server's OpenAPI document is checked in
 * as openapi.json once the control host generates it; contract.test.ts then fails when this
 * file's route map and that document disagree. The shapes stay hand-written, and the runtime
 * checks in shapes.ts catch a server that sends something else.
 *
 * Conventions: JSON over REST under `api/v1`, camelCase names, ISO 8601 UTC timestamps, lists
 * wrapped in `{ items }`, and errors as RFC 9457 problem details
 * (`application/problem+json`), which is what ASP.NET Core produces.
 *
 * `ApiRoutes` near the end is the one list of JSON endpoints. The client and the mock are
 * both typed by it, so a mock answer that diverges from these shapes does not compile.
 */

export interface ListResponse<Item> {
  items: Item[];
}

/** The answer to `GET events`: `next`, when there, is the id to pass as `before` to go on past rows the user may not see. */
export interface EventListResponse extends ListResponse<BoxEventModel> {
  next?: string;
}

/** One setting or field the server refused, in a 422 with `PROBLEM_VALIDATION`. */
export interface FieldError {
  path: string;
  message: string;
  /**
   * Set when the refusal is about a camera's own settings, for example a global change that
   * leaves a camera's resolved settings invalid. Null or absent: the global layer, or a field
   * that belongs to no camera. A client keys its fields by `path` only where this is empty.
   */
  cameraId?: string | null;
}

/** Body of every non-2xx response. */
export interface ProblemDetails {
  /** A URI that identifies the kind of problem; the UI branches on it, never on the status. */
  type: string;
  title: string;
  status: number;
  detail?: string;
  /** Extension member: the usual causes of this failure, for the user to check. */
  hints?: string[];
  /** Extension member: what is wrong with which field. */
  errors?: FieldError[];
  /** Extension member of `PROBLEM_CAMERA_UNREACHABLE` from a probe: the ports asked and their answers. */
  tried?: PortTried[];
  /** Extension member of `PROBLEM_MODEL_LIBRARY`: why, as a code (`MODEL_LIBRARY_REASONS`). */
  reason?: string;
  /** Extension member of `PROBLEM_MODEL_LIBRARY` `InUse`: the id of the module that uses the model; absent for the detector with no module. */
  usedBy?: string;
  /** Extension member of `PROBLEM_FACE_GROUP_LINKED`: the person the group looks like. */
  linkedPerson?: { id: string; name: string };
  /** Extension member of `PROBLEM_FACE_SPLIT_FROM`: the person the face was split off from. */
  splitFrom?: { id: string; name: string };
  /** Extension member of `PROBLEM_FACE_NOT_PERSON`: the person the face was said not to be. */
  notPerson?: { id: string; name: string };
  /** Extension member of `PROBLEM_MODULE_OFF`: the id of the module that is off (a write to its API, or a search by its condition). */
  module?: string;
  /** Extension member of `PROBLEM_MODULE_DATA_DEPENDENTS`: the other modules' rows that go with the data. */
  dependents?: ModuleDataDependent[];
  /** Extension member of `PROBLEM_CAMERA_CERTIFICATE_UNTRUSTED` and `PROBLEM_CERTIFICATE_NOT_SHOWN`: the certificate the box saw. */
  certificate?: CameraCertificate | null;
  /** Extension member of `PROBLEM_CAMERA_CERTIFICATE_UNTRUSTED`: the found camera to trust it for. */
  cameraId?: string;
  /** Extension member of `PROBLEM_CAMERA_CERTIFICATE_UNTRUSTED`: true when the user may trust it (trust on first use). */
  canTrust?: boolean;
  /** Extension member of `PROBLEM_CAMERA_CERTIFICATE_UNTRUSTED`: true when it is not the one the user trusted before. */
  changed?: boolean;
  /** Extension member of `PROBLEM_CAMERA_NO_STREAM` and `PROBLEM_CAMERA_LOGIN_IN_ADDRESS`: each profile left out, and why. */
  profiles?: ProblemProfile[];
  /** Extension member of `PROBLEM_PTZ_BUSY`: who holds the camera's PTZ, `person`, `rule`, `autotrack` (a follow), `test` (a PTZ test), `action` (another action of the box) or `system`. */
  heldBy?: string;
  /** Extension member of `PROBLEM_PTZ_BUSY`: true when the holder is the same user (in another tab, or their own test). */
  sameUser?: boolean;
  /** Extension member of `PROBLEM_PTZ_BUSY`: the longest to wait, in seconds. */
  retryAfterSeconds?: number;
  /** Extension member of `PROBLEM_PTZ_PRESET_IN_USE`: what uses the preset. */
  uses?: { kind: string; description: string }[];
  /** Extension member of `PROBLEM_PTZ_CALIBRATION_INVERTED`: the setting to turn on, `ptz.invert_pan` or `ptz.invert_tilt`. */
  setting?: string;
  /** Extension member of `PROBLEM_PTZ_CALIBRATION_INVERTED`: true to turn `setting` on, false to turn it off. */
  turnOn?: boolean;
  /** A calibration step is still turning the camera: the 409 leaves the session going. */
  moving?: boolean;
  /** Extension member of `PROBLEM_REPLAY_TOO_LONG`: the longest span an analysis replay takes (`analysis.replay_max_seconds`). */
  maxSeconds?: number;
  /** Extension member of `PROBLEM_REPLAY_BUSY`: the name of the user whose analysis replay runs now. */
  replayingUser?: string;
}

/**
 * A profile of a camera that was left out, with the check that failed. `detail` is the box's own
 * words: it names the check and shows an address only by its shape (scheme, port, path, query names),
 * never a value, a login or a host, so it can be pasted into a bug report.
 */
export interface ProblemProfile {
  token: string;
  /** `NotRecordableCodec`, `StreamUriRefused`, `StreamUriUnreadable`, `NotRtsp`, `LoginInAddress` or `OtherLogin`. */
  reason: string;
  detail: string;
}

/**
 * A camera's HTTPS certificate as the box saw it. Not a secret: what the camera shows
 * everyone who connects.
 */
export interface CameraCertificate {
  /** The SHA-256 fingerprint, 64 upper-case hexadecimal digits. */
  sha256: string;
  subject: string;
  notBefore: string;
  notAfter: string;
}

/**
 * The body of the certificate routes: the fingerprint the user was shown. It only names which
 * certificate is meant; what is trusted is what the box saw.
 */
export interface TrustCertificateRequest {
  sha256: string;
}

/*
 * Problem types the UI knows. A camera that refuses its login is a 422 with its own
 * type, never a 401: 401 is reserved for the user's own session having ended.
 */
export const PROBLEM_CAMERA_LOGIN_REFUSED = 'urn:bullseye:problem:camera-login-refused';
export const PROBLEM_CAMERA_UNREACHABLE = 'urn:bullseye:problem:camera-unreachable';
/** 409: the recorder previews as many cameras as it may; close another wizard and test again. */
/** 409: a scan for cameras is running already; the box runs one at a time. */
export const PROBLEM_SCAN_RUNNING = 'urn:bullseye:problem:scan-running';
export const PROBLEM_PREVIEWS_BUSY = 'urn:bullseye:problem:previews-busy';
/** 409: a face coverage measurement's dense re-read is still going; a new one waits for it. */
export const PROBLEM_MEASURE_RUNNING = 'urn:bullseye:problem:measure-running';
/** 401: there is no session, or it ended. The only 401 the API sends. */
export const PROBLEM_SESSION_REQUIRED = 'urn:bullseye:problem:session-required';
/** 422: the user name or password of this site is wrong. Not a 401: there was no session to lose. */
export const PROBLEM_SIGN_IN_REFUSED = 'urn:bullseye:problem:sign-in-refused';
/** 429: too many failed sign-ins; `Retry-After` says when to try again. */
export const PROBLEM_TOO_MANY_ATTEMPTS = 'urn:bullseye:problem:too-many-attempts';
/** An access token not valid, revoked, expired, or sent where none is taken (401). The app never sends one. */
export const PROBLEM_MODE_TOKEN_REFUSED = 'urn:bullseye:problem:mode-token-refused';
/** 403: a working access token without the right the address asks for, whose name is in `right`. */
export const PROBLEM_TOKEN_RIGHT_MISSING = 'urn:bullseye:problem:token-right-missing';
/** 403, 409 or 429: an added module may not do this now, and `reason` says why. The app never sends a module's key. */
export const PROBLEM_MODULE_REFUSED = 'urn:bullseye:problem:module-refused';
/** 410: a program's place in the event journal is gone, and `cursor` is a fresh one. The app never sends one. */
export const PROBLEM_CURSOR_GONE = 'urn:bullseye:problem:cursor-gone';
/** 429: an access token has as many event streams open as it may. The app never opens one of these. */
export const PROBLEM_TOO_MANY_STREAMS = 'urn:bullseye:problem:too-many-streams';
/** 429: an access token has made as many requests in a minute as it may. The app makes none with a token. */
export const PROBLEM_TOO_MANY_REQUESTS = 'urn:bullseye:problem:too-many-requests';
/** 429: programs have as many pictures in the making as they may. The app asks for its pictures elsewhere. */
export const PROBLEM_TOO_MANY_PICTURES = 'urn:bullseye:problem:too-many-pictures';
/** 429: this session reads as many recording files at once as it may (eight); `Retry-After` says when to ask again. */
export const PROBLEM_TOO_MANY_RECORDINGS = 'urn:bullseye:problem:too-many-recordings';
/** 409: the first account exists already. */
export const PROBLEM_SETUP_DONE = 'urn:bullseye:problem:setup-done';
/**
 * 422: the first-run setup came without the setup code the box printed to its log at start, or
 * with a wrong one; the field error's path is `setupCode`. Wrong codes are throttled like wrong
 * passwords (429 `PROBLEM_TOO_MANY_ATTEMPTS`).
 */
export const PROBLEM_SETUP_CODE_REFUSED = 'urn:bullseye:problem:setup-code-refused';
/**
 * 400: the box was reached by a name that is not its own: every request, the first-run setup
 * included, must come by the box's IP address, `localhost`, a local name or a name the operator
 * listed. The title and detail say so. The web app is not served by such a name either, so it
 * meets this only if the name changes under an open page.
 */
export const PROBLEM_UNKNOWN_HOST = 'urn:bullseye:problem:unknown-host';
/**
 * 403: the box runs behind a reverse proxy and was opened directly, not through the proxy. The
 * web app is not served that way either, so it meets this only from a script.
 */
export const PROBLEM_NOT_THROUGH_PROXY = 'urn:bullseye:problem:not-through-proxy';
/** 5xx: something failed on the server; the answer says nothing more. */
export const PROBLEM_INTERNAL = 'urn:bullseye:problem:internal-error';
/** 422: a field or setting was refused; `errors` says which and why. */
export const PROBLEM_VALIDATION = 'urn:bullseye:problem:validation';
/**
 * 409: the stored settings have parts that cannot be read (damaged or edited by hand). A save
 * would drop them, so it is refused unless the request says `discardUnreadable: true`.
 */
export const PROBLEM_SETTINGS_UNREADABLE = 'urn:bullseye:problem:settings-unreadable';
/** 409: the settings changed since the `revision` the request was based on. Nothing was saved. */
export const PROBLEM_SETTINGS_CHANGED = 'urn:bullseye:problem:settings-changed';
/**
 * 409: the save keeps something longer than the chosen jurisdiction preset suggests,
 * or turns sound on against it. Nothing was saved; one `errors` entry per setting. Sent again with
 * `confirmBeyondPreset: true`, it is saved and audited.
 */
export const PROBLEM_BEYOND_PRESET = 'urn:bullseye:problem:beyond-preset';
/** 409: the camera is already a device. */
export const PROBLEM_CAMERA_EXISTS = 'urn:bullseye:problem:camera-exists';
/** 409: recording starts only after the stream test passed. */
export const PROBLEM_ADOPTION_NOT_TESTED = 'urn:bullseye:problem:adoption-not-tested';
/**
 * 422 on `POST adoptions`: every stream of the camera puts its login where it cannot be taken out (a
 * secret-named parameter that is no user or password name, a placeholder of the box's own, a raw @
 * after the host). `profiles` says which check each stream failed. `POST adoptions/manual` refuses
 * such an address too. The title and detail say so.
 */
export const PROBLEM_CAMERA_LOGIN_IN_ADDRESS = 'urn:bullseye:problem:camera-login-in-address';
/**
 * 422 on `POST adoptions`: the camera answered ONVIF, but none of its profiles can be recorded. The
 * title and detail say which kind of reason it is; `profiles` lists each profile with its check.
 */
export const PROBLEM_CAMERA_NO_STREAM = 'urn:bullseye:problem:camera-no-stream';
/**
 * 409 on `POST adoptions/{id}/confirm`: the id the camera would get was a deleted camera's whose
 * recordings are still kept. The title and detail say what to do.
 */
export const PROBLEM_CAMERA_ID_RETIRED = 'urn:bullseye:problem:camera-id-retired';
/** 409: a deleted camera's footage was asked for, and the camera exists (or the recorder still runs it). */
export const PROBLEM_CAMERA_NOT_DELETED = 'urn:bullseye:problem:camera-not-deleted';
/** 503: a camera was removed with its footage, and some of the footage was not deleted yet; Storage per camera deletes the rest. */
export const PROBLEM_FOOTAGE_NOT_DELETED = 'urn:bullseye:problem:footage-not-deleted';
/**
 * 422 on `POST discovery/probe`, `POST adoptions` and the certificate routes: the camera answers over
 * HTTPS with a certificate the box does not trust. `certificate` is what the box saw;
 * with `canTrust` the user may trust it by `cameraId` (`POST discovery/cameras/{cameraId}/certificate`),
 * otherwise the detail says why it cannot be added and the hints what can be changed.
 */
export const PROBLEM_CAMERA_CERTIFICATE_UNTRUSTED =
  'urn:bullseye:problem:camera-certificate-untrusted';
/**
 * 409 on the certificate routes: the certificate shown is not the one the camera presents now, or
 * none is waiting to be trusted. Nothing was trusted; `certificate`, when set, is the one it presents.
 */
export const PROBLEM_CERTIFICATE_NOT_SHOWN = 'urn:bullseye:problem:certificate-not-shown';
/** 503: the control plane is up and the media core does not answer. Recording may still run. */
export const PROBLEM_MEDIA_UNAVAILABLE = 'urn:bullseye:problem:media-core-unavailable';
/**
 * 503: the recorder answers, and is still indexing its recordings after a restart; `Retry-After`
 * says when to ask again. A clip, an export or a share waits for it; playback shows a quiet note.
 */
export const PROBLEM_RECORDINGS_INDEXING = 'urn:bullseye:problem:recordings-indexing';
/**
 * 503: the event and audit log database (`logs.sqlite`) is not in use: a newer release wrote it, it cannot be read, or its
 * update failed. It is kept as it is; System, Health says why. Events, faces and background analysis are off until it is fixed.
 */
export const PROBLEM_LOGS_OFF = 'urn:bullseye:problem:logs-off';
/** 415: the recording cannot be served in the asked audio format (a transcode not built yet, or `pass` of G.726). */
export const PROBLEM_AUDIO_FORMAT_UNAVAILABLE = 'urn:bullseye:problem:audio-format-unavailable';
/**
 * 422: the camera did not take the stream settings asked of it, or has no ONVIF to set them with. The
 * `detail` is the box's own words and safe to show.
 */
export const PROBLEM_CAMERA_SETTINGS_REFUSED = 'urn:bullseye:problem:camera-settings-refused';
/** 429: a camera's stream settings were set a moment ago; `Retry-After` says how long to wait. */
export const PROBLEM_TOO_MANY_CHANGES = 'urn:bullseye:problem:too-many-changes';
/** 409: a change to this stream's settings is being made now; wait for it and read the settings again. */
export const PROBLEM_STREAM_BUSY = 'urn:bullseye:problem:stream-busy';
/**
 * 409: someone else, or a rule of higher priority, has this camera's PTZ now (the PTZ lock), or another PTZ
 * action runs on it. `heldBy` is `person`, `rule`, `autotrack`, `test`, `action` or `system`; `retryAfterSeconds` is the longest to wait.
 */
export const PROBLEM_PTZ_BUSY = 'urn:bullseye:problem:ptz-busy';
/** 409: a PTZ action that a stop or a newer action of the same person took over before it finished (an action route answers it as 200 `superseded`). */
export const PROBLEM_PTZ_STOPPED = 'urn:bullseye:problem:ptz-stopped';
/** 503: the camera's PTZ loop is being made again; try again in a moment. */
export const PROBLEM_PTZ_UNAVAILABLE = 'urn:bullseye:problem:ptz-unavailable';
/** 422: the camera has no PTZ, or does not do what was asked (remove a preset, go home, take a position). The words say which. */
export const PROBLEM_PTZ_UNSUPPORTED = 'urn:bullseye:problem:ptz-unsupported';
/** 422: the camera cannot be asked to save a preset: its PTZ test has not passed that, or it refused. The words say which. */
export const PROBLEM_PTZ_CANNOT_SAVE_PRESETS = 'urn:bullseye:problem:ptz-cannot-save-presets';
/** 422: the camera answered a PTZ request with a fault or in a form this box cannot read. The words are the box's own. */
export const PROBLEM_PTZ_CAMERA_REFUSED = 'urn:bullseye:problem:ptz-camera-refused';
/** 409 on `DELETE â¦/ptz/presets/{key}`: something uses the preset (`uses`); ask again with `force=true` to go on. */
export const PROBLEM_PTZ_PRESET_IN_USE = 'urn:bullseye:problem:ptz-preset-in-use';
/** 409 on `POST …/ptz/presets` with a `slot`: the camera already lists a preset in that slot. Rewrite that one instead. */
export const PROBLEM_PTZ_SLOT_TAKEN = 'urn:bullseye:problem:ptz-slot-taken';
/** 409 on a calibration step, point or end: no calibration of this camera was started, or it has ended. */
export const PROBLEM_PTZ_CALIBRATION_NOT_STARTED =
  'urn:bullseye:problem:ptz-calibration-not-started';
/** 422 on a calibration point: the camera turned the other way. The detail says which Invert setting to turn on. */
export const PROBLEM_PTZ_CALIBRATION_INVERTED = 'urn:bullseye:problem:ptz-calibration-inverted';
/** 422 on a calibration point: the click cannot be measured. The detail says why; click again, or turn less. */
export const PROBLEM_PTZ_CALIBRATION_UNCLEAR = 'urn:bullseye:problem:ptz-calibration-unclear';
/** 422 on a calibration step with a direction: the camera is at the end of its turn that way. Nothing moved; turn the other way. */
export const PROBLEM_PTZ_CALIBRATION_NO_ROOM = 'urn:bullseye:problem:ptz-calibration-no-room';
/**
 * 409 on a follow: the camera may not follow. `reason` (`AutotrackOffReason`) says why: autotrack is off for it, detection is off
 * for it, or it has no PTZ that moves. The detail says what to do.
 */
export const PROBLEM_AUTOTRACK_OFF = 'urn:bullseye:problem:autotrack-off';
/** 422 on a follow: no person or vehicle at the point clicked, nor near it. Nothing moved. */
export const PROBLEM_AUTOTRACK_NOTHING_THERE = 'urn:bullseye:problem:autotrack-nothing-there';
/** 503 on the follow routes: the camera's follow cannot run now (its analysis is not running). Nothing moved. */
export const PROBLEM_AUTOTRACK_UNAVAILABLE = 'urn:bullseye:problem:autotrack-unavailable';
/** 404: the device, adoption or recording asked for does not exist. */
export const PROBLEM_NOT_FOUND = 'urn:bullseye:problem:not-found';
/** 403: the session may not do this. */
export const PROBLEM_FORBIDDEN = 'urn:bullseye:problem:forbidden';
/** 403: a state-changing request claims an origin that is not this site's. */
export const PROBLEM_CROSS_ORIGIN = 'urn:bullseye:problem:cross-origin';
/** 409: the change would leave the box with no admin. */
export const PROBLEM_LAST_ADMIN = 'urn:bullseye:problem:last-admin';
/** 409: a built-in alert rule cannot be deleted; it can be switched off. */
export const PROBLEM_BUILTIN_RULE = 'urn:bullseye:problem:builtin-rule';
/** 409: the filter is a module's (it comes with a list): renamed and deleted with the list, never on its own. */
export const PROBLEM_MODULE_FILTER = 'urn:bullseye:problem:module-filter';
/** 409: a user cannot delete their own account. */
export const PROBLEM_CANNOT_DELETE_YOURSELF = 'urn:bullseye:problem:cannot-delete-yourself';
/** 409: System, Health was asked to dismiss an error; only a warning can be dismissed. */
export const PROBLEM_CANNOT_DISMISS_ERROR = 'urn:bullseye:problem:cannot-dismiss-error';
/** 403 on every route but `GET session`, `PUT session/password` and `DELETE session` while the user must change their password. */
export const PROBLEM_PASSWORD_CHANGE_REQUIRED = 'urn:bullseye:problem:password-change-required';
/** 404: the invite is unknown, used or expired. */
export const PROBLEM_INVITE_NOT_VALID = 'urn:bullseye:problem:invite-not-valid';
/** 422: the push service address is not one the box will send to. */
export const PROBLEM_PUSH_ENDPOINT_REFUSED = 'urn:bullseye:problem:push-endpoint-refused';
/** 422: a case clip is longer than the limit. */
export const PROBLEM_CLIP_TOO_LONG = 'urn:bullseye:problem:clip-too-long';
/** 422: the case holds as many clips as it may. */
export const PROBLEM_CASE_FULL = 'urn:bullseye:problem:case-full';
/** 403 on the shared case: unknown, expired or revoked (one answer for all three). */
export const PROBLEM_SHARE_NOT_VALID = 'urn:bullseye:problem:share-not-valid';
/** 403 on the shared case: every viewer place of the link is taken. */
export const PROBLEM_SHARE_VIEWERS_FULL = 'urn:bullseye:problem:share-viewers-full';
/** The box has no mail server set, so nothing can be e-mailed. */
export const PROBLEM_MAIL_NOT_CONFIGURED = 'urn:bullseye:problem:mail-not-configured';
/** 409: the camera's clock setting is `off`, so the box does not set its time. */
export const PROBLEM_CLOCK_SYNC_OFF = 'urn:bullseye:problem:clock-sync-off';
/** 422: this moment's picture is too large to show as a still. */
export const PROBLEM_STILL_TOO_LARGE = 'urn:bullseye:problem:still-too-large';
/** 409: the segment holding the moment is still being written, so the picture is not ready yet. */
export const PROBLEM_STILL_NOT_YET = 'urn:bullseye:problem:still-not-yet';
/** 503: the picture could not be made (the ffmpeg run failed or passed its time limit). */
export const PROBLEM_STILL_UNAVAILABLE = 'urn:bullseye:problem:still-unavailable';
/** 409: a write to a module's API while the module is off (or not licensed); its reads and its delete-all still answer. */
export const PROBLEM_MODULE_OFF = 'urn:bullseye:problem:module-off';
/**
 * 409: accepting a calibrated face match threshold while none is proposed: too few reviewed
 * matches, too few wrong ones, or no threshold keeps wrong matches under 1 in 100.
 */
export const PROBLEM_CALIBRATION_NOT_PROPOSED = 'urn:bullseye:problem:calibration-not-proposed';
/**
 * 409: an accept named another threshold than the one proposed now (more reviews, or a threshold
 * saved meanwhile). Nothing was written; read the calibration again (PR 477 review).
 */
export const PROBLEM_CALIBRATION_CHANGED = 'urn:bullseye:problem:calibration-changed';
/**
 * 409: a group of unknown faces being named looks like a person already enrolled whom the caller
 * is shown (`linkedPerson`); ask again with `resolve`.
 */
export const PROBLEM_FACE_GROUP_LINKED = 'urn:bullseye:problem:face-group-linked';
/**
 * 409: a face being added to a person was split off from that person's group earlier
 * (`splitFrom`); ask again with `confirmSplit: true` to add it all the same.
 */
export const PROBLEM_FACE_SPLIT_FROM = 'urn:bullseye:problem:face-split-from';
/**
 * 409: a face being added to a person was said not to be them, perhaps in another tab
 * (`notPerson`); ask again with `confirmNotPerson: true` to add it all the same, which takes back
 * the Not (2026-12-02).
 */
export const PROBLEM_FACE_NOT_PERSON = 'urn:bullseye:problem:face-not-person';
/** 409: deleting a module's data while it is on for any camera; switch it off first. */
export const PROBLEM_MODULE_ON = 'urn:bullseye:problem:module-on';
/** 422: an analysis replay's span is longer than `analysis.replay_max_seconds` (`maxSeconds`). */
export const PROBLEM_REPLAY_TOO_LONG = 'urn:bullseye:problem:replay-too-long';
/** 409: an analysis replay runs on the box already, one at a time (`replayingUser` names whose). */
export const PROBLEM_REPLAY_BUSY = 'urn:bullseye:problem:replay-busy';
/** 409: deleting the data of a failed module whose manifest names another module's (its id, an own table). */
export const PROBLEM_MODULE_DATA_SHARED = 'urn:bullseye:problem:module-data-shared';
/**
 * 409: deleting a module's data that other modules' rows hang from without confirming how many
 * (`dependents` = their total): the `dependents` extension lists them.
 */
export const PROBLEM_MODULE_DATA_DEPENDENTS = 'urn:bullseye:problem:module-data-dependents';
/**
 * 409, 413 or 422: the model library did not do what was asked. The `reason` extension is a code the page says in
 * its own words.
 */
export const PROBLEM_MODEL_LIBRARY = 'urn:bullseye:problem:model-library';
/**
 * 409: an update was not checked for or not asked. The `reason` extension is one of
 * `UPDATE_REFUSAL_REASONS`.
 */
export const PROBLEM_UPDATE = 'urn:bullseye:problem:update';
/** The `reason` of `PROBLEM_UPDATE`. */
export const UPDATE_REFUSAL_REASONS = [
  'check-off',
  'not-offered',
  'manual-only',
  'updater-absent',
  'busy',
  'pending',
  'development-build',
] as const;
export type UpdateRefusalReason = (typeof UPDATE_REFUSAL_REASONS)[number];
/**
 * 503: the AI host does not answer, so a model cannot be tested now, or an analysis replay cannot run (it did not
 * start within 60 s).
 */
export const PROBLEM_AI_UNAVAILABLE = 'urn:bullseye:problem:ai-unavailable';

// ---------- Session ----------

export const SESSION_STATES = ['setup', 'signedOut', 'signedIn'] as const;
/** `setup`: no account exists yet and the first one must be made. */
export type SessionState = (typeof SESSION_STATES)[number];

export interface Session {
  state: SessionState;
  /** Null unless signed in. */
  userName: string | null;
  /** The signed-in user; null unless signed in. */
  me: Me | null;
  /** The version the server runs, `X.Y.Z[-pre][+commit]`; only for a signed-in user (the open answer names no build). */
  version?: string;
}

/** For `POST session`, and with the setup code for `POST setup`. */
export interface Credentials {
  username: string;
  password: string;
}

/**
 * For `POST setup` (makes the first admin and signs in): the account, and the one-time code the
 * box printed to its log at start. Case, spaces and dashes in the code do not matter.
 */
export interface SetupRequest extends Credentials {
  setupCode: string;
}

// ---------- Devices ----------

/**
 * The server sends 'camera': ONVIF does not say what shape a camera has. One image ships the
 * server and this app, so both ends know the same enum values; the one value the client
 * tolerates anyway is an unknown device `kind`, which it shows as 'camera'. Any other
 * unknown value makes the answer a `MalformedResponseError`.
 */
export const DEVICE_KINDS = ['camera', 'bullet', 'dome', 'turret', 'doorbell'] as const;
export const DEVICE_STATUSES = [
  'online',
  'connecting',
  'unreachable',
  'needs-attention',
  'disabled',
  'unknown',
] as const;
export const LINK_QUALITIES = ['excellent', 'good', 'poor'] as const;
export const RECORDING_MODES = ['always', 'events', 'never'] as const;
export const STREAM_ROLES = ['main', 'sub'] as const;
export const STREAM_STATES = ['connecting', 'receiving', 'reconnecting', 'stopped'] as const;

export type DeviceKind = (typeof DEVICE_KINDS)[number];
export type KnownDeviceStatus = (typeof DEVICE_STATUSES)[number];
/**
 * A state this build knows, or one a newer box sends: that is shown grey with its raw word, so a
 * reader never has to fail on it.
 */
export type DeviceStatus = KnownDeviceStatus | (string & {});
export type LinkQuality = (typeof LINK_QUALITIES)[number];
export type RecordingMode = (typeof RECORDING_MODES)[number];
export type StreamRole = (typeof STREAM_ROLES)[number];
export type StreamState = (typeof STREAM_STATES)[number];

/** One stream of a device as the media core measures it. A fact is null until it was measured. */
export interface DeviceStream {
  role: StreamRole;
  state: StreamState;
  /** As the browser's MediaSource wants it, such as `avc1.64001F` or `hvc1.1.6.L93.90`. */
  codec: string | null;
  width: number | null;
  height: number | null;
  frameRate: number | null;
  gopSeconds: number | null;
  bitrateKbps: number | null;
}

/** One row of the Devices table. */
export interface Device {
  id: string;
  kind: DeviceKind;
  name: string;
  /** What the camera is doing; a value this build does not know is shown grey, as sent. */
  status: DeviceStatus;
  /** Why the camera needs attention, in the words of the matching health alert; null or absent otherwise. */
  statusReason?: string | null;
  model: string;
  /** IP address or host name on the LAN. */
  address: string;
  /** Null while the device is not connected. Always null in this version. */
  linkQuality: LinkQuality | null;
  /** Null when the device has not reported an event yet. Always null in this version. */
  lastEventAt: string | null;
  recordingMode: RecordingMode;
  /**
   * Which streams the camera records (`recording.streams`). A camera that records only its sub
   * stream is never "low quality only" on the timeline. Absent from an older server: both.
   */
  recordedStreams?: 'main' | 'sub' | 'both' | null;
  /** Main first. A camera with one stream has one entry. */
  streams: DeviceStream[];
  /** The HTTPS certificate trusted for the camera's ONVIF service; null or absent when none is. */
  certificate?: CameraCertificate | null;
  /**
   * A certificate the camera presented instead, not used until a user trusts it
   * (`POST devices/{id}/certificate`); null or absent when there is none.
   */
  offeredCertificate?: CameraCertificate | null;
  /**
   * The camera's privacy masks, each a polygon of fractions of the picture: every
   * picture of the camera is shown with them blacked out. Null or absent when it has none.
   */
  privacyMasks?: ZonePoint[][] | null;
}

/**
 * The body of `PATCH devices/{id}`: the name the camera is shown under. Its id stays. 422
 * `PROBLEM_VALIDATION` with path `name` for a name that is blank or longer than 200 characters.
 */
export interface RenameDeviceRequest {
  name: string;
}

/**
 * The body of `PUT devices/{id}/login`: the camera's login and stream addresses given again, as a
 * camera whose login cannot be opened any more needs (or one whose password was changed). The
 * addresses hold no login. 422 `PROBLEM_VALIDATION` with path `mainAddress` or `subAddress` for
 * an address that is missing (main), not rtsp:// or rtsps://, or holds a login, and with path
 * `username` for a password without a user name. No message repeats what was sent.
 */
export interface ReplaceLoginRequest {
  /** Empty, with an empty password, for a camera that asks for no login. */
  username: string;
  password: string;
  mainAddress: string;
  /** Null for a camera with one stream. */
  subAddress: string | null;
}

// ---------- Stream tuning (wizard step 6) ----------

/** The codecs the box records. */
export const ENCODER_CODECS = ['H264', 'H265'] as const;
export type EncoderCodec = (typeof ENCODER_CODECS)[number];

export const RATE_CONTROLS = ['cbr', 'vbr'] as const;
export type RateControl = (typeof RATE_CONTROLS)[number];

/**
 * What a stream's video encoder is set to, and the body of a change (`PUT â¦/encoder`), where a member
 * that is absent or null is left as it is. A member the camera does not carry is null in an answer.
 */
export interface EncoderValues {
  encoding?: string | null;
  width?: number | null;
  height?: number | null;
  /** Frames per second; a camera may take a fraction. */
  frameRate?: number | null;
  /** Keyframe interval in frames. */
  govLength?: number | null;
  bitrateKbps?: number | null;
  rateControl?: RateControl | null;
  quality?: number | null;
  /** The H.264 or H.265 profile ("Main", "High"). */
  profile?: string | null;
}

export interface EncoderRange {
  min: number;
  max: number;
}

/**
 * What one codec can be set to. A frame rate is one of `frameRates` when that list is not empty,
 * otherwise inside `frameRateRange` when there is one. An empty `rateControls` or `profiles`: the
 * camera does not let ONVIF choose.
 */
export interface CodecOptions {
  encoding: string;
  resolutions: { width: number; height: number }[];
  frameRates: number[];
  frameRateRange: EncoderRange | null;
  govLengthRange: EncoderRange | null;
  bitrateRangeKbps: EncoderRange | null;
  qualityRange: EncoderRange | null;
  profiles: string[];
  rateControls: RateControl[];
}

/**
 * A stream's encoder: what it holds (`current`, null when it was not read), what it offers, and
 * whether it can be adjusted at all. When `adjustable` is false, `notes[0]` says why. `notes` are
 * facts of this box about what ONVIF carries ("B-frames are not offered by ONVIF").
 */
export interface StreamEncoder {
  role: StreamRole;
  current: EncoderValues | null;
  options: CodecOptions[];
  adjustable: boolean;
  /** True when the camera uses this stream's encoder setting for another stream too: a change affects both. */
  shared?: boolean;
  notes: string[];
  /**
   * The video codec set on this stream by hand, which the wanted codecs leave alone; null or absent for none, and always for a camera
   * being adopted.
   */
  videoByHand?: string | null;
}

export interface EncoderDifference {
  field: string;
  wanted: string;
  actual: string;
}

/**
 * The answer to a change: what was asked (`applied`), what the camera holds now (`readBack`), and
 * the members it did not take as asked (`differences`; the answer is still 200). `restartExpected`:
 * the camera starts the stream over, and recording goes on with a new segment at the next keyframe.
 *
 * Errors: 422 `PROBLEM_VALIDATION` (path = the member, for a value the camera does not offer),
 * 422 `PROBLEM_CAMERA_SETTINGS_REFUSED` (the camera refused; the detail says what), 422
 * `PROBLEM_CAMERA_LOGIN_REFUSED` or `PROBLEM_CAMERA_UNREACHABLE`, 429 `PROBLEM_TOO_MANY_CHANGES`.
 */
export interface EncoderApplied {
  applied: EncoderValues;
  /** Null when the change went through and the camera could not be read back; `note` says so. */
  readBack: EncoderValues | null;
  note?: string | null;
  differences: EncoderDifference[];
  restartExpected: boolean;
}

/** Whose stream: an adopted camera, or one still in the wizard. */
export type EncoderOwner = { device: string } | { adoption: string };

// ---------- PTZ ----------

/** Where a camera points, in the camera's own units (pan and tilt usually -1..1, zoom 0..1); null where it does not say. */
export interface PtzPoint {
  pan: number | null;
  tilt: number | null;
  zoom: number | null;
}

/**
 * A continuous move: velocities -1..1 (pan right, tilt up, zoom in are positive) and how long the camera
 * keeps moving without the next command, 1 to 1000 ms. Resend while the control is held; all zeros stops.
 * The server sends on at most ten a second per camera, and answers a command that a newer one replaced
 * with `superseded: true`.
 */
export interface PtzMoveRequest {
  pan?: number;
  tilt?: number;
  zoom?: number;
  timeoutMs?: number;
}

/** A continuous zoom: -1 (out) to 1 (in); zero stops it. */
export interface PtzZoomRequest {
  velocity: number;
  timeoutMs?: number;
}

/**
 * A tap of a pad button: a direction for each axis, -1..1 (pan right, tilt up, zoom in are positive), at least one not zero.
 * The box sends a small relative step where the camera has one, and a continuous move of a quarter of a second otherwise.
 */
export interface PtzNudgeRequest {
  pan?: number;
  tilt?: number;
  zoom?: number;
}

/** Click-to-center: the point of the picture, `x` and `y` in 0..1 from the top left, and an optional zoom step -1..1. */
export interface PtzCenterRequest {
  x: number;
  y: number;
  zoomStep?: number;
}

/** The axis a click-to-move calibration measures. */
export type PtzCalibrationAxis = 'pan' | 'tilt';

/**
 * The way a calibration step turns the camera, as the person sees it on the axis of the picture that feeds the camera's axis:
 * `positive` is right or up, `negative` left or down. The camera's pan is fed by left and right, its tilt by up and down, unless
 * its axes are swapped (`swapAxes`); the box applies the inversions.
 */
export type PtzCalibrationDirection = 'positive' | 'negative';

/**
 * The start of a click-to-move calibration: the shares the camera uses now (`ptz.view_pan_share` and `ptz.view_tilt_share`:
 * the share of the absolute pan or tilt range its widest picture spans), whether each was measured or is the built-in one, and
 * whether the camera's axes are swapped (`ptz.swap_axes`: its pan then moves the picture up and down).
 */
export interface PtzCalibrationStart {
  panShare: number;
  tiltShare: number;
  panCalibrated: boolean;
  tiltCalibrated: boolean;
  swapAxes: boolean;
}

/**
 * Turns the camera from the start so that the old middle lands a quarter of the picture away, times `scale` (0.1 to 1.5): 1 by hand,
 * halved after each "I can’t find it"; 0.5 for the first measurement from the picture and 1.1 for the fine one. `direction`: the way
 * to turn; without it, toward the end of the range with more room. `refused`: why the page refused its last measurement from the
 * picture, only logged.
 */
export interface PtzCalibrationStepRequest {
  axis: PtzCalibrationAxis;
  scale?: number;
  refused?: PtzCalibrationRefused;
  direction?: PtzCalibrationDirection;
}

/** Why the page refused a measurement from the picture, as the box logs it: a code from a fixed list, never words. */
export type PtzCalibrationRefusal =
  | 'low_confidence'
  | 'too_small'
  | 'too_large'
  | 'crosswise'
  | 'not_still'
  | 'unreadable'
  | 'refused_point'
  | 'patch_weak'
  | 'off_prior';

/**
 * A measurement from the picture the page refused, for the box’s log: the code, the axis, the stage (1 the first turn, 2 the fine
 * one), the way the step turned, and what it measured when it got that far (`confidence` 0 to 1000, `dx` and `dy` shares of the
 * picture, -1 to 1).
 */
export interface PtzCalibrationRefused {
  reason: PtzCalibrationRefusal;
  axis: PtzCalibrationAxis;
  stage: 1 | 2;
  direction?: PtzCalibrationDirection;
  confidence?: number;
  dx?: number;
  dy?: number;
}

/**
 * What the page measured from the picture for a point, for the box’s log: `dx` and `dy` where the old middle went (the centre
 * patch), `coarseDx` and `coarseDy` the whole picture’s shift, `confidence` 0 to 1000, the stage, and the way the step turned.
 */
export interface PtzCalibrationMeasured {
  confidence: number;
  dx: number;
  dy: number;
  stage: 1 | 2;
  coarseDx?: number;
  coarseDy?: number;
  direction?: PtzCalibrationDirection;
}

/** The end of a calibration: why the last measurement from the picture was refused, if one was, for the log. */
export interface PtzCalibrationEndRequest {
  refused?: PtzCalibrationRefused;
}

/** A step made: the way it turned as the person sees it, and the share of the turn asked the camera made (1 the whole way). */
export interface PtzCalibrationStep {
  axis: PtzCalibrationAxis;
  direction: PtzCalibrationDirection;
  reached: number;
}

/**
 * Where the old middle of the picture is now: `x` and `y` in 0..1 from the top left, as for click-to-center. `averageWith`: the
 * share the same axis measured turned the other way; the box keeps the mean of the two.
 */
export interface PtzCalibrationPointRequest {
  axis: PtzCalibrationAxis;
  x: number;
  y: number;
  measured?: PtzCalibrationMeasured;
  averageWith?: number;
}

/** The share stored for the camera, and the share this point measured (they differ when averaged); the camera is back at the start. */
export interface PtzCalibrationPoint {
  axis: PtzCalibrationAxis;
  share: number;
  measured: number;
}

/** The name of a preset to save, or to give it. 1 to 80 characters. */
export interface PtzNameRequest {
  name: string;
}

/** A preset to save: its name, and the camera's slot to save it in. An empty or absent `slot` lets the camera pick. */
export interface PtzSaveRequest {
  name: string;
  slot?: string | null;
}

/** The self-test moves the camera and saves a test preset on it: it runs only with `consent: true`. */
export interface PtzSelfTestRequest {
  consent: boolean;
}

export const PTZ_PRESET_KINDS = ['camera', 'position'] as const;
/** `camera`: a slot of the camera, key `slot:<token>`. `position`: coordinates Bullseye keeps, key `pos:<id>` (`pos:home` is home). */
export type PtzPresetKind = (typeof PTZ_PRESET_KINDS)[number];

/** A preset. `name` is Bullseye's; `cameraName` is what the camera calls it, when that differs. `missing`: the camera no longer lists the slot. */
export interface PtzPreset {
  key: string;
  name: string;
  kind: PtzPresetKind;
  token: string | null;
  missing: boolean;
  cameraName: string | null;
  position: PtzPoint | null;
  lastSeen: string | null;
  isHome: boolean;
}

/**
 * What an action came to. `ok`: the camera took it. `verified`: Bullseye then saw it happen (the position
 * read back, the list read back). `note` says what really happened whenever that is not just "done".
 * `superseded`: a newer move took this one's place and it was not sent. `method`, for a centering, is `fov` or `proportional`.
 * `seenTurning`, for a centering that was checked: whether the camera was seen to turn; null when it was not checked or nothing could tell.
 */
export interface PtzAction {
  ok: boolean;
  verified: boolean;
  note: string;
  preset: PtzPreset | null;
  position: PtzPoint | null;
  superseded: boolean;
  method: string | null;
  seenTurning?: boolean | null;
}

/** The camera's presets read now, and which keys are new to Bullseye or have vanished since the last read. */
export interface PtzPresets {
  presets: PtzPreset[];
  imported: string[];
  vanished: string[];
}

/** Something that uses a preset: `kind` is `home` or `return-home` (later patrols and rules). */
export interface PtzUse {
  kind: string;
  description: string;
}

/** The answer to a delete; `uses` lists what used the preset (a delete that was forced). */
export interface PtzDeleted {
  result: PtzAction;
  uses: PtzUse[];
}

/** The answer to a rewrite (the current view saved over a preset); `uses` lists what used the preset (a rewrite that was forced). */
export interface PtzRewritten {
  result: PtzAction;
  uses: PtzUse[];
}

export const PTZ_SAVE_STORAGES = ['position', 'camera'] as const;
export const PTZ_HOME_KINDS = ['camera', 'stored'] as const;

/**
 * What the PTZ panel may offer. Only what passed the self-test is offered, apart from the basics every PTZ camera does:
 * moves, zoom, click-to-center and going to the camera's own presets. `saveStorage` says where a saved preset goes
 * (`position`: coordinates in Bullseye, `camera`: a slot of the camera); `homeKind`, where home is (`camera`: its own, `stored`: a position Bullseye keeps).
 */
export interface PtzOffer {
  move: boolean;
  zoom: boolean;
  center: boolean;
  presets: boolean;
  savePreset: boolean;
  saveStorage: (typeof PTZ_SAVE_STORAGES)[number] | null;
  removePreset: boolean;
  goHome: boolean;
  setHome: boolean;
  homeKind: (typeof PTZ_HOME_KINDS)[number] | null;
  selfTest: boolean;
  /** The buttons can tap-nudge the camera: it takes a relative step or a continuous move. A camera that takes steps only has `move` false and `nudge` true. */
  nudge: boolean;
  /**
   * Click to move turns the camera by short timed turns, approximate: its own steps were seen not to turn it, or it has none (2026-11-15). Older boxes
   * leave it out.
   */
  centerApproximate?: boolean;
  /** Something turns the camera, so it can follow; false: nothing does, and Follow is not offered. Older boxes leave it out (true). */
  follow?: boolean;
  /**
   * A follow can zoom to keep the target's size: the camera zooms continuously and says how far, whatever turns it (steps or short timed turns).
   * The Autotrack card offers `autotrack.zoom` only then. Older boxes leave it out (false).
   */
  followZoom?: boolean;
}

/** How a click to move and an autotrack step turn the camera now: its own steps, short timed turns, or nothing. */
export const PTZ_STEP_ROUTES = ['steps', 'pulses', 'none'] as const;

/** What a kind of move was seen to do. */
export const PTZ_STEP_VERDICTS = ['unknown', 'works', 'ignored'] as const;

/**
 * What click to move's moves were seen to do (2026-11-15), and how they go now. `seenBy` is `position` or `picture`; `learnedFrom` names another
 * camera of the same model this one starts from. "Try steps again" (`resetPtzSteps`) clears it.
 */
export interface PtzSteps {
  route: (typeof PTZ_STEP_ROUTES)[number];
  steps: (typeof PTZ_STEP_VERDICTS)[number];
  pulses: (typeof PTZ_STEP_VERDICTS)[number];
  seenBy: string | null;
  at: string | null;
  learnedFrom: string | null;
}

/**
 * Home, as the page shows it. `supported`: going home works (the camera's own home, or a position Bullseye keeps), so the Home button shows.
 * `settable`: the current position can be made home; false for a camera whose home is fixed.
 */
export interface PtzHome {
  supported: boolean;
  settable: boolean;
}

/** What the camera's PTZ node lists: a claim, not a test result. */
export interface PtzNode {
  continuousPanTilt: boolean;
  continuousZoom: boolean;
  relativePanTilt: boolean;
  relativeFov: boolean;
  relativeZoom: boolean;
  absolute: boolean;
  maxPresets: number;
  homeClaimed: boolean;
}

/**
 * A camera's PTZ. `hasPtz` false is "No PTZ". `tested` false: nobody has run the self-test. `reasons` says in plain words
 * why each thing that did not pass did not (keys such as `canSavePreset`). `leftoverTestPreset` is the token of a test preset the
 * camera would not remove.
 */
export interface PtzCapabilities {
  hasPtz: boolean;
  tested: boolean;
  testedAt: string | null;
  canMove: boolean;
  canReportPosition: boolean;
  canAbsolute: boolean;
  canSavePreset: boolean;
  canRemovePreset: boolean;
  /** False: the camera moves on one axis at a time, and Bullseye moves it left or right, then up or down. Absent from an older box: true. */
  canMoveDiagonally?: boolean;
  homeWorks: boolean;
  reasons: Record<string, string>;
  leftoverTestPreset: string | null;
  offer: PtzOffer;
  node: PtzNode | null;
  home: PtzHome;
  /** The move modes the camera supports for click to move (`ptz.move_mode`): `fov`, `absolute`; `auto` always. Older boxes leave it out. */
  moveModes?: string[];
  /** How the camera answers its commands, as the response measurement found; null until it has run. Older boxes leave it out. */
  response?: PtzResponse | null;
  /** What click to move's moves were seen to do; null without PTZ. Older boxes leave it out. */
  steps?: PtzSteps | null;
  /** The test could not tell whether the camera moved (no position that changes and no picture): `canMove` is false, and the list says "not checked". */
  moveUnchecked?: boolean;
  /**
   * The test sent the camera a turn and nothing confirmed that it turned (it refused, or neither its position nor its picture changed or could be had):
   * the offer then holds nothing that turns it (2026-12-08). Older boxes leave it out.
   */
  notSeenToMove?: boolean;
  /**
   * The camera has no way home (`noWayHome`) and Bullseye moved it, or it was switched off away from home and not taken home: it stays away, its zones
   * paused until it is counted home: with no way home, once it has been left alone for `ptz.return_home_after` (five minutes when that is 0).
   * Older boxes leave it out.
   */
  positionUnknown?: boolean;
  /**
   * With `positionUnknown`, for a camera with no way home: how long from this answer until Bullseye counts it home by itself and its zones resume (its
   * idle time after it was left alone), in ms; a duration, so that this browser's clock does not matter. Null or left out when nothing counts it home.
   */
  zonesResumeInMs?: number | null;
  /**
   * The camera was tested, can't say where it points and its own home did not pass: Bullseye has no home for it (no go home, set home or return home) and
   * it never follows. It goes home by itself, as set up in its own app. Older boxes leave it out.
   */
  noWayHome?: boolean;
  /**
   * The camera reports PTZ but its PTZ controls are switched off (`ptz.enabled`): it counts as fixed, so `hasPtz` is false and nothing
   * is offered. Older boxes leave it out.
   */
  switchedOff?: boolean;
  /** The camera has a privacy mask, so it does not turn: no move, zoom or click to move is offered, and Live says why. Older boxes leave it out. */
  masked?: boolean;
}

/** One speed of a camera's axis: the velocity sent (0..1) and the picture's speed it makes, in shares of the widest picture a second. */
export interface PtzSpeedStep {
  velocity: number;
  imageSpeed: number;
}

/**
 * How the camera answers its commands (autotrack's response measurement): measured facts, shown read-only. A figure is null where it
 * was not measured, and `missing` says why in plain words (keys `calibration`, `continuous`, `steps`, `putBack`). The speeds are the camera's own
 * axes, slowest first; `panContinuous` and `tiltContinuous` say continuous moves work on the axis and it is calibrated, so its speeds are listed.
 */
export interface PtzResponse {
  measuredAt: string;
  stepDelayMs: number | null;
  stepTimeMs: number | null;
  continuousDelayMs: number | null;
  panSpeeds: PtzSpeedStep[];
  tiltSpeeds: PtzSpeedStep[];
  panContinuous: boolean;
  tiltContinuous: boolean;
  missing: Record<string, string>;
  /**
   * How many times narrower the picture is fully zoomed in than at its widest, by the camera's measured zoom curve; null where it was not
   * measured (`missing.zoomCurve` says why, unless the camera has no zoom). Older boxes leave it out.
   */
  zoomNarrowsUpTo?: number | null;
}

/** Why a camera may not follow (`reason` of `PROBLEM_AUTOTRACK_OFF`). */
export type AutotrackOffReason =
  'autotrack_off' | 'detection_off' | 'no_ptz' | 'cannot_turn' | 'no_way_home';

/**
 * Why a follow ended: the target was lost for `autotrack.lost_after`, `autotrack.max_duration` passed, someone pressed Stop, a person
 * or a rule took the camera, detection went off, the AI host went away, or the camera went offline. A box that does not know a reason
 * sends one of its own: show it as an end.
 */
export type FollowEndReason =
  | 'lost'
  | 'timeout'
  | 'stopped'
  | 'taken_over'
  | 'detection_off'
  | 'ai_gone'
  | 'camera_gone'
  | 'cannot_turn';

/** A click to follow: a point of the picture, 0 to 1 from the left and from the top. */
export interface PtzFollowRequest {
  x: number;
  y: number;
}

/** The follow that started: the tracker's track and its label (`person`, `vehicle` or one of their sub-labels). */
export interface PtzFollow {
  trackId: string;
  label: string;
}

/** A box in the picture, in shares of it from the left and the top. */
export interface PtzFollowBox {
  x: number;
  y: number;
  width: number;
  height: number;
}

/**
 * A camera's follow now. `idle`: nothing is followed (the other members are null); `following`; `lost`: the target has not been
 * seen for a moment and the camera holds. `startedBy` is `person` (a click on Live), `filter`, or `everything` (the camera's
 * Follow automatically on Everything, with no filter); `userName` names the person.
 */
export interface PtzFollowState {
  state: 'idle' | 'following' | 'lost';
  trackId: string | null;
  label: string | null;
  startedBy: 'person' | 'filter' | 'everything' | null;
  userName: string | null;
  startedAt: string | null;
  box: PtzFollowBox | null;
  /** A follow a filter started: the filter, and its name as at the start. */
  filterId?: string | null;
  filterName?: string | null;
}

/**
 * A message of a camera's follow socket (`devices/{id}/ptz/follow/stream`): the followed target's box at every detector step
 * (`matched` false while it is not seen: the box is then where it is predicted), and the end of the follow. Nothing comes while
 * nothing is followed; the socket stays open for the next follow. A reader ignores a message type it does not know.
 */
export type PtzFollowMessage =
  | {
      type: 'box';
      trackId: string;
      label: string;
      box: PtzFollowBox;
      matched: boolean;
      at: string;
    }
  | { type: 'end'; reason: FollowEndReason };

/**
 * The events socket's word of a follow (`{"type":"autotrack","autotrack":…}`): a PTZ camera the user may see started or ended one,
 * for the Following badge on its tile. `reason` is set on an end; `by` names the person who started it, stopped it or took the
 * camera, where one did.
 */
export interface AutotrackChange {
  cameraId: string;
  state: 'started' | 'ended';
  trackId: string;
  label: string;
  startedBy: 'person' | 'filter' | 'everything';
  reason?: FollowEndReason;
  by?: string;
  at: string;
  /** A follow a filter started: the filter, and its name as at the start, for "Following (rule: …)". */
  filterId?: string;
  filterName?: string;
}

/** A filter that may start a PTZ camera's follows: a public filter that covers the camera. */
export interface AutotrackRuleChoice {
  filterId: string;
  name: string;
}

/**
 * What starts a PTZ camera's follows by itself (admins): its `ptz_autotrack` rule's filter (nulls when none), whether
 * the rule is on, and the filters that may; or `everything`, any object of the camera with no filter. The rule
 * lives on the filter; the camera's Autotrack card and the filter's rules show it alike.
 */
export interface CameraFollowRule {
  filterId: string | null;
  filterName: string | null;
  ruleId: string | null;
  on: boolean;
  filters: AutotrackRuleChoice[];
  /** False when the rule's filter was edited so that it leaves the camera out: it starts nothing here. */
  covers: boolean;
  /** A follow ended and the camera is not back home or at its return preset yet: the rule waits for it. */
  waitingForReturn: boolean;
  /** The camera follows everything it detects, with no filter (`autotrack.follow_everything`); the filter is then null. */
  everything: boolean;
}

/** What the camera's Follow automatically is set to: a filter by its id, Everything, or Off (`filterId` null, no `everything`). */
export interface CameraFollowChoice {
  filterId: string | null;
  everything?: boolean;
}

/** The self-test's result: the capabilities now, and notes for the person (a test preset left behind, a camera that could not be put back). */
export interface PtzSelfTest {
  capabilities: PtzCapabilities;
  notes: string[];
}

// ---------- Adoption ----------

export const PORT_ANSWERS = [
  'onvif',
  'onvifLoginRefused',
  'loginWall',
  'nothing',
  'webPage',
  'httpStatus',
  'soapFault',
  'notOnvif',
  'untrustedCertificate',
  'noSuchName',
] as const;
export type PortAnswer = (typeof PORT_ANSWERS)[number];

/** One port a probe asked, and what it answered. The words name the port only, never the host. */
export interface PortTried {
  port: number;
  /** True for HTTPS. */
  secure: boolean;
  answer: PortAnswer;
  /** The answer in a sentence, such as "Port 80 answers, but not as ONVIF (a web page)." */
  words: string;
}

/** A camera that is not adopted yet: found by discovery, a scan, or by asking one address. */
export interface DiscoveredCamera {
  id: string;
  name: string;
  model: string;
  /** The host, without a port. */
  address: string;
  /** The port of its ONVIF service; null or absent when not known. */
  port?: number | null;
  /** True when it is reached over HTTPS. */
  secure?: boolean;
  /** Set by a probe: the ports it asked, in order, with what each answered. */
  tried?: PortTried[] | null;
  /** The HTTPS certificate the user trusted for it; null or absent when none was. */
  certificate?: CameraCertificate | null;
}

/**
 * Asks one address for a camera: the way to reach a camera on another subnet, which
 * multicast discovery does not see. Without a port (in `port` or as `host:port`) the usual
 * ONVIF ports are tried in order. Fails with 422 and `PROBLEM_CAMERA_UNREACHABLE`, whose
 * `detail` and `tried` say what each port answered.
 */
export interface ProbeCameraRequest {
  /** IP address or host name, optionally with `:port`. */
  address: string;
  /** 1 to 65535; absent to try the usual ports. */
  port?: number;
}

export const SCAN_KINDS = ['ports', 'network'] as const;
export type ScanKind = (typeof SCAN_KINDS)[number];

export const SCAN_STATES = ['running', 'done', 'cancelled', 'failed'] as const;
export type ScanState = (typeof SCAN_STATES)[number];

/**
 * Starts a scan: `ports` scans every TCP port of the camera at `address` (up to about 2 minutes);
 * `network` scans every address of `range`: a private IPv4 network up to a /16, or several separated by commas (together at most 65536 addresses).
 */
export interface StartScanRequest {
  kind: ScanKind;
  address?: string;
  range?: string;
}

/** The box's scan, running or recently ended. */
export interface Scan {
  kind: ScanKind;
  state: ScanState;
  /** Steps behind it (ports or addresses) of `total`. */
  done: number;
  total: number;
  /** The cameras found so far, adoptable by id. */
  cameras: DiscoveredCamera[];
  /** What it found, in plain words, once it has ended. */
  message: string | null;
  /** For a port scan that ended: the open ports. */
  openPorts?: number[] | null;
}

/** What the box knows of the networks it can scan. */
export interface ScanNetworks {
  /** The range to offer, such as "192.0.2.0/24"; null when the box cannot tell. */
  suggested: string | null;
  /** The box's own private networks, as /24s. */
  networks: string[];
  /** True in a container, where the box cannot see the host's network. */
  inContainer: boolean;
  /**
   * Settings âº Finding cameras: false when multicast discovery is off, so the wizard
   * asks for no discovery. Absent counts as true.
   */
  multicast?: boolean;
  /** True when the network scan of `suggested` starts as soon as Add camera opens. */
  scanOnOpen?: boolean;
  /** True when the network scan is switched on in Settings; with no `suggested` range it could not run. */
  networkScan?: boolean;
  /** The /24s that hold cameras already found or adopted, for a box on a network too wide to scan at once. */
  cameraNetworks?: string[];
}

/**
 * Fails with 422 and `PROBLEM_CAMERA_LOGIN_REFUSED`, with `hints`, when the camera refuses the
 * login, with 422 and `PROBLEM_CAMERA_UNREACHABLE` when the camera does not answer, and with 409
 * and `PROBLEM_CAMERA_EXISTS` when the camera is a device already.
 */
export interface StartAdoptionRequest {
  cameraId: string;
  username: string;
  password: string;
}

/** One media profile the camera offers. What the camera does not say is null. */
export interface StreamProfile {
  token: string;
  name: string;
  /** As the camera names it (`H264`, `H.265`), for display only. */
  codec: string | null;
  width: number | null;
  height: number | null;
  frameRate: number | null;
}

/**
 * A camera without usable ONVIF, added by its stream addresses. The addresses hold no login;
 * the user name and password are given apart, and may both be empty.
 * Fails with 422 and `PROBLEM_VALIDATION` for an address that is not rtsp:// or rtsps:// or holds
 * a login, and for a name that is empty or longer than 64 characters.
 */
export interface ManualAdoptionRequest {
  name: string;
  mainAddress: string;
  /** Null for a camera with one stream: it is then main and sub at once. */
  subAddress: string | null;
  username: string;
  password: string;
}

export interface StreamRoles {
  /** Recording and fullscreen. */
  mainProfileToken: string;
  /** Grid and detection. */
  subProfileToken: string;
}

/**
 * An adoption in progress: the camera answered the login and handed over its profiles.
 *
 * The server holds the camera's credential for as long as the adoption exists. The
 * client deletes an adoption it abandons, but a closed tab deletes nothing, so the
 * server must also expire adoptions that are neither confirmed nor deleted.
 */
export interface Adoption {
  id: string;
  camera: DiscoveredCamera;
  profiles: StreamProfile[];
  /** The server's default: the highest resolution as main, the lowest as sub. */
  roles: StreamRoles;
}

export type AssignRolesRequest = StreamRoles;

/**
 * The optional body of the confirmation: the name the camera is stored under, instead of the one
 * it gave itself. Adopting several cameras sends each its own, so that no two are named alike.
 * Fails with 422 `PROBLEM_VALIDATION` (path `name`) for a name that is empty or over 64 characters.
 */
export interface ConfirmAdoptionRequest {
  name?: string;
}

export interface StreamTestResult {
  role: StreamRole;
  connected: boolean;
  codec: string | null;
  width: number | null;
  height: number | null;
  frameRate: number | null;
  gopSeconds: number | null;
  bitrateKbps: number | null;
  /** Why the stream did not connect, in words for the user; null when it did. */
  problem: string | null;
}

/** What the wizard's test step found. While it is open, the preview sockets of the adoption deliver video. */
export interface StreamTest {
  /** One entry per assigned stream, main first; a camera whose main and sub are one profile has one entry. */
  streams: StreamTestResult[];
  /** Both streams recorded for a day at the measured bitrates; null when a bitrate is unknown. */
  storageBytesPerDay: number | null;
  /** True when every assigned stream delivered a keyframe. Only then can the adoption be confirmed. */
  passed: boolean;
}

// ---------- Recordings ----------

/**
 * Half-open: from `start` up to, not including, `end`. Times are ISO 8601 instants: compare them
 * with `Date.parse`, never as strings (the server may send another number of fraction digits).
 */
export interface TimeRange {
  start: string;
  end: string;
}

/** The longest range `GET devices/{id}/coverage` answers: 31 days. */
export const COVERAGE_MAX_RANGE_MS = 31 * 24 * 3_600_000;

/** The most ranges `footage/next` and `footage/previous` answer at once. */
export const FOOTAGE_MAX_COUNT = 10;

export interface CoverageStream {
  role: StreamRole;
  /** Where footage exists, oldest first, never overlapping. */
  ranges: TimeRange[];
}

/**
 * Why the recorder did not store footage that reached it, as the media core's `DropCause`
 * names it. The client accepts a cause it does not know (a newer server) and words it in general.
 */
export const DROP_CAUSES = [
  /** A write to the store failed: the disk is full or failing. */
  'storageFailure',
  /** The write queue was full: the disk was too slow to take the footage. */
  'writerBehind',
  /** The MP4 writer refused a group of pictures (no parameter sets, a broken one, not a frame). */
  'groupRefused',
  /** A group of pictures grew past the largest the recorder keeps before a keyframe. */
  'groupOversize',
  /** A keyframe on its own whose length nothing tells. */
  'loneKeyframe',
] as const;
export type DropCause = (typeof DROP_CAUSES)[number];

/**
 * Footage of one stream that reached the recorder and was not stored. A drop is also a hole in
 * that stream's coverage. A stretch when the camera was away is a hole with no drop.
 */
export interface Drop extends TimeRange {
  role: StreamRole;
  /** One of `DROP_CAUSES`, or a cause this build does not know yet. */
  cause: string;
}

export interface Coverage {
  streams: CoverageStream[];
  drops: Drop[];
}

/** The footage of one stream from the start of its oldest segment to the end of its newest. */
export interface StreamExtent extends TimeRange {
  role: StreamRole;
}

/** How far back and how far forward a camera's footage reaches. */
export interface FootageExtent {
  /** One entry per stream that has footage; a stream without footage is not listed. */
  streams: StreamExtent[];
}

/** One segment file. The file plays from 0; `start` places it on the timeline. */
export interface RecordedSegment {
  start: string;
  durationMs: number;
  sizeBytes: number;
  /** True for the segment still being written: it grows, so ask again for more. */
  open: boolean;
  /** The audio the file holds; null when it holds none. */
  audio: SegmentAudio | null;
}

/** `GET devices/{id}/segments`: the segments, and whether the list may be missing older ones. */
export interface SegmentListResponse extends ListResponse<RecordedSegment> {
  /** True while the recorder is still indexing its recordings after a restart. */
  indexIncomplete?: boolean;
}

/**
 * What `listSegments` gives: the segments, oldest first. `indexIncomplete` is true while the
 * recorder is still indexing its recordings after a restart (older ones may be missing); absent or
 * false, the list is whole.
 */
export type SegmentList = RecordedSegment[] & { indexIncomplete?: boolean };

// ---------- Audio ----------

/** What a stream carries: none (the camera has no input), off (the camera sends none) or on. */
export type AudioState = 'none' | 'off' | 'on';

export interface StreamAudio {
  role: StreamRole;
  state: AudioState;
  /** As the stream carries it: 'PCMA', 'AAC', and so on, or 'unsupported:<x>'. */
  codec: string | null;
  sampleRate: number | null;
  channels: number | null;
  /** False only for a codec the box does not know (`unsupported:<x>`): every other one is recorded, G.726 included. */
  recordable: boolean;
}

/** How a camera takes the voice: its ONVIF backchannel, or its maker's audio API. */
export const TALK_HOWS = ['onvif_backchannel', 'vendor'] as const;
export type TalkHow = (typeof TALK_HOWS)[number];

/**
 * What the talk (speaker) side of a camera offers, found at adoption. Supported: how, the
 * maker's API when `how` is `vendor` (`dahua`, â¦), and the codec and rate the camera takes. The
 * browser always sends 16 kHz mono PCM; the box converts.
 */
export type TalkFacts =
  | {
      supported: true;
      how: TalkHow;
      vendorApi: string | null;
      codec: string;
      sampleRate: number;
    }
  | { supported: false };

export interface CameraAudio {
  deviceId: string;
  /** False: no speaker button anywhere. */
  hasInput: boolean;
  streams: StreamAudio[];
  readAt: string | null;
  /** The box's MSE codec string for G.711 and G.726: 'opus', the one transcode the box makes; null from a box that transcodes none. */
  transcodeTarget: string | null;
  /** Whether and how the camera can be talked through; null until the camera has been checked. */
  talk: TalkFacts | null;
}

export const AUDIO_ENCODINGS = ['AAC', 'G711', 'G726', 'OPUS'] as const;
export type AudioEncoding = (typeof AUDIO_ENCODINGS)[number];

/** Only the members that change are sent. */
export interface AudioEncoderValues {
  encoding?: AudioEncoding;
  sampleRateKhz?: number;
  bitrateKbps?: number;
}

export interface AudioEncoderOption {
  encoding: string;
  sampleRatesKhz: number[];
  bitratesKbps: number[];
}

export interface AudioEncoder {
  role: StreamRole;
  state: AudioState;
  current: AudioEncoderValues | null;
  options: AudioEncoderOption[];
  canTurnOn: boolean;
  /** The current encoding is not AAC and AAC is offered. */
  recommendAac: boolean;
  notes: string[];
}

export interface AudioEncoderApplied {
  applied: AudioEncoderValues | null;
  differences: { field: string; wanted: string; actual: string }[];
}

export interface SegmentAudio {
  codec: string;
  sampleRate: number;
  channels: number;
  expired: boolean;
}

// ---------- Settings ----------

export const SETTING_SOURCES = ['default', 'global', 'camera'] as const;
export type SettingSource = (typeof SETTING_SOURCES)[number];

export type SettingScalar = number | boolean | string;

/**
 * One entry of a list setting: a plain string (`detection.labels`) or a record of members
 * such as `{ source: 'onvif_profile_m', kind: 'person' }` (`events.counted`). A list replaces as
 * a whole: to change one entry, send the entire list. A member may itself be a list of such
 * records (`plates.own_formats`: a format's `sets`).
 */
export type SettingItem = string | { [member: string]: SettingScalar | SettingItem[] };
export type SettingData = SettingScalar | SettingItem[];

/**
 * One setting as a layer sees it (the global layer, or one camera's). Three states, which stay
 * apart on the wire:
 *
 * - a value: `source` is the layer it is set in (`camera`, `global`) or `default` (built in);
 *   in a camera's answer, `global` or `default` means the camera inherits it;
 * - unset here: `value` is null and `source` is `global`. Only an optional setting such as
 *   `retention.max_days` has it, and it is a real choice ("no value"), not a missing one;
 * - inheriting: the layer holds nothing for the setting, so `source` is `default` and `value`
 *   is what is inherited, which is null for an optional setting that nothing sets.
 */
export interface SettingValue {
  /**
   * The setting's path in the catalog, such as `retention.total_days`, or a path of the
   * event-recording family, `events.record.<source>.<kind>`: one per camera event kind the server
   * lists (the kinds the camera has sent, and any kind a layer switches on or off).
   */
  path: string;
  value: SettingData | null;
  source: SettingSource;
  unit: string;
  description: string;
}

export interface Settings {
  values: SettingValue[];
  /**
   * The layer's revision: it changes when a save changes the layer. Send it back as
   * `UpdateSettingsRequest.revision` to refuse a save that would overwrite a newer one.
   */
  revision: number;
  /**
   * True when the stored layer has parts that cannot be read: the values above are then the
   * lenient read (defaults where the damage is). A page shows it before any edit. Absent means false.
   */
  unreadable?: boolean;
}

/**
 * A change to the global layer. A path is in at most one of `values` and `inherit`; the three
 * states of a setting are told apart by where it is:
 *
 * - a value in `values` sets it in this layer (a list replaces as a whole);
 * - null in `values` means "unset here": the setting has no value in this layer and the layer
 *   above is not asked. Only an optional setting accepts it; for any other it is a 422;
 * - a path in `inherit` removes it from this layer, so it is inherited again.
 *
 * All or nothing: if anything is refused, none is saved. A save that changes nothing keeps the
 * revision. Errors, none of which echoes a submitted value:
 *
 * - 422 `PROBLEM_VALIDATION`, one `errors` entry per refused path (with `cameraId` where a
 *   camera's settings are the problem);
 * - 409 `PROBLEM_SETTINGS_CHANGED` when `revision` is given and is not the layer's;
 * - 409 `PROBLEM_SETTINGS_UNREADABLE` when the stored layer has unreadable parts and
 *   `discardUnreadable` is not true;
 * - 409 `PROBLEM_BEYOND_PRESET` when a value goes beyond the chosen jurisdiction preset and
 *   `confirmBeyondPreset` is not true.
 *
 * Choosing a preset (`privacy.jurisdiction`, global) also sets each privacy value still at its
 * starting value to the preset's, in the same save; values someone set stay.
 */
export interface UpdateSettingsRequest {
  values?: Record<string, SettingData | null>;
  inherit?: string[];
  /** The `Settings.revision` this change was made from; leave out to overwrite whatever is there. */
  revision?: number;
  /** True to let the save drop the parts of the stored layer that cannot be read. */
  discardUnreadable?: boolean;
  /** True to save a value beyond the chosen jurisdiction preset; the save is audited with both values. */
  confirmBeyondPreset?: boolean;
}

/** One starting value of a jurisdiction preset, as the settings API takes it, and why. */
export interface PrivacyPresetValue {
  path: string;
  value: SettingData;
  reason: string;
}

/** A jurisdiction preset. `verified` is false until a qualified person has checked it. */
export interface PrivacyPreset {
  id: string;
  name: string;
  verified: boolean;
  /** Always false today: no hosted search exists. */
  hostedSearch: boolean;
  summary: string;
  values: PrivacyPresetValue[];
  sources: string[];
}

/** Every preset and the notice shown with them: not legal advice, the owner's responsibility. */
export interface PrivacyPresets {
  notice: string;
  presets: PrivacyPreset[];
}

// ---------- Health ----------

export const HEALTH_STATUSES = ['ok', 'warning', 'error'] as const;
export type HealthStatus = (typeof HEALTH_STATUSES)[number];

/**
 * Every alert kind the server knows, in the server's order (`AlertKinds` in the control host; a
 * server test keeps the two lists the same). The first fourteen are the control plane's own, the rest
 * the media core's. The media core's set grows: a kind not listed here is shown by its message.
 */
export const ALERT_KINDS = [
  'media-core-unreachable',
  'camera-needs-login',
  'camera-refused',
  'camera-not-recorded',
  'configuration-refused',
  'configuration-replacement-held',
  'database-behind-media-core',
  'settings-unreadable',
  'camera-record-damaged',
  'retention-target-not-met',
  'camera-certificate-changed',
  'camera-certificate-untrusted',
  'ptz-stop-failing',
  'case-locks-unsupported',
  'camera-clock-drift',
  'camera-clock-refused',
  'camera-events-failing',
  'camera-offline',
  'camera-reconnecting',
  'camera-stream-down',
  'camera-stream-flapping',
  'recording-degraded',
  'recording-gaps',
  'cameras-down-together',
  'disk-too-slow',
  'storage-failing',
  'stream-stopped',
  'filesystem-unreadable',
  'index-rebuilt',
  'retention-policy-invalid',
  'retention-limit-not-met',
  'retention-locked-exceeds-limit',
  'retention-limit-unreachable',
  'retention-delete-failed',
  'saved-configuration-unreadable',
  'index-row-invalid',
  'configuration-not-saved',
  'write-queue-budget-too-small',
  'index-incomplete',
  'analysis-feed-unavailable',
  'retention-short-history',
  'camera-clock-rate-corrected',
  'retention-event-target-not-met',
  'mail-failing',
  'ai-model-refused',
  'ai-module-stuck',
  'ai-module-over-usual',
  'logs-database-refused',
] as const;

export interface HealthAlert {
  /** A stable name from `ALERT_KINDS`, or a newer one this build does not know. */
  kind: string;
  /** `info` is worth knowing and needs nothing done now: it does not make the box a warning. */
  severity: 'info' | 'warning' | 'error';
  message: string;
  cameraId: string | null;
  /** The AI module the problem is of (a stuck one, or one far over its usual load); titled with its name. Absent from an older server. */
  moduleId?: string | null;
  since: string;
}

export interface StorageHealth {
  /** The effective space limit. */
  limitBytes: number;
  usedBytes: number;
  /** What the filesystem can really hold; null when it could not be read. */
  filesystemBytes: number | null;
  /** How many days of footage the limit holds at the measured bitrates; null until measured. */
  reachDays: number | null;
  /** The total age asked for. */
  totalDays: number;
  /**
   * True when the configured limit is more than the recordings location can hold beside its other
   * data, so limitBytes is what it can hold. The media core raises retention-limit-unreachable
   * for it too, with the figures, whether the limit is a share of the disk or a size.
   */
  limitedByFreeSpace: boolean;
  /** How the recorder ages footage out now: `space` is the automatic retention, `days` the fixed days. */
  strategy: RetentionStrategy;
  /** Under `space`: what each stream is given and how long that holds; empty under `days`. */
  streams: StreamEstimate[];
  /** The deleted cameras whose footage is in `streams` until it ages out. */
  deletedCameras: DeletedCamera[];
  /**
   * Whether expiring audio in place (`recording.audio_retention_days`) frees disk space: false when
   * the filesystem refuses hole punching. Null or absent while no audio has been expired.
   */
  audioSpaceFreed?: boolean | null;
  /** The footage cases lock. Null or absent from a recorder older than the figure. */
  lockedBytes?: number | null;
  /**
   * Of `lockedBytes`, what only the cases keep: footage regular and event retention would already
   * have deleted, the real cost of the cases. Null or absent while not known.
   */
  casesOnlyBytes?: number | null;
}

/** A deleted camera whose footage is still on the volume, with the name it had when it was deleted. */
export interface DeletedCamera {
  cameraId: string;
  /** Null for a camera deleted before names were kept. */
  name: string | null;
  deletedAt: string;
}

/**
 * What deleting a deleted camera's footage deletes (asked first: would delete), and what stays
 * because open cases hold it. `leftBytes` is what the camera keeps afterwards (asked first: now).
 */
export interface DeletedCameraFootage {
  cameraId: string;
  name: string;
  deletedBytes: number;
  deletedSegments: number;
  keptBytes: number;
  keptSegments: number;
  /** How many open cases hold some of its footage. */
  cases: number;
  leftBytes: number;
}

export type RetentionStrategy = 'space' | 'days';

/**
 * The automatic retention's figures for one stream. `estimatedDays` and
 * `bytesPerDay` are null while the camera has less than an hour of data ("estimating") and for a
 * `settled` stream, which takes no part in the sharing (its camera is switched off, or wrote
 * nothing in 24 hours). `oldest` is the start of the oldest footage of the stream on the disk.
 */
export interface StreamEstimate {
  cameraId: string;
  stream: 'main' | 'sub';
  budgetBytes: number;
  usedBytes: number;
  bytesPerDay: number | null;
  estimatedDays: number | null;
  oldest: string | null;
  settled: boolean;
  /** The part of `bytesPerDay` that is event footage, whatever the event mode; absent or null when not measured. */
  eventBytesPerDay?: number | null;
  /**
   * The event footage the stream keeps now as its event mode counts it: in fixed
   * days what is younger than its days, in a share the newest within it. Absent or null when the
   * mode keeps none of this stream's (off, a quality without it, a deleted camera); 0 when it
   * would but there is none.
   */
  eventUsedBytes?: number | null;
  /** The start of the oldest of that event footage; absent or null when there is none. */
  eventOldest?: string | null;
  /** The start of the stream's oldest continuous footage (of no event, not locked); null when none, absent from an older server. */
  continuousOldest?: string | null;
  /**
   * True while `bytesPerDay` and `estimatedDays` are an early estimate from the stream's live bitrate, before its camera
   * has an hour of footage to measure; absent from an older server.
   */
  provisional?: boolean;
}

export interface Health {
  status: HealthStatus;
  alerts: HealthAlert[];
  /** Null while the media core cannot be asked. */
  storage: StorageHealth | null;
  /** The box's own id, for an admin; absent or null for anyone else. */
  siteId?: string | null;
}

// ---------- People, events, audit, notifications, cases, network, time ----------
//
// Off-site archiving is in the backlog: there is no archive type, method or route.

export const PERMISSIONS = [
  'live',
  'playback',
  'playbackDownload',
  'deleteFootage',
  'editDeviceSettings',
  'removeDevice',
  'talk',
  'ptz',
  // Home and Away: switch the mode, or go back to the schedule. Not tied to cameras.
  'switchMode',
] as const;
export type Permission = (typeof PERMISSIONS)[number];
export const ACCESS_LEVELS = ['full', 'viewOnly', 'liveOnly', 'custom'] as const;
export type AccessLevel = (typeof ACCESS_LEVELS)[number];
/** Which cameras a scope holds: every camera but the listed ones, or none but the listed ones. */
export interface CameraScopeModel {
  kind: 'allExcept' | 'noneExcept';
  cameras: string[];
}
export const EVENT_SOURCES = [
  'system',
  'onvif_profile_t',
  'onvif_profile_m',
  'server_motion',
  'server_analytics',
] as const;
export const SYSTEM_EVENT_KINDS = [
  'camera_offline',
  'recorder_unreachable',
  'bullseye_offline',
  'storage_problem',
  'camera_stream_down',
  'camera_stream_flapping',
  'recording_degraded',
  'recording_gaps',
  'cameras_down_together',
  'update_ended',
  'access_token_expiring',
] as const;
/** Kinds with a matrix row; other kinds are free strings, `vendor.<topic>` included. */
export const PROFILE_T_KINDS = ['motion', 'tamper', 'audio_alarm', 'io_input'] as const;
export const PROFILE_M_KINDS = [
  'person',
  'vehicle',
  'face',
  'plate',
  'line_cross',
  'intrusion',
] as const;
export const SYSTEM_TRIGGERS = [
  'camera_offline',
  'camera_online',
  'recorder_unreachable',
  'bullseye_offline',
  'storage_problem',
  // Camera and recording health (each problem, then its recovery), as the box lists them.
  'camera_stream_down',
  'camera_stream_down_ended',
  'camera_stream_flapping',
  'camera_stream_flapping_ended',
  'recording_degraded',
  'recording_degraded_ended',
  'recording_gaps',
  'recording_gaps_ended',
  'cameras_down_together',
  'cameras_down_together_ended',
  // Home and Away: the active mode changed. About no camera; off for everyone by default.
  'mode_changed',
  // An update automatic updates asked for ended (installed, rolled back, failed). Admins only.
  'update_ended',
  // An access token stops working within 14 days. Admins only.
  'access_token_expiring',
] as const;
/**
 * Bullseye's own detector alerts, by label (`server_analytics.<label>`): a zone, a label and a
 * schedule the user chose. A source of their own, never folded into the camera's rows.
 */
export const DETECTOR_ALERT_TRIGGERS = [
  'server_analytics.person',
  'server_analytics.vehicle',
  'server_analytics.animal',
] as const;
/** A camera-event trigger is `<source>.<kind>`. */
export const NOTIFICATION_TRIGGERS = [
  ...SYSTEM_TRIGGERS,
  'onvif_profile_t.motion',
  'onvif_profile_t.tamper',
  'onvif_profile_t.audio_alarm',
  'onvif_profile_t.io_input',
  'onvif_profile_m.person',
  'onvif_profile_m.vehicle',
  'onvif_profile_m.face',
  'onvif_profile_m.plate',
  'onvif_profile_m.line_cross',
  'onvif_profile_m.intrusion',
  ...DETECTOR_ALERT_TRIGGERS,
] as const;
/**
 * An alert rule's row: `alert_rule.<id>`, one per rule that is not built in, named by
 * the rule's `name`. The built-in rule "Camera events ticked Alert" has no row of its own: its
 * kinds keep their camera-event rows.
 */
export type AlertRuleTrigger = `alert_rule.${string}`;
export type NotificationTrigger = (typeof NOTIFICATION_TRIGGERS)[number] | AlertRuleTrigger;
/** True for an alert rule's row. */
export function isAlertRuleTrigger(trigger: string): trigger is AlertRuleTrigger {
  return trigger.startsWith('alert_rule.') && trigger.length > 'alert_rule.'.length;
}
export type EventSeverity = 'info' | 'warning' | 'error';
export const EVENT_SEVERITIES = ['info', 'warning', 'error'] as const;

/** The signed-in user, in `Session`. `permissions` holds every permission held (all six for an admin). */
/** How far a user may use one feature (permissions layer 1): not at all, look, or change. */
export const FEATURE_LEVELS = ['none', 'view', 'manage'] as const;
export type FeatureLevel = (typeof FEATURE_LEVELS)[number];

/**
 * A feature users are given a level of (`GET users/features`): the core's `cases`, or a module's
 * manifest `userAccess`. `name`, `view` and `manage` are the box's words in English; the app shows
 * its own catalog's where it has them. `defaults` is the level by preset when nobody chose one
 * (full is an admin, who manages; a custom set takes `viewOnly`'s with Playback, `liveOnly`'s
 * without). `module` is the module that declares it, null for the core's.
 */
export interface UserFeature {
  id: string;
  name: string;
  view: string;
  manage: string;
  defaults: { viewOnly: FeatureLevel; liveOnly: FeatureLevel };
  module: string | null;
}

export interface Me {
  id: string;
  name: string;
  email: string | null;
  level: AccessLevel;
  permissions: Permission[];
  isAdmin: boolean;
  /** Makes the app show the change-password screen before anything else. */
  mustChangePassword: boolean;
  /**
   * The box's playback values every user follows (add-only; an older box leaves it out): `eventLeadInSeconds` is
   * `playback.event_lead_in`, how many seconds before its start opening an event plays from.
   */
  playback?: { eventLeadInSeconds: number };
  /** The user's level of every feature, by id (add-only, permissions layer 1; an older box leaves it out). */
  features?: Record<string, FeatureLevel>;
  /** Their own theme (add-only; null: never saved), so the first paint after sign-in has it. */
  theme?: 'system' | 'light' | 'dark' | null;
}

export const USER_STATUSES = ['active', 'invited', 'disabled'] as const;
export interface UserSummary {
  id: string;
  name: string;
  email: string | null;
  level: AccessLevel;
  permissions: Permission[];
  viewScope: CameraScopeModel;
  editScope: CameraScopeModel;
  status: (typeof USER_STATUSES)[number];
  lastActiveAt: string | null;
  isYou: boolean;
  /** Their level of every feature in effect, by id (add-only, permissions layer 1). */
  features?: Record<string, FeatureLevel>;
}

/**
 * `features` (add-only) sets levels by feature id; one left out follows the preset, and on a
 * change null clears one back to the preset's default. An unknown feature is a 422 on `features`.
 *
 * `permissions` is read only when `level` is `custom`; a set that breaks the nesting is a 422 on
 * `permissions` ("Playback download needs Playback."). `editScope` is ignored unless the set holds
 * `editDeviceSettings`. A user made without `password` is invited and the answer holds `invite`.
 */
export interface NewUserRequest {
  name: string;
  email?: string | null;
  level: AccessLevel;
  permissions?: Permission[];
  viewScope: CameraScopeModel;
  editScope?: CameraScopeModel;
  password?: string;
  features?: Record<string, FeatureLevel>;
}
export interface UpdateUserRequest {
  name?: string;
  email?: string | null;
  level?: AccessLevel;
  permissions?: Permission[];
  viewScope?: CameraScopeModel;
  editScope?: CameraScopeModel;
  disabled?: boolean;
  features?: Record<string, FeatureLevel | null>;
}
/** `link` is `<base>/#/invite/<token>` and is shown once. `emailed` is true when the mail server sent it. */
export interface Invite {
  link: string;
  expiresAt: string;
  emailed: boolean;
  /** Why the invite was not e-mailed although a mail server is set (the box's address is not set); else null or absent. */
  emailNotice?: string | null;
}
export interface UserCreated {
  user: UserSummary;
  invite: Invite | null;
}
export interface PasswordChangeRequest {
  currentPassword: string;
  newPassword: string;
}
export interface NewPasswordRequest {
  newPassword: string;
}
export interface InviteInspected {
  userName: string;
  expiresAt: string;
}

/** `source` and `kind` are open sets (the constants above are what the server sends). */
export interface BoxEventModel {
  id: string;
  source: string;
  kind: string;
  cameraId: string | null;
  severity: EventSeverity;
  start: string;
  end: string | null;
  message: string;
  /** `cap` when the box ended the event because it had been open for `events.max_duration`; absent when its camera ended it. */
  ended?: string;
  /** Why Bullseye was down, for a `system`/`bullseye_offline` event: `stopped`, `updated`, `lost_power` or `stopped_unexpectedly`; absent otherwise. */
  reason?: string;
  /** A camera health problem's episodes: 1, or more when it came back within `health.merge_within`; absent for any other event. */
  count?: number;
  /** Seconds of recorded video a camera health problem lost while it was open; absent for any other event. */
  lostSeconds?: number;
  /** The AI module a server event is of (a module stuck, or far over its usual load); absent for any other event. */
  moduleId?: string;
}
/** The ranges a camera's health strip offers (`GET devices/{id}/health?range=`). */
export const CAMERA_HEALTH_RANGES = ['24h', '7d', '30d'] as const;
export type CameraHealthRange = (typeof CAMERA_HEALTH_RANGES)[number];

/** What a stretch of a camera's health strip was; a state this build does not know is drawn as recording. */
export type HealthSpanState = 'recording' | 'low_quality' | 'down' | 'flapping' | 'gap';

/** One stretch of a camera's health strip, half-open like `TimeRange`. */
export interface HealthSpan {
  from: string;
  to: string;
  state: HealthSpanState | (string & {});
}

/**
 * A camera's health over the last day, week or month (`GET devices/{id}/health`): its spans
 * oldest first from `from` (the range's start, or the camera's creation when later) to `to`
 * (now), its availability with expected downtime left out (null for a camera set to record
 * nothing), its stream drops and the minutes of expected footage it lost.
 */
export interface CameraHealth {
  from: string;
  to: string;
  mode: RecordingMode | (string & {});
  spans: HealthSpan[];
  availabilityPercent: number | null;
  drops: number;
  minutesLost: number;
}
/**
 * One open problem on System, Health (`GET health/problems`): the server event, whether it was
 * dismissed (a warning only; an error never is), its episodes and its lost seconds (1 and 0 for
 * an event that is not a camera health problem).
 */
export interface HealthProblem {
  event: BoxEventModel;
  dismissed: boolean;
  count: number;
  lostSeconds: number;
}
/**
 * The events socket's word of a camera's recording (`{"type":"recording","recording":…}`, beside
 * `{"type":"event","event":…}`): one of its streams started writing, or stopped (it went quiet,
 * lost its camera, or its recording was turned off). Read from the recorder's status, so it comes
 * a few seconds after the fact. A reader ignores a message type it does not know.
 */
export interface RecordingChange {
  cameraId: string;
  role: StreamRole;
  state: 'started' | 'stopped';
  /** When the box saw it. */
  at: string;
}
/** `limit` is 1 to 500 (100 by default); `before` is an event id to page from. */
export interface EventQuery {
  from?: string;
  to?: string;
  source?: string;
  kind?: string;
  camera?: string;
  /** Events of any of these cameras (a grid's), in one paged query; at most 64. */
  cameras?: readonly string[];
  before?: string;
  limit?: number;
  /** Events of any of these severities (System, Health's history). */
  severity?: readonly EventSeverity[];
  /** Kinds left out (System, Health's history leaves out the entries kept for a camera's log only). */
  notKind?: readonly string[];
}
/**
 * An alarm is something happening in the scene or to the camera's integrity (motion, tamper, a
 * line crossed, an input); a status report is monitoring telemetry (processor load, a restart, a
 * clock sync). The server's own events are status. The server decides (`EventClasses`).
 */
export const EVENT_CLASSES = ['alarm', 'status'] as const;
export type EventClass = (typeof EVENT_CLASSES)[number];
export interface EventKind {
  source: string;
  kind: string;
  class: EventClass;
}
/** One entry of a camera's Alert list: a source, and one kind of it or (no kind) every kind. */
export interface CountedType {
  source: string;
  kind?: string;
}
/** The event types that are Alerts on one camera: its effective `events.counted`. */
export interface CameraCounted {
  camera: string;
  counted: CountedType[];
}

export const AUDIT_ACTIONS = [
  'sign_in',
  'sign_in_refused',
  'sign_out',
  'password_changed',
  'live_viewed',
  'playback_viewed',
  'case_downloaded',
  'clip_downloaded',
  'share_created',
  'share_revoked',
  'share_opened',
  'share_refused',
  'user_created',
  'user_changed',
  'user_deleted',
  'invite_accepted',
  'invite_sent',
  'settings_changed',
  'device_added',
  'device_changed',
  'device_deleted',
  'media_replaced',
  'mail_settings_changed',
  'access_refused',
  'talk_session',
  'talk_refused',
  'alert_rule_changed',
  'armed_changed',
  'filter_changed',
  'subscription_changed',
  'filter_rule_changed',
  'delivery_changed',
  'notice_tested',
  'module_data_deleted',
  'read_grant_issued',
  'list_changed',
  'reindex_cancelled',
  'identity_changed',
  'identity_delete_started',
  'identity_deleted',
  'identity_merged',
  'model_changed',
  'ptz_follow',
  'footage_deleted',
  'switched_mode',
  'update_requested',
  'update_ended',
  'static_place_forgotten',
] as const;
/** `description` is one plain sentence naming who and what; `count` is above 1 for refusals folded within a minute. */
export interface AuditEntryModel {
  id: string;
  at: string;
  actorKind: 'user' | 'token' | 'module' | 'share' | 'system';
  actorName: string | null;
  action: string;
  outcome: 'done' | 'refused';
  cameraId: string | null;
  description: string;
  count: number;
}
export interface AuditQuery {
  from?: string;
  to?: string;
  actor?: string;
  action?: string;
  outcome?: string;
  camera?: string;
  before?: string;
  limit?: number;
}

export const NOTIFICATION_GROUPS = [
  'cameras',
  'system',
  'onvif_profile_t',
  'onvif_profile_m',
  'server_analytics',
  'alert_rules',
] as const;
export interface NotificationRule {
  trigger: NotificationTrigger;
  group: (typeof NOTIFICATION_GROUPS)[number];
  /** An alert rule's row: the rule's name. Absent or null for every other row. */
  name?: string | null;
  push: boolean;
  email: boolean;
  pushAvailable: boolean;
  emailAvailable: boolean;
  /** Says in plain words why a channel is unavailable. */
  unavailableReason: string | null;
  /** True for a camera-event row whose type no camera the user may see detects: it makes no event, so it cannot notify. */
  recordedOff: boolean;
  /** True for a camera-event row whose type is detected but not an Alert (`events.counted`) on every camera the user may see: it never notifies. False when `recordedOff` is. */
  alertOff: boolean;
  /** How many cameras the user may see (0 for a row that is not a camera event). */
  cameras: number;
  /** Of those, how many do not detect the type. */
  recordedOffCameras: number;
  /** Of those, how many detect the type but do not make it an Alert. */
  alertOffCameras: number;
}
export interface NotificationRules {
  rules: NotificationRule[];
  cameras: CameraScopeModel;
}
export interface NotificationRuleChoice {
  trigger: NotificationTrigger;
  push: boolean;
  email: boolean;
}
export interface PutNotificationRulesRequest {
  rules: NotificationRuleChoice[];
  cameras: CameraScopeModel;
}
export type NotificationChannel = 'push' | 'email';
export interface NotificationTestResult {
  sent: number;
  failed: number;
  problem: string | null;
}
export interface PushDevice {
  id: string;
  label: string;
  createdAt: string;
  lastDeliveredAt: string | null;
  failing: boolean;
}
/**
 * What a device's test came to: whether the push service took it, why not, and the device after it
 * (its "Not getting through" cleared when it got through; null when the service said it is gone).
 */
export interface PushDeviceTest {
  sent: boolean;
  problem: string | null;
  device: PushDevice | null;
}
/** The channels each level uses (how notices reach a person), by name. */
export type DeliveryChannels = Record<NoticeLevel, string[]>;
/**
 * A user's delivery settings. `quietHours`: an hour '1' is quiet, on `timeZone`'s clock (null: the
 * box's, `boxTimeZone`). In quiet hours normal is held, important goes silent, critical goes. While
 * `pausedUntil` is ahead only critical goes.
 */
/**
 * What follows one person from browser to browser (Preferences › Account). Null is never saved: the
 * theme is then this browser's own until the app moves it to the account, once.
 */
export interface Preferences {
  theme: 'system' | 'light' | 'dark' | null;
  language: string | null;
}

export interface PreferencesRequest {
  theme?: 'system' | 'light' | 'dark';
  language?: string;
}

/** A channel that cannot reach me now, and why in the server's plain words. */
export interface UnreachableChannel {
  channel: string;
  reason: string;
}

export interface DeliverySettings {
  channels: DeliveryChannels;
  quietHours: WeekSchedule | null;
  timeZone: string | null;
  boxTimeZone: string;
  pausedUntil: string | null;
  /** Every channel the box sends by, in the grid's order: push, email, then any added later. */
  available: string[];
  /**
   * Those of `available` that cannot reach me now: no device, no mail server, no address. An older
   * server does not say.
   */
  unreachable?: UnreachableChannel[];
}
export interface DeliverySettingsRequest {
  channels?: Partial<DeliveryChannels>;
  quietHours?: WeekSchedule | null;
  timeZone?: string | null;
  pausedUntil?: string | null;
}
export interface UserDelivery {
  delivery: DeliverySettings;
  devices: PushDevice[];
  email: string | null;
}
export interface PushSubscriptionRequest {
  endpoint: string;
  keys: { p256dh: string; auth: string };
  label: string;
}
export const MAIL_SECURITIES = ['starttls', 'tls'] as const;
/** The answer never carries the password: `passwordSet` says whether one is stored. */
export interface MailServer {
  configured: boolean;
  host: string;
  port: number;
  security: (typeof MAIL_SECURITIES)[number];
  userName: string;
  passwordSet: boolean;
  fromAddress: string;
}
/** `password` absent or null keeps the stored one; `""` clears it. */
export interface MailServerRequest {
  host: string;
  port: number;
  security: (typeof MAIL_SECURITIES)[number];
  userName: string;
  password?: string | null;
  fromAddress: string;
}

export type CaseStatus = 'open' | 'closed';
export interface CaseSummary {
  id: string;
  title: string;
  status: CaseStatus;
  clipCount: number;
  cameraIds: string[];
  ownerName: string;
  updatedAt: string;
  /** The caller may delete it: its creator with cases at manage, or an admin (add-only, permissions layer 1). */
  canDelete?: boolean;
}
export interface CaseClip {
  id: string;
  cameraId: string;
  cameraName: string;
  stream: StreamRole;
  start: string;
  end: string;
  note: string;
  addedBy: string;
  addedAt: string;
  /** The event the clip was added from, which the case player opens; null (or absent from an older server) for a time range. */
  eventId?: string | null;
}
export interface ShareLinkModel {
  id: string;
  createdAt: string;
  expiresAt: string;
  maxViewers: number;
  viewers: number;
  state: 'active' | 'expired' | 'revoked';
}
/** Clips come oldest first. `canShare` is true when the user has Export on every camera of the case. */
export interface Case {
  id: string;
  title: string;
  summary: string;
  status: CaseStatus;
  ownerName: string;
  createdAt: string;
  updatedAt: string;
  clips: CaseClip[];
  shares: ShareLinkModel[];
  canShare: boolean;
  /**
   * Add-only (permissions layer 1): `canEdit`, the caller's cases feature is at manage, so they may
   * change it, its clips and its shares; `canDelete`, they may delete it (its creator, or an admin).
   * An older box leaves both out.
   */
  canEdit?: boolean;
  canDelete?: boolean;
}
export interface NewCaseRequest {
  title: string;
}
export interface UpdateCaseRequest {
  title?: string;
  summary?: string;
  status?: CaseStatus;
}
export interface NewClipRequest {
  cameraId: string;
  stream: StreamRole;
  start: string;
  end: string;
  note?: string;
  /** The event the clip is added from; left out for a time range. */
  eventId?: string;
}
export interface UpdateClipRequest {
  note?: string;
  start?: string;
  end?: string;
}
export const SHARE_DURATIONS = ['1h', '1d', '7d', '30d'] as const;
export type ShareDuration = (typeof SHARE_DURATIONS)[number];
/** `maxViewers` is 1 to 6. */
export interface NewShareRequest {
  expiresIn: ShareDuration;
  maxViewers: number;
}
/** `link` is `<base>/#/share/<token>`, shown once. */
export interface ShareCreated {
  share: ShareLinkModel;
  link: string;
}
/** A share never answers a camera id, a user name or an address. */
export interface SharedClip {
  id: string;
  cameraName: string;
  stream: StreamRole;
  start: string;
  end: string;
  note: string;
  /** The camera's privacy masks, blacked out over the video; null or absent when it has none. */
  privacyMasks?: ZonePoint[][] | null;
}
export interface SharedCase {
  title: string;
  summary: string;
  expiresAt: string;
  clips: SharedClip[];
}
/** A same-origin path, `api/v1/shared/download?ticket=â¦`, valid 60 s and once. */
export interface SharedDownload {
  url: string;
}
/** The request header that carries a share's token; the token is never in an address. */
export const SHARE_HEADER = 'X-Bullseye-Share';

export interface NetworkInterfaceFacts {
  name: string;
  up: boolean;
  mac: string | null;
  addresses: string[];
}
export interface NetworkFacts {
  hostname: string;
  inContainer: boolean;
  interfaces: NetworkInterfaceFacts[];
  gateways: string[];
  dnsServers: string[];
  httpsPort: number | null;
  httpPort: number | null;
  /** The app is served over plain HTTP too, to the local network alone (`BULLSEYE_PLAIN_HTTP`). */
  plainHttp: boolean;
  proxyMode: boolean;
  basePath: string;
  trustedProxies: string[];
  hostnames: string[];
  certificateAddresses: string[];
  publicUrl: string | null;
  /**
   * Where the HTTPS certificate comes from: `local` is issued by the server's own CA, which a
   * phone installs from `GET network/ca.crt`; `own` is the user's (`BULLSEYE_TLS_CERT`); `proxy`
   * is the reverse proxy's.
   */
  certificate: 'local' | 'own' | 'proxy';
  /** The server's local CA, for its fingerprint; null with the user's own certificate, behind a proxy, or before one is made. */
  localCa: CameraCertificate | null;
}
/** The targets are `pushGoogle`, `pushMozilla`, `pushApple`, `pushMicrosoft` and, when one is set, `mailServer`. */
export interface NetworkCheck {
  target: string;
  ok: boolean;
  detail: string;
}
export interface NetworkChecks {
  checks: NetworkCheck[];
}

/**
 * The release offered by the version check: its version, its notes on GitHub, and whether Update now may install it. When it may
 * not, `manualReason` says why: `breaking`, `compose` (another compose contract, or none known), `min-upgrade-from` or
 * `updater-absent`.
 */
export interface UpdateOffer {
  version: string;
  notes: string;
  breaking: boolean;
  oneClick: boolean;
  manualReason: 'breaking' | 'compose' | 'min-upgrade-from' | 'updater-absent' | null;
  /** When the release was made, from its release.json; automatic updates wait `updates.min_age_days` from it. Null when not known. */
  published: string | null;
}
/**
 * How the last update ended: `updated`, `rolled-back` (the switch was undone), `interrupted` (stopped before the switch, nothing
 * changed; it may be asked again), `failed` (left for the admin) or `refused` (turned down before anything stopped). `error` has no path.
 */
export interface UpdateResult {
  state: 'updated' | 'rolled-back' | 'interrupted' | 'failed' | 'refused';
  from: string | null;
  to: string | null;
  error: string | null;
  at: string | null;
  /** True when automatic updates asked for it (`requestedBy: schedule`), not an admin. */
  automatic: boolean;
}
/**
 * `GET updates` (admins): the running version, the version check's settings and last answer, the release offered, the updater and
 * how the last update ended. `lastCheckResult` is `ok`, `no-info` (a private repository or no `release.json`) or `failed`; null
 * before the first check. `updaterStep` names the step while `busy` (`requested` while the request waits). `manualSteps` is ready
 * to copy, or null with nothing offered.
 */
export interface Updates {
  running: string;
  /** `development build: updates come from its own deploy` on a `0.0.0-*` build, which is never offered a release. */
  note: string | null;
  channel: 'stable' | 'staging';
  check: boolean;
  lastCheck: string | null;
  lastCheckResult: 'ok' | 'no-info' | 'failed' | null;
  available: UpdateOffer | null;
  updater: 'absent' | 'idle' | 'busy' | 'failed';
  updaterStep: string | null;
  lastResult: UpdateResult | null;
  manualSteps: string | null;
  /** How the last update automatic updates asked for ended, from the updater's history (no reason); null when there was none. */
  lastAutomatic: UpdateResult | null;
  /** `updates.auto`: `off` (no notice), `notify` (the default: the notice) or `install` (and the nightly install). */
  auto: 'off' | 'notify' | 'install';
}

export type ClockSyncMode = 'box' | 'ntp' | 'off';
export interface BoxTime {
  zone: string;
  clockFormat: '24h' | '12h';
  dateFormat: 'dmy' | 'mdy' | 'ymd';
  now: string;
  /** `offsetMs` is the box's own clock against its NTP server. */
  ntp: {
    server: string;
    state: 'ok' | 'no-answer' | 'unchecked';
    offsetMs: number | null;
    answeredAt: string | null;
  };
}
export const CLOCK_STATES = ['in-sync', 'drifting', 'refused', 'unknown', 'unmanaged'] as const;
export type ClockState = (typeof CLOCK_STATES)[number];
/**
 * `offsetMs` is the camera's clock minus the box's, rounded to 100 ms. `drifting` is above 5,000 ms
 * either way; `refused` when the last set failed; `unknown` when the camera has not answered;
 * `unmanaged` with `off` and no measure yet.
 */
export interface CameraClock {
  cameraId: string;
  mode: ClockSyncMode;
  state: ClockState;
  offsetMs: number | null;
  measuredAt: string | null;
  zoneTakenAs: 'posix-rule' | 'fixed-offset' | null;
  lastSetAt: string | null;
  problem: string | null;
}
export interface CameraEventPath {
  /** Null until the box has looked at the camera; `none` only once the camera confirmed it has no events. */
  path: 'pullpoint' | 'basic' | 'none' | null;
  /**
   * `checking` until the box has heard from the camera; `blocked` (path null) when the box cannot
   * check it, such as a login it cannot open or its camera limit; `subscribing` and `failing` only
   * after it worked.
   */
  state: 'checking' | 'blocked' | 'receiving' | 'subscribing' | 'failing' | 'none';
  lastEventAt: string | null;
  /** Such as "This camera sends no events". */
  reason: string | null;
  /**
   * The ONVIF profiles the camera says it offers, by letter ("S", "T", "M", ...), as the box read
   * them from its scopes when it opened the camera's events; null or absent until read, or when the
   * camera would not say. Older servers leave it out.
   */
  profiles?: string[] | null;
}

// ---------- Endpoints ----------

interface Route<Request, Response> {
  /** JSON body of the request; `undefined` when there is none. */
  request: Request;
  /** JSON body of the 2xx answer; `undefined` for 204 No Content. */
  response: Response;
}

/* Live view layouts. */

/** Columns Ã rows, then the one-large presets. */
export const LIVE_VIEW_PRESETS = [
  '1x1',
  '2x1',
  '2x2',
  '3x2',
  '3x3',
  '4x3',
  '4x4',
  '5x5',
  '1+5',
  '1+7',
  '1+12',
] as const;
export type LiveViewPreset = (typeof LIVE_VIEW_PRESETS)[number];
export type LiveViewLayout =
  { kind: 'auto' } | { kind: 'fixed'; preset: LiveViewPreset; pages: number };
export interface LiveViewCycle {
  on: boolean;
  /** Whole seconds, LIVE_VIEW_CYCLE_MIN_S to LIVE_VIEW_CYCLE_MAX_S. */
  seconds: number;
}
export const LIVE_VIEW_CYCLE_DEFAULT_S = 10;
export const LIVE_VIEW_CYCLE_MIN_S = 5;
export const LIVE_VIEW_CYCLE_MAX_S = 300;
export const LIVE_VIEW_MAX_PAGES = 8;
export const LIVE_VIEW_MAX_SLOTS = 200;
export const LIVE_VIEW_NAME_MAX = 60;
export const LIVE_VIEWS_PRIVATE_MAX = 50;
export const LIVE_VIEWS_SHARED_MAX = 50;
/** The address's name for All cameras (`#/live?view=all`); never a stored view's id. */
export const ALL_CAMERAS_VIEW = 'all';
export interface LiveView {
  id: string;
  name: string;
  shared: boolean;
  /** True for the caller's own private view. */
  mine: boolean;
  /** The owner's name for a shared view; null when the owner was deleted, and for the caller's own. */
  ownerName: string | null;
  /** Whether the caller may change and delete it. */
  mayEdit: boolean;
  layout: LiveViewLayout;
  /**
   * Fixed: exactly pages Ã slots-of-preset entries, a camera id or null. Null is an empty slot, or
   * a camera the caller may not see: the two are the same. Auto: the cameras in order, no null.
   */
  slots: (string | null)[];
  cycle: LiveViewCycle;
  revision: number;
  updatedAt: string;
}
export interface LiveViewsResponse {
  /** The caller's own private views, then the shared views; each group by name. */
  views: LiveView[];
  /** The order of All cameras: ids of cameras the caller may watch now, in the saved order. */
  order: string[];
}
export interface SaveLiveViewRequest {
  name: string;
  shared: boolean;
  layout: LiveViewLayout;
  slots: (string | null)[];
  cycle: LiveViewCycle;
  /** Required on PUT: the revision the change was made from. */
  revision?: number;
}
export interface SaveLiveOrderRequest {
  order: string[];
}
/** 409: the view was saved from another device since this change was based on it. */
export const PROBLEM_LIVE_VIEW_CHANGED = 'urn:bullseye:problem:live-view-changed';

/**
 * Every JSON endpoint, as "METHOD path" under `api/v1`. Every route but `GET session`,
 * `POST session` and `POST setup` answers 401 with `PROBLEM_SESSION_REQUIRED` without a session
 * (`DELETE session` included), and a state-changing request that claims another origin gets 403
 * with `PROBLEM_CROSS_ORIGIN`. Where a route lists its errors, 401, 403 and 5xx are not repeated.
 */
// ---------- Stream stats ----------

/** A stall the recorder marked as a gap of the stream's coverage. */
export interface StreamStall {
  start: string;
  durationMs: number;
}

/** What the box receives of one stream from its camera. A fact that is not known yet is null. */
export interface StreamIngestStats {
  codec: string | null;
  width: number | null;
  height: number | null;
  /** Over the last 10 s of the stream. */
  framesPerSecond: number | null;
  bitrateKbps: number | null;
  gopSeconds: number | null;
  framesReceived: number;
  framesWritten: number;
  framesDropped: number;
  /** The box's clock now minus the newest frame's time. */
  lastFrameAgeMs: number | null;
  /** Positive: the newest frame's time is ahead of the box's clock. */
  clockDriftMs: number | null;
  reconnects: number;
  lastStall: StreamStall | null;
}

/** One live socket to a browser. */
export interface StreamSocketStats {
  bytesSent: number;
  /** How long the send in progress has lasted; 0 while idle. */
  sendingForMs: number;
  /** Sends that took a quarter of a second or more. */
  slowSends: number;
  longestSendMs: number;
  openMs: number;
}

/** The live viewers of the stream, this box to browsers. */
export interface StreamRelayStats {
  viewers: number;
  /** The send queue of the slowest viewer, in the media core. */
  waitingBytes: number;
  /** Viewers cut off for not taking their frames, since the stream started. */
  viewersTooSlow: number;
  sockets: number;
  items: StreamSocketStats[];
}

/** The box. CPU is a share of the whole machine, 0 to 100. */
export interface StreamBoxStats {
  mediaCpuPercent: number | null;
  controlCpuPercent: number | null;
  systemCpuPercent: number | null;
  mediaWorkingSetBytes: number;
  controlWorkingSetBytes: number;
}

/** One live audio transcode of the stream. */
export interface StreamAudioTranscodeStats {
  /** The MSE codec string it makes: 'opus'. */
  target: string;
  sampleRate: number;
  channels: number;
  /** Measured on what it made since it started; null before its first frame. */
  bitrateKbps: number | null;
  /** Listeners that hold it; 0 while it waits to stop after the last one left. */
  listeners: number;
  /** The time its encoder took per second it has run, since it started. */
  cpuSecondsPerSecond: number | null;
}

/** The stream's audio: what the box receives, whether it is recorded, who is given it live. */
export interface StreamAudioStats {
  /** As the stream carries it: 'PCMA', 'AAC'… or 'unsupported:<x>' (described, not received). */
  codec: string;
  sampleRate: number | null;
  channels: number | null;
  /** Over the last 10 s of the stream. */
  bitrateKbps: number | null;
  framesReceived: number;
  /** Silent frames written into recordings where the camera sent none. */
  framesFilled: number;
  framesDropped: number;
  /** The segment being written has an audio track. */
  recorded: boolean;
  /** Live listeners given the camera's audio as it came. */
  listeners: number;
  transcodes: StreamAudioTranscodeStats[];
}

/** A snapshot of one stream for the stats overlay. Holds no address and no login. */
export interface StreamStats {
  role: StreamRole;
  state: StreamState;
  at: string;
  ingest: StreamIngestStats;
  relay: StreamRelayStats;
  box: StreamBoxStats;
  /** Null for a stream without audio. */
  audio: StreamAudioStats | null;
}

export interface ApiRoutes {
  /** Tells whether to show the first-run screen, the sign-in screen or the app. Needs no session. */
  'GET session': Route<undefined, Session>;
  /**
   * Makes the first admin and signs in (200). 409 `PROBLEM_SETUP_DONE` once an account exists;
   * 422 `PROBLEM_SETUP_CODE_REFUSED` without the right setup code, `PROBLEM_VALIDATION`; 429
   * `PROBLEM_TOO_MANY_ATTEMPTS` with `Retry-After` after too many wrong codes.
   */
  'POST setup': Route<SetupRequest, Session>;
  /** Signs in (200). 422 `PROBLEM_SIGN_IN_REFUSED`; 429 `PROBLEM_TOO_MANY_ATTEMPTS` with `Retry-After`. */
  'POST session': Route<Credentials, Session>;
  /** Signs out (204). Without a session it is a 401 like any other call. */
  'DELETE session': Route<undefined, undefined>;
  'GET devices': Route<undefined, ListResponse<Device>>;
  /** Stops and forgets the camera (204). `?footage=delete` (admin, else 403) deletes its footage too, but what open cases hold; 503 `PROBLEM_FOOTAGE_NOT_DELETED` when some was left. Without it the footage stays until retention removes it. 404. */
  'DELETE devices/{id}': Route<undefined, undefined>;
  /** Renames the camera (200, the device). 404; 422 (see `RenameDeviceRequest`). */
  'PATCH devices/{id}': Route<RenameDeviceRequest, Device>;
  /** Gives the camera its login again (204); the recorder uses it from its next push. 404; 422. */
  'PUT devices/{id}/login': Route<ReplaceLoginRequest, undefined>;
  /** What a camera stream's encoder holds and offers (admin). 404; 422 when the camera cannot be asked. */
  /** Measurements of one stream for the stats overlay (`ViewLive`). 404 when the stream does not run; 503 when the media core is away. */
  'GET devices/{id}/streams/{role}/stats': Route<undefined, StreamStats>;
  'GET devices/{id}/streams/{role}/encoder': Route<undefined, StreamEncoder>;
  /** Sets the encoder, then reads it back (see `EncoderApplied`). */
  'PUT devices/{id}/streams/{role}/encoder': Route<EncoderValues, EncoderApplied>;
  /** Lets go of the stream's hand-set video codec (`StreamEncoder.videoByHand`): the next refresh applies the wanted codecs. 404. */
  'DELETE devices/{id}/streams/{role}/encoder/by-hand': Route<undefined, undefined>;
  /** The same for a camera in the wizard, with the login the adoption holds. */
  'GET adoptions/{id}/streams/{role}/encoder': Route<undefined, StreamEncoder>;
  'PUT adoptions/{id}/streams/{role}/encoder': Route<EncoderValues, EncoderApplied>;
  /**
   * Trusts the certificate the camera presented instead of its trusted one, as the box saw it
   * (200, the device). 404; 409 `PROBLEM_CERTIFICATE_NOT_SHOWN` when it now presents another one
   * or none waits; 422 `PROBLEM_CAMERA_CERTIFICATE_UNTRUSTED` when its setting requires a trusted certificate.
   */
  'POST devices/{id}/certificate': Route<TrustCertificateRequest, Device>;
  /**
   * Query: `from`, `to`, both required ISO 8601. Errors: 404 `PROBLEM_NOT_FOUND` for an unknown
   * device; 422 `PROBLEM_VALIDATION` for a range that is missing, not a time, backwards, longer
   * than 31 days (`COVERAGE_MAX_RANGE_MS`), or starting before the year 2000 (`errors[].path` is
   * not a per-field promise here); 503 `PROBLEM_MEDIA_UNAVAILABLE`. To find footage further away,
   * ask `footage/next`, `footage/previous` or `footage/extent`.
   */
  'GET devices/{id}/coverage': Route<undefined, Coverage>;
  /**
   * Query: `stream` (`main` or `sub`) and `after` (ISO 8601, from the year 2000), required;
   * `count`, 1 to 10, default 1. Where footage of the stream is next from `after` on: ranges
   * oldest first, joined and with drops cut out as in coverage. The first starts where footage is
   * first after `after` (at `after` when footage holds it); the far end of the last one is only
   * as far as one bounded read of the index reached, and a long run can give fewer ranges than
   * `count`. An empty list: no footage after `after`. One search of the index however far back,
   * so there is no range cap. Errors: 404; 422 `PROBLEM_VALIDATION` (path `stream`, `after` or
   * `count`); 503 `PROBLEM_MEDIA_UNAVAILABLE`.
   */
  'GET devices/{id}/footage/next': Route<undefined, ListResponse<TimeRange>>;
  /**
   * Query: `stream`, `before`, `count`, as for `footage/next`. Where footage of the stream was
   * last before `before`: ranges oldest first, the nearest last; it ends at `before` when footage
   * holds it, and the start of the oldest one is as far back as one bounded read reached.
   */
  'GET devices/{id}/footage/previous': Route<undefined, ListResponse<TimeRange>>;
  /** The oldest start and the newest end of each stream's footage, from the index. 404; 503. */
  'GET devices/{id}/footage/extent': Route<undefined, FootageExtent>;
  /**
   * Query: `stream` (`main` or `sub`), `from`, `to`, all required; the same range rules and
   * errors as coverage, except that the range is at most 8 days (the player asks for minutes).
   * Every segment that overlaps the range, oldest first. `indexIncomplete`: the recorder is still
   * indexing its recordings after a restart, so older segments may be missing from the list.
   */
  'GET devices/{id}/segments': Route<undefined, SegmentListResponse>;
  /** Needs 'ViewLive'. 404. */
  'GET devices/{id}/audio': Route<undefined, CameraAudio>;
  /** Reads the camera again ('EditCamera'). 404. */
  'POST devices/{id}/audio/refresh': Route<undefined, CameraAudio>;
  /** Needs 'TuneStream'. 404. */
  'GET devices/{id}/streams/{role}/audio-encoder': Route<undefined, AudioEncoder>;
  /** Sends only the members that change; reads back ('TuneStream'). 404; 422 'PROBLEM_VALIDATION'. */
  'PUT devices/{id}/streams/{role}/audio-encoder': Route<AudioEncoderValues, AudioEncoderApplied>;
  'GET discovery/cameras': Route<undefined, ListResponse<DiscoveredCamera>>;
  /**
   * 422 `PROBLEM_CAMERA_UNREACHABLE`; 409 `PROBLEM_CAMERA_EXISTS` when the camera at that
   * address is a device already; 422 `PROBLEM_VALIDATION` (path `address`) for an empty address.
   */
  'POST discovery/probe': Route<ProbeCameraRequest, DiscoveredCamera>;
  /**
   * Trusts, for a camera being added, the certificate it presented as the box saw it (200, the
   * camera with `certificate`). 404 for a camera no longer known; 409 `PROBLEM_CERTIFICATE_NOT_SHOWN`;
   * 422 `PROBLEM_CAMERA_CERTIFICATE_UNTRUSTED` (`canTrust` false) when Settings require a trusted certificate.
   */
  'POST discovery/cameras/{cameraId}/certificate': Route<TrustCertificateRequest, DiscoveredCamera>;
  /** The networks the box offers to scan. */
  'GET discovery/networks': Route<undefined, ScanNetworks>;
  /**
   * Starts a scan (202). One runs at a time: 409 `PROBLEM_SCAN_RUNNING`. 422
   * `PROBLEM_VALIDATION` with path `address` (not a private address), `range` (not a private
   * IPv4 network or list, up to a /16 in all) or `kind`.
   */
  'POST discovery/scan': Route<StartScanRequest, Scan>;
  /** The scan running, or the last one for a quarter of an hour after it ended. 404 when none. */
  'GET discovery/scan': Route<undefined, Scan>;
  /** Cancels the scan that runs (204, also when none runs). */
  'DELETE discovery/scan': Route<undefined, undefined>;
  /** (201.) Errors: see `StartAdoptionRequest`; 404 when the camera is no longer available. */
  'POST adoptions': Route<StartAdoptionRequest, Adoption>;
  /** Like `POST adoptions`, for a camera added by its stream addresses (201). */
  'POST adoptions/manual': Route<ManualAdoptionRequest, Adoption>;
  /**
   * Assigning other roles voids an earlier test of the adoption; the same roles keep it.
   * 404; 422 `PROBLEM_VALIDATION` with one error, path `mainProfileToken`, for an unknown token.
   */
  'PUT adoptions/{id}/roles': Route<AssignRolesRequest, Adoption>;
  /** Connects both assigned streams and measures them. Takes up to twenty seconds. 404; 503. */
  'POST adoptions/{id}/test': Route<undefined, StreamTest>;
  /**
   * Ends the adoption: the camera becomes a device and recording starts (201).
   * 409 `PROBLEM_ADOPTION_NOT_TESTED` unless the current roles were tested and passed;
   * 409 `PROBLEM_CAMERA_EXISTS` when the camera became a device meanwhile; 404; 503.
   */
  'POST adoptions/{id}/confirm': Route<ConfirmAdoptionRequest | undefined, Device>;
  /** Abandons the adoption and forgets the credential. */
  'DELETE adoptions/{id}': Route<undefined, undefined>;
  /** The global layer: each setting that may be set globally (log rules listed, not changeable). */
  'GET settings': Route<undefined, Settings>;
  'PATCH settings': Route<UpdateSettingsRequest, Settings>;
  /**
   * One camera's layer: the settings that may be set on a camera, resolved for it; `source` is
   * `camera` for its own overrides. The same shapes and errors as the global routes, plus 404 for
   * an unknown device. A global change that breaks a camera's override is a 422 whose entry has
   * that camera's `cameraId`; a problem of the layer being saved has none.
   */
  'GET devices/{id}/settings': Route<undefined, Settings>;
  'PATCH devices/{id}/settings': Route<UpdateSettingsRequest, Settings>;
  'GET health': Route<undefined, Health>;
  /** The container's health check, with no session: the app's light probe while the box is away (`api/connection.ts`). */
  'GET health/ready': Route<undefined, { ready: boolean; mediaCore: string }>;
  /** The deleted cameras whose footage is kept and that the caller may play back, for Playback's Deleted cameras group. */
  'GET deleted-cameras': Route<undefined, ListResponse<DeletedCamera>>;
  /** What deleting a deleted camera's footage would delete and what open cases keep (admin). 404 for no deleted camera's id; 409 for a camera that exists. */
  'GET deleted-cameras/{id}/footage': Route<undefined, DeletedCameraFootage>;
  /** Deletes a deleted camera's footage but what open cases hold (admin). Cannot be undone; 503 when some is left (asking again finishes it). */
  'DELETE deleted-cameras/{id}/footage': Route<undefined, DeletedCameraFootage>;
  /** System, Health's active list (admin): the open server events, newest first; a cleared problem, a quiet outage and a deleted camera's are left out. */
  'GET health/problems': Route<undefined, ListResponse<HealthProblem>>;
  /** Dismisses an open warning (admin): 204; 409 `PROBLEM_CANNOT_DISMISS_ERROR` for an error; 404 when it is no longer open. */
  'POST health/problems/{eventId}/dismiss': Route<undefined, undefined>;
  /** What the PTZ panel may offer for the camera (`PtzCapabilities`). A camera with no PTZ answers `hasPtz: false`. 404. */
  'GET devices/{id}/ptz/capabilities': Route<undefined, PtzCapabilities>;
  /**
   * A continuous move; all zeros is a stop. Every PTZ write is 409 `PROBLEM_PTZ_BUSY` while a higher-priority
   * lease on the camera is live, and 422 `PROBLEM_PTZ_UNSUPPORTED`, `PROBLEM_PTZ_CAMERA_REFUSED`,
   * `PROBLEM_CAMERA_UNREACHABLE` or `PROBLEM_CAMERA_LOGIN_REFUSED` when the camera cannot do it.
   */
  'POST devices/{id}/ptz/move': Route<PtzMoveRequest, PtzAction>;
  'POST devices/{id}/ptz/stop': Route<undefined, PtzAction>;
  /** Moves the camera so that the point clicked becomes the middle of the picture. */
  'POST devices/{id}/ptz/center': Route<PtzCenterRequest, PtzAction>;
  'POST devices/{id}/ptz/zoom': Route<PtzZoomRequest, PtzAction>;
  /** A tap of a pad button: a small relative step, or a continuous move of a quarter of a second where the camera has no relative move. The answer's `method` says which. */
  'POST devices/{id}/ptz/nudge': Route<PtzNudgeRequest, PtzAction>;
  /** Reads the camera's presets now and merges them with Bullseye's names: ask when the panel opens. */
  'GET devices/{id}/ptz/presets': Route<undefined, PtzPresets>;
  /**
   * Saves a preset (as a position in Bullseye or in a slot of the camera, see `PtzOffer.saveStorage`); 422 `PROBLEM_PTZ_CANNOT_SAVE_PRESETS`.
   * `slot` names the camera's slot (empty: the camera picks); the answer's `preset.token` is the slot really used, and `note` says when it
   * is not the one asked. A slot the camera already lists: 409 `PROBLEM_PTZ_SLOT_TAKEN`.
   */
  'POST devices/{id}/ptz/presets': Route<PtzSaveRequest, PtzAction>;
  /** Renames in Bullseye; nothing is written to the camera. Answers the list. 404; 422. */
  'PATCH devices/{id}/ptz/presets/{key}': Route<PtzNameRequest, PtzPresets>;
  /**
   * Deletes. Query `force=true` to go on when something uses the preset; without it 409 `PROBLEM_PTZ_PRESET_IN_USE`
   * lists the uses. A camera that cannot remove presets: 422 `PROBLEM_PTZ_UNSUPPORTED`.
   */
  'DELETE devices/{id}/ptz/presets/{key}': Route<undefined, PtzDeleted>;
  'POST devices/{id}/ptz/presets/{key}/go': Route<undefined, PtzAction>;
  /**
   * Saves the current view over the preset, in its slot or as its position. Query `force=true` to go on when something uses the preset;
   * without it 409 `PROBLEM_PTZ_PRESET_IN_USE` lists the uses.
   */
  'POST devices/{id}/ptz/presets/{key}/rewrite': Route<undefined, PtzRewritten>;
  'POST devices/{id}/ptz/home/go': Route<undefined, PtzAction>;
  /** Sets home where the camera points. Query `force=true` to replace a home that something uses; without it 409 `PROBLEM_PTZ_PRESET_IN_USE` lists the uses. */
  'POST devices/{id}/ptz/home/set': Route<undefined, PtzAction>;
  /** Admin only. Moves the camera and writes a test preset to it; 422 `PROBLEM_VALIDATION` (path `consent`) without consent. About ten seconds. */
  'POST devices/{id}/ptz/self-test': Route<PtzSelfTestRequest, PtzSelfTest>;
  /** Starts a click-to-move calibration of the camera (the absolute move mode); 422 `PROBLEM_PTZ_UNSUPPORTED` when it cannot go to a position. */
  'POST devices/{id}/ptz/calibration/start': Route<undefined, PtzCalibrationStart>;
  /** Turns the camera from the start along one axis; 409 `PROBLEM_PTZ_CALIBRATION_NOT_STARTED`. */
  'POST devices/{id}/ptz/calibration/step': Route<PtzCalibrationStepRequest, PtzCalibrationStep>;
  /**
   * Where the old middle went: stores the measured share in the camera's setting and returns the camera to the start.
   * 422 `PROBLEM_PTZ_CALIBRATION_INVERTED` or `PROBLEM_PTZ_CALIBRATION_UNCLEAR` (the detail says what to do); 409 not started.
   */
  'POST devices/{id}/ptz/calibration/point': Route<PtzCalibrationPointRequest, PtzCalibrationPoint>;
  /** Returns the camera to the start and lets go (204). The body is optional: why the last measurement from the picture was refused, for the log. */
  'POST devices/{id}/ptz/calibration/end': Route<PtzCalibrationEndRequest | undefined, undefined>;
  /**
   * Measures how the camera answers its commands (about twenty seconds; it moves) and keeps it with its capabilities. 422
   * `PROBLEM_PTZ_UNSUPPORTED` for a camera that does not report where it points; 409 `PROBLEM_PTZ_STOPPED` when a person pressed a control meanwhile.
   */
  'POST devices/{id}/ptz/response/measure': Route<undefined, PtzResponse>;
  /** "Try steps again": forgets what click to move's moves were seen to do; answers the capabilities. Nothing moves. */
  'POST devices/{id}/ptz/steps/reset': Route<undefined, PtzCapabilities>;

  // ---------- Autotrack ----------

  /**
   * Starts following the person or vehicle at the point (needs the Ptz permission). 409 `PROBLEM_AUTOTRACK_OFF` with its reason;
   * 409 `PROBLEM_PTZ_BUSY` when a person or a rule holds the camera; 422 `PROBLEM_AUTOTRACK_NOTHING_THERE`; 503
   * `PROBLEM_AUTOTRACK_UNAVAILABLE` when the camera's analysis is not running.
   */
  'POST devices/{id}/ptz/follow': Route<PtzFollowRequest, PtzFollow>;
  /** Ends the camera's follow (204, also when nothing was followed); the camera stays where it is. */
  'POST devices/{id}/ptz/follow/stop': Route<undefined, undefined>;
  /** The camera's follow now. */
  'GET devices/{id}/ptz/follow': Route<undefined, PtzFollowState>;
  /** Admins: which filter starts the camera's follows by itself, and the public filters that cover it. */
  'GET devices/{id}/ptz/follow/rule': Route<undefined, CameraFollowRule>;
  /**
   * Admins: the filter that starts the camera's follows (null for none): the same `ptz_autotrack` rule on that filter that
   * `filters/{id}/rules` writes, moved off any other filter. 422 in plain words when the filter does not cover the camera or the
   * camera may not follow; 409 `PROBLEM_RULE_EXISTS` when that filter starts another camera's follows.
   */
  'PUT devices/{id}/ptz/follow/rule': Route<CameraFollowChoice, CameraFollowRule>;

  // ---------- People, events, audit, notifications, cases, network, time ----------

  /** Changes the signed-in user's password (204). 422 `PROBLEM_VALIDATION` or `PROBLEM_SIGN_IN_REFUSED`; 429 with `Retry-After`. */
  'PUT session/password': Route<PasswordChangeRequest, undefined>;
  /** Admin (ManageUsers). By name. */
  'GET users': Route<undefined, ListResponse<UserSummary>>;
  /** Admin (ManageUsers). The features users are given a level of: the core's, then each module's (on or off). */
  'GET users/features': Route<undefined, ListResponse<UserFeature>>;
  /** Makes a user (201). 422 `PROBLEM_VALIDATION` on `name` for a taken name or on `permissions` for a set that breaks the nesting. */
  'POST users': Route<NewUserRequest, UserCreated>;
  'PATCH users/{userId}': Route<UpdateUserRequest, UserSummary>;
  /** 204; 409 `PROBLEM_LAST_ADMIN`; 409 `PROBLEM_CANNOT_DELETE_YOURSELF`. */
  'DELETE users/{userId}': Route<undefined, undefined>;
  /** A new invite; the old one stops working. */
  'POST users/{userId}/invite': Route<undefined, Invite>;
  /** Sets the password (204); the user must change it at next sign-in. */
  'PUT users/{userId}/password': Route<NewPasswordRequest, undefined>;
  /** Open, rate-limited like sign-in. 404 `PROBLEM_INVITE_NOT_VALID`. */
  'POST invites/inspect': Route<{ token: string }, InviteInspected>;
  /** Open. 204 with the session cookie set; 404 `PROBLEM_INVITE_NOT_VALID`; 422 `PROBLEM_VALIDATION`. */
  'POST invites/accept': Route<{ token: string; password: string }, undefined>;
  /** Newest first, filtered to what the user may see. */
  'GET events': Route<undefined, EventListResponse>;
  /** The source and kind pairs the user's visible events hold, sorted by source, then kind. */
  'GET events/kinds': Route<undefined, ListResponse<EventKind>>;
  /** The event types that are Alerts (`events.counted`, with each camera's override) on each camera whose events the user may see. */
  'GET events/counted': Route<undefined, ListResponse<CameraCounted>>;
  /** Admin (ViewAudit). Newest first. */
  'GET logs/audit': Route<undefined, ListResponse<AuditEntryModel>>;
  'GET notifications/rules': Route<undefined, NotificationRules>;
  'PUT notifications/rules': Route<PutNotificationRulesRequest, NotificationRules>;
  'POST notifications/test': Route<{ channel: NotificationChannel }, NotificationTestResult>;
  /** The box's public key for Web Push, base64url. */
  'GET notifications/push/key': Route<undefined, { publicKey: string; contactSet: boolean }>;
  'GET notifications/push/subscriptions': Route<undefined, ListResponse<PushDevice>>;
  /** 201; 422 `PROBLEM_PUSH_ENDPOINT_REFUSED`. */
  'POST notifications/push/subscriptions': Route<PushSubscriptionRequest, PushDevice>;
  /** 204; another user's is 404. */
  'DELETE notifications/push/subscriptions/{subscriptionId}': Route<undefined, undefined>;
  /** The device's new name, kept when the browser subscribes again; another user's is 404. */
  'PATCH notifications/push/subscriptions/{subscriptionId}': Route<{ label: string }, PushDevice>;
  /** One test push to this device of mine only; another user's is 404; 429 `PROBLEM_TOO_MANY_TESTS`. */
  'POST notifications/push/subscriptions/{subscriptionId}/test': Route<undefined, PushDeviceTest>;
  'GET notifications/delivery': Route<undefined, DeliverySettings>;
  /** The whole settings; 422 by field (`channels.normal`, `quietHours`, `timeZone`). */
  'PUT notifications/delivery': Route<DeliverySettingsRequest, DeliverySettings>;
  /** The signed-in user's own address; null removes it. 422 `email` as in Users. */
  'PUT notifications/email': Route<{ email: string | null }, { email: string | null }>;
  /** An admin's read of another user's delivery. */
  'GET users/{userId}/delivery': Route<undefined, UserDelivery>;
  /** The signed-in user's own preferences; another user's are never reachable. */
  'GET me/preferences': Route<undefined, Preferences>;
  /** What is left out (or null) keeps what is stored; 422 `theme`, `language`. */
  'PUT me/preferences': Route<PreferencesRequest, Preferences>;
  'GET notifications/mail': Route<undefined, MailServer>;
  'PUT notifications/mail': Route<MailServerRequest, MailServer>;
  'DELETE notifications/mail': Route<undefined, undefined>;
  'GET cases': Route<undefined, ListResponse<CaseSummary>>;
  'POST cases': Route<NewCaseRequest, Case>;
  'GET cases/{caseId}': Route<undefined, Case>;
  'PATCH cases/{caseId}': Route<UpdateCaseRequest, Case>;
  /** 204; its links stop at once and its locks are lifted. */
  'DELETE cases/{caseId}': Route<undefined, undefined>;
  /** 201; 403 unless the user may play back the camera; 422 `PROBLEM_CLIP_TOO_LONG` or `PROBLEM_CASE_FULL`. */
  'POST cases/{caseId}/clips': Route<NewClipRequest, CaseClip>;
  'PATCH cases/{caseId}/clips/{clipId}': Route<UpdateClipRequest, CaseClip>;
  'DELETE cases/{caseId}/clips/{clipId}': Route<undefined, undefined>;
  /** 201; 403 unless the user may export every camera of the case. The link is shown once. */
  'POST cases/{caseId}/shares': Route<NewShareRequest, ShareCreated>;
  /** 204, revoked at once. */
  'DELETE cases/{caseId}/shares/{shareId}': Route<undefined, undefined>;
  /** Open; the token goes in the header `X-Bullseye-Share`. 403 `PROBLEM_SHARE_NOT_VALID` or `PROBLEM_SHARE_VIEWERS_FULL`. */
  'GET shared': Route<undefined, SharedCase>;
  'GET shared/clips/{clipId}/segments': Route<undefined, ListResponse<RecordedSegment>>;
  /** A same-origin path to the case archive, valid 60 s, once. */
  'POST shared/download': Route<undefined, SharedDownload>;
  /** Admin (ChangeSystemSettings). */
  'GET network': Route<undefined, NetworkFacts>;
  'POST network/check': Route<undefined, NetworkChecks>;
  'GET time': Route<undefined, BoxTime>;
  /** Admin (ChangeSystemSettings). */
  'GET updates': Route<undefined, Updates>;
  /** Check now, at most once a minute; 409 `PROBLEM_UPDATE` `check-off` while `updates.check` is off (nothing is sent). */
  'POST updates/check': Route<undefined, Updates>;
  /** Update now: one request for the updater, audited; 409 `PROBLEM_UPDATE` with the reason when it is not asked. */
  'POST updates/install': Route<{ target: string }, Updates>;
  /** Needs Live on the camera. */
  'GET devices/{id}/clock': Route<undefined, CameraClock>;
  /** The clock after the attempt; 409 `PROBLEM_CLOCK_SYNC_OFF` when the camera's clock setting is `off`. */
  'POST devices/{id}/clock/sync': Route<undefined, CameraClock>;
  /** Needs Live on the camera. */
  'GET devices/{id}/events': Route<undefined, CameraEventPath>;
  /** Needs Live on the camera. Query: `range`, `24h` (the default), `7d` or `30d`; 422 for another. */
  'GET devices/{id}/health': Route<undefined, CameraHealth>;
  /**
   * Query: `from`, `to`, repeatable `camera`, `source` and `type` (`<source>.<kind>`),
   * `before` (an event id) and `limit` (1 to 200, 50 by default). Newest first. 422 `PROBLEM_VALIDATION`.
   */
  'GET search/events': Route<undefined, EventSearchResponse>;
  /** One event as a result, by its id (a notice's link). 404 alike for one no longer kept and one the user may not see. */
  'GET search/events/{id}': Route<undefined, EventHit>;
  /** Query: `from`, `to` as `YYYY-MM-DD` in the box's zone, 31 days at most. 404; 422; 503. */
  'GET devices/{id}/footage/days': Route<undefined, FootageDays>;
  /** Needs `ViewEvents` on the camera. A camera with no zones answers `[]`. 404. */
  'GET devices/{id}/zones': Route<undefined, Zone[]>;
  /**
   * The camera's privacy masks, for anyone who may watch it live or recorded, to black
   * them out at display. A camera with none answers `{ masks: [] }`. 404.
   */
  'GET devices/{id}/privacy-masks': Route<undefined, PrivacyMasksAnswer>;
  /** Replaces the whole list (200, the list as kept). Needs `EditDeviceSettings`. 404; 422 `PROBLEM_VALIDATION` (see `ZONES_MAX`). */
  'PUT devices/{id}/zones': Route<Zone[], Zone[]>;
  /** Anyone signed in; a camera the user may not see is counted in `hiddenCameras`, never named. */
  'GET alert-rules': Route<undefined, AlertRule[]>;
  /** 201. Admins. 422 `PROBLEM_VALIDATION` at the field (see `ALERT_RULES_MAX`). */
  'POST alert-rules': Route<AlertRuleDraft, AlertRule>;
  /** Admins; the whole rule. 404; 422 (the built-in rule refuses its conditions, trigger, schedule, minimum score and PTZ option). */
  'PUT alert-rules/{id}': Route<AlertRuleDraft, AlertRule>;
  /** 204. Admins. 404; 409 `PROBLEM_BUILTIN_RULE`. */
  'DELETE alert-rules/{id}': Route<undefined, undefined>;
  /** Admins. Every rule's id once, in the order wanted; the rules in order. 422. */
  'PUT alert-rules/order': Route<{ ids: string[] }, AlertRule[]>;
  /** Admins. What the draft would have matched in the last 24 h, from stored objects and camera events. 422. */
  'POST alert-rules/preview': Route<AlertRuleDraft, RulePreview>;
  /** Matches today (the box's clock) and the last match, on cameras the user may see. 404. */
  'GET alert-rules/{id}/summary': Route<undefined, RuleSummary>;
  /** The user's own mute, 1 to `RULE_MUTE_MAX_MINUTES` minutes. 404; 422. */
  'PUT alert-rules/{id}/mute': Route<{ minutes: number }, { mutedUntil: string }>;
  /** 204. 404. */
  'DELETE alert-rules/{id}/mute': Route<undefined, undefined>;
  /** Clears the whole dataset (204). Needs `ManageSystem`. */
  'DELETE intelligence/wrong-detections': Route<undefined, undefined>;
  /** Needs `ManageSystem`. When the AI host is not running, `running` is false. */
  'GET intelligence': Route<undefined, IntelligenceStatus>;
  /** The model library. Needs `ManageSystem`. */
  'GET intelligence/models': Route<undefined, ModelLibrary>;
  /**
   * Downloads a catalogue model from the catalogue's own address (202); `GET intelligence/models`
   * shows its progress. 404; 409 (`reason`); 507 `NoSpace`.
   */
  'POST intelligence/models/{name}/download': Route<undefined, undefined>;
  /** Stops a running download (204). 404. */
  'DELETE intelligence/models/{name}/download': Route<undefined, undefined>;
  /**
   * Fetches a custom model from an https link (202); `GET` shows how it goes and how it ended, and the
   * model then waits for its confirmation as an uploaded one does. 409, 422, 507 (`reason`).
   */
  'POST intelligence/models/{name}/link': Route<ModelLinkRequest, undefined>;
  'GET intelligence/models/{name}/link': Route<undefined, ModelLinkProgress>;
  /** Stops it (204). 404. */
  'DELETE intelligence/models/{name}/link': Route<undefined, undefined>;
  /**
   * An upload, the body the file (`application/octet-stream`). A catalogue model's file must have the
   * catalogue's hash; another name adds a custom model of the query's `family`, which waits for its
   * confirmation. 404; 409; 413; 422; 507.
   */
  'PUT intelligence/models/{name}': Route<Blob, ModelCard>;
  /** Confirms a custom model after its test (204): `detection.model` may name it from then on. 404; 409. */
  'POST intelligence/models/{name}/confirm': Route<undefined, undefined>;
  /** Removes a model (204); never the image's own (`BuiltIn`), nor the one in use (`InUse`). 404; 409. */
  'DELETE intelligence/models/{name}': Route<undefined, undefined>;
  /**
   * Runs a model once on a picture: the body its BGR rows, `width` and `height` in the query, at
   * most `MODEL_TEST_MAX_SIDE` on the long side. 404; 409 (`Busy`, `NotRun`); 422; 503 `PROBLEM_AI_UNAVAILABLE`.
   */
  'POST intelligence/models/{name}/test': Route<Blob, ModelTest>;
  /**
   * Query: `show` (`alerts`, the default, `detections` or `all`), `reviewed` (`all`, the default, or
   * `unreviewed`), `from`, `to`, `before` (a row id), `limit` (1 to `FEED_MAX_LIMIT`), and the one filter (`FEED_FILTER_QUERY`;
   * a zone is an id or `name:<name>`). Alerts critical first, then newest; `groups` on the first page of alerts. 422.
   */
  'GET feed': Route<undefined, FeedPage>;
  /** The user's unreviewed alerts, up to 999 (`more` past it). */
  'GET feed/unreviewed-count': Route<undefined, UnreviewedCount>;
  /** `ids` (at most `FEED_MARK_MAX`), or `before` with a `filter` ("mark all"); rows the user may not see are passed over. 422. */
  'POST feed/reviewed': Route<MarkFeedReviewedRequest, { marked: number }>;
  /** 204. 404, also for a row the user may not see. */
  'PUT feed/{alertId}/reviewed': Route<undefined, undefined>;
  /** 204. As `PUT feed/{alertId}/reviewed`. */
  'DELETE feed/{alertId}/reviewed': Route<undefined, undefined>;
  /** Marks the row reviewed and keeps its object in the wrong-detection dataset. Needs Playback on the camera: 403. 404. */
  'POST feed/{alertId}/false-alarm': Route<undefined, FalseAlarmResult>;
  /** 204. Undo: unreviewed again, and out of the dataset. As `POST feed/{alertId}/false-alarm`. */
  'DELETE feed/{alertId}/false-alarm': Route<undefined, undefined>;
  /** "Why is this here?": the rule, its conditions in words, what matched and what became of the push for this user. 404. */
  'GET feed/{alertId}/why': Route<undefined, AlertWhy>;
  /** The user's own views of the feed, in their order. */
  'GET feed-views': Route<undefined, FeedView[]>;
  /** 201. At most `FEED_VIEWS_MAX`; names unique among the user's views whatever the case. 422 at the field. */
  'POST feed-views': Route<FeedViewDraft, FeedView>;
  /** The user's own view. 404; 422. */
  'PUT feed-views/{id}': Route<FeedViewDraft, FeedView>;
  /** 204. 404. */
  'DELETE feed-views/{id}': Route<undefined, undefined>;
  /** Each of the user's views once, in the order wanted; the views in order. 422. */
  'PUT feed-views/order': Route<{ ids: string[] }, FeedView[]>;
  /**
   * The System page in one answer. Needs `ChangeSystemSettings`. Query: `range` (`MetricsRange`) and, optionally,
   * `since` (Unix ms): only series points after it come back. 400 `PROBLEM_VALIDATION`; 403.
   */
  'GET system/metrics': Route<undefined, SystemMetrics>;
  'GET system/codecs': Route<undefined, { codecs: CodecFigures[] }>;
  /** AI load (2026-11-15): a row for the detector and each module now, with its day's sparkline. Needs `ChangeSystemSettings`; 403. */
  'GET system/ai-load': Route<undefined, AiLoad>;
  /**
   * One row's series over the last 24 h, a point a minute. Query: `source` (a row's id) and, optionally, `metric` (one of the row's
   * series; all of them without it). 400 `PROBLEM_VALIDATION`; 403; 404 for a row that is not there.
   */
  'GET system/ai-load/series': Route<undefined, { series: MetricsSeries[] }>;
  /** The caller's private views, every shared view, and the order of All cameras. */
  'GET live-views': Route<undefined, LiveViewsResponse>;
  /** 201; 403 for a shared view from a non-admin; 422 `PROBLEM_VALIDATION`. */
  'POST live-views': Route<SaveLiveViewRequest, LiveView>;
  /** 201, a private copy; 404 for a view the caller cannot read. */
  'POST live-views/{viewId}/duplicate': Route<undefined, LiveView>;
  /** 409 `PROBLEM_LIVE_VIEW_CHANGED` when `revision` is stale. */
  'PUT live-views/{viewId}': Route<SaveLiveViewRequest, LiveView>;
  'DELETE live-views/{viewId}': Route<undefined, undefined>;
  /** A literal path: it never reaches `PUT live-views/{viewId}`. */
  'PUT live-views/order': Route<SaveLiveOrderRequest, { order: string[] }>;
  /**
   * Every module and whether it is on, for every signed-in user. A module's switch is
   * its setting (`switch`), saved through `PATCH settings` or a camera's settings.
   */
  'GET modules': Route<undefined, ModuleInfo[]>;
  /**
   * Admin, audited: deletes everything the module made (its reads, crops, lists' members it
   * made). Answers while the module is off. Query `confirm`: the module's id again. 204.
   */
  'GET modules/{id}/data': Route<undefined, ModuleDataInfo>;
  'DELETE modules/{id}/data': Route<undefined, undefined>;
  /**
   * Admin, audited: downloads the models the module still needs. Query `size`: the bytes the admin
   * was shown; another size, or no room for all, starts none. 202.
   */
  'POST modules/{id}/models': Route<undefined, undefined>;
  /** Admin, audited: stops it; the models that came stay. 204. */
  'DELETE modules/{id}/models': Route<undefined, undefined>;
  /** Admin. The tier-2 backlog per camera and module. */
  'GET tier2/backlog': Route<undefined, Tier2Backlog>;
  /** `PlateReadsQuery`; only the cameras whose recordings the caller may see. */
  'GET plates/reads': Route<undefined, PlateReadsPage>;
  'GET plates/lists': Route<undefined, PlateListsResponse>;
  /**
   * What a filter may name of a module, by its API prefix: the lists of one that declares
   * `list_match`, and whom or what one that declares `identity_match` knows by name.
   */
  'GET {module}/{things}': Route<undefined, ModuleThingsResponse>;
  /** Admin. 201; 422 `PROBLEM_VALIDATION`; 409 `PROBLEM_MODULE_OFF` while plates are off. */
  'POST plates/lists': Route<SavePlateListRequest, PlateList>;
  'PUT plates/lists/{id}': Route<SavePlateListRequest, PlateList>;
  'DELETE plates/lists/{id}': Route<undefined, undefined>;
  'GET plates/lists/{id}/members': Route<undefined, PlateListMembersResponse>;
  /** Admin. Finds the vehicle whose plate text folds to the same text, or makes one. 201. */
  'POST plates/lists/{id}/members': Route<AddPlateListMemberRequest, PlateListMember>;
  'DELETE plates/lists/{id}/members/{identityId}': Route<undefined, undefined>;
  'GET plates/vehicles': Route<undefined, VehiclesResponse>;
  /** Admin. 201; 422 `PROBLEM_VALIDATION`. */
  'POST plates/vehicles': Route<SaveVehicleRequest, Vehicle>;
  'PUT plates/vehicles/{id}': Route<SaveVehicleRequest, Vehicle>;
  /** Admin, audited. */
  'DELETE plates/vehicles/{id}': Route<undefined, undefined>;
  /**
   * Admin. Every static place of the module (candidates, learned and blocked), on the camera of
   * query `camera` or on every camera.
   */
  'GET plates/static-places': Route<undefined, StaticPlacesResponse>;
  /**
   * Admin. Forgets one place and its sightings by its id; 204 whether or not it was there, audited
   * once when it went; 409 `PROBLEM_MODULE_OFF` while plates are off.
   */
  'DELETE plates/static-places/{id}': Route<undefined, undefined>;
  /**
   * Admin. 202 with the job; 404 for a module or camera that is not there; 409 `PROBLEM_MODULE_OFF`
   * for a camera the module is off on; 422 `PROBLEM_VALIDATION` for an empty range, or for naming
   * a camera and `allCameras` both or neither. Its read grant is audited.
   */
  'POST reindex': Route<StartReindexRequest, ReindexJob>;
  'GET reindex/{id}': Route<undefined, ReindexJob>;
  'GET reindex': Route<undefined, ReindexJobsPage>;
  /** Admin. Its queued work leaves; tracks already read stay replaced. A finished job is answered as it is. */
  'POST reindex/{id}/cancel': Route<undefined, ReindexJob>;
  /** Admin. Per module, the hours holding reads of an older model version (the Intelligence page). */
  'GET reindex/stale': Route<undefined, ReindexStaleResponse>;
  /** Admin. A run per camera over that camera's stale hours of the module (a set switch's reindex); none when nothing is stale. */
  'POST reindex/stale': Route<{ module: string }, ReindexJobsResponse>;
  /**
   * `FaceSightingsQuery`; only the cameras whose recordings the caller may see. Reads
   * answer while face recognition is off; every write answers 409 `PROBLEM_MODULE_OFF` then.
   */
  'GET faces/sightings': Route<undefined, FaceSightingsPage>;
  'GET faces/lists': Route<undefined, FaceListsResponse>;
  /** Admin, audited. 201; 422 `PROBLEM_VALIDATION`. */
  'POST faces/lists': Route<SaveFaceListRequest, FaceList>;
  'PUT faces/lists/{id}': Route<SaveFaceListRequest, FaceList>;
  /** Admin, audited with both values. 422 `PROBLEM_VALIDATION` outside 0 to a day. */
  'PUT faces/lists/{id}/cooldown': Route<SaveFaceListCooldownRequest, FaceList>;
  'DELETE faces/lists/{id}': Route<undefined, undefined>;
  'GET faces/lists/{id}/members': Route<undefined, FaceListMembersResponse>;
  /** Admin, audited. 201. */
  'POST faces/lists/{id}/members': Route<AddFaceListMemberRequest, FaceListMember>;
  'DELETE faces/lists/{id}/members/{identityId}': Route<undefined, undefined>;
  'GET faces/identities': Route<undefined, FaceIdentitiesResponse>;
  /** The People tab: how often each person shown was seen and when last, on the cameras the caller may watch. */
  'GET faces/seen': Route<undefined, FaceSeenResponse>;
  /** Admin, audited (enrolment). 201; 422 `PROBLEM_VALIDATION`. */
  'POST faces/identities': Route<CreateFaceIdentityRequest, FaceIdentity>;
  'GET faces/identities/{id}': Route<undefined, FaceIdentity>;
  'PUT faces/identities/{id}': Route<SaveFaceIdentityRequest, FaceIdentity>;
  /**
   * Admin, audited: deletes everything for one person. Query `confirm`: the person's id
   * again. 204.
   */
  'DELETE faces/identities/{id}': Route<undefined, undefined>;
  /**
   * Faces manage on every camera of both people's data, audited: merges `from` into this person;
   * `confirm` is the name of `from`. 200 with the person kept; 404 when either is gone or
   * not shown; 403 for data on a camera the caller may not watch; 422 for a person into themselves.
   */
  'POST faces/identities/{id}/merge': Route<MergeFaceIdentityRequest, FaceIdentity>;
  /**
   * Add to person: faces at manage and the face's camera, audited. 201 with the sample; 200 with
   * the sample it already is when the face is one of the person's (a second press adds nothing). A
   * face linked to someone else the caller is shown (its name, or one of their samples) answers 409
   * `PROBLEM_FACE_GROUP_LINKED` with `linkedPerson` while `resolve` is left out; `addAnyway` adds it
   * to the person chosen all the same. 422 when the sighting has no face of at least
   * `faces.min_size`, or the person has 20 samples all at least as good.
   */
  'POST faces/identities/{id}/samples': Route<AddFaceSampleRequest, FaceSample>;
  'DELETE faces/identities/{id}/samples/{sampleId}': Route<undefined, undefined>;
  /** Only faces of cameras whose recordings the caller may see are grouped; a group is never a person. */
  'GET faces/unknown-groups': Route<undefined, UnknownFaceGroupsResponse>;
  /**
   * Faces at manage, audited. 201 with the new person, its samples the group's best faces; with
   * `resolve: 'addToExisting'`, 200 with the linked person the faces were added to. Without
   * `resolve`, a group linked to a person the caller is shown answers 409
   * `PROBLEM_FACE_GROUP_LINKED` with `linkedPerson`; a link to a person not shown is never told.
   * The same request again a moment later answers the same (a double submit makes one). 404 for a
   * group the caller is not shown; 422 when no face of it is fit to enrol.
   */
  'POST faces/unknown-groups/{id}/name': Route<NameFaceGroupRequest, FaceGroupEnrolled>;
  /**
   * A group's sightings, one per track, newest first, a page at a time
   * (`cursor`, `limit` 1 to 50). Faces at view, only from cameras the caller may watch; 404 for a
   * group the caller is not shown.
   */
  'GET faces/unknown-groups/{id}/sightings': Route<undefined, UnknownFaceGroupSightingsPage>;
  /**
   * Split off, faces at manage: the sightings given go into a group of their own. Nothing is
   * deleted; the same request again changes nothing. 404 for a sighting or group the caller is not
   * shown; 422 for one not in the group, or every sighting of it.
   */
  'POST faces/unknown-groups/{id}/split': Route<SplitFaceGroupRequest, FaceGroupSplit>;
  /**
   * Add to person on a group, faces at manage, audited: its best 5 faces added to the person
   * chosen; 200 with them. The same request again answers the same. A group linked to someone else
   * answers 409 `PROBLEM_FACE_GROUP_LINKED` with `linkedPerson` until `resolve: 'addAnyway'`.
   */
  'POST faces/unknown-groups/{id}/samples': Route<AddFaceGroupToPersonRequest, FaceGroupEnrolled>;
  /**
   * Faces at manage and every camera: the face in an uploaded photo, before it is saved. The
   * body is `multipart/form-data` with `width`, `height` and `pixels` (the picture's BGR rows,
   * decoded and scaled down in the browser): the photo's file never leaves the browser. 422 at
   * `photo` with no face, more than one, or one under `faces.min_size` (and 80 px) or too blurred.
   */
  'POST faces/photos/check': Route<FormData, FacePhotoCheck>;
  /**
   * Saves a checked photo's face, audited: 200 added to `identityId`, or 201 as a new person
   * named `name`. Only its uploader, within 10 minutes; the same save again answers the same.
   */
  'POST faces/photos/enrol': Route<EnrolFacePhotoRequest, FaceIdentity>;
  /**
   * Manage and the face's camera, audited: "Add to list" on one face. Its best usable
   * face becomes a sample (keeping its camera) of a new person named `name`, or, with
   * `resolve: addToExisting`, of the person it is linked to; then they go on `listIds`. 201 for a
   * new person, 200 when added to one. A face linked to a person the caller is shown (its name, or
   * already one of their samples; never a suggestion) answers 409 `PROBLEM_FACE_GROUP_LINKED` with
   * `linkedPerson` while `resolve` is left out. The same request again answers the same. 404 for a
   * face the caller is not shown; 422 for a face too small or unclear to enrol.
   */
  'POST faces/sightings/{id}/lists': Route<AddFaceToListRequest, FaceIdentity>;
  /**
   * Not <name>, manage and the face's camera, audited once: the track is not
   * this person. Bullseye keeps that and decides the track again, so no re-index, catch-up or
   * group's Identify names it as them again; it deletes no face, sample or event. 200 with the
   * sighting as it is now (null when it has no face event). 404 for a face or a person not shown.
   */
  'POST faces/sightings/{id}/not-person': Route<NotFacePersonRequest, FaceSightingAnswer>;
  /**
   * Move to…: Not <from>, then the face added to `identityId` by the add's
   * own rule (its 409s `PROBLEM_FACE_GROUP_LINKED` and `PROBLEM_FACE_SPLIT_FROM`, and its 422s),
   * or a new person named `name`. Refused, nothing is written. 200 with the sighting as it is now.
   */
  'POST faces/sightings/{id}/move': Route<MoveFaceSightingRequest, FaceSightingAnswer>;
  /**
   * Admin. 204; a match or a suggestion, at its own score; a later review of
   * the same one replaces it. 404 for no such sighting; 422 when it names and suggests no one (or a
   * deleted person) or the verdict is neither `right` nor `wrong`.
   */
  'POST faces/sightings/{id}/verdict': Route<FaceVerdictRequest, undefined>;
  /** Admin. */
  'GET faces/calibration': Route<undefined, FaceCalibration>;
  /**
   * Admin, audited with both values: sets the global `faces.match_threshold` to the proposed value
   * and makes it calibrated (a camera's own threshold stays). 409
   * `PROBLEM_CALIBRATION_NOT_PROPOSED` while none is proposed, `PROBLEM_CALIBRATION_CHANGED` when
   * `threshold` is not the value proposed now.
   */
  'POST faces/calibration/accept': Route<FaceCalibrationAcceptRequest, FaceCalibration>;
  /** Admin (system settings). The jurisdiction presets; the choice is `privacy.jurisdiction` through the settings routes. */
  'GET privacy/presets': Route<undefined, PrivacyPresets>;
  /**
   * The ranked answer of Smart search. Only the cameras whose recordings the
   * caller may see; 422 `PROBLEM_VALIDATION` without a `filter`, `text` or other query word, or
   * with `limit` above `SMART_SEARCH_LIMIT_MAX`. A request's own `text` the worker could not read
   * is answered, not refused: `textNotRead` says why, and the items are what the rest of the
   * request finds (the saved filter and the other query words) without the sentence. A saved
   * filter's own `describes` condition is never dropped this way: with no kept vector it matches
   * nothing, here as in the feed and its notices.
   */
  'POST smart-search/search': Route<SmartSearchRequest, SmartSearchAnswer>;
  /** What Smart search knows of one tracked object, for a result's details. 404 outside the caller's cameras. */
  'GET smart-search/objects/{id}': Route<undefined, SmartSearchObject>;
  /** One scene (a described moment of the whole picture). 404 outside the caller's cameras. */
  'GET smart-search/scenes/{id}': Route<undefined, SmartSearchScene>;
  /** The attributes Smart search can tell apart, with their words. */
  'GET smart-search/vocabulary': Route<undefined, SmartSearchVocabulary>;
}

// ---------- Zones, the review feed and intelligence ----------

/**
 * What a zone does, named by what it does: a zone is a place (it tags detections and
 * filters refer to it), an object mask hides objects of its labels (every label when none), a
 * motion mask hides movement from the box's motion, and a privacy mask is blacked out wherever the
 * picture is shown (live, playback, stills and exports; detection still sees under it). The server
 * still reads the older names `alert` and `exclude` as `zone` and `object_mask`. A privacy mask is
 * refused on a camera that turns (422 on its `kind`).
 */
export type ZoneKind = 'zone' | 'object_mask' | 'motion_mask' | 'privacy_mask';
export type DetectorLabel = 'person' | 'vehicle' | 'animal';
export const ZONE_KINDS: readonly ZoneKind[] = [
  'zone',
  'object_mask',
  'motion_mask',
  'privacy_mask',
];
export const DETECTOR_LABELS: readonly DetectorLabel[] = ['person', 'vehicle', 'animal'];
export interface ZonePoint {
  x: number;
  y: number;
} // 0..1
/** A camera's privacy masks, each a polygon of fractions of the picture (`GET devices/{id}/privacy-masks`). */
export interface PrivacyMasksAnswer {
  masks: ZonePoint[][];
}
/** A filter that refers to a zone (the zone editor's "Used by"). */
export interface ZoneUser {
  id: string;
  name: string;
}
export interface Zone {
  id: string;
  name: string;
  kind: ZoneKind;
  points: ZonePoint[];
  /** An object mask's labels, [] for every label; a zone and a motion mask have none. */
  labels: DetectorLabel[];
  minBoxHeight: number | null; // percent; null = the camera's value
  color: string; // a token name from the design system
  /**
   * In an answer: the filters I may use that refer to the zone, by id or by name.
   * Never sent: a save touches no filter.
   */
  usedBy?: ZoneUser[];
}
/** 7 strings of 24 '0'/'1', Monday first, hours in the box's time zone. */
export type WeekSchedule = string[];

// ---------- Alert rules and mute ----------

export const ALERT_RULES_MAX = 64;
export const RULE_NAME_MAX = 60;
export const RULE_STAYS_MIN_SECONDS = 5;
export const RULE_STAYS_MAX_SECONDS = 600;
export const RULE_MUTE_MAX_MINUTES = 1440;
export const RULE_URGENCIES = ['normal', 'critical'] as const;
export type RuleUrgency = (typeof RULE_URGENCIES)[number];
export const RULE_TRIGGERS = ['enters', 'stays'] as const;
export type RuleTriggerKind = (typeof RULE_TRIGGERS)[number];

/** An empty include list is everything; a value left out never passes. */
export interface RulePick<T = string> {
  include: T[];
  leaveOut: T[];
}
/** A zone by name (every zone of that name on the rule's cameras) or one zone by id. */
export interface RuleZonePick {
  name: string | null;
  id: string | null;
}
export interface RuleConditions {
  cameras: RulePick;
  zones: RulePick<RuleZonePick>;
  labels: RulePick;
  sources: RulePick;
  kinds: RulePick;
}
/**
 * The one filter of the feed, Search and the timeline: a rule's conditions, plus the
 * rules and the urgency (the feed's). In a query each list is a repeatable parameter and its
 * leave-out list the same name with `not` (`FEED_FILTER_QUERY`); a zone is an id or `name:<name>`.
 */
export interface FeedFilter {
  cameras?: RulePick;
  zones?: RulePick<RuleZonePick>;
  labels?: RulePick;
  sources?: RulePick;
  kinds?: RulePick;
  rules?: RulePick;
  urgency?: RuleUrgency | null;
  /** A saved filter's id, sent as `filter`: the rows must pass it too. */
  saved?: string;
}
export const FEED_FILTER_QUERY = [
  'camera',
  'notCamera',
  'zone',
  'notZone',
  'label',
  'notLabel',
  'source',
  'notSource',
  'kind',
  'notKind',
  'rule',
  'notRule',
  'urgency',
] as const;
export const FEED_SHOWS = ['alerts', 'detections', 'all'] as const;
export type FeedShow = (typeof FEED_SHOWS)[number];
export const FEED_DEFAULT_LIMIT = 50;
export const FEED_MAX_LIMIT = 100;
export const FEED_MARK_MAX = 500;
export const FEED_VIEWS_MAX = 20;
export const FEED_VIEW_NAME_MAX = 60;
export const FEED_UNREVIEWED_CAP = 999;
/** A row of the feed: an alert (one per tracked object and rule), a detection (an object) or an event. */
export interface FeedRow {
  id: string;
  show: 'alert' | 'detection' | 'event';
  cameraId: string | null;
  start: string;
  end: string | null;
  eventId: string | null;
  objectId: string | null;
  reviewItemId: string | null;
  source: string;
  kind: string | null;
  label: string | null;
  score: number | null;
  zones: string[]; // the zone ids its object entered
  // An alert's only:
  ruleId?: string;
  ruleName?: string;
  urgency?: RuleUrgency;
  trigger?: string;
  pushed?: boolean;
  reviewed?: boolean;
  bestFrame?: string; // the address of the object's best frame
  // The camera's effective pre-roll and post-roll, the clip window round the row; left out for a
  // row of no camera, and by an older box.
  preRollMs?: number;
  postRollMs?: number;
  // Found on a second look at moments the detector was too busy for; left out otherwise.
  foundLater?: boolean;
  // Seen while its PTZ camera was turned away from home, listed under a filter whose zone stood for
  // the whole picture then: the zone was not checked. Left out otherwise.
  ptzAway?: boolean;
}
export interface FeedGroup {
  ruleId: string;
  name: string;
  count: number;
  unreviewed: number;
}
export interface FeedPage {
  items: FeedRow[];
  next?: string;
  groups?: FeedGroup[];
  groupsCapped?: boolean; // the groups counted the newest 10,000 rows: their counts are "at least"
}
export interface UnreviewedCount {
  count: number;
  more: boolean;
}
export interface MarkFeedReviewedRequest {
  ids?: string[];
  before?: string;
  filter?: FeedFilter;
}
export interface FalseAlarmResult {
  reviewed: boolean;
  recorded: boolean; // an object of our detector went into the dataset
}
export const WHY_PUSH_STATES = ['pushed', 'held', 'not-sent'] as const;
export const WHY_PUSH_REASONS = [
  'push-off',
  'muted',
  'cooldown',
  'camera-break',
  'already-pushed-for-track',
  'not-opted-in',
  'rule-deleted',
] as const;
export interface AlertWhy {
  alertId: string;
  ruleId: string;
  ruleName: string;
  ruleExists: boolean;
  conditions?: string; // the rule in words, while it exists
  urgency: RuleUrgency;
  matched: {
    zones: { id: string; name: string | null }[];
    label: string | null;
    score: number | null;
    trigger: string;
    scheduled: boolean;
  };
  push: {
    state: (typeof WHY_PUSH_STATES)[number];
    reasons: (typeof WHY_PUSH_REASONS)[number][];
  };
}
export interface FeedView {
  id: string;
  name: string;
  filter: FeedFilter;
  position: number;
}
export interface FeedViewDraft {
  name: string;
  filter?: FeedFilter;
}
export interface AlertRuleDraft {
  name: string;
  enabled: boolean;
  conditions: RuleConditions;
  trigger: { kind: RuleTriggerKind; staysSeconds: number | null };
  schedule: WeekSchedule | null; // null = always
  minScore: number | null;
  urgency: RuleUrgency;
  push: boolean;
  cooldownSeconds: number | null; // null = the camera's break; 0 = none
  ptzAwayWholeFrame: boolean;
  /** The preview of the built-in rule only. */
  builtin?: string | null;
}
export interface AlertRule extends AlertRuleDraft {
  id: string;
  builtin: string | null; // 'camera_events' for the built-in rule
  position: number;
  summary: string;
  hiddenCameras: number;
  mutedUntil: string | null; // this user's own mute
}
export interface RulePreviewRow {
  cameraId: string;
  at: string;
  trigger: string; // enters | stays | no_zone | whole_frame | event
  label: string;
  zones: string[];
  objectId: string | null;
  eventId: string;
}
/** `staysApproximate`: a Stays rule counts the objects that entered its zones; the stay is not checked. */
export interface RulePreview {
  count: number;
  estimated: boolean;
  rows: RulePreviewRow[];
  staysApproximate: boolean;
}
export interface RuleSummary {
  matchesToday: number;
  lastMatch: string | null;
}
export const ZONES_MAX = 16;
export const ZONE_POINTS_MAX = 24;

export type ReviewSeverity = 'alert' | 'detection';
export const REVIEW_SEVERITIES: readonly ReviewSeverity[] = ['alert', 'detection'];
export interface ReviewItemModel {
  id: string;
  camera: string;
  start: string;
  end: string | null;
  severity: ReviewSeverity;
  reviewed: boolean;
  wrong: boolean; // this user marked it a wrong detection
  labels: { source: string; label: string; count: number }[]; // source and label kept apart
  bestFrame: { objectId: string; at: string } | null;
}
export interface ObjectModel {
  id: string;
  camera: string;
  source: string;
  label: string;
  subLabel: string | null;
  start: string;
  end: string | null;
  maxScore: number | null;
  zones: { zone: string; in: string; out: string | null }[];
  path: { t: number; x1: number; y1: number; x2: number; y2: number }[];
  bestFrame: string | null; // ISO time of the best frame, to the millisecond
  model: string | null;
  modelVersion: string | null;
  ptzAway: boolean;
  links: { objectId: string; reason: string; score: number | null }[];
}
/** A model's state in the library. `unconfirmed`: a custom model waiting for its test and confirmation. */
export const MODEL_STATES = [
  'built_in',
  'installed',
  'not_installed',
  'downloading',
  'unconfirmed',
] as const;
export type ModelState = (typeof MODEL_STATES)[number];
/** The `reason` of `PROBLEM_MODEL_LIBRARY`. */
export const MODEL_LIBRARY_REASONS = [
  'BuiltIn',
  'NoSource',
  'Present',
  'NoFile',
  'HashDiffers',
  'TooLarge',
  'BadName',
  'BadFamily',
  'Taken',
  'InUse',
  'NotPending',
  'NotFound',
  'NotRun',
  'NoSpace',
  'Busy',
  'CutOff',
  'BadLink',
  'NoAnswer',
  'NotAFile',
  'NotPublic',
  'NotOnnx',
  'Stopped',
  'SizeChanged',
] as const;
export type ModelLibraryReason = (typeof MODEL_LIBRARY_REASONS)[number];
/** The largest model file the box takes (`ModelLimits.MaxFileBytes`): a larger one is refused before a byte goes. */
export const MODEL_MAX_FILE_BYTES = 512 * 1024 * 1024;
/** The longest side of a test picture, and its most pixels. */
export const MODEL_TEST_MAX_SIDE = 1280;
export const MODEL_TEST_MAX_PIXELS = 1280 * 960;

/** A custom model to fetch: the link to its file, and its output format. */
export interface ModelLinkRequest {
  url: string;
  family: string;
}

export const MODEL_LINK_STATES = ['downloading', 'done', 'failed'] as const;

/** How the download of a link stands. */
export interface ModelLinkProgress {
  state: (typeof MODEL_LINK_STATES)[number];
  /** Bytes so far. */
  done: number;
  /** The file's size, when the source says it. */
  total: number | null;
  /** Why it failed, a `ModelLibraryReason`; null otherwise. */
  reason: string | null;
}

/** One model of the library. Codes, never prose: the page says them in its own words. */
export interface ModelCard {
  name: string;
  version: string;
  /** `detect`, or a module's task. */
  task: string;
  /** The module whose manifest lists the task; null when none does. */
  module: string | null;
  family: string;
  /** Bytes. */
  size: number;
  licence: string;
  licenceUrl: string | null;
  trainingData: string;
  state: ModelState;
  custom: boolean;
  /** The catalogue has a public address for its file; otherwise it comes only as an upload. */
  downloadable: boolean;
  /** `detection.model` may name it. */
  offered: boolean;
  /** The detector runs it now: the model the AI host reports, or the one `detection.model` names while the AI host is not asked. */
  inUse: boolean;
  /** Bytes downloaded so far, while it downloads. */
  done: number | null;
  /** One inference on this box, measured while the cameras use it. */
  inferenceMs: number | null;
  /** The AI host did not take it at its last send; it is sent again after a while. */
  notTakenByAiHost: boolean;
  /** `detection.model` names it, but the AI host runs another: it refused it, or its file is still on its way. */
  notLoadedByAiHost: boolean;
  /** Not loaded, and the AI host refused it with its file there: it will not load by waiting. */
  refusedByAiHost: boolean;
  /** How it is used, a module's model too (2026-11-16). */
  usage: ModelUsage;
  /** What "Use this model" writes for a module's fallback: its module's choice setting and the set's name. */
  choice: ModelChoice | null;
  /** The set it belongs to, for a module with a model choice, installed or not: the page shows a set as one block. */
  set: ModelSet | null;
}

/**
 * `in_use`: the detector or a module uses it now; `fallback`: installed and complete, but another
 * of its role is used; `when_needed`: an optional model, read beside the others when needed;
 * `not_used`: not installed, or not used.
 */
export type ModelUsage = 'in_use' | 'fallback' | 'when_needed' | 'not_used';

/** A module's model choice: the global setting its manifest names, and the set's name to write. */
export interface ModelChoice {
  setting: string;
  value: string;
  /** The set's name as people read it (its catalogue `title`), else `value`. */
  label: string;
}

/** The set a module's model belongs to: every model of it carries it. */
export interface ModelSet {
  setting: string;
  /** The set's name: what choosing it writes. */
  value: string;
  /** The set's name as people read it (its catalogue `title`), else `value`. */
  label: string;
  /** Every model of it is installed, at one version: only then can it be used. */
  complete: boolean;
}

export interface ModelLibrary {
  models: ModelCard[];
  /** The detector families a custom model may be. */
  customFamilies: string[];
}

/** One thing a test found; the box as shares of the picture. */
export interface ModelTestDetection {
  label: string;
  subLabel: string | null;
  score: number;
  x: number;
  y: number;
  width: number;
  height: number;
}

export interface ModelTest {
  detections: ModelTestDetection[];
  inferenceMs: number;
  device: string;
}

export interface IntelligenceStatus {
  running: boolean;
  siteId: string;
  device: 'cuda' | 'openvino-gpu' | 'openvino-cpu' | 'cpu' | 'fake' | null;
  model: string | null;
  modelVersion: string | null;
  modelLoaded: boolean;
  /** Every registry entry; licence and training data are shown for the record. */
  models: {
    name: string;
    version: string;
    family: string;
    licence: string;
    trainingData: string;
    refused: string | null;
  }[];
  /** A share from 0 to 1; null when not reported. */
  gpuBusy: number | null;
  gpuMemoryBytes: number | null; // displayed only
  capacityEstimate: number | null;
  wrongDetections: { count: number; bytes: number };
  cameras: {
    camera: string;
    enabled: boolean;
    /** detection.wake: ['always'], or a set of motion, camera_events and sound. */
    wake: ('always' | 'motion' | 'camera_events' | 'sound')[];
    decodeMsPerFrame: number | null;
    inferenceMs: number | null;
    decodedFps: number | null;
    rateInForce: number | null;
    shedFramesHour: number | null;
    feed: string | null;
    ptzAway: boolean;
    note: string | null; // e.g. "Detection needs an Analysis-tier box"
    /** The AI host's advice: this camera's decoding costs a large share of the box; lower its sub stream to 5-10 fps. */
    lowerSubFpsAdvised: boolean;
  }[];
}

// ---------- System metrics ----------

/** How far back the System page looks: the server keeps 5-second points for 1h, minutes for 6h and 24h, five minutes for 7d. */
export type MetricsRange = '1h' | '6h' | '24h' | '7d';

export interface MetricsVerdict {
  state: 'ok' | 'warning' | 'problem';
  sentence: string;
  evidence: string | null;
  /** The cameras the verdict concerns. */
  cameraIds: string[];
}

/** One figure over time: the point at index i is at startUnixMs + i * stepMs; null is a point not read. */
export interface MetricsSeries {
  /** `cpu.recording`, `mem.used`, `cam.<cameraId>.written` and so on (the server's SeriesKey). */
  key: string;
  startUnixMs: number;
  stepMs: number;
  values: (number | null)[];
}

export interface StreamFigures {
  role: string;
  inBitsPerSecond: number | null;
  receivedFps: number | null;
  writtenFps: number | null;
  lostPercent: number | null;
}

/** One camera now; null is not measured yet. */
export interface CameraFigures {
  id: string;
  name: string;
  inBitsPerSecond: number | null;
  receivedFps: number | null;
  writtenFps: number | null;
  /** Frames recording dropped, 0 to 100. */
  lostPercent: number | null;
  /** `disk too slow`, `write queue too small` or `writer stopped`. */
  lostCause: string | null;
  decodedFps: number | null;
  analysedFps: number | null;
  detectMs: number | null;
  decodeMs: number | null;
  decodePath: string | null;
  /** The share of the last hour's asked-for frames the detector skipped, 0 to 100. */
  skippedPercent: number | null;
  detecting: boolean;
  streams: StreamFigures[];
  /** The tracker's shadow confirm rule (confirm at the second hit, counted, never applied): running totals since the camera's analysis started. */
  shadowEarlyTotal: number | null;
  shadowRescuedTotal: number | null;
  /** The same as tracks a minute over the last sample. */
  shadowEarlyPerMinute: number | null;
  shadowRescuedPerMinute: number | null;
}

export interface CodecFigures {
  /** `h264`, `h265` or `av1`. */
  codec: string;
  records: boolean;
  /** `hardware`, `software` or null (not measured yet). */
  boxDecodes: string | null;
}

export interface SystemHardware {
  processor: string | null;
  cores: number | null;
  /** The CPUs the container may use; null is no limit. */
  cpuLimit: number | null;
  memoryBytes: number | null;
  swapBytes: number | null;
  diskBytes: number | null;
  /** How far back the oldest footage goes. */
  daysKept: number | null;
  linkBitsPerSecond: number | null;
  upSinceUnixMs: number | null;
  detectionDevice: string | null;
  gpuForDetectionUnused: boolean | null;
  gpuName: string | null;
  /** A share from 0 to 1. */
  gpuBusy: number | null;
  gpuMemoryBytes: number | null;
  codecs: CodecFigures[];
}

export interface SystemMetrics {
  nowUnixMs: number;
  recording: MetricsVerdict;
  detection: MetricsVerdict;
  hardware: SystemHardware;
  cameras: CameraFigures[];
  series: MetricsSeries[];
  /** The version the server runs, `X.Y.Z[-prerelease][+commit]` (SemVer; `0.0.0-dev` when built without one). */
  version: string;
}

// ---------- AI load (2026-11-15) ----------

/** A row's state now: working now, models in memory with no work, nothing loaded, cut off, or a job that does not return. */
export type AiLoadState = 'active' | 'loaded' | 'idle' | 'failed' | 'stuck';

/**
 * One camera's share of the detector's work now; null is not measured yet. The gaps (ms, between analysed frames while awake) and the
 * lookback frames per motion wake are those since the last sample: null when there were none.
 */
export interface AiLoadCamera {
  id: string;
  name: string;
  analysedPerSecond: number | null;
  skippedBusyPerMinute: number | null;
  skippedRatePerMinute: number | null;
  frameGapMsP50: number | null;
  frameGapMsP95: number | null;
  frameGapMsMax: number | null;
  lookbackFramesPerWake: number | null;
  /** Shadow of confirming a track at hit 2 (min_score + 0.1), counted, never applied: tracks a minute confirmed sooner, mean ms sooner, tracks a minute added. */
  shadowEarlyPerMinute: number | null;
  shadowEarlyMs: number | null;
  shadowRescuedPerMinute: number | null;
  /** The two counts as running totals since the camera's analysis started; lower after a restart. */
  shadowEarlyTotal: number | null;
  shadowRescuedTotal: number | null;
}

/** One of a module's own figures, declared in its manifest. `label` is a key of the module's text catalog (namespace: the module id). */
export interface AiLoadFigure {
  id: string;
  label: string;
  /** `per_second`, `ms`, `percent`, `bytes` or `count`. */
  unit: string;
  /** `gauge` (its value now) or `counter` (shown as its rate a second). */
  kind: string;
  value: number | null;
}

/**
 * One row of the AI load: the detector or a module. CPU and accelerator in seconds of work a minute; the rate in `rateUnit` a
 * second; skipped (the detector's frames, a module's refused jobs) and errors a minute; job times in ms. Null is not measured yet;
 * a null `state` is an AI host that does not answer.
 */
export interface AiLoadSource {
  id: string;
  /** `detector` or `module`. */
  kind: string;
  name: string;
  state: AiLoadState | null;
  stuckSinceUnixMs: number | null;
  cpuSecondsPerMinute: number | null;
  acceleratorSecondsPerMinute: number | null;
  memoryBytes: number | null;
  ratePerSecond: number | null;
  /** `frames` or `jobs`. */
  rateUnit: string;
  skippedPerMinute: number | null;
  skippedBusyPerMinute: number | null;
  skippedRatePerMinute: number | null;
  errorsPerMinute: number | null;
  queue: number | null;
  jobMsP50: number | null;
  jobMsP95: number | null;
  restarts: number | null;
  /** Its live load of the last 10 minutes is far over its usual (the health alarm says so too). */
  overUsual: boolean;
  /** CPU and accelerator seconds a minute over the last 24 h: the point at i is at sparkStartUnixMs + i * sparkStepMs. */
  sparkStartUnixMs: number;
  sparkStepMs: number;
  spark: (number | null)[];
  figures: AiLoadFigure[];
  cameras: AiLoadCamera[];
  /**
   * A module's only: of its CPU and accelerator, the seconds a minute of work asked for on old footage (catch-up, re-index,
   * measure). `overUsual` leaves it out. Absent from an older server.
   */
  backgroundSecondsPerMinute?: number | null;
}

/**
 * The second look at skipped moments (`detection.recheck_skipped`) on the System page: what waits,
 * what came of it since `countsSinceUnixMs` (null: counted before the box dated its counts), and
 * whether it falls behind over the last `behindHours` hours (`grewBy` more moments wait than then,
 * null when not measured then; `dropped` let go because too many waited).
 */
export interface AiLoadRecheck {
  waiting: number;
  waitingSeconds: number;
  oldestUnixMs: number | null;
  looked: number;
  found: number;
  footageGone: number;
  tooMany: number;
  failed: number;
  countsSinceUnixMs: number | null;
  behind: boolean;
  grewBy: number | null;
  dropped: number;
  behindHours: number;
}

export interface AiLoad {
  nowUnixMs: number;
  sources: AiLoadSource[];
  /** Null while no camera has the second look on; absent from an older box. */
  recheck?: AiLoadRecheck | null;
}

// ---------- Search, footage days and the still ----------

export const SEARCH_MAX_CAMERAS = 64;
export const SEARCH_MAX_TYPES = 64;
export const SEARCH_MAX_LIMIT = 200;
export const SEARCH_DEFAULT_LIMIT = 50;
export const SEARCH_COUNT_CAP = 1000;
/** `<source>.<kind>`; the first dot splits it (a source never holds one). */
export type EventType = string;
export interface EventSearchQuery {
  from?: string;
  to?: string;
  cameras?: string[];
  sources?: string[];
  types?: EventType[];
  before?: string;
  limit?: number;
  /** A saved filter's id: the events must also pass it. 404 when the user may not use it. */
  filter?: string;
  /** "Every day from 20:00 to 02:30" on the box's clock (`HH:mm`, both or neither); a `to` before the `from` crosses midnight. */
  timeOfDayFrom?: string;
  timeOfDayTo?: string;
  /**
   * Add-only: a module's read text (`?` one character, `*` any run; similar characters
   * alike, and without a wildcard one character off too), the filter's `text_match` condition. 422
   * at `text` while no module that adds it is on.
   */
  text?: string;
  /**
   * Add-only (2026-11-17): with a `text` of four characters or more, also the events whose read is
   * one character off a part of it. Off: the text itself, a part of it, and the whole plate one off.
   */
  near?: boolean;
  /** Add-only: the ids of a module's lists a read is on, any of them (`list_match`). */
  lists?: string[];
  /**
   * Add-only: people by id (`person=`), a face that named any of them, the filter's
   * `identity_match`; only on cameras whose faces the user may see. 403 without the faces feature at
   * view; 422 at `person` for a person the user is not shown, as for none.
   */
  people?: string[];
  /** Add-only: a face that named no one (`unknownFaces=true`, `unknown_face`); with `people`, either. */
  unknownFaces?: boolean;
}
export const FOOTAGE_STATES = ['available', 'expired', 'not-allowed', 'unknown'] as const;
export type FootageState = (typeof FOOTAGE_STATES)[number];
export const EVENT_TIME_SOURCES = ['camera', 'arrival'] as const;
export interface EventDetails {
  rule: string | null;
  objectClass: string | null;
  confidence: number | null;
  timeSource: 'camera' | 'arrival' | null;
  /**
   * Add-only: the tracked object the event is about (a module's read event names its
   * track), so a module can show what it read of it. Absent for none and from an older box.
   */
  objectId?: string | null;
  /**
   * Add-only: the object whose best frame is kept (`bestFrameUrl`), to stand in for footage that is
   * not there. Absent when none is kept, and for a camera whose recordings the viewer may not see.
   */
  keptPictureOf?: string | null;
  /**
   * Add-only: true when the box found this on a second look at moments its detector was too busy
   * for (`detection.recheck_skipped`). Absent otherwise and from an older box.
   */
  foundLater?: boolean;
  /**
   * True when its object was seen while its PTZ camera was turned away from home (or where it
   * pointed was not known) and the filter it is listed under let a zone stand for the whole picture
   * (from its feed row; the search route never sends it). Absent otherwise.
   */
  ptzAway?: boolean;
}
export interface EventHit {
  event: BoxEventModel;
  details: EventDetails;
  footage: FootageState;
  /** The camera's effective pre-roll and post-roll in ms: the clip window round the event. Absent for no camera. */
  preRollMs?: number;
  postRollMs?: number;
  /**
   * Search's Alerts, read from the feed: a critical alert, which heads the list under "Critical"
   * as it does in the feed. The search route never sends it.
   */
  urgency?: RuleUrgency;
  /**
   * The feed's row a result was read from (Alerts, Detections, a view): its rule's actions ("Why
   * is this here?", mute, edit) need it. The search route never sends it.
   */
  feedRow?: FeedRow;
}
export interface EventSearchResponse {
  items: EventHit[];
  /** The id to pass as `before` for the next page; absent at the end. */
  next?: string;
  /** On the first page only (no `before`). */
  total?: { count: number; more: boolean };
}

export const FOOTAGE_DAYS_MAX = 31;
export interface FootageDayStream {
  role: StreamRole;
  recordedMs: number;
  holes: number;
  droppedMs: number;
  first: string | null;
  last: string | null;
}
export interface FootageDay {
  /** `YYYY-MM-DD` in `zone`. */
  date: string;
  start: string;
  end: string;
  /** One entry per stream role, also for a role with no footage that day. */
  streams: FootageDayStream[];
}
export interface FootageDays {
  zone: string;
  days: FootageDay[];
}

export type RouteKey = keyof ApiRoutes;

/** Every key of `ApiRoutes` as a value, for the mock's router and for the contract test. */
const PHASE_1_ROUTES = [
  'GET session',
  'POST setup',
  'POST session',
  'DELETE session',
  'GET devices',
  'DELETE devices/{id}',
  'PATCH devices/{id}',
  'PUT devices/{id}/login',
  'GET devices/{id}/streams/{role}/stats',
  'GET devices/{id}/streams/{role}/encoder',
  'PUT devices/{id}/streams/{role}/encoder',
  'DELETE devices/{id}/streams/{role}/encoder/by-hand',
  'GET adoptions/{id}/streams/{role}/encoder',
  'PUT adoptions/{id}/streams/{role}/encoder',
  'POST devices/{id}/certificate',
  'GET devices/{id}/coverage',
  'GET devices/{id}/segments',
  'GET devices/{id}/footage/next',
  'GET devices/{id}/footage/previous',
  'GET devices/{id}/footage/extent',
  'GET discovery/cameras',
  'POST discovery/probe',
  'POST discovery/cameras/{cameraId}/certificate',
  'GET discovery/networks',
  'POST discovery/scan',
  'GET discovery/scan',
  'DELETE discovery/scan',
  'POST adoptions',
  'POST adoptions/manual',
  'PUT adoptions/{id}/roles',
  'POST adoptions/{id}/test',
  'POST adoptions/{id}/confirm',
  'DELETE adoptions/{id}',
  'GET settings',
  'PATCH settings',
  'GET devices/{id}/settings',
  'PATCH devices/{id}/settings',
  'GET health',
  'GET health/ready',
  'GET deleted-cameras',
  'GET deleted-cameras/{id}/footage',
  'DELETE deleted-cameras/{id}/footage',
  'GET devices/{id}/ptz/capabilities',
  'POST devices/{id}/ptz/move',
  'POST devices/{id}/ptz/stop',
  'POST devices/{id}/ptz/center',
  'POST devices/{id}/ptz/zoom',
  'POST devices/{id}/ptz/nudge',
  'GET devices/{id}/ptz/presets',
  'POST devices/{id}/ptz/presets',
  'PATCH devices/{id}/ptz/presets/{key}',
  'DELETE devices/{id}/ptz/presets/{key}',
  'POST devices/{id}/ptz/presets/{key}/go',
  'POST devices/{id}/ptz/presets/{key}/rewrite',
  'POST devices/{id}/ptz/home/go',
  'POST devices/{id}/ptz/home/set',
  'POST devices/{id}/ptz/self-test',
  'POST devices/{id}/ptz/calibration/start',
  'POST devices/{id}/ptz/calibration/step',
  'POST devices/{id}/ptz/calibration/point',
  'POST devices/{id}/ptz/calibration/end',
  'POST devices/{id}/ptz/response/measure',
  'POST devices/{id}/ptz/steps/reset',
] as const satisfies readonly RouteKey[];

/** The routes for following a target with a PTZ camera (its socket is a media route, below). */
export const PHASE_1K_ROUTES = [
  'POST devices/{id}/ptz/follow',
  'POST devices/{id}/ptz/follow/stop',
  'GET devices/{id}/ptz/follow',
] as const satisfies readonly RouteKey[];

// ---------- Home and Away ----------

/** The built-in modes. A mode is an id on the wire; its name is the app's words. */
export const MODE_IDS = ['home', 'away'] as const;
export type ModeId = (typeof MODE_IDS)[number];
/** The schedule has one mode per hour of the week, Monday 00:00 first, on the server's clock. */
export const MODE_SCHEDULE_HOURS = 168;
/**
 * Why the active mode is active: the schedule, a switch until the schedule changes (`until`), a
 * switch until someone changes it, or a switch with no scheduled change ahead.
 */
export const MODE_REASONS = [
  'schedule',
  'manual_until',
  'manual_held',
  'manual_no_scheduled_change',
] as const;
export type ModeReason = (typeof MODE_REASONS)[number];
/** How long a switch holds: until the schedule changes, or until someone changes it. */
export type ModeHold = 'schedule' | 'indefinite';
export interface ModeActor {
  kind: 'user' | 'token' | 'module';
  id: string;
  name: string;
}
/** `GET modes`: the active mode and why, the modes, the schedule, the switch while it decides, and the next scheduled change. */
export interface ModesView {
  active: { mode: string; reason: ModeReason; until: string | null };
  modes: { id: string; builtIn: boolean }[];
  /** 168 mode ids, or null: no schedule, Home all week. */
  schedule: string[] | null;
  manual: { mode: string; setAt: string; hold: ModeHold; by: ModeActor | null } | null;
  nextChange: string | null;
}

/** The settings that vary by mode: `autotrack.enabled` alone, read by automatic follows. */
export const MODE_SETTING_PATHS = ['autotrack.enabled'] as const;
export type ModeSettingPath = (typeof MODE_SETTING_PATHS)[number];
/** A mode's own values, by path: only those the mode sets. A path left out is as without a mode. */
export type ModeSettingValues = Partial<Record<ModeSettingPath, boolean>>;
/** `GET settings/modes/{modeId}`: a mode's own values. */
export interface ModeSettingsView {
  mode: string;
  values: ModeSettingValues;
}

/**
 * `POST modes/suggested`: where the perimeter is, as the filter editor's places: cameras on their
 * whole picture, and cameras in some of their zones (camera id → zone ids). One at least.
 */
export interface SuggestedSetupPick {
  whole: string[];
  zoned: Record<string, string[]>;
}
/** The suggested filters, Perimeter at night then Any person; `already` when both were there and nothing was made. */
export interface SuggestedSetupResult {
  filterIds: string[];
  already: boolean;
}

export interface ApiRoutes {
  /** Any signed-in user, or an access token that may see the mode. */
  'GET modes': Route<undefined, ModesView>;
  /** Admins (403). 404 for a mode that is not there. */
  'GET settings/modes/{modeId}': Route<undefined, ModeSettingsView>;
  /** Admins (403). Replaces the mode's values; a path left out is no longer set. 422 at a path that does not vary by mode, or a value that is not one. */
  'PUT settings/modes/{modeId}': Route<{ values: ModeSettingValues }, ModeSettingsView>;
  /** Needs `switchMode` (403). The server stamps the time. 422 at `mode` or `hold`. */
  'PUT modes/active': Route<{ mode: string; hold: ModeHold }, ModesView>;
  /** Back to the schedule. Needs `switchMode` (403). */
  'DELETE modes/active': Route<undefined, ModesView>;
  /** Admins (403). 168 known mode ids, or null for no schedule; 422 at `hours`. */
  'PUT modes/schedule': Route<{ hours: string[] | null }, ModesView>;
  /**
   * Admins (403). Set up as suggested: makes what is missing of Perimeter at night and Any person,
   * subscribes the caller, and sets automatic autotrack per mode where unset. 422 when nothing is
   * picked, or a camera or zone is not there.
   */
  'POST modes/suggested': Route<SuggestedSetupPick, SuggestedSetupResult>;
}

/** The routes of Home and Away. */
export const MODES_ROUTES = [
  'GET modes',
  'PUT modes/active',
  'DELETE modes/active',
  'PUT modes/schedule',
  'GET settings/modes/{modeId}',
  'PUT settings/modes/{modeId}',
  'POST modes/suggested',
] as const satisfies readonly RouteKey[];

// ---------- Access tokens ----------

/** What an access token may do, in the order it is listed. Pictures and names need `read`, switching the mode needs seeing it. */
export const ACCESS_RIGHTS = ['read', 'images', 'names', 'see_mode', 'switch_mode'] as const;
export type AccessRight = (typeof ACCESS_RIGHTS)[number];

/** An access token as it is listed: never its key. */
export interface AccessToken {
  id: string;
  name: string;
  rights: AccessRight[];
  /** The cameras it reads; null for all of them, later ones too, and for a token without `read`. */
  cameras: string[] | null;
  /** The name of the admin who made it, as it was then. */
  createdBy: string;
  /** Their id. */
  createdById: string;
  /** False while they are disabled: every request with it is refused until they are enabled again. */
  makerActive: boolean;
  created: string;
  /** When it stops working; null for never. */
  expires: string | null;
  /** To the minute; null before its first use. */
  lastUsed: string | null;
  /** The token made to take its place; null while none was, and again once this one is given another end. */
  replacedBy: string | null;
  /** The last right it asked for and does not have, since the server started; null for none. */
  refused: { right: AccessRight; at: string } | null;
}

/** A token just made and its key: the one answer that holds the key. */
export interface AccessTokenCreated {
  token: AccessToken;
  key: string;
}

/** How long a token works: 30 or 365 days from now, or null for no end. */
export type AccessTokenDays = 30 | 365 | null;

/** A new token. `cameras` null is all of them, and `expiresInDays` null is no end: both are always sent. */
export interface AccessTokenRequest {
  name: string;
  rights: AccessRight[];
  cameras: string[] | null;
  expiresInDays: AccessTokenDays;
}

/** When the token that is replaced stops. */
export type OldTokenStops = 'now' | 'in24Hours';

/** The longest name of an access token, in characters. */
export const ACCESS_TOKEN_NAME_MAX = 60;

export interface ApiRoutes {
  /** Admins (403), as every route here. The tokens, oldest first, without their keys. */
  'GET access-tokens': Route<undefined, { items: AccessToken[] }>;
  /** Makes a token (201) and answers its key, once. 422 at `name`, `rights` or `cameras`. */
  'POST access-tokens': Route<AccessTokenRequest, AccessTokenCreated>;
  /** Gives a token another end, counted from now. 404 for none. */
  'PUT access-tokens/{tokenId}/expiry': Route<{ expiresInDays: AccessTokenDays }, AccessToken>;
  /** Makes a token in the place of another (201). The old one stops now, or in 24 hours at the latest and is marked (old). */
  'POST access-tokens/{tokenId}/replacement': Route<
    AccessTokenRequest & { oldStops: OldTokenStops },
    AccessTokenCreated
  >;
  /** Revokes a token (204). 404 for none. */
  'DELETE access-tokens/{tokenId}': Route<undefined, undefined>;
}

/** The routes of the access tokens. */
export const ACCESS_TOKENS_ROUTES = [
  'GET access-tokens',
  'POST access-tokens',
  'PUT access-tokens/{tokenId}/expiry',
  'POST access-tokens/{tokenId}/replacement',
  'DELETE access-tokens/{tokenId}',
] as const satisfies readonly RouteKey[];

/** The routes of people, events, audit, notifications, cases, network and time. */
export const PHASE_1B_ROUTES = [
  'PUT session/password',
  'GET users',
  'GET users/features',
  'POST users',
  'PATCH users/{userId}',
  'DELETE users/{userId}',
  'POST users/{userId}/invite',
  'PUT users/{userId}/password',
  'POST invites/inspect',
  'POST invites/accept',
  'GET events',
  'GET events/kinds',
  'GET events/counted',
  // System, Health (recording health PR 3): the open problems and dismissing a warning, over the event log.
  'GET health/problems',
  'POST health/problems/{eventId}/dismiss',
  'GET logs/audit',
  'GET notifications/rules',
  'PUT notifications/rules',
  'POST notifications/test',
  'GET notifications/push/key',
  'GET notifications/push/subscriptions',
  'POST notifications/push/subscriptions',
  'DELETE notifications/push/subscriptions/{subscriptionId}',
  'PATCH notifications/push/subscriptions/{subscriptionId}',
  'POST notifications/push/subscriptions/{subscriptionId}/test',
  'GET notifications/delivery',
  'PUT notifications/delivery',
  'PUT notifications/email',
  'GET users/{userId}/delivery',
  'GET me/preferences',
  'PUT me/preferences',
  'GET notifications/mail',
  'PUT notifications/mail',
  'DELETE notifications/mail',
  'GET cases',
  'POST cases',
  'GET cases/{caseId}',
  'PATCH cases/{caseId}',
  'DELETE cases/{caseId}',
  'POST cases/{caseId}/clips',
  'PATCH cases/{caseId}/clips/{clipId}',
  'DELETE cases/{caseId}/clips/{clipId}',
  'POST cases/{caseId}/shares',
  'DELETE cases/{caseId}/shares/{shareId}',
  'GET shared',
  'GET shared/clips/{clipId}/segments',
  'POST shared/download',
  'GET network',
  'POST network/check',
  'GET time',
  'GET updates',
  'POST updates/check',
  'POST updates/install',
  'GET devices/{id}/clock',
  'POST devices/{id}/clock/sync',
  'GET devices/{id}/events',
  'GET devices/{id}/health',
] as const satisfies readonly RouteKey[];

/** The routes of search and footage days (the still is a media route, below). */
export const PHASE_1C_ROUTES = [
  'GET search/events',
  'GET search/events/{id}',
  'GET devices/{id}/footage/days',
] as const satisfies readonly RouteKey[];

/** The routes of zones, the review feed, intelligence and alert rules (the best frame and the snapshot are media routes, below). */
export const PHASE_1D_ROUTES = [
  'GET devices/{id}/zones',
  'GET devices/{id}/privacy-masks',
  'PUT devices/{id}/zones',
  'DELETE intelligence/wrong-detections',
  'GET intelligence',
  'GET intelligence/models',
  'POST intelligence/models/{name}/download',
  'DELETE intelligence/models/{name}/download',
  'POST intelligence/models/{name}/link',
  'GET intelligence/models/{name}/link',
  'DELETE intelligence/models/{name}/link',
  'PUT intelligence/models/{name}',
  'POST intelligence/models/{name}/confirm',
  'DELETE intelligence/models/{name}',
  'POST intelligence/models/{name}/test',
  'GET alert-rules',
  'POST alert-rules',
  'PUT alert-rules/{id}',
  'DELETE alert-rules/{id}',
  'PUT alert-rules/order',
  'POST alert-rules/preview',
  'GET alert-rules/{id}/summary',
  'PUT alert-rules/{id}/mute',
  'DELETE alert-rules/{id}/mute',
  'GET feed',
  'GET feed/unreviewed-count',
  'POST feed/reviewed',
  'PUT feed/{alertId}/reviewed',
  'DELETE feed/{alertId}/reviewed',
  'POST feed/{alertId}/false-alarm',
  'DELETE feed/{alertId}/false-alarm',
  'GET feed/{alertId}/why',
  'GET feed-views',
  'POST feed-views',
  'PUT feed-views/{id}',
  'DELETE feed-views/{id}',
  'PUT feed-views/order',
] as const satisfies readonly RouteKey[];

/** The jurisdiction presets; the choice itself is a setting. */
export const PRIVACY_ROUTES = ['GET privacy/presets'] as const satisfies readonly RouteKey[];

/** The System page's route. */
export const SYSTEM_ROUTES = [
  'GET system/metrics',
  'GET system/codecs',
  'GET system/ai-load',
  'GET system/ai-load/series',
] as const satisfies readonly RouteKey[];

/** The routes of live view layouts. */
export const PHASE_1J_ROUTES = [
  'GET live-views',
  'POST live-views',
  'POST live-views/{viewId}/duplicate',
  'PUT live-views/{viewId}',
  'DELETE live-views/{viewId}',
  'PUT live-views/order',
] as const satisfies readonly RouteKey[];

/** The audio routes (the audio socket is a media route, below). */
export const PHASE_1E_ROUTES = [
  'GET devices/{id}/audio',
  'POST devices/{id}/audio/refresh',
  'GET devices/{id}/streams/{role}/audio-encoder',
  'PUT devices/{id}/streams/{role}/audio-encoder',
] as const satisfies readonly RouteKey[];

/** The routes of modules, the tier-2 queue, licence plates and re-index (the plate pictures are media routes, below). */
export const PHASE_1F_ROUTES = [
  'GET modules',
  'GET modules/{id}/data',
  'DELETE modules/{id}/data',
  'POST modules/{id}/models',
  'DELETE modules/{id}/models',
  'GET tier2/backlog',
  'GET plates/reads',
  'GET plates/lists',
  'GET {module}/{things}',
  'POST plates/lists',
  'PUT plates/lists/{id}',
  'DELETE plates/lists/{id}',
  'GET plates/lists/{id}/members',
  'POST plates/lists/{id}/members',
  'DELETE plates/lists/{id}/members/{identityId}',
  'GET plates/vehicles',
  'POST plates/vehicles',
  'PUT plates/vehicles/{id}',
  'DELETE plates/vehicles/{id}',
  'GET plates/static-places',
  'DELETE plates/static-places/{id}',
  'POST reindex',
  'GET reindex/{id}',
  'GET reindex',
  'POST reindex/{id}/cancel',
  'GET reindex/stale',
  'POST reindex/stale',
] as const satisfies readonly RouteKey[];

/** The face recognition routes (the face pictures are media routes, below). */
export const PHASE_1H_ROUTES = [
  'GET faces/sightings',
  'GET faces/lists',
  'POST faces/lists',
  'PUT faces/lists/{id}',
  'PUT faces/lists/{id}/cooldown',
  'DELETE faces/lists/{id}',
  'GET faces/lists/{id}/members',
  'POST faces/lists/{id}/members',
  'DELETE faces/lists/{id}/members/{identityId}',
  'GET faces/identities',
  'GET faces/seen',
  'POST faces/identities',
  'GET faces/identities/{id}',
  'PUT faces/identities/{id}',
  'DELETE faces/identities/{id}',
  'POST faces/identities/{id}/merge',
  'POST faces/identities/{id}/samples',
  'DELETE faces/identities/{id}/samples/{sampleId}',
  'GET faces/unknown-groups',
  'POST faces/unknown-groups/{id}/name',
  'GET faces/unknown-groups/{id}/sightings',
  'POST faces/unknown-groups/{id}/split',
  'POST faces/unknown-groups/{id}/samples',
  'POST faces/photos/check',
  'POST faces/photos/enrol',
  'POST faces/sightings/{id}/lists',
  'POST faces/sightings/{id}/not-person',
  'POST faces/sightings/{id}/move',
  'POST faces/sightings/{id}/verdict',
  'GET faces/calibration',
  'POST faces/calibration/accept',
] as const satisfies readonly RouteKey[];

/** The Smart search routes: its ranked answer and what it knows of objects and scenes. */
export const PHASE_1G_ROUTES = [
  'POST smart-search/search',
  'GET smart-search/objects/{id}',
  'GET smart-search/scenes/{id}',
  'GET smart-search/vocabulary',
] as const satisfies readonly RouteKey[];

// ---------- Filters (F5a) ----------
// One entity for the feed, Search, the timeline and notifications. A private filter is its owner's (at most
// FILTERS_PRIVATE_MAX); a public one is an admin's and belongs to the box. Subscriptions and rules are records on
// top. The old `alert-rules*` and `feed-views*` routes answer for one release, deprecated.

export const FILTER_VISIBILITIES = ['private', 'public'] as const;
export type FilterVisibility = (typeof FILTER_VISIBILITIES)[number];
export const FILTER_NAME_MAX = 60;
export const FILTERS_PRIVATE_MAX = 100;
/** Conditions in a filter at most, those in OR groups counted. */
export const FILTER_CONDITIONS_MAX = 32;
export const FILTER_CONDITIONS_VERSION = 1;
export const FILTER_ALL_EVENTS_ID = '00000000000000000000000000000001';
export const FILTER_DETECTIONS_ID = '00000000000000000000000000000002';
/** A system filter's `builtIn` starts with this: `system:<trigger>` (a notification's own filter; it has no place). */
export const FILTER_SYSTEM_PREFIX = 'system:';
/** 409: the filter has a rule of this kind already (one per filter and kind). */
export const PROBLEM_RULE_EXISTS = 'urn:bullseye:problem:rule-exists';
/** 409: the filter is still an alert rule or a feed view; for one release it is deleted there. */
export const PROBLEM_FILTER_IN_USE = 'urn:bullseye:problem:filter-in-use';
/** 409: a rule acts box-wide, so it goes on a public filter only. */
export const PROBLEM_RULES_PUBLIC_ONLY = 'urn:bullseye:problem:rules-public-only';
/** 409 (E2): an audience notifies others, so only a public filter has one; the web app shows the server's title. */
export const PROBLEM_AUDIENCE_PUBLIC_ONLY = 'urn:bullseye:problem:audience-public-only';
/** 429, with `Retry-After`: two filter previews are running already. */
export const PROBLEM_TOO_MANY_PREVIEWS = 'urn:bullseye:problem:too-many-previews';
/** 429, with `Retry-After`: a subscription's "Send a test" was asked for again too soon. */
export const PROBLEM_TOO_MANY_TESTS = 'urn:bullseye:problem:too-many-tests';

/** A zone by its id, or every zone of a name (any case). */
export interface FilterZonePick {
  id?: string;
  name?: string;
}
type FilterHours = { days?: WeekSchedule };
type FilterFactScore = { minScore?: number; leaveOut?: FilterZonePick[] };
/** One condition, as the server stores it (typed JSON; kinds are only ever added). */
/**
 * `hidden`, on a public filter read by someone who may not see every camera: how many entries the
 * condition holds that they may not see (cameras, or zones on those cameras), left out of its lists. An
 * include list emptied this way is never "any". An owner's own private filter is never cut.
 */
export type FilterCondition = FilterConditionBody & { hidden?: number };
type FilterConditionBody =
  | { kind: 'camera' | 'source' | 'kind'; include: string[]; leaveOut: string[] }
  | { kind: 'label'; include: string[]; leaveOut: string[]; minConfidence?: number }
  | {
      kind: 'zone';
      include: FilterZonePick[];
      leaveOut: FilterZonePick[];
      /**
       * While the camera is turned away from home: absent (the default) counts the whole picture of
       * the zones' own cameras; `false` stays silent. Since 2026-11-22 `true` reads as absent.
       */
      wholeFrameWhenPtzAway?: boolean;
    }
  | { kind: 'time'; days: WeekSchedule }
  // The mode the event started in (Home and Away): one mode id or more, never a leave-out list.
  // An event from before modes existed has no mode and matches no Mode condition.
  | { kind: 'mode'; include: string[] }
  | ({ kind: 'dwell'; zones: FilterZonePick[]; seconds: number } & FilterHours & FilterFactScore)
  | ({
      kind: 'moving';
      zones: FilterZonePick[];
      /** As the zone condition's: absent counts the whole picture while turned, `false` stays silent. */
      wholeFrameWhenPtzAway?: boolean;
    } & FilterHours &
      FilterFactScore)
  | ({ kind: 'first_step' } & FilterHours & FilterFactScore)
  | { kind: 'count'; zones: FilterZonePick[]; atLeast: number }
  | {
      kind: 'line';
      include: string[];
      leaveOut: string[];
      direction?: 'a_to_b' | 'b_to_a';
      source?: 'camera' | 'ours';
    }
  | { kind: 'counted' }
  | { kind: 'any_of'; groups: FilterCondition[][] }
  // A module's, accepted only while a module that adds it is on: a read on
  // any of its lists, and a read's text (`?` one character, `*` any run).
  | { kind: 'list_match'; lists: string[] }
  | { kind: 'text_match'; text: string }
  // A module's: a face that named one of these people (ids), or that named no one.
  | { kind: 'identity_match'; identities: string[] }
  | { kind: 'unknown_face' }
  // A module's, on its read of an object's look (one event per track), accepted only
  // while a module that adds it is on. Label and zone conditions in the same group bind to the
  // read's object. `attribute`: one of the vocabulary's values (`GET smart-search/vocabulary`) at
  // the camera's least confidence, or at `minConfidence` when higher (it only raises it).
  // `describes`: the object's best crop looks like `text` (1 to `SMART_SEARCH_TEXT_MAX`
  // characters) at the model's band for `strength`. A sentence the box has not read is refused on
  // save (422 at its `text`), and one no longer kept matches nothing: a saved filter never falls
  // back to its other conditions (that is only the ranked search's own `text`, `textNotRead`).
  | { kind: 'attribute'; attribute: string; values: string[]; minConfidence?: number }
  | { kind: 'describes'; text: string; strength: SmartSearchWord };
/** The conditions joined by AND; none is every event. */
export interface FilterConditions {
  version: number;
  all: FilterCondition[];
}
/**
 * A filter. `conditions` is null when this release cannot read them (it matches nothing); cameras the
 * reader may not see are left out of them and counted in `hiddenCameras`.
 */
export interface SavedFilter {
  id: string;
  name: string;
  visibility: FilterVisibility;
  builtIn: string | null; // 'all_events' | 'detections' | 'system:<trigger>'
  ownerUserId: string | null;
  createdBy: string | null;
  conditions: FilterConditions | null;
  revision: number; // raised on every change of the conditions
  created: string;
  updated: string;
  hiddenCameras: number;
  /**
   * F5b (add-only): a short note about how the filter came to be, null or absent for most. A feed view whose rule or urgency list was
   * dropped says so, e.g. "Rule limit removed: open the Front door filter instead." or "Critical limit removed: critical events have their own lane."
   */
  note?: string | null;
  /**
   * Add-only (2026-11-08): the group it is listed under for me: `system` (All events, Detections, the box's built-ins), `mine`,
   * `shared` (public), `other` (others' private, an admin's), or a group a module added. Absent from an older box.
   */
  group?: string;
  /**
   * Add-only: the module that made it (the id, `faces`), null for a person's or Bullseye's own. Its name and its end are
   * the module's, with the list it came with; what it lets through and whom it tells are set as on any filter.
   */
  module?: string | null;
  /** Add-only, in the list only: the level its notices go at, which a new subscription follows. */
  urgency?: NoticeLevel | null;
}
/** One group of the filter lists: drawn in `order`, then by `id`. */
export interface FilterListGroup {
  id: string;
  label: string;
  order: number;
  /** A module's group: the page its lists are on, where a filter of the group is renamed or deleted. */
  route?: string | null;
}
/** Mine: placed first in my order, then the rest (system filters last). `others`: an admin's view of other users' private filters. `groups` (add-only): every group, in order. */
export interface SavedFilterList {
  filters: SavedFilter[];
  others?: SavedFilter[];
  groups?: FilterListGroup[];
}
/** `visibility` left out: private on create, unchanged on update. `conditions` left out: every event on create, the stored ones on update (E2 review). */
export interface SavedFilterDraft {
  name: string;
  visibility?: FilterVisibility;
  conditions?: FilterConditions;
}
export interface FilterPlace {
  filterId: string;
  position: number;
  pinned: boolean;
  hidden: boolean;
}
export interface FilterPlacesDraft {
  places: { filterId: string; pinned?: boolean; hidden?: boolean }[];
}
export interface FilterPreviewRow {
  eventId: string;
  cameraId: string | null;
  at: string;
  source: string;
  kind: string;
  objectId: string | null;
  label: string | null;
  zones: string[];
  // When it ended (left out while it goes on, and by an older box), and the camera's effective
  // pre-roll and post-roll (left out for an event of no camera, and by an older box).
  end?: string;
  preRollMs?: number;
  postRollMs?: number;
}
/** "Would have matched `count` times in the last 24 h" (at least, when `capped`), and the newest rows. */
export interface FilterPreview {
  count: number;
  capped: boolean;
  rows: FilterPreviewRow[];
}
/** What re-checking one condition against a stored event says: a stateful one is counted at the time, never re-checked. */
export const EXPLAIN_STATES = ['matched', 'not_matched', 'counted_at_the_time'] as const;
export type ExplainState = (typeof EXPLAIN_STATES)[number];
/**
 * One condition of `filter.conditions.all` (at `index`) re-checked; a label's has the object's
 * score, a zone's the zones it entered. An `attribute`'s has the event's `value` of it, its
 * probability as `score` and its `word`; a `describes`'s the best `score` and its `word` (none
 * below good).
 */
export interface ExplainCondition {
  index: number;
  kind: string;
  state: ExplainState;
  score?: number;
  value?: string;
  word?: SmartSearchWord;
  zonesEntered?: string[];
}
/** A notice of the event from the notice log: mine, or (an admin) someone else's; `filterName` null when the filter is gone. */
export interface ExplainNotice {
  at: string;
  mine: boolean;
  userName: string;
  filterId: string;
  filterName: string | null;
  filterRevision: number;
  channel: string;
  level: NoticeLevel;
  result: string;
  /**
   * What the user's delivery settings did with it: one of `NOTICE_DELIVERIES`, or a value a newer
   * box added, which reads as "Not sent".
   */
  delivery: string;
  /** Why it was held back or reached no one, as the box decided it then. */
  reason?: ExplainReason;
}
/**
 * Why a notice was held back or reached no one: a code (`break`, `own_break`, `window`,
 * `hourly_cap`, `retry_dropped`, `channels_off`, `not_set_up`; a newer box may add more), when
 * the push that started a break or the window went (`since`), and the limit then in force: the
 * break or window in seconds, or the hourly cap in notices.
 */
export interface ExplainReason {
  code: string;
  since?: string;
  limit?: number;
}
/**
 * "Why is this here?" worked out when asked: the filter as I may read it, its
 * conditions re-checked against the stored event (`asItIsNow` when it changed after the event),
 * the event's notices I may read, its urgency in this filter and whether it keeps footage.
 */
export interface EventExplain {
  eventId: string;
  filter: SavedFilter;
  revision: number;
  asItIsNow: boolean;
  conditions: ExplainCondition[];
  notices: ExplainNotice[];
  urgency: RuleUrgency;
  keepsFootage: boolean;
}
export const NOTICE_LEVELS = ['normal', 'important', 'critical'] as const;
export type NoticeLevel = (typeof NOTICE_LEVELS)[number];
export const SUBSCRIPTION_CHANNELS = ['push', 'email'] as const;
export type SubscriptionChannel = (typeof SUBSCRIPTION_CHANNELS)[number];
export const SUBSCRIPTION_SET_BY = ['self', 'admin'] as const;
export const SUBSCRIPTION_POLICIES = ['may_leave', 'mandatory'] as const;
/** A break at most, in seconds (`notifications.break_time`'s range). */
export const SUBSCRIPTION_BREAK_MAX_S = 3600;
/**
 * One user's "notify me about this filter". `breakSeconds` null: the camera's break. `quietHours` is
 * deprecated (the user's `DeliverySettings` hold them): kept readable for one release, never sent.
 */
export interface FilterSubscription {
  id: string;
  userId: string;
  filterId: string;
  channels: SubscriptionChannel[];
  level: NoticeLevel;
  breakSeconds: number | null;
  quietHours: WeekSchedule | null;
  setBy: (typeof SUBSCRIPTION_SET_BY)[number];
  setByUserId: string | null;
  policy: (typeof SUBSCRIPTION_POLICIES)[number];
  pausedUntil: string | null;
  mayLeave: boolean;
  /**
   * True: it goes by the channels my Settings give its level (`channels` is that as at its last
   * save). False: `channels` are its own, a visible override.
   */
  followsLevel: boolean;
  /**
   * My nudge of the filter's urgency: 0 follows it, 1 one level louder, -1 one level
   * quieter (±2 only as the migration kept a level). `level` is the level it goes at: `urgency`
   * moved by it.
   */
  nudge: number;
  /**
   * The nudge keeps a level from before (the migration's, an older app's): it goes as that level
   * went. False: my own; a quieter one under a critical filter keeps the critical guarantee.
   */
  nudgeKept?: boolean;
  /** The filter's urgency now. */
  urgency: NoticeLevel;
}
export interface MyFilterSubscription {
  subscription: FilterSubscription | null;
  /** The filter's urgency now, which a new subscription follows. */
  urgency: NoticeLevel;
}
export interface FilterSubscriptionDraft {
  /** Null: follow the level's channels in Settings; a list: this filter's own (at least one). */
  channels: SubscriptionChannel[] | null;
  /** My nudge of the filter's urgency: -1, 0 or 1 (a stored ±2 goes back as it came). */
  nudge?: number;
  /** An older app's level: the box takes it as the nudge that keeps it. */
  level?: NoticeLevel;
  breakSeconds?: number | null;
  quietHours?: WeekSchedule | null;
  pausedUntil?: string | null;
}
/** An admin's subscription for a user; no route sets `mandatory`. */
export interface AdminSubscriptionDraft {
  userId: string;
  filterId: string;
  channels: SubscriptionChannel[] | null;
  nudge?: number;
  level?: NoticeLevel;
  breakSeconds?: number | null;
  quietHours?: WeekSchedule | null;
  policy?: 'may_leave';
}
/**
 * A public filter's audience: `everyone`, people added later included, given the
 * admin's subscription at these channels and level; or `chosen`, the subscriptions as they stand.
 */
export interface FilterAudience {
  audience: 'everyone' | 'chosen';
  channels: SubscriptionChannel[] | null;
  level: NoticeLevel | null;
}
export type FilterAudienceDraft =
  | { audience: 'everyone'; channels: SubscriptionChannel[] | null; level?: NoticeLevel }
  | { audience: 'chosen' };
/** The urgency rule (normal, important, critical; normal is no rule), keep footage, and a PTZ camera's follow. */
export const FILTER_RULE_KINDS = ['urgency', 'keep_footage', 'ptz_autotrack'] as const;
export type FilterRuleKind = (typeof FILTER_RULE_KINDS)[number];
/** An admin's rule on a filter. `params` null: a kind or version this release keeps and does not act on. */
export interface FilterRule {
  id: string;
  filterId: string;
  kind: string;
  params: Record<string, unknown> | null;
  on: boolean;
  offUntil: string | null;
  madeByUserId: string | null; // null: the migration ("System")
  created: string;
  updated: string;
}
export interface FilterRuleDraft {
  kind: FilterRuleKind;
  /** `camera_id`: a `ptz_autotrack` rule's PTZ camera, one the filter covers. */
  params?: { level?: NoticeLevel; camera_id?: string };
}
/** `offUntil` left out ends an off-until. */
export interface FilterRuleChange {
  params?: { level?: NoticeLevel; camera_id?: string };
  on?: boolean;
  offUntil?: string | null;
}
/** One listed filter in `GET filters/summary` (E2 review): its rules (the list's badges), the bell, and its count in the last 24 h. */
export interface FilterSummary {
  filterId: string;
  /** Null for a filter whose events I may not read (the feed refuses it too). */
  count: number | null;
  /** Past `FILTER_SUMMARY_COUNT_CAP`: "999+". */
  capped: boolean;
  notifiesMe: boolean;
  /** Its audience is everyone, people added later included (the list's people mark). */
  notifiesEveryone: boolean;
  rules: FilterRuleBadge[];
}
/** What the list's badges need of one rule, for any reader: never its params, maker or times (rules are read whole by admins only). */
export interface FilterRuleBadge {
  kind: string;
  on: boolean;
  offUntil: string | null;
  /** An urgency's level; null for other kinds. */
  level: string | null;
}
export const FILTER_SUMMARY_MAX = 40;
export const FILTER_SUMMARY_COUNT_CAP = 999;
export interface NoticeLogRow {
  id: string;
  at: string;
  userId: string;
  subscriptionId: string;
  filterId: string;
  filterRevision: number;
  eventId: string;
  phase: string;
  trigger: string;
  channel: string;
  level: NoticeLevel;
  result: string; // sending | sent | pending | failed | skipped
  /** What the user's delivery settings did with it: held and paused were not sent. */
  delivery: NoticeDelivery;
}
export const NOTICE_DELIVERIES = ['sent', 'silent', 'held', 'paused', 'no_channel'] as const;
export type NoticeDelivery = (typeof NOTICE_DELIVERIES)[number];
/** Newest first; `next` is the id to give as `before`. */
export interface NoticeLogPage {
  items: NoticeLogRow[];
  next?: string;
}
export const NOTICE_LOG_MAX_LIMIT = 200;

export interface ApiRoutes {
  /** Mine and the box's, and for an admin the others' private ones apart. */
  'GET filters': Route<undefined, SavedFilterList>;
  /** 201. Public: admins only (403). 422 at `name` (taken, or `FILTERS_PRIVATE_MAX` reached, with the count), `visibility`, `conditions…`. */
  'POST filters': Route<SavedFilterDraft, SavedFilter>;
  /** My places, in my order. */
  'GET filters/places': Route<undefined, FilterPlace[]>;
  /** My places as given, in that order; a filter left out loses its place. 422. */
  'PUT filters/places': Route<FilterPlacesDraft, FilterPlace[]>;
  /** One I may use (an admin: any). 404. */
  'GET filters/{id}': Route<undefined, SavedFilter>;
  /** Its owner (private) or an admin (public). 403; 404; 409 a built-in; 422 as POST, and `visibility` public to private. */
  'PUT filters/{id}': Route<SavedFilterDraft, SavedFilter>;
  /** 204. 403; 404; 409 a built-in. */
  'DELETE filters/{id}': Route<undefined, undefined>;
  /** "Would have matched N times in the last 24 h", on cameras I see. 404. */
  'GET filters/{id}/preview': Route<undefined, FilterPreview>;
  /** The editor's draft, before a save: the same window, cap and rows, on cameras I see. 422 at `conditions…`. */
  'POST filters/preview': Route<{ conditions?: FilterConditions }, FilterPreview>;
  /** My subscription to it, or null. 404. */
  'GET filters/{id}/subscription': Route<undefined, MyFilterSubscription>;
  /** Made or changed; one per user and filter. 404; 422. */
  'PUT filters/{id}/subscription': Route<FilterSubscriptionDraft, FilterSubscription>;
  /** 204. 403 when an admin set it and it may not be left; 404. */
  'DELETE filters/{id}/subscription': Route<undefined, undefined>;
  /** Admins. Query `user`, `filter`. */
  'GET subscriptions': Route<undefined, FilterSubscription[]>;
  /** Every subscription of mine, on filters I may use (E2 review). */
  'GET subscriptions/mine': Route<undefined, FilterSubscription[]>;
  /** My listed filters (at most `FILTER_SUMMARY_MAX`): rules, the bell, the 24 h count. 429 when previews are busy. */
  'GET filters/summary': Route<undefined, FilterSummary[]>;
  /** Query `camera`: the filters I may use that can notify about it, as the dispatcher reads them. 404 out of my scope. */
  'GET filters/notifying': Route<undefined, CameraFilters>;
  /** Admins: made or changed for a user (audited). 404; 422 (`policy` mandatory). */
  'POST subscriptions': Route<AdminSubscriptionDraft, FilterSubscription>;
  /** Admins. 204; 404. */
  'DELETE subscriptions/{id}': Route<undefined, undefined>;
  /** Admins: a public filter's audience. 404. */
  'GET filters/{id}/audience': Route<undefined, FilterAudience>;
  /** Admins: everyone (people added later included) or the chosen users (audited). 404; 409 not public; 422. */
  'PUT filters/{id}/audience': Route<FilterAudienceDraft, FilterAudience>;
  /** Admins. 404. */
  'GET filters/{id}/rules': Route<undefined, FilterRule[]>;
  /** Admins. 201; 404; 409 `PROBLEM_RULE_EXISTS`; 422. */
  'POST filters/{id}/rules': Route<FilterRuleDraft, FilterRule>;
  /** Admins. 404; 422. */
  'PUT filters/{id}/rules/{ruleId}': Route<FilterRuleChange, FilterRule>;
  /** Admins. 204; 404. */
  'DELETE filters/{id}/rules/{ruleId}': Route<undefined, undefined>;
  /** Mine; an admin's: everyone's, or `user`'s. Query `user`, `before`, `limit`. 403; 422. */
  'GET notice-log': Route<undefined, NoticeLogPage>;
  /** Why the event is in the filter (query `filter`): both must be mine to read, 404 alike; 422 without `filter`. */
  'GET events/{id}/explain': Route<undefined, EventExplain>;
  /** For each filter that noticed me: how many today (my zone) and when the last was (the Notifications tab). */
  'GET subscriptions/mine/activity': Route<undefined, SubscriptionActivity[]>;
  /** One notice of my own subscription, marked as a test, to me only. Audited; 404 anyone else's; 429 too soon. */
  'POST subscriptions/{id}/test': Route<undefined, SubscriptionTest>;
  /**
   * Analysis replay. An admin (`ChangeSystemSettings`) who may watch the camera's recordings. 201 with the replay;
   * 422 `PROBLEM_REPLAY_TOO_LONG` (`maxSeconds`) or `PROBLEM_VALIDATION`; 404 with no recording of the span;
   * 409 `PROBLEM_REPLAY_BUSY` (`replayingUser`); 503 `PROBLEM_AI_UNAVAILABLE`. Its records come on
   * `events/stream?replay=<replayId>`, which the starting session binds within 10 s.
   */
  'POST devices/{id}/replay': Route<ReplayRequest, ReplayStarted>;
  /** 204: the replay stops and frees the box. The same guards, and the replay must be this camera's. */
  'DELETE devices/{id}/replay/{replayId}': Route<undefined, undefined>;
}

/**
 * `GET filters/notifying?camera=`: the filters I may use that can notify about one camera, as the
 * dispatcher reads them (a system filter by its trigger, any other by its camera conditions, an OR
 * group's included), in the list's order.
 */
export interface CameraFilters {
  cameraId: string;
  filterIds: string[];
  /** Admins only: by filter id, how many other people are subscribed (none left out). */
  others?: Record<string, number>;
  /** False when I left the camera out of the cameras I want to hear about: none of them notifies me about it. */
  heard: boolean;
}

/** One filter's notices to me: how many today, each event's change once, and when the last was. */
export interface SubscriptionActivity {
  filterId: string;
  today: number;
  lastAt: string;
}
/** What a subscription's test came to: the channels it reached and failed on, and why none, when none. */
export interface SubscriptionTest {
  sent: number;
  failed: number;
  problem: string | null;
}

/** The analysis replay's routes (its records come on the events socket, `events/stream?replay=`). */
export const REPLAY_ROUTES = [
  'POST devices/{id}/replay',
  'DELETE devices/{id}/replay/{replayId}',
] as const satisfies readonly RouteKey[];

/** The filters routes (F5a). */
export const FILTERS_ROUTES = [
  'GET filters',
  'POST filters',
  'GET filters/places',
  'PUT filters/places',
  'GET filters/{id}',
  'PUT filters/{id}',
  'DELETE filters/{id}',
  'GET filters/{id}/preview',
  'POST filters/preview',
  'GET filters/{id}/subscription',
  'PUT filters/{id}/subscription',
  'DELETE filters/{id}/subscription',
  'GET subscriptions',
  'GET subscriptions/mine',
  'GET filters/summary',
  'GET filters/notifying',
  'POST subscriptions',
  'DELETE subscriptions/{id}',
  'GET filters/{id}/audience',
  'PUT filters/{id}/audience',
  'GET filters/{id}/rules',
  'POST filters/{id}/rules',
  'PUT filters/{id}/rules/{ruleId}',
  'DELETE filters/{id}/rules/{ruleId}',
  'GET notice-log',
  'GET events/{id}/explain',
  'GET subscriptions/mine/activity',
  'POST subscriptions/{id}/test',
  // A PTZ camera's follow rule, which lives on a filter.
  'GET devices/{id}/ptz/follow/rule',
  'PUT devices/{id}/ptz/follow/rule',
] as const satisfies readonly RouteKey[];

// ---------- Face coverage measurement ----------

/** A spread of values: the median (null with none), and the count in each bucket, the lowest first. */
export interface FaceCoverageSpread {
  median: number | null;
  buckets: number[];
}

/**
 * What the normal passes read of one camera's person tracks in the window. `height` spreads each
 * track's largest face (px; buckets under 40, 40 to 79, 80 to 119, 120 and up) and `quality` its
 * best quality (under 0.3, 0.3 to 0.55, 0.55 and up), over the tracks with a face. The rest are
 * counts of tracks, but `headMedian`: the head estimated at the largest box (px), null when the
 * camera's main stream size is unknown.
 */
export interface FaceCoverageCamera {
  cameraId: string;
  tracks: number;
  withFace: number;
  height: FaceCoverageSpread;
  quality: FaceCoverageSpread;
  /** With a face read at least `floorPx` high. */
  face80: number;
  /** Largest box touched an edge, so the nearest moment was never a second-pass candidate. */
  cutNearest: number;
  /** Second pass skipped because the first pass matched. */
  secondSkipped: number;
  headMedian: number | null;
  /** Head estimated at least `floorPx`, no read that high: big enough, not read. */
  lostNotRead: number;
}

/** What the dense re-read found on one camera, next to the normal passes' reads of the same tracks. */
export interface FaceRereadCamera {
  cameraId: string;
  tracks: number;
  /** Tracks whose every job has ended. */
  settled: number;
  bestHeightMedian: number | null;
  bestQualityMedian: number | null;
  best80: number;
  normalHeightMedian: number | null;
  normal80: number;
  /** Could reach `floorPx`, were not read at it. */
  gained: number;
  /** Where the best face was, 0 the track's start to 1 its end. */
  whereMedian: number | null;
  bestCut: number;
  native: number;
}

export type FaceCoverageState = 'planning' | 'reading' | 'done' | 'failed';

/** The latest face coverage measurement: numbers and camera ids only. */
export interface FaceCoverageReport {
  id: string;
  /** `planning` while the analysis reads the tracks (nothing else filled yet), `reading` while the re-read's work waits or runs, `done`, or `failed`. */
  state: FaceCoverageState;
  made: string;
  from: string;
  to: string;
  /** The share of a person's box height taken as the head: 1/7. */
  headRatio: number;
  /** The face height every "80" count uses (the enrolment floor). */
  floorPx: number;
  /** The window held more tracks than are read; the newest were. */
  capped: boolean;
  cameras: FaceCoverageCamera[];
  sampled: number;
  jobs: number;
  pending: number;
  reread: FaceRereadCamera[];
}

export interface FaceCoverageRequest {
  /** 1 to 30; 7 unless said. */
  days?: number;
  /** Tracks to re-read densely, 0 to 200; 50 unless said, 0 for none. */
  sample?: number;
}

export interface ApiRoutes {
  /**
   * Admin, with face recognition on. 202 with the analysis done and the dense re-read queued; 409
   * `PROBLEM_MEASURE_RUNNING` while the one before still reads; 422 `PROBLEM_VALIDATION` for days or
   * sample out of bounds.
   */
  'POST faces/coverage': Route<FaceCoverageRequest, FaceCoverageReport>;
  /** Admin. The latest measurement, its re-read so far; 404 before the first. */
  'GET faces/coverage': Route<undefined, FaceCoverageReport>;
}

/** The face coverage measurement's routes. */
export const FACE_COVERAGE_ROUTES = [
  'POST faces/coverage',
  'GET faces/coverage',
] as const satisfies readonly RouteKey[];

export const ROUTES = [
  ...PHASE_1_ROUTES,
  ...PHASE_1B_ROUTES,
  ...PHASE_1C_ROUTES,
  ...PHASE_1D_ROUTES,
  ...PHASE_1E_ROUTES,
  ...PHASE_1J_ROUTES,
  ...SYSTEM_ROUTES,
  ...PRIVACY_ROUTES,
  ...PHASE_1F_ROUTES,
  ...PHASE_1H_ROUTES,
  ...PHASE_1G_ROUTES,
  ...FILTERS_ROUTES,
  ...REPLAY_ROUTES,
  ...PHASE_1K_ROUTES,
  ...MODES_ROUTES,
  ...ACCESS_TOKENS_ROUTES,
  ...FACE_COVERAGE_ROUTES,
] as const satisfies readonly RouteKey[];

// Fails to compile when a route is in ApiRoutes and not in ROUTES.
type UnlistedRoute = Exclude<RouteKey, (typeof ROUTES)[number]>;
export const ALL_ROUTES_LISTED: UnlistedRoute extends never ? true : never = true;

/**
 * Endpoints that carry video, not JSON, so they have no entry in `ApiRoutes`:
 * live and preview are WebSockets (see src/video/liveStream.ts for the messages), a recording
 * is a fragmented MP4 file. `{start}` is the segment's start in Unix milliseconds plus `.mp4`.
 *
 * The session cookie authenticates these requests like any other; there is no ticket in the
 * address. A socket closes with 4001 (the stream restarted: reconnect now), 4002 (this viewer was
 * too slow: reconnect), 4004 (no such stream, it has no keyframe yet, or every viewer place is taken: try again shortly) or
 * 1001 (going away: the server stops, or the preview's adoption ended) or 4401 (the session that
 * opened it ended: signed out, password changed, lapsed; connecting again is refused with 401). Anything that is refused
 * is refused before the upgrade, with a status a browser cannot read: 401 (no session), 403, 404
 * (no such camera, adoption or stream) or 503 (the recorder does not answer). It shows as a
 * failed connection: ask `GET session`. The recording file answers 200, 206 and 416 with the
 * recorder's own `Content-Range`, `Accept-Ranges` and `Cache-Control`, and 401, 404, 429
 * (`PROBLEM_TOO_MANY_RECORDINGS`, eight files at once) and 503 (`PROBLEM_MEDIA_UNAVAILABLE`) as problem details.
 */
export const MEDIA_ROUTES = [
  'GET devices/{id}/live/{stream}',
  'GET adoptions/{id}/preview/{stream}',
  'GET devices/{id}/recordings/{stream}/{start}',
  // The live audio socket (query 'codec', 'from'), and the recording's both-tracks view (query 'tracks', 'audio', 'after').
  'GET devices/{id}/live/{stream}/audio',
  // The talk socket: first the text {"sampleRate":16000}, then 640-byte frames of 16 kHz PCM. 4004: no talk; 4009: someone talks already; 4010: the speaker was lost.
  'GET devices/{id}/talk',
  // The events socket, the case archive, and the shared case's footage and archive.
  // The socket sends {"type":"event","event":BoxEventModel}, {"type":"recording","recording":RecordingChange} and
  // {"type":"autotrack","autotrack":AutotrackChange}.
  // With `?replay=<replayId>` it is bound to that analysis replay and sends only `ReplayTraceMessage`s.
  'GET events/stream',
  // One camera's follow socket: `PtzFollowMessage`s (its target's box at every detector step, and the end).
  'GET devices/{id}/ptz/follow/stream',
  'GET cases/{caseId}/download',
  // The event player's Download: a span of footage as one MP4 (query `from`, `to`, optional `stream`).
  'GET devices/{id}/clip',
  'GET shared/clips/{clipId}/recordings/{start}',
  'GET shared/download',
  // A JPEG made from the keyframe at or before `at` (query `at` in ms, `stream`).
  'GET devices/{id}/footage/still',
  // Trick play: the recording's own keyframes at up to 16 moments (query `at`, comma-separated ms,
  // `stream`), for the browser to decode (video/keyframeWire.ts).
  'GET devices/{id}/footage/keyframes',
  // A JPEG of an object's best frame (query `width`: 320, 480 or the stored size; 404 when gone).
  'GET objects/{id}/best-frame',
  // A JPEG of the last keyframe of the newest closed sub-stream segment (query `width`: 320 or 640).
  'GET devices/{id}/snapshot',
  // The server's local CA as DER, for a phone to install: no session, 404 with the user's own certificate.
  'GET network/ca.crt',
  // What a token opens, as an OpenAPI file: for whoever writes the program.
  'GET access-tokens/openapi.json',
  // A plate read's pictures as JPEG, the plate and the vehicle (ViewRecordings on its camera; 404 when gone).
  'GET plates/reads/{id}/crop',
  'GET plates/reads/{id}/context',
  // A face's aligned picture as JPEG: a sighting's, a person's sample's, an unknown group's best
  // (ViewRecordings on the camera for a sighting; 404 when gone).
  'GET faces/sightings/{id}/crop',
  'GET faces/identities/{id}/samples/{sampleId}/crop',
  'GET faces/unknown-groups/{id}/crop',
  // One face's picture by its read, the one a face list's push carries, fetched by the
  // device with the user's session (ViewRecordings on its camera; 404 when gone or not theirs).
  'GET faces/reads/{id}/crop',
  // A UI text catalog, one namespace in one language as nested ICU JSON (no session; ETag; English
  // for a language the box lacks). Read by src/i18n/backend.ts, not the API client.
  'GET i18n/{locale}/{ns}.json',
] as const;

// ---------- Modules, the tier-2 queue, licence plates and re-index ----------

/**
 * A module's state: `on`, `off`, `failed` (its manifest did not pass, or a breaker
 * cut it off) and `no_worker` (no worker has the hardware its manifest requires);
 * `needs_models`: on, but the model library lacks a present model of a task its manifest names
 *; the box says it, never of a module that is off. It counts as on.
 * `unavailable`: not available yet, since the model catalogue has no model at all of a task its
 * manifest names: nothing to download, it cannot be switched on, and it counts
 * as off whatever its switch holds.
 */
export type ModuleStateName =
  'on' | 'off' | 'failed' | 'needs_models' | 'no_worker' | 'unavailable';
export const MODULE_STATES: readonly ModuleStateName[] = [
  'on',
  'off',
  'failed',
  'needs_models',
  'no_worker',
  'unavailable',
];

/** Where a module's screen has its menu entry: the rail (`main`), Settings, or nowhere. */
export type ModuleMenu = 'main' | 'settings' | 'none';
export const MODULE_MENUS: readonly ModuleMenu[] = ['main', 'settings', 'none'];

/** A module's declared resources: estimates until its `measured` is true. */
export interface ModuleBudget {
  memoryMiB: number;
  cpuShare: number;
  gpuSecondsPerHour: number;
}

/** A screen a module adds: its id, its route (`/plates`) and where its menu entry goes. */
export interface ModuleScreen {
  id: string;
  route: string;
  menu: ModuleMenu;
}

/**
 * One module (`GET modules`). `on` is on globally or for any camera; `onCameras` the
 * cameras it is on for whose recordings the caller may see. The switch is the setting `switch`
 * names, set through the settings API; there is no second way. `worker` is the worker it is placed
 * on, null for the box itself; `unmet` the hardware no worker has (state `no_worker`). `backlog` is
 * null until the tier-2 queue exists. Its screens, search filters, event kinds and
 * settings exist in this app only while it is on.
 */
/**
 * Rows of another module that go with a module's data: `count` rows of `what` (`enrichments`,
 * `tier2_jobs`), which are `module`'s, named `moduleName`.
 */
export interface ModuleDataDependent {
  module: string;
  moduleName: string;
  what: string;
  count: number;
}

/** `GET modules/{id}/data`: what deleting the module's data would take with it; empty for most. */
export interface ModuleDataInfo {
  dependents: ModuleDataDependent[];
}

export interface ModuleInfo {
  id: string;
  version: string;
  name: string;
  on: boolean;
  onCameras: string[];
  licensed: boolean;
  state: ModuleStateName;
  worker: string | null;
  budget: ModuleBudget;
  measured: boolean;
  backlog: number | null;
  switch: string;
  settings: string[];
  screens: ModuleScreen[];
  searchFilters: string[];
  eventKinds: string[];
  apiPrefix: string;
  /** The layers its switch may be set at: `global`, and `camera` for a per-camera switch. */
  switchScopes: string[];
  /** Where its settings are drawn (manifest schema 2): read by `web/src/modules/`. */
  contributes: ModuleContributes;
  licenceKind: ModuleLicenceKind;
  /** Who signed it: `bullseye`, `partner`, `community` or `unsigned`. */
  signing: string;
  /** The model registry tasks it needs. */
  models: string[];
  /** The hardware it runs better on: `cpu`, `intel_gpu`, `nvidia`. */
  prefers: string[];
  permissions: ModulePermission[];
  /** The tables it writes: what "Delete this module's data" deletes. */
  tables: ModuleTable[];
  /** Why a failed module's manifest did not pass; empty otherwise. */
  problems: string[];
  /** The hardware its manifest requires that no worker has (`cpu`, `intel_gpu`, `nvidia`); empty when placed. */
  unmet: string[];
  /**
   * While `needs_models`: each task no installed model does, with the family the model library
   * lists it under, in the manifest's order; empty otherwise (add-only: absent from an older box).
   */
  missingModels?: ModuleMissingModel[];
  /**
   * The download of the models it still needs, on or off: what switching it on takes, and how it
   * stands while it runs. Null when it needs none or one of them can only be uploaded (add-only:
   * absent from an older box).
   */
  modelDownload?: ModuleModelDownload | null;
}

/** The models a module still needs, as one download. Only `POST modules/{id}/models` starts it. */
export interface ModuleModelDownload {
  /** The bytes of those left to ask for; while it runs, of all that were asked for. */
  size: number;
  done: number;
  /** How many models it is. */
  models: number;
  running: boolean;
  /** Why the last one failed, a `ModelLibraryReason`; null otherwise. */
  failed: string | null;
}

/** A task a module needs that no installed model does, and the family its models are listed under. */
export interface ModuleMissingModel {
  task: string;
  family: string;
}

export type ModuleLicenceKind = 'free' | 'paid' | 'trial';
export const MODULE_LICENCE_KINDS: readonly ModuleLicenceKind[] = ['free', 'paid', 'trial'];

/**
 * Some of a module's own settings at one settings target (`web/src/modules/settings-targets.json`):
 * a card titled `title` on a page, or rows under a subheading `title` in a card, a camera-panel
 * group or the module's own panel. Drawn after the target's own rows, by `order`, then module id.
 */
export interface ModuleSettingsContribution {
  target: string;
  title: string;
  order: number;
  rows: string[];
}

/** What a module knows by name: its row in the filter condition By name. */
export interface ModuleByName {
  /** The row's title ("People", "Vehicles"). */
  label: string;
  /** The route of its API that answers them: `GET {apiPrefix}/{read}`. */
  read: string;
  /** The page they are kept on. */
  route: string;
}

export interface ModuleContributes {
  settings: ModuleSettingsContribution[];
  /** Null or absent for a module that knows no one by name. */
  byName?: ModuleByName | null;
  /**
   * The filter condition kinds it adds (`list_match` for a module with lists): the
   * filter editor offers one only while a module that adds it is on, and the server refuses it in
   * a filter that is written while none is.
   */
  filterConditions?: string[];
}

export type ModulePermissionLevel = 'normal' | 'sensitive' | 'privileged';
export const MODULE_PERMISSION_LEVELS: readonly ModulePermissionLevel[] = [
  'normal',
  'sensitive',
  'privileged',
];

export interface ModulePermission {
  name: string;
  level: ModulePermissionLevel;
}

export interface ModuleTable {
  database: string;
  table: string;
  shared: boolean;
}

/** A tier-2 job's class, in the order the scheduler takes them; `alert` is never held. */
export type Tier2Class = 'alert' | 'detection' | 'catchup' | 'reindex';
export const TIER2_CLASSES: readonly Tier2Class[] = ['alert', 'detection', 'catchup', 'reindex'];

/** One camera and module of the tier-2 backlog. */
export interface Tier2BacklogRow {
  camera: string;
  module: string;
  /** Jobs waiting, by class. */
  queued: Record<Tier2Class, number>;
  /** When the oldest waiting job was queued; null when none waits. */
  oldestAt: string | null;
  /** Jobs dropped because their footage would be gone first. */
  skippedFootageGone: number;
  /** Seconds this camera and module used in the rolling hour (whole-job wall time). */
  usedSeconds: number;
}

/**
 * What is left of a module's catch-up (add-only, 2026-11-18): the tracks and hours its model in use has
 * yet to describe, those neither stream has footage for, and those that failed and wait to be tried again.
 */
export interface Tier2CatchUp {
  module: string;
  objects: number;
  hours: number;
  noFootage: number;
  failed: number;
}

/**
 * The second look at moments the detector was too busy for (`detection.recheck_skipped`, add-only): the
 * moments waiting and the seconds of footage they hold, and in all what it came to.
 */
export interface Tier2Recheck {
  waiting: number;
  waitingSeconds: number;
  looked: number;
  found: number;
  footageGone: number;
  tooMany: number;
  failed: number;
}

/**
 * `GET tier2/backlog`: the backlog per camera and module. No cap or night budget since
 * the owner removed them (2026-11-30): background work is paced by the live load.
 */
export interface Tier2Backlog {
  rows: Tier2BacklogRow[];
  /** Each module's catch-up with anything to say. Absent from an older box. */
  catchUp?: Tier2CatchUp[];
  /** The second look at skipped moments; absent while it has nothing to say and from an older box. */
  recheck?: Tier2Recheck | null;
}

/** A list a plate read or a vehicle is on, by name. */
export interface PlateListRef {
  id: string;
  name: string;
}

/** A known vehicle (an identity of kind `plate`), by name. */
export interface VehicleRef {
  id: string;
  name: string;
}

/**
 * One plate read. The text is in full: the caller has ViewRecordings on its camera.
 * `cropUrl` is the plate's picture and `contextUrl` the vehicle's (JPEG).
 */
export interface PlateRead {
  id: string;
  objectId: string;
  camera: string;
  at: string;
  text: string;
  confidence: number;
  lists: PlateListRef[];
  vehicle: VehicleRef | null;
  cropUrl: string;
  contextUrl: string;
  /**
   * Add-only: whether the pictures are on the disk. False for a crop the cap took, or a
   * context picture only the track's best read kept: its URL answers 404, so draw no picture. Absent
   * from an older box: try the URL.
   */
  cropKept?: boolean;
  contextKept?: boolean;
  /**
   * Add-only: below the module's confidence setting when it was read, as the
   * box recorded it: kept, never alerts. Absent from an older box: not marked.
   */
  low?: boolean;
  /**
   * Add-only: with a `text` asked for, how the read matched it: `exact` as written,
   * `similar` only with the characters an OCR confuses folded alike, `near` one character
   * off or, from four characters, one edit off a part of it (a look-alike swapped, a
   * character missing or extra; 2026-11-17), `part` holding it (from three characters). Null
   * without a text, absent from an older box.
   */
  match?: PlateReadMatch | null;
  /**
   * Add-only (2026-11-17): for a `part` match, or a `near` one off a part of the read, where it
   * sits in `text`: its first character and its length (the fold keeps every character in its
   * place). Null otherwise, absent from an older box.
   */
  part?: PlateReadPart | null;
  /**
   * Add-only (plate formats, 2026-11-10): the plate format the read was fitted to, an id of the
   * module's formats file (`ru-car`), or `unknown` for a read that fits no enabled format (kept,
   * never alerts). Null or absent for a read stored before formats.
   */
  format?: string | null;
  /** Add-only: the format's country, ISO 3166-1 alpha-2 (`RU`). Null or absent for `unknown` and older reads. */
  country?: string | null;
  /**
   * Add-only (2026-11-15): the format's script when it is not Latin (`cyrillic`, `greek`), so the
   * text, kept as the reader gave it, is shown in it. Null or absent for Latin and older reads.
   */
  script?: string | null;
}

/** How a plate read matched the text searched for (`part` 2026-11-17). */
export type PlateReadMatch = 'exact' | 'similar' | 'near' | 'part';
export const PLATE_READ_MATCHES: readonly PlateReadMatch[] = ['exact', 'similar', 'near', 'part'];

/** Where a searched text sits in a read found as a part of it: first character and length. */
export interface PlateReadPart {
  start: number;
  length: number;
}

/**
 * `GET plates/reads`: newest first; with a `text` of three characters or more and no wildcard, the
 * reads that are it first, then those starting with it, those holding it, then (from four
 * characters) those one edit off a part of it, look-alikes first; newest first within each.
 * Query: `camera`, `from`, `to`, `text` (`?` one character, `*` any run; a shorter text also finds
 * reads within one edit), `list`, `cursor`.
 */
export interface PlateReadsPage {
  items: PlateRead[];
  next: string | null;
}

/** The query of `GET plates/reads`; every field is optional. */
export interface PlateReadsQuery {
  camera?: string;
  from?: string;
  to?: string;
  text?: string;
  list?: string;
  cursor?: string;
  /** Add-only: the best reads of these tracks alone, at most 200 (`object=` each). */
  objects?: readonly string[];
}

/** A plate list ("Blacklist", "VIP", "Staff"), and the alert rule that pushes for it, if any. */
export interface PlateList {
  id: string;
  name: string;
  memberCount: number;
  ruleId: string | null;
}

export interface SavePlateListRequest {
  name: string;
}

/** A list, a person, a vehicle: what a filter names of a module has, whatever else its own API says of it. */
export interface ModuleThing {
  id: string;
  name: string;
  /** Of a list: the filter made with it, which keeps that list; absent or null where the module says none. */
  ruleId?: string | null;
}

export interface ModuleThingsResponse {
  items: ModuleThing[];
}

export interface PlateListsResponse {
  items: PlateList[];
}

/** A static place's state: being sighted, learned (its boxes set aside), or blocked by a fitted read. */
export type StaticPlaceState = 'candidate' | 'learned' | 'blocked';

/**
 * A module's static place: where on a camera's main picture reads that
 * fit no format keep landing, such as the camera's clock. `box` is in fractions of the picture;
 * `cameraName` is the camera's id when the camera is gone; `learnedAt` and `blockedAt` are null
 * when it is not so; `tracks` the tracks sighted on it.
 */
export interface StaticPlace {
  id: string;
  camera: string;
  cameraName: string;
  state: StaticPlaceState;
  box: { x: number; y: number; width: number; height: number };
  firstSeenAt: string;
  lastSeenAt: string;
  learnedAt: string | null;
  blockedAt: string | null;
  tracks: number;
}

export interface StaticPlacesResponse {
  items: StaticPlace[];
}

/** A member of a list: a known vehicle and its plate texts. */
export interface PlateListMember {
  identityId: string;
  name: string | null;
  texts: string[];
}

export interface PlateListMembersResponse {
  items: PlateListMember[];
}

/** Adds a read's vehicle, or a plate text (with a name for a new vehicle), to a list. */
export type AddPlateListMemberRequest = { readId: string } | { text: string; vehicleName?: string };

/** A known vehicle: its name, its plate texts and the lists it is on. */
export interface Vehicle {
  id: string;
  name: string;
  texts: string[];
  lists: PlateListRef[];
}

export interface SaveVehicleRequest {
  name: string;
  texts: string[];
}

export interface VehiclesResponse {
  items: Vehicle[];
}

/** A re-index job's state. */
export type ReindexState = 'queued' | 'running' | 'done' | 'cancelled';
export const REINDEX_STATES: readonly ReindexState[] = ['queued', 'running', 'done', 'cancelled'];

/**
 * `POST reindex` (admin): run the current model of `module` over the tracks that started in a
 * camera's hours again; or, with `allCameras` and no camera, over every camera it is on for.
 */
export interface StartReindexRequest {
  camera?: string;
  allCameras?: boolean;
  from: string;
  to: string;
  module: string;
}

/**
 * One re-index job: of the total, the objects read again, those whose footage was gone, those read
 * with nothing found (both kept as they were) and those that failed. `requestedBy` is a name.
 */
export interface ReindexJob {
  id: string;
  /** Null for a job over every camera. */
  camera: string | null;
  module: string;
  from: string;
  to: string;
  state: ReindexState;
  objectsDone: number;
  objectsTotal: number;
  footageGone: number;
  /** Failed or dropped: the module off, an invalid job, or the track gone in the events purge. */
  objectsFailed: number;
  /** Read with nothing found: they keep their rows. */
  objectsUnchanged: number;
  /** The version its reads carry; until one is read, the newest the module had (empty when none). */
  modelVersion: string;
  requestedBy: string;
  requestedAt: string;
}

export interface ReindexJobsResponse {
  items: ReindexJob[];
}

/**
 * The answer to `GET reindex`: the runs still waiting or running first, on every page, then up to
 * `limit` finished runs newest first. `next`, while older finished runs remain, is the `before` that
 * asks for them.
 */
export interface ReindexJobsPage extends ReindexJobsResponse {
  next?: string;
}

/** One camera's hours holding reads of an older model, and its tracks in them. */
export interface ReindexStaleCamera {
  camera: string;
  hours: number;
  objects: number;
}

/** A module's newest model (null before any read) and the hours, by UTC hour, holding another. */
export interface ReindexStale {
  module: string;
  model: string | null;
  modelVersion: string | null;
  hours: number;
  cameras: ReindexStaleCamera[];
}

export interface ReindexStaleResponse {
  items: ReindexStale[];
}

// ---------- Face recognition ----------

/**
 * How a face claim was made: one face (`face`), or the middle tier, the face crops of one
 * track combined and checked by body re-ID within it (`face_crops_body`). The screen words them.
 */
export type FaceMethod = 'face' | 'face_crops_body';
export const FACE_METHODS: readonly FaceMethod[] = ['face', 'face_crops_body'];

/**
 * The confidence word of a match, from the camera's threshold: `high` at or above it
 * plus `faces.high_margin` once the threshold is calibrated, `likely` at or above it. Before
 * calibration only `likely`.
 */
export type FaceConfidenceWord = 'high' | 'likely';
export const FACE_CONFIDENCE_WORDS: readonly FaceConfidenceWord[] = ['high', 'likely'];

/** A person a sighting names or a list holds: an identity of kind `person`, by name. */
export interface FaceIdentityRef {
  id: string;
  name: string;
}

/** A face list a sighting's person is on, by name. */
export interface FaceListRef {
  id: string;
  name: string;
}

/** A middle-tier suggestion: shown on the review item only; it never alerts or fires a rule. */
export interface FaceSuggestion {
  identity: FaceIdentityRef;
  confidence: number;
}

/**
 * One face sighting: a track's face result. `identity` is null for an unknown face, and then
 * `confidence` and `word` are null too. Every claim carries its method and confidence. `cropUrl`
 * is the aligned face (JPEG). A sighting is a person track: its `id` is the track's, the same as
 * `objectId`, and a sample's `sightingId` names it.
 */
export interface FaceSighting {
  id: string;
  objectId: string;
  camera: string;
  at: string;
  identity: FaceIdentityRef | null;
  lists: FaceListRef[];
  method: FaceMethod;
  confidence: number | null;
  word: FaceConfidenceWord | null;
  suggestion: FaceSuggestion | null;
  cropUrl: string;
  /** Whether its face may become a person's sample, by the add's own rule. */
  sample: FaceSampleCheck;
  /**
   * The quality of the face it is shown by, 0 to 1 (size, sharpness, pose and the detector's score
   * multiplied); null when that face is no longer kept.
   */
  quality: number | null;
  /**
   * Why that face is under the recognition floor; null when it is clear. An unclear sighting names
   * and suggests no one, is no unknown face, and is never offered to identify.
   */
  unclear: FaceUnclearReason | null;
  /**
   * The person's sample a name matched, kept with the decision; null when it
   * names no one, was decided before, or the sample is gone or not shown to the user.
   */
  matchedSample: FaceMatchedSample | null;
  /**
   * The person it names keeps a sample cut from this face (2026-12-02): a Move to someone else
   * takes that sample off them too, and its confirm says so.
   */
  heldAsSample: boolean;
}

/** The sample a named sighting matched: its id and its picture. */
export interface FaceMatchedSample {
  id: string;
  cropUrl: string;
}

/** Not <name>: the person a sighting is not. */
export interface NotFacePersonRequest {
  identityId: string;
}

/**
 * Move to…: the sighting taken off `from` and added to `identityId`, or made a new person `name`.
 * `resolve`, `confirmSplit` and `confirmNotPerson` answer the add's questions, as on
 * `AddFaceSampleRequest`; a new person that looks like someone answers with `newPerson`, or
 * `addToExisting` and `identityId`.
 */
export interface MoveFaceSightingRequest {
  from: string;
  identityId?: string;
  name?: string;
  resolve?: FaceSampleResolve | FaceGroupResolve;
  confirmSplit?: boolean;
  confirmNotPerson?: boolean;
}

/** A sighting as it is after a correction, for its row's place; null when it has no face event. */
export interface FaceSightingAnswer {
  sighting: FaceSighting | null;
}

/**
 * Why a face is too unclear to recognise: its weakest part, or `low_quality` when none is known;
 * `gone` when the face is no longer kept, so nothing is known of its quality.
 */
export type FaceUnclearReason = 'small' | 'blurred' | 'turned' | 'unsure' | 'low_quality' | 'gone';
export const FACE_UNCLEAR_REASONS: readonly FaceUnclearReason[] = [
  'small',
  'blurred',
  'turned',
  'unsure',
  'low_quality',
  'gone',
];

/**
 * Why a face may not become a sample: shorter than a sample's least height (80 px, or the camera's
 * `faces.min_size` when higher; recognition may go lower), marked small by the AI host, not sharp
 * or frontal enough, or no face of it kept with its picture and vector.
 */
export type FaceSampleBlock = 'too_small' | 'marked_small' | 'low_quality' | 'no_face';

/**
 * Whether a listed face may become a sample. `reason` is null when it may; `sizePx` is the height
 * of the face the reason speaks of, `neededPx` the least a sample needs on its camera.
 */
export interface FaceSampleCheck {
  eligible: boolean;
  reason: FaceSampleBlock | null;
  sizePx: number | null;
  neededPx: number;
}

/** `GET faces/sightings`: newest first; only the cameras whose recordings the caller may see. */
export interface FaceSightingsPage {
  items: FaceSighting[];
  next: string | null;
}

/** The query of `GET faces/sightings`; every field is optional. `unknown`: only faces nobody is named for. */
export interface FaceSightingsQuery {
  camera?: string;
  from?: string;
  to?: string;
  identity?: string;
  list?: string;
  unknown?: boolean;
  cursor?: string;
  /**
   * The faces of these tracks only (`object=`, at most a page), one page with no cursor:
   * a page of results' claims, asked together.
   */
  objects?: readonly string[];
}

/**
 * A face list ("Blacklist", "VIP", "Staff"), the alert rule that pushes for it, if any, and
 * its own break between pushes about one person on one camera in seconds: 0 for none, null when it
 * follows `faces.list_cooldown`.
 */
export interface FaceList {
  id: string;
  name: string;
  memberCount: number;
  ruleId: string | null;
  cooldownSeconds: number | null;
}

export interface SaveFaceListRequest {
  name: string;
}

/** A face list's own break, 0 to a day in seconds; null follows `faces.list_cooldown`. */
export interface SaveFaceListCooldownRequest {
  seconds: number | null;
}

export interface FaceListsResponse {
  items: FaceList[];
}

/** A member of a face list: a person, how many samples they have, and their best sample's picture. */
export interface FaceListMember {
  identityId: string;
  name: string;
  sampleCount: number;
  cropUrl: string | null;
}

export interface FaceListMembersResponse {
  items: FaceListMember[];
}

export interface AddFaceListMemberRequest {
  identityId: string;
}

/** Where a gallery sample came from: a sighting, or a photo an admin uploaded. */
export type FaceSampleSource = 'sighting' | 'upload';
export const FACE_SAMPLE_SOURCES: readonly FaceSampleSource[] = ['sighting', 'upload'];

/** At most this many samples per person; the lowest quality is replaced. */
export const FACE_SAMPLES_MAX = 20;

/** One gallery sample of a person. */
export interface FaceSample {
  id: string;
  source: FaceSampleSource;
  sightingId: string | null;
  quality: number;
  addedBy: string;
  addedAt: string;
  cropUrl: string;
}

/** A person as the list of people shows them. */
export interface FaceIdentitySummary {
  id: string;
  name: string;
  sampleCount: number;
  lists: FaceListRef[];
  cropUrl: string | null;
}

/**
 * How often a person was seen (the People tab): the tracks a face named them on, on the cameras
 * the caller may watch, and the start of the latest. A person never seen there is not listed.
 */
export interface FaceSeen {
  identityId: string;
  count: number;
  lastAt: string;
}

/** `GET faces/seen`: most recently seen first. */
export interface FaceSeenResponse {
  items: FaceSeen[];
}

export interface FaceIdentitiesResponse {
  items: FaceIdentitySummary[];
}

/** One person with their samples. */
export interface FaceIdentity {
  id: string;
  name: string;
  lists: FaceListRef[];
  samples: FaceSample[];
  createdAt: string;
}

/**
 * The person a group of unknown faces was named as or added to: `enrolled` of its faces became
 * their samples; `leftOut` usable faces did not look alike to those and stay unknown.
 */
export interface FaceGroupEnrolled extends FaceIdentity {
  enrolled: number;
  leftOut: number;
}

/** Enrols a person: a name, and the sighting whose face is their first sample, if any. */
export interface CreateFaceIdentityRequest {
  name: string;
  sightingId?: string;
}

export interface SaveFaceIdentityRequest {
  name: string;
}

/** Merges the person `from` into the one in the path, confirmed with the name of `from`. */
export interface MergeFaceIdentityRequest {
  from: string;
  confirm: string;
}

/**
 * Adds a sighting's face as a sample (Add to person): the best of its faces at least 80 px high
 * (and the camera's `faces.min_size`) that passes quality; 422 at `sightingId` when it has none.
 * `resolve: 'addAnyway'` answers a 409 for a face linked to someone else.
 */
export interface AddFaceSampleRequest {
  sightingId: string;
  resolve?: FaceSampleResolve;
  /** Add it although it was split off from this person earlier (409 `PROBLEM_FACE_SPLIT_FROM`). */
  confirmSplit?: boolean;
  /** Add it although it was said not to be this person (409 `PROBLEM_FACE_NOT_PERSON`). */
  confirmNotPerson?: boolean;
}

/** The answer to a face or group linked to someone else, once a 409 has said whom: add it to the person chosen all the same. */
export type FaceSampleResolve = 'addAnyway';

/** Add to person on a group of unknown faces: the person chosen. */
export interface AddFaceGroupToPersonRequest {
  identityId: string;
  resolve?: FaceSampleResolve;
}

/**
 * The face Bullseye found in an uploaded photo, held for its save: its token, its crop as a
 * `data:` address (the picture that is kept, with no metadata), its height and quality.
 */
export interface FacePhotoCheck {
  token: string;
  crop: string;
  sizePx: number;
  quality: number;
}

/** A photo's pixels as the AI host takes them: packed BGR rows, scaled down (never up) to the model test's limits. */
export interface FacePhotoPixels {
  width: number;
  height: number;
  bgr: Uint8Array<ArrayBuffer>;
}

/** Saves a checked photo's face: to a person (`identityId`) or as a new person (`name`), one of the two. */
export type EnrolFacePhotoRequest =
  | { token: string; identityId: string; name?: never }
  | { token: string; name: string; identityId?: never };

/**
 * Unknown faces grouped by similarity: a computed view, never stored as an identity. Its
 * count, first and last time seen, the cameras, and its best face.
 */
export interface UnknownFaceGroup {
  id: string;
  count: number;
  firstAt: string;
  lastAt: string;
  cameras: string[];
  cropUrl: string;
  /** The person the group looks like, when the user is shown them (PR 532 review); absent or null for none. */
  linkedPerson?: FaceListRef | null;
}

export interface UnknownFaceGroupsResponse {
  items: UnknownFaceGroup[];
  /** True when Bullseye's bounds cut the groups short: only the newest unknown faces were grouped. */
  truncated: boolean;
}

/** One sighting of a group of unknown faces: its track (`id`), camera, start and best face. */
export interface UnknownFaceGroupSighting {
  id: string;
  camera: string;
  at: string;
  cropUrl: string;
}

/** `GET faces/unknown-groups/{id}/sightings`: newest first; `next` goes on, null at the end. */
export interface UnknownFaceGroupSightingsPage {
  items: UnknownFaceGroupSighting[];
  next: string | null;
}

/** The query of a group's sightings: where the page before stopped, and how many (1 to 50). */
export interface UnknownFaceGroupSightingsQuery {
  cursor?: string;
  limit?: number;
}

/** Split off: the sightings (tracks) of a group to move into a group of their own. */
export interface SplitFaceGroupRequest {
  sightingIds: string[];
}

/**
 * What a split did: the group the sightings left are in now (its id moves when its best face was
 * split off), and the group the sightings split off are in; null for one no longer shown.
 */
export interface FaceGroupSplit {
  groupId: string | null;
  splitGroupId: string | null;
}

/**
 * How a group linked to a person already enrolled is named, once a 409
 * `PROBLEM_FACE_GROUP_LINKED` has said whom: its faces added to them, or a new person anyway.
 */
export type FaceGroupResolve = 'addToExisting' | 'newPerson';
export const FACE_GROUP_RESOLVES: readonly FaceGroupResolve[] = ['addToExisting', 'newPerson'];

/**
 * Names a group once: its best 5 faces become a new person's samples, on these lists.
 * Without `resolve`, a group linked to a person the caller is shown answers 409
 * `PROBLEM_FACE_GROUP_LINKED` with `linkedPerson`, never silently with them.
 */
export interface NameFaceGroupRequest {
  name: string;
  listIds: string[];
  resolve?: FaceGroupResolve;
  /** With `addToExisting`: the person the manager confirmed; another link now asks again (409). */
  identityId?: string;
}

/** "Add to list" on one face: `name` is not asked when adding to the linked person. */
export interface AddFaceToListRequest {
  name?: string;
  listIds: string[];
  resolve?: FaceGroupResolve;
  /** With `addToExisting`: the person the manager confirmed; another link now asks again (409). */
  identityId?: string;
}

/** An admin's review of a face match. */
export type FaceVerdict = 'right' | 'wrong';
export const FACE_VERDICTS: readonly FaceVerdict[] = ['right', 'wrong'];

export interface FaceVerdictRequest {
  verdict: FaceVerdict;
}

/** Calibration needs at least this many reviewed matches, this many of them wrong. */
export const FACE_CALIBRATION_REVIEWED_MIN = 30;
export const FACE_CALIBRATION_WRONG_MIN = 5;

/**
 * `GET faces/calibration`: the reviewed matches, the threshold proposed from them (a
 * whole percent: the lowest that keeps reviewed wrong matches under 1 in 100; null until there are
 * enough, or when none does), the current global `faces.match_threshold`, and whether an admin
 * has accepted a calibrated one.
 */
export interface FaceCalibration {
  reviewed: number;
  wrong: number;
  proposed: number | null;
  current: number;
  calibrated: boolean;
  /**
   * The rule of the proposal (PR 461 review): `lower` only when the one-sided 95% Clopper-Pearson
   * upper bound on the wrong share above it is under 1 in 100; `raise` when today's threshold keeps
   * wrong ones and a higher whole percent keeps them under 1 in 100 as reviewed; null for none.
   */
  rule: FaceCalibrationRule | null;
  /** With nothing lowering it: how many more confirmed matches, none wrong, a lowering needs. */
  lowerNeeds: number | null;
  /** When the latest calibrated threshold was accepted (ISO 8601); null while none was. */
  calibratedAt: string | null;
  /** The latest calibrated threshold accepted; `current` differs once it was set by hand since. */
  calibratedThreshold: number | null;
}

/** An accept of the proposal: the value the caller was shown. */
export interface FaceCalibrationAcceptRequest {
  threshold: number;
}

export type FaceCalibrationRule = 'lower' | 'raise';

/*
 * Analysis replay: a span of one camera's recording run through its tier 0 and tier 1 pipeline on
 * demand, every stage's verdict sent back as a coded record (the codes are worded at
 * display, `analysisReplay` in the core catalog). Nothing of it is stored.
 */

/** What the panel asks for: `auto` reads the stream live analysed (the sub stream, or the main one scaled down to it). */
export type ReplayStreamAsk = 'auto' | 'main_full';

/** The stream a replay read: the sub stream, the main one scaled to the sub stream's size, or main at its own size. */
export const REPLAY_STREAMS = ['sub', 'main_scaled', 'main_full'] as const;
export type ReplayStream = (typeof REPLAY_STREAMS)[number];

/** The settings a replay runs with: the camera's own, or the ones tried in the panel. Never saved. */
export interface ReplayValues {
  minScore: number;
  minBoxHeight: number;
  motionSensitivity: number;
  rateFps: number;
  labels: string[];
  keepWeak: boolean;
}

/** `POST devices/{id}/replay`: the span (ISO times), the stream and the values to try, each left out for the camera's own. */
export interface ReplayRequest {
  from: string;
  to: string;
  stream?: ReplayStreamAsk;
  values?: Partial<ReplayValues>;
  /** The player's stream the span was picked on; left out, the stream read. The box moves the span by the sub-to-main offset. */
  playerStream?: 'main' | 'sub';
  /** An installed detector to replay on, by name; left out, the live model. Live's model is never changed. */
  model?: string;
}

/** The notes the box adds to a replay, as codes. */
export const REPLAY_NOTES = [
  'detection_off',
  'main_scaled',
  'main_full_not_live',
  'offset_unmeasured',
  'values_tried',
  'model_tried',
] as const;

/**
 * The 201: the replay's id, the stream it reads (a `REPLAY_STREAMS` code; a string, so a newer
 * box's passes), the camera's sub-to-main offset (main = sub + offset; null while unmeasured), the
 * notes (`REPLAY_NOTES`) and the values it runs with.
 */
export interface ReplayStarted {
  replayId: string;
  stream: string;
  offsetMs: number | null;
  notes: string[];
  settings: ReplayValues;
  /** The detector model the replay runs on, and the one live detection runs (unchanged by the replay). */
  model: string;
  liveModel: string;
}

/** The stage a trace record comes from (`TraceCodes.Stage`). */
export const TRACE_STAGES = [
  'decode',
  'motion',
  'gate',
  'detector',
  'filter',
  'tracker',
  'weak_tracker',
  'track',
  'zone',
  'gap',
] as const;
export type TraceStage = (typeof TRACE_STAGES)[number];

/** `decode`: a unit the decode gate let through, or one decoded only for the decoder's references. */
export const TRACE_DECODE_CODES = ['decoded', 'skipped'] as const;
/**
 * `gate`: why a frame was due for the detector (`TRACE_GATE_DUE`), or why not (`rate`, `asleep`).
 * `motion_lookback`: a frame from before a motion wake, sent to the detector at the wake
 * (`detection.motion_lookback_seconds`).
 */
export const TRACE_GATE_CODES = [
  'always',
  'motion',
  'trigger',
  'ptz',
  'floor',
  'motion_lookback',
  'rate',
  'asleep',
] as const;
/** The gate's causes that send a frame to the detector. */
export const TRACE_GATE_DUE: readonly string[] = [
  'always',
  'motion',
  'trigger',
  'ptz',
  'floor',
  'motion_lookback',
];
/** `filter`: why a detection never reached the tracker. */
export const TRACE_DROP_CODES = ['label_not_looked_for', 'too_small', 'stationary'] as const;
/** `tracker` and `weak_tracker`: what the tracker did with a detection. */
export const TRACE_ASSOCIATION_CODES = [
  'matched_high',
  'matched_low',
  'started',
  'under_new_track',
  'unmatched_low',
  'below_floor',
] as const;
/** `track`: a track's change. */
export const TRACE_TRACK_CODES = [
  'confirmed',
  'held',
  'reported',
  'updated',
  'ended',
  'remembered',
] as const;
/** What held a track back or ended it (`none` when nothing did). */
export const TRACE_HOLD_CODES = [
  'none',
  'not_moved',
  'excluded',
  'ptz_away',
  'ended_by_ptz',
  'merged_into_live',
  'label_not_looked_for',
  'relabelled',
] as const;
/** `zone`: a track entered or left a zone. */
export const TRACE_ZONE_CODES = ['entered', 'left'] as const;
/**
 * `motion`: the sample's state against the wake line: over it, settling after a change of light or
 * a camera move, or under it. The API contract named no code for these; this is the web's ask.
 */
export const TRACE_MOTION_CODES = ['active', 'settling', 'quiet'] as const;
/** `detector`: the detector ran on the frame (its boxes and best score are the record's). */
export const TRACE_DETECTOR_CODES = ['detected'] as const;
/**
 * `gap`: no footage (a reboot, or footage removed by retention). The record sits at the last frame
 * before the gap, and its `value` is the gap's length in seconds.
 */
export const TRACE_GAP_CODES = ['no_footage'] as const;

/** A box in frame fractions, with its score, label, the verdict on it (a code of its record's stage) and its track (0: none). */
export interface TraceBox {
  x1: number;
  y1: number;
  x2: number;
  y2: number;
  score: number;
  label: string;
  code: string;
  track: number;
}

/**
 * One verdict. `atMs` is the frame's own time on the stream read, in Unix ms. `stage` and `code`
 * are strings, so a newer box's codes pass and read as "Other". `value` is motion's changed share,
 * the detector's best score, or a gap's length in seconds; `line` motion's wake share or the least score; `cells` the motion
 * sample's 16 by 9 changed cells, 18 bytes in base64; `track` the replay's own track number (from 1).
 * `hold` is a `track` record's `TRACE_HOLD_CODES` (what held it back or ended it): the trace's
 * `Track` hook gives two codes, and the proto's `TraceRecord` has room for one, so the web asks
 * for `hold` beside `code`.
 */
export interface TraceRecord {
  atMs: number;
  stage: string;
  code: string;
  value?: number;
  line?: number;
  boxes?: TraceBox[];
  track?: number;
  zoneId?: string;
  cells?: string;
  weak?: boolean;
  hold?: string;
}

/** The first message: the stream read and its decoded size, and the model. */
export interface ReplayStartInfo {
  stream: string;
  width: number;
  height: number;
  model: string;
  modelVersion: string;
}

/**
 * What a replay waits for before its first footage, on a message of its own: `loading_model` (its
 * own model, named in `model`) or `waiting_detector` (live cameras keep the detector busy; the replay
 * gets its share of it).
 */
export const REPLAY_PHASES = ['starting', 'loading_model', 'waiting_detector'] as const;
export interface ReplayProgressInfo {
  phase: string;
  model: string;
}

/** How a replay ended. `done` with a reason read only part of the span (the reason says why). */
export const REPLAY_END_STATES = ['done', 'cancelled', 'failed'] as const;
/**
 * Why it failed, or why a done replay read only part of the span: the footage's and the analysis
 * service's reasons, `read_busy` when recordings are busy being read, and `connection` when the
 * socket dropped.
 */
export const REPLAY_END_REASONS = [
  'gone',
  'start_gone',
  'not_written',
  'not_allowed',
  'read_busy',
  'busy',
  'decoder',
  'unavailable',
  'connection',
  // The pipeline threw: the replay stopped with an error.
  'pipeline',
  // The detector model chosen for the replay could not be loaded.
  'model',
  // The analysis service said what the replay waited for, then went silent before any footage.
  'not_started',
] as const;

/** The last message. `reason` is empty when done with the whole span; `fragmentsSkipped` counts footage the reader could not use. */
export interface ReplayEndInfo {
  state: string;
  reason: string;
  fragmentsSkipped: number;
}

/**
 * A message of the replay's socket, `events/stream?replay=<replayId>`, one per second of footage.
 * The first carries `start`, each `records` and `reachedMs` (the footage time done so far), the
 * last `end`.
 */
export interface ReplayTraceMessage {
  type: 'replayTrace';
  replayId: string;
  start?: ReplayStartInfo;
  records?: TraceRecord[];
  reachedMs?: number;
  end?: ReplayEndInfo;
  progress?: ReplayProgressInfo;
}

// ---------- Smart search ----------

/** The most items one ranked answer holds. */
export const SMART_SEARCH_LIMIT_MAX = 100;
/** The longest sentence a `describes` condition or a ranked search's `text` holds. */
export const SMART_SEARCH_TEXT_MAX = 200;
/** How sure a reason is, in words: `strong` at 0.8 and above, `good` at `smart_search.min_confidence`. */
export const SMART_SEARCH_WORDS = ['good', 'strong'] as const;
export type SmartSearchWord = (typeof SMART_SEARCH_WORDS)[number];
/** The words of a ranked result: those, and `possible` for one under good that passed its query's floor. A filter never asks for it. */
export const SMART_SEARCH_REASON_WORDS = ['possible', ...SMART_SEARCH_WORDS] as const;
export type SmartSearchReasonWord = (typeof SMART_SEARCH_REASON_WORDS)[number];
/** What a ranked item is: a tracked object's read event, or a scene. */
export const SMART_SEARCH_ITEM_KINDS = ['event', 'scene'] as const;
export type SmartSearchItemKind = (typeof SMART_SEARCH_ITEM_KINDS)[number];
/** Why a reason matched: an attribute's value, the sentence, or its likeness to the object searched by. */
export const SMART_SEARCH_REASON_KINDS = ['attribute', 'describes', 'similar'] as const;
export type SmartSearchReasonKind = (typeof SMART_SEARCH_REASON_KINDS)[number];
/**
 * Why a camera's span was not searched: Smart search is off there, the worker that reads it is
 * away, its text model is not installed, the span is not indexed yet (a re-index is running or
 * footage was never read), or more objects passed the other conditions than one search ranks (its
 * older hours, `too_many`).
 */
export const SMART_SEARCH_NOT_SEARCHED = [
  'module_off',
  'worker_away',
  'model_missing',
  'not_indexed',
  'too_many',
] as const;
export type SmartSearchNotSearchedWhy = (typeof SMART_SEARCH_NOT_SEARCHED)[number];
/**
 * Why the sentence could not be read: the worker that encodes it is away and the box has
 * no vector of it kept, no text model is installed (or sent to the AI host: `model_missing`, with
 * the answer's `missingFamily`), or the encoder refused it (empty after the place and day words,
 * or too long).
 */
export const SMART_SEARCH_TEXT_NOT_READ = ['worker_away', 'model_missing', 'refused'] as const;
export type SmartSearchTextNotRead = (typeof SMART_SEARCH_TEXT_NOT_READ)[number];
/**
 * Why an object cannot be searched by: it has no image vector at all, only vectors of a model no
 * longer in use, or the model in use has no measured image bands.
 */
export const SMART_SEARCH_NOT_COMPARABLE = ['no_vectors', 'other_model', 'not_measured'] as const;
export type SmartSearchNotComparable = (typeof SMART_SEARCH_NOT_COMPARABLE)[number];
/** Where a scene came from. */
export const SMART_SEARCH_SCENE_TRIGGERS = ['interval', 'event', 'motion', 'change'] as const;
export type SmartSearchSceneTrigger = (typeof SMART_SEARCH_SCENE_TRIGGERS)[number];

/**
 * `POST smart-search/search`: a saved filter or the query words of `search/events`, plus the
 * sentence. Times are ISO 8601; the box's own span when absent.
 */
export interface SmartSearchRequest {
  filter?: string;
  text?: string;
  from?: string;
  to?: string;
  cameras?: string[];
  types?: EventType[];
  /** At most `SMART_SEARCH_LIMIT_MAX`; 50 when absent. */
  limit?: number;
  /** Phrases the user took back from the answer's chips: they stay in the sentence. */
  keep?: string[];
  /** An object to find others like ("Find similar"), in place of `text`; 404 when it cannot be seen. */
  similarTo?: string;
  /** With `similarTo`: also objects of other labels than its own. */
  anyLabel?: boolean;
}

/** What a word lifted out of the sentence names. */
export const SMART_SEARCH_CHIP_KINDS = ['camera', 'zone', 'day'] as const;
export type SmartSearchChipKind = (typeof SMART_SEARCH_CHIP_KINDS)[number];

/**
 * A camera or zone name, or a day word, lifted out of the sentence into a removable chip:
 * `id` for a camera or zone, `from` and `to` for a day. `phrase` is the words as written; sent
 * back in `keep`, they stay in the sentence.
 */
export interface SmartSearchChip {
  kind: SmartSearchChipKind;
  phrase: string;
  id: string | null;
  from: string | null;
  to: string | null;
}

/** Why an item ranks where it does: the attribute or the sentence, its score and its word ("strong, 0.31"). */
export interface SmartSearchReason {
  kind: SmartSearchReasonKind;
  /** `<attribute>:<value>` for an attribute, the sentence for `describes`, the source object's id for `similar`. */
  label: string;
  score: number;
  word: SmartSearchReasonWord;
}

export interface SmartSearchItem {
  kind: SmartSearchItemKind;
  /** The event's id, or the scene's. */
  id: string;
  cameraId: string;
  from: string;
  to: string;
  /**
   * Absent on an unranked item: the other conditions' answer alone (no sentence asked or read),
   * which is newest first, not best first.
   */
  score?: number;
  reasons: SmartSearchReason[];
  /**
   * Add-only: the object's label (`person`) and its event's `<source>.<kind>`
   * (`server_analytics.person`), so the result reads as any result of that event; null for a scene,
   * absent from an older box.
   */
  label?: string | null;
  type?: string | null;
  /** Add-only: the object the result is about, so its details can say what was read of it; null for a scene. */
  objectId?: string | null;
}

export interface SmartSearchNotSearched {
  cameraId: string;
  from: string;
  to: string;
  why: SmartSearchNotSearchedWhy;
}

/** The object a "Find similar" search is by, as its chip says it. */
export interface SmartSearchSimilar {
  objectId: string;
  eventId: string | null;
  cameraId: string;
  from: string;
  to: string;
  label: string | null;
  type: string | null;
  /** Why it cannot be searched by; null when it was. */
  notComparable: SmartSearchNotComparable | null;
}

export interface SmartSearchAnswer {
  /** Best first. */
  items: SmartSearchItem[];
  notSearched: SmartSearchNotSearched[];
  /** Null when the sentence was read, or none was asked. */
  textNotRead: SmartSearchTextNotRead | null;
  /** The words lifted out of the sentence, in its order. */
  chips?: SmartSearchChip[];
  /** The object searched by, when `similarTo` was asked (add-only). */
  similar?: SmartSearchSimilar;
  /** Older hours are being read again with the model in use, so some may be missing; for every user (add-only). */
  reindexing?: boolean;
  /**
   * With `textNotRead` `model_missing`: the family of the text model to install, as the model
   * library lists it (`embed-text`); null otherwise (add-only).
   */
  missingFamily?: string | null;
}

export interface SmartSearchAttribute {
  attribute: string;
  value: string;
  confidence: number;
  word: SmartSearchWord | null;
  model: string;
  modelVersion: string;
}

/** `GET smart-search/objects/{id}`. `vector` is null while the object has no vector yet. */
export interface SmartSearchObject {
  attributes: SmartSearchAttribute[];
  vector: { model: string; modelVersion: string } | null;
  /** Whether it has a vector of the model in use, so "Find similar" can answer (add-only). */
  canFindSimilar?: boolean;
}

/** `GET smart-search/scenes/{id}`. */
export interface SmartSearchScene {
  cameraId: string;
  from: string;
  to: string;
  trigger: SmartSearchSceneTrigger;
  stillUrl: string;
}

/** One attribute of the vocabulary: the labels it describes and its values, each with its word. */
export interface SmartSearchVocabularyEntry {
  attribute: string;
  word: string;
  labels: string[];
  values: { value: string; word: string }[];
}

export interface SmartSearchVocabulary {
  version: number;
  items: SmartSearchVocabularyEntry[];
  /** The probability from which an attribute's value reads strong: what an appearance's Strong asks as its least confidence. */
  attributeStrong: number;
}
