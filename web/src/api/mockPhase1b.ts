/*
 * The mock's routes of users and invites, events, the audit log, notifications, cases and
 * shares, the network page, the box's time and the cameras' clocks. Kept apart from mock.ts as
 * mockPtz.ts and mockSettings.ts are. All data is made up; the addresses are documentation ones.
 *
 * Failure conventions for tests and the gallery:
 * - a new user named `Taken` is a 422 on `name`; deleting `you` is a 409 `cannot-delete-yourself`;
 * - the share token `good` opens `Shed break-in`, `expired` is a 403 `share-not-valid` and `full`
 *   a 403 `share-viewers-full`;
 * - the network check fails only for `pushApple`.
 * Off-site archiving is in the backlog: the mock has no archive route.
 */
import type { MockTokenLine } from './mockAccessTokens';
import { seedUpdates, type UpdatesDemoState } from './mockUpdates';
import {
  AUDIT_ACTIONS,
  NOTIFICATION_TRIGGERS,
  PERMISSIONS,
  PHASE_1B_ROUTES,
  PROBLEM_CANNOT_DELETE_YOURSELF,
  PROBLEM_CANNOT_DISMISS_ERROR,
  PROBLEM_CASE_FULL,
  PROBLEM_CLIP_TOO_LONG,
  PROBLEM_CLOCK_SYNC_OFF,
  PROBLEM_UPDATE,
  PROBLEM_FORBIDDEN,
  PROBLEM_INVITE_NOT_VALID,
  PROBLEM_LAST_ADMIN,
  PROBLEM_MAIL_NOT_CONFIGURED,
  PROBLEM_NOT_FOUND,
  PROBLEM_PUSH_ENDPOINT_REFUSED,
  PROBLEM_SHARE_NOT_VALID,
  PROBLEM_SHARE_VIEWERS_FULL,
  PROBLEM_SIGN_IN_REFUSED,
  PROBLEM_TOO_MANY_TESTS,
  PROBLEM_VALIDATION,
  SHARE_DURATIONS,
  type AccessLevel,
  type ApiRoutes,
  type AuditEntryModel,
  type BoxEventModel,
  type BoxTime,
  type Updates,
  type HealthSpan,
  type CameraClock,
  type CameraEventPath,
  type CameraScopeModel,
  type Case,
  type CaseClip,
  type CaseSummary,
  type FieldError,
  type Invite,
  type MailServer,
  type Me,
  type NotificationRule,
  type NotificationTrigger,
  type Permission,
  FEATURE_LEVELS,
  type FeatureLevel,
  type ProblemDetails,
  type PushDevice,
  type DeliverySettings,
  NOTICE_LEVELS,
  type RecordedSegment,
  type ShareLinkModel,
  type UserSummary,
  type EventClass,
  type CountedType,
  type EventKind,
  type Preferences,
} from './types';
import { CASES_FEATURE } from './featureAccess';
import { MOCK_FEATURES, mockFeatureLevels } from './mockFeatures';

/** The mock's copy of the server's `EventClasses`: a vendor kind is an alarm only under an alarm topic. */
const ALARM_TOPICS = [
  'RuleEngine',
  'VideoSource/MotionAlarm',
  'VideoSource/ImageTooBlurry',
  'VideoSource/ImageTooDark',
  'VideoSource/ImageTooBright',
  'VideoSource/GlobalSceneChange',
  'VideoSource/SignalLoss',
  'AudioAnalytics',
  'Device/Trigger/DigitalInput',
  'Device/Trigger/Relay',
  'Device/IO',
  'VideoAnalytics',
].map((topic) => topic.toLowerCase());

export function mockClassOf(source: string, kind: string): EventClass {
  if (source === 'system') return 'status';
  if (!kind.startsWith('vendor.')) return 'alarm';
  const topic = kind.slice('vendor.'.length).toLowerCase();
  return ALARM_TOPICS.some((branch) => topic === branch || topic.startsWith(`${branch}/`))
    ? 'alarm'
    : 'status';
}

/** The mock's copy of `EventClasses.IsCameraStatus`: a camera's status report, for Logs only. */
export function mockIsCameraStatus(source: string, kind: string): boolean {
  return (
    (source === 'onvif_profile_t' || source === 'onvif_profile_m') &&
    mockClassOf(source, kind) === 'status'
  );
}

export type Answer<Body> =
  | { kind: 'ok'; status: 200 | 201 | 202 | 204; body: Body }
  | { kind: 'problem'; problem: ProblemDetails };

export type Phase1bHandlers = {
  [Key in (typeof PHASE_1B_ROUTES)[number]]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

/** The event the demo case's first clip was added from: the shed door, ten hours ago (mockPhase1c seeds it). */
export const SHED_DOOR_EVENT = 'shed-door';

export const ok = <Body>(status: 200 | 201, body: Body): Answer<Body> => ({
  kind: 'ok',
  status,
  body,
});
export const noContent: Answer<undefined> = { kind: 'ok', status: 204, body: undefined };
export const problem = (status: number, title: string, extra: Partial<ProblemDetails> = {}) =>
  ({
    kind: 'problem',
    problem: { type: 'about:blank', title, status, ...extra },
  }) satisfies Answer<never>;
export const invalid = (title: string, errors: FieldError[]) =>
  problem(422, title, { type: PROBLEM_VALIDATION, errors });
export const notFound = (title: string) => problem(404, title, { type: PROBLEM_NOT_FOUND });
export const forbidden = () => problem(403, 'You may not do this', { type: PROBLEM_FORBIDDEN });

export interface Phase1bEnv {
  /** The mock's clock, in Unix milliseconds. */
  now: number;
  /** The name of a camera of the box, or null when there is none of that id. */
  cameraName(cameraId: string): string | null;
  /** What access tokens did, for the audit log. */
  tokenLines?: readonly MockTokenLine[];
  /** Starts with a second administrator, `cleo`. */
  team?: boolean;
  /** A user was deleted, or is no administrator any more. */
  onAdminGone?(userId: string): void;
  /** The share token the request carries in `X-Bullseye-Share`, if any. */
  shareToken(): string | null;
  /** The password of the mock's admin: what `PUT session/password` asks for as the current one. */
  adminPassword: string;
  /** Signs the mock in as a user (an accepted invite does). */
  signInAs(userId: string): void;
  /** The box's time settings as the settings store holds them; `GET time` answers with them. */
  timeSettings?(): Pick<BoxTime, 'zone' | 'clockFormat' | 'dateFormat'>;
  /** The box's `playback.event_lead_in` in seconds, which the session gives every user; the built-in 2 when absent. */
  eventLeadInSeconds?(): number;
  /** `live` makes the mock's signed-in user the live-only `ben`; `view` the View only `ann`. */
  as?: 'live' | 'view';
  /** Feature levels chosen for the signed-in user at start (`?features=`), beyond their preset's. */
  features?: Readonly<Record<string, FeatureLevel>>;
  /** Whether the settings record a camera's events of this source and kind; every kind when absent (the store applies `eventRecordDefault`). */
  recordsEvent?(cameraId: string, source: string, kind: string): boolean;
  /** Whether the global settings record this source and kind (`events.record.*`); every kind when absent (the store applies `eventRecordDefault`). */
  recordsGlobally?(source: string, kind: string): boolean;
  /** Whether a camera's settings (the global ones for `null`) make this source and kind an Alert (`events.counted`); every kind when absent. */
  countsEvent?(cameraId: string | null, source: string, kind: string): boolean;
  /** A camera's effective Alert list (`events.counted`, with its override); none when absent. */
  countedOf?(cameraId: string): CountedType[];
  /** How the demo's updates start (`?updates=`, `mockUpdates.ts`); not checked yet when absent. */
  updates?: UpdatesDemoState;
  /** `updates.check` as the settings hold it. */
  updatesCheck?(): boolean;
  /** `updates.channel` as the settings hold it. */
  updatesChannel?(): 'stable' | 'staging';
  /** `updates.auto` as the settings hold it. */
  updatesAuto?(): 'off' | 'notify' | 'install';
  /** Plain detections added over 30 days on the box's cameras, to try a busy box; none when absent. */
  extraEvents?: number;
  /** The box's cameras, for the matrix's per-camera counts; none when absent. */
  cameraIds?(): string[];
}

export interface Phase1b {
  /** The version the demo runs, as `GET updates` says it: the System page's Server card shows the same. */
  runningVersion(): string;
  handlers: Phase1bHandlers;
  /** The signed-in user. */
  me(): Me;
  /** Whether that user is an administrator who can sign in: the tokens of any other are refused. */
  isActiveAdmin(userId: string): boolean;
  /** Writes a line about an access token to the audit log, as of now. */
  logToken(line: MockTokenLine): void;
  /** Has a user (or no longer) change their password first; see `StoredUser.mustChangePassword`. */
  requirePasswordChange(userId: string, required?: boolean): void;
  /** Back to the user the box starts as: signing out ends an accepted invite's sign-in. */
  resetUser(): void;
  /** Whether the signed-in user may watch the camera live (the one rule of the mock). */
  mayWatch(cameraId: string): boolean;
  /** The name of a user, or null when there is none of that id. */
  userName(userId: string): string | null;
  /** Whether the signed-in user may see an event with this camera: the rule of `GET events`. */
  maySeeEvent(event: Pick<BoxEventModel, 'cameraId' | 'source' | 'kind'>): boolean;
  /** Whether the signed-in user may play back this camera's footage. */
  mayPlayBack(cameraId: string): boolean;
  /** The signed-in user's id: what the per-user review marks are kept under. */
  userId(): string;
  /** Every user's id. */
  userIds(): string[];
  /** Whether the signed-in user holds `ManageSystem`: the administrators. */
  mayManageSystem(): boolean;
  /** Whether the signed-in user may edit this camera's settings. */
  mayEditDevice(cameraId: string): boolean;
  /** The kinds the log holds events of, and those a camera said that were not kept, for one camera or every camera (`EventStore.Kinds`, `SeenKindStore`). */
  cameraKinds(cameraId?: string): { source: string; kind: string }[];
  /**
   * A camera says an event, as the server's ingest takes it: kept in the log unless its kind is
   * switched off for the camera (`events.record.<source>.<kind>`). True when it was kept.
   */
  cameraSays(event: BoxEventModel): boolean;
}

const BASE = 'https://bullseye.example.com';
const PASSWORD_MIN = 10;
const HOUR_MS = 3_600_000;
const MINUTE_MS = 60_000;
const DAY_MS = 24 * HOUR_MS;
const MIN_CLIP_MS = 1000;
const MAX_CLIP_MS = 6 * HOUR_MS;
const MAX_CLIPS_PER_CASE = 100;
/** Cameras this data names that the demo box does not hold as devices. */
const EXTRA_CAMERAS: Readonly<Record<string, string>> = {
  shed: 'Shed',
};
const PERMISSION_NAMES: Readonly<Record<Permission, string>> = {
  live: 'Live',
  playback: 'Playback',
  playbackDownload: 'Playback download',
  deleteFootage: 'Delete footage',
  editDeviceSettings: 'Edit device settings',
  removeDevice: 'Remove device',
  talk: 'Talk through the camera',
  ptz: 'Move the camera (PTZ)',
  switchMode: 'Switch the mode',
};
/** Each permission and the one it needs. */
const NEEDS: Readonly<Partial<Record<Permission, Permission>>> = {
  playback: 'live',
  playbackDownload: 'playback',
  deleteFootage: 'playback',
  editDeviceSettings: 'live',
  removeDevice: 'editDeviceSettings',
  talk: 'live',
  ptz: 'live',
};
const ALL_CAMERAS: CameraScopeModel = { kind: 'allExcept', cameras: [] };
const NO_CAMERAS: CameraScopeModel = { kind: 'noneExcept', cameras: [] };

function presetPermissions(level: AccessLevel, custom: Permission[] = []): Permission[] {
  if (level === 'full') return [...PERMISSIONS];
  if (level === 'viewOnly') return ['live', 'playback', 'playbackDownload'];
  if (level === 'liveOnly') return ['live'];
  return PERMISSIONS.filter((permission) => custom.includes(permission));
}

/** "Playback download needs Playback.", one for each missing parent. */
function nestingErrors(permissions: Permission[]): FieldError[] {
  if (permissions.length === 0) {
    return [{ path: 'permissions', message: 'Choose at least one permission.' }];
  }
  return permissions.flatMap((permission) => {
    const parent = NEEDS[permission];
    return parent === undefined || permissions.includes(parent)
      ? []
      : [
          {
            path: 'permissions',
            message: `${PERMISSION_NAMES[permission]} needs ${PERMISSION_NAMES[parent]}.`,
          },
        ];
  });
}

const inScope = (scope: CameraScopeModel, cameraId: string) =>
  scope.kind === 'allExcept' ? !scope.cameras.includes(cameraId) : scope.cameras.includes(cameraId);

interface StoredUser extends Omit<UserSummary, 'isYou' | 'features'> {
  /** The feature levels chosen (permissions layer 1); a feature left out follows the preset. */
  chosen?: Record<string, FeatureLevel>;
  /** Set while the user has an invite to accept. */
  inviteToken?: string;
  /**
   * Makes the app show the change-password screen first, and every route but `GET session`,
   * `PUT session/password` and `DELETE session` answer 403 `password-change-required`. An admin
   * setting the user's password sets it; changing the password clears it.
   */
  mustChangePassword?: boolean;
}

/** The password of the mock's `ann` and `ben` (test value); the admin's is `adminPassword`. */
export const MOCK_USER_PASSWORD = 'made-up-password-1';

interface StoredCase extends Case {
  ownerId: string;
}

/** The rows only an admin has: a user sees the other system rows, such as the recorder not answering. */
const ADMIN_ONLY_TRIGGERS: readonly NotificationTrigger[] = [
  'storage_problem',
  'cameras_down_together',
  'cameras_down_together_ended',
  'access_token_expiring',
];

const DEFAULT_ON: Readonly<Record<string, { push: boolean; email: boolean }>> = {
  camera_offline: { push: true, email: true },
  camera_online: { push: true, email: false },
  recorder_unreachable: { push: true, email: true },
  bullseye_offline: { push: true, email: true },
  storage_problem: { push: true, email: true },
  // Camera and recording health: errors by push and e-mail, warnings and recoveries by push, for admins.
  camera_stream_down: { push: true, email: true },
  camera_stream_down_ended: { push: true, email: false },
  camera_stream_flapping: { push: true, email: false },
  camera_stream_flapping_ended: { push: true, email: false },
  recording_degraded: { push: true, email: false },
  recording_degraded_ended: { push: true, email: false },
  recording_gaps: { push: true, email: false },
  recording_gaps_ended: { push: true, email: false },
  cameras_down_together: { push: true, email: true },
  cameras_down_together_ended: { push: true, email: false },
  access_token_expiring: { push: true, email: false },
  'onvif_profile_t.tamper': { push: true, email: false },
  'onvif_profile_m.person': { push: true, email: false },
  'onvif_profile_m.vehicle': { push: true, email: false },
  'onvif_profile_m.face': { push: true, email: false },
  'onvif_profile_m.plate': { push: true, email: false },
  'onvif_profile_m.line_cross': { push: true, email: false },
  'onvif_profile_m.intrusion': { push: true, email: false },
  'server_analytics.person': { push: true, email: false },
  'server_analytics.vehicle': { push: true, email: false },
  'server_analytics.animal': { push: true, email: false },
};

/**
 * The demo box's alert rules as day one made them: one from the Gate's alert zone,
 * and "Objects anywhere" for the cameras with none. Each has a row of the matrix, on as the
 * detector rows they came from were; the built-in camera events rule has none.
 */
export const MOCK_ALERT_RULES: readonly { id: string; name: string }[] = [
  { id: 'rule-gate', name: 'Gate' },
  { id: 'rule-anywhere', name: 'Objects anywhere' },
];

const ALERT_RULE_TRIGGERS: readonly NotificationTrigger[] = MOCK_ALERT_RULES.map(
  (rule) => `alert_rule.${rule.id}` as const,
);

function groupOf(trigger: NotificationTrigger): NotificationRule['group'] {
  if (trigger.startsWith('alert_rule.')) return 'alert_rules';
  if (
    trigger === 'camera_offline' ||
    trigger === 'camera_online' ||
    /^(camera_stream_|recording_)/.test(trigger)
  )
    return 'cameras';
  if (trigger.startsWith('onvif_profile_t.')) return 'onvif_profile_t';
  if (trigger.startsWith('onvif_profile_m.')) return 'onvif_profile_m';
  if (trigger.startsWith('server_analytics.')) return 'server_analytics';
  return 'system';
}

/** Admins get the system rows; everyone else gets `camera_offline` by push, plus the camera-event rows. */
function defaultChoice(trigger: NotificationTrigger, isAdmin: boolean) {
  const on = ALERT_RULE_TRIGGERS.includes(trigger)
    ? { push: true, email: false }
    : (DEFAULT_ON[trigger] ?? { push: false, email: false });
  if (!isAdmin && (trigger === 'recorder_unreachable' || trigger === 'bullseye_offline'))
    return { push: false, email: false };
  if (isAdmin || groupOf(trigger) !== 'cameras') return { ...on };
  return { push: trigger === 'camera_offline', email: false };
}

const NOTICE_PUSH = 'No device is subscribed to push.';
const NOTICE_MAIL = 'No mail server is set.';
const NOTICE_NO_ADDRESS = 'You have no e-mail address.';

function isTime(value: unknown): value is string {
  return typeof value === 'string' && !Number.isNaN(Date.parse(value));
}

function slug(name: string, taken: (id: string) => boolean): string {
  const base =
    name
      .toLowerCase()
      .replace(/[^a-z0-9]+/g, '-')
      .replace(/^-+|-+$/g, '') || 'user';
  let id = base;
  for (let number = 2; taken(id); number++) id = `${base}-${number}`;
  return id;
}

export function createMockPhase1b(env: Phase1bEnv): Phase1b {
  const { now } = env;
  const at = (offsetMs: number) => new Date(now + offsetMs).toISOString();
  let sequence = 100;
  const next = (prefix: string) => `${prefix}-${++sequence}`;
  const nameOf = (cameraId: string) => env.cameraName(cameraId) ?? EXTRA_CAMERAS[cameraId] ?? null;
  const cameraKnown = (cameraId: string) => nameOf(cameraId) !== null;
  /** What a share calls a camera that was deleted, as the server does (`SharedApi.RemovedCamera`). */
  const REMOVED_CAMERA = 'A removed camera';

  // ---------- Users ----------

  const users: StoredUser[] = [
    {
      id: 'you',
      name: 'Admin',
      email: 'admin@example.com',
      level: 'full',
      permissions: presetPermissions('full'),
      viewScope: ALL_CAMERAS,
      editScope: ALL_CAMERAS,
      status: 'active',
      lastActiveAt: at(0),
    },
    {
      id: 'ann',
      name: 'Ann',
      email: 'ann@example.com',
      level: 'viewOnly',
      permissions: presetPermissions('viewOnly'),
      viewScope: ALL_CAMERAS,
      editScope: NO_CAMERAS,
      status: 'active',
      lastActiveAt: at(-2 * HOUR_MS),
    },
    {
      id: 'ben',
      name: 'Ben',
      email: null,
      level: 'liveOnly',
      permissions: presetPermissions('liveOnly'),
      viewScope: { kind: 'noneExcept', cameras: ['gate'] },
      editScope: NO_CAMERAS,
      status: 'active',
      lastActiveAt: at(-DAY_MS),
    },
    ...(env.team === true
      ? [
          {
            id: 'cleo',
            name: 'Cleo',
            email: null,
            level: 'full' as const,
            permissions: presetPermissions('full'),
            viewScope: ALL_CAMERAS,
            editScope: ALL_CAMERAS,
            status: 'active' as const,
            lastActiveAt: at(-HOUR_MS),
          },
        ]
      : []),
  ];
  const startId = env.as === 'live' ? 'ben' : env.as === 'view' ? 'ann' : 'you';
  let currentId = startId;
  const starting = users.find((user) => user.id === startId);
  if (starting && env.features !== undefined) {
    starting.chosen = { ...starting.chosen, ...env.features };
  }
  /** Each user's password, for `PUT session/password` to check against. */
  const passwords = new Map<string, string>([
    ['you', env.adminPassword],
    ['ann', MOCK_USER_PASSWORD],
    ['ben', MOCK_USER_PASSWORD],
  ]);
  const current = (): StoredUser => {
    const found = users.find((user) => user.id === currentId) ?? users[0];
    if (!found) throw new Error('The mock has no users');
    return found;
  };
  const isAdmin = () => current().level === 'full';
  const levelsOf = (user: StoredUser) =>
    mockFeatureLevels(user.level, user.permissions, user.chosen);
  /** The signed-in user's level of a feature, as the box decides it. */
  const featureNow = (feature: string): FeatureLevel => levelsOf(current())[feature] ?? 'none';
  /** The levels of a request: a 422 on `features` for a feature the box does not have. */
  const featureErrors = (
    requested: Record<string, FeatureLevel | null> | undefined,
  ): FieldError[] =>
    Object.entries(requested ?? {}).flatMap(([id, level]) =>
      !MOCK_FEATURES.some((feature) => feature.id === id)
        ? [{ path: 'features', message: 'One of the features is not one Bullseye offers.' }]
        : level !== null && !(FEATURE_LEVELS as readonly string[]).includes(level)
          ? [{ path: `features.${id}`, message: 'Choose none, view or manage.' }]
          : [],
    );
  const applyFeatures = (
    user: StoredUser,
    requested: Record<string, FeatureLevel | null> | undefined,
  ) => {
    if (requested === undefined) return;
    const merged: Record<string, FeatureLevel | null> = { ...user.chosen, ...requested };
    user.chosen = Object.fromEntries(
      Object.entries(merged).flatMap(([id, level]) => (level === null ? [] : [[id, level]])),
    );
  };
  const may = (permission: Permission) => current().permissions.includes(permission);
  const mayWatch = (cameraId: string) => may('live') && inScope(current().viewScope, cameraId);
  const summary = (user: StoredUser): UserSummary => ({
    id: user.id,
    name: user.name,
    email: user.email,
    level: user.level,
    permissions: [...user.permissions],
    viewScope: user.viewScope,
    editScope: user.editScope,
    status: user.status,
    lastActiveAt: user.lastActiveAt,
    isYou: user.id === currentId,
    features: levelsOf(user),
  });
  const userNamed = (name: string, except?: string) =>
    users.some(
      (user) => user.id !== except && user.name.toLowerCase() === name.trim().toLowerCase(),
    ) || name.trim().toLowerCase() === 'taken';
  const adminsLeft = (except: string) =>
    users.some((user) => user.id !== except && user.level === 'full' && user.status !== 'disabled');

  const invites = new Map<string, { userId: string; expiresAt: string }>();
  const makeInvite = (user: StoredUser): Invite => {
    if (user.inviteToken !== undefined) invites.delete(user.inviteToken);
    const token = next('invite-token');
    const expiresAt = at(7 * DAY_MS);
    user.inviteToken = token;
    user.status = 'invited';
    invites.set(token, { userId: user.id, expiresAt });
    return {
      link: `${BASE}/#/invite/${token}`,
      expiresAt,
      emailed: mail.configured && user.email !== null,
    };
  };
  const adminOnly = <Result>(then: () => Answer<Result>): Answer<Result> =>
    isAdmin() ? then() : forbidden();

  // ---------- Updates ----------

  // Before any check: the running version, nothing offered, the updater there and waiting; `?updates=` starts it in another state.
  const updates: Updates = seedUpdates(env.updates ?? null, at);
  // The version check's switch and channel are the settings' own.
  const updatesNow = (): Updates => ({
    ...updates,
    // `?updates=off` starts it off whatever the settings say.
    check: updates.check && (env.updatesCheck?.() ?? true),
    channel: env.updatesChannel?.() ?? updates.channel,
    auto: env.updatesAuto?.() ?? updates.auto,
  });
  const updateRefused = (reason: string, title: string) =>
    problem(409, title, { type: PROBLEM_UPDATE, reason });

  // ---------- Events ----------

  const events: BoxEventModel[] = [];
  // The open warnings an admin dismissed on System, Health.
  const dismissedProblems = new Set<string>();
  // The kinds a camera said that were not kept, their Detect being off (`SeenKindStore`): the Event types tree lists them.
  const seenKinds: { cameraId: string; source: string; kind: string }[] = [];
  const addEvent = (
    source: string,
    kind: string,
    cameraId: string | null,
    severity: BoxEventModel['severity'],
    startOffset: number,
    durationMs: number | null,
    message: string,
    reason?: string,
  ) => {
    events.push({
      id: next('event'),
      source,
      kind,
      cameraId,
      severity,
      start: at(startOffset),
      end: durationMs === null ? null : at(startOffset + durationMs),
      message,
      ...(reason === undefined ? {} : { reason }),
    });
  };
  addEvent(
    'system',
    'storage_problem',
    null,
    'warning',
    -5 * HOUR_MS,
    HOUR_MS,
    'The disk was almost full.',
  );
  addEvent(
    'system',
    'camera_offline',
    'orchard',
    'error',
    -8 * HOUR_MS,
    10 * MINUTE_MS,
    'Orchard was offline for 10 minutes.',
  );
  addEvent(
    'system',
    'recorder_unreachable',
    null,
    'error',
    -3 * HOUR_MS,
    2 * MINUTE_MS,
    'The recorder did not answer for 2 minutes.',
  );
  // Rows in a row that only an administrator sees, so that a restricted user's scan has to follow `next`.
  addEvent(
    'system',
    'storage_problem',
    null,
    'warning',
    -25 * HOUR_MS,
    20 * MINUTE_MS,
    'The disk was slow for 20 minutes.',
  );
  addEvent(
    'system',
    'storage_problem',
    null,
    'warning',
    -12 * HOUR_MS,
    30 * MINUTE_MS,
    'The disk was slow for 30 minutes.',
  );
  addEvent(
    'system',
    'camera_offline',
    'cellar',
    'error',
    -26 * HOUR_MS,
    HOUR_MS,
    'Cellar was offline for an hour.',
  );
  addEvent(
    'system',
    'camera_offline',
    'workshop',
    'error',
    -30 * MINUTE_MS,
    null,
    'Workshop is offline.',
  );
  // Camera health problems (System, Health): two open warnings, one that came back, and two over,
  // with their episodes and lost footage.
  const addProblem = (
    kind: string,
    cameraId: string | null,
    severity: BoxEventModel['severity'],
    startOffset: number,
    durationMs: number | null,
    message: string,
    count: number,
    lostSeconds: number,
  ) => {
    addEvent('system', kind, cameraId, severity, startOffset, durationMs, message);
    const added = events[events.length - 1];
    if (added) Object.assign(added, { count, lostSeconds });
  };
  addProblem(
    'recording_degraded',
    'yard',
    'warning',
    -40 * MINUTE_MS,
    null,
    'Yard is recording in low quality only: its main stream keeps dropping.',
    3,
    720,
  );
  addProblem(
    'camera_stream_flapping',
    'cellar',
    'warning',
    -12 * MINUTE_MS,
    null,
    'The sub stream of Cellar keeps dropping its connection.',
    1,
    0,
  );
  addProblem(
    'cameras_down_together',
    null,
    'error',
    -(3 * HOUR_MS + 20 * MINUTE_MS),
    HOUR_MS + 37 * MINUTE_MS,
    '3 cameras lost their streams at once.',
    2,
    5280,
  );
  addProblem(
    'camera_stream_down',
    'orchard',
    'warning',
    -(6 * HOUR_MS),
    25 * MINUTE_MS,
    'The detection stream of Orchard sends no video.',
    1,
    0,
  );
  addEvent('onvif_profile_m', 'vehicle', 'gate', 'info', -2 * HOUR_MS, 9000, 'Gate: vehicle');
  addEvent(
    'onvif_profile_t',
    'vendor.RuleEngine/CellMotion',
    'gate',
    'info',
    -90 * MINUTE_MS,
    6000,
    'Gate: cell motion',
  );
  // A camera's status reports, as ONVIF PullPoint brings them: kept, but never alarms (EventClasses).
  for (const [kind, ago, message] of [
    ['vendor.Monitoring/ProcessorUsage', 95 * MINUTE_MS, 'Gate: processor load 82 %.'],
    ['vendor.Monitoring/OperatingTime/LastReboot', 100 * MINUTE_MS, 'Gate restarted.'],
    [
      'vendor.Monitoring/OperatingTime/LastClockSynchronization',
      105 * MINUTE_MS,
      'Gate synchronised its clock.',
    ],
    [
      'vendor.Device/HardwareFailure/StorageFailure',
      110 * MINUTE_MS,
      'Gate reports a problem with its SD card.',
    ],
  ] as const) {
    addEvent('onvif_profile_t', kind, 'gate', 'info', -ago, 1000, message);
  }
  // A rule of the camera's own with a long name, so that long words are seen to fit.
  addEvent(
    'onvif_profile_t',
    'vendor.RuleEngine/MyRuleDetector/ObjectLeftBehindNearTheSouthLoadingBayGate',
    'gate',
    'info',
    -91 * MINUTE_MS,
    5000,
    'Gate: an object was left behind near the south loading bay gate.',
  );
  addEvent('onvif_profile_t', 'tamper', 'gate', 'warning', -45 * MINUTE_MS, null, 'Gate: tamper');
  addEvent('onvif_profile_m', 'person', 'gate', 'info', -20 * MINUTE_MS, 8000, 'Gate: person');
  addEvent('onvif_profile_t', 'motion', 'gate', 'info', -10 * MINUTE_MS, 14_000, 'Gate: motion');
  // Bullseye's outages (everyone sees them) and a disconnect of Yard, where the footage is not:
  // the power was lost until the footage begins six hours ago, it was stopped inside the gap two
  // hours ago, and Yard was away for an hour before both. The timeline draws them as gray bands.
  addEvent(
    'system',
    'bullseye_offline',
    null,
    'error',
    -(7 * HOUR_MS + 50 * MINUTE_MS),
    HOUR_MS + 50 * MINUTE_MS,
    'Bullseye was down: the power was lost.',
    'lost_power',
  );
  addEvent(
    'system',
    'bullseye_offline',
    null,
    'error',
    -118 * MINUTE_MS,
    6 * MINUTE_MS,
    'Bullseye was down: it was stopped.',
    'stopped',
  );
  addEvent(
    'system',
    'camera_offline',
    'yard',
    'error',
    -10 * HOUR_MS,
    HOUR_MS,
    'Yard was offline for an hour.',
  );
  // A busy box (`extraEvents`): plain detections spread over 30 days, on the same cameras each run.
  if (env.extraEvents !== undefined && env.extraEvents > 0) {
    const cameras = env.cameraIds?.() ?? [];
    const kinds = ['motion', 'person', 'vehicle'] as const;
    let state = 7;
    const random = () => {
      state = (Math.imul(state, 1_103_515_245) + 12_345) >>> 0;
      return state / 4_294_967_296;
    };
    for (let made = 0; made < env.extraEvents; made++) {
      const camera = cameras[Math.floor(random() * cameras.length)] ?? 'gate';
      const kind = kinds[Math.floor(random() * kinds.length)] ?? 'motion';
      const offset = -Math.floor(random() * 30 * 24 * HOUR_MS);
      const length = 5000 + Math.floor(random() * 55_000);
      addEvent('onvif_profile_m', kind, camera, 'info', offset, length, `${camera}: ${kind}`);
    }
  }
  // Newest first, whatever order they were made in.
  events.sort((a, b) => Date.parse(b.start) - Date.parse(a.start));

  /** What the signed-in user may see: system events are for admins; camera events follow Live and the view scope. */
  // Like the server's `EventsApi.MaySee`: `system.recorder_unreachable` and `system.bullseye_offline` are for everyone, any other
  // event without a camera is for admins. (The server gates camera events on `ViewEvents`; the mock on Live.)
  const maySeeEvent = (event: Pick<BoxEventModel, 'cameraId' | 'source' | 'kind'>) =>
    event.cameraId === null
      ? (event.source === 'system' &&
          (event.kind === 'recorder_unreachable' || event.kind === 'bullseye_offline')) ||
        isAdmin()
      : mayWatch(event.cameraId);
  const visibleEvents = () => events.filter(maySeeEvent);

  /** Reads `limit`, `from` and `to` of a listing; a refused value is the 422 the server gives. */
  function listingErrors(query: URLSearchParams): FieldError[] {
    const errors: FieldError[] = [];
    const limit = query.get('limit');
    if (limit !== null && !(/^\d+$/.test(limit) && Number(limit) >= 1 && Number(limit) <= 500)) {
      errors.push({ path: 'limit', message: 'The limit must be 1 to 500.' });
    }
    for (const name of ['from', 'to']) {
      const value = query.get(name);
      if (value !== null && !isTime(value)) {
        errors.push({ path: name, message: 'Must be an ISO 8601 time.' });
      }
    }
    return errors;
  }

  /** Newest-first rows cut by `from`, `to`, `before` and `limit`; `startOf` gives a row's time. */
  function page<Row extends { id: string }>(
    rows: Row[],
    query: URLSearchParams,
    startOf: (row: Row) => string,
    /** Where to page from; the query's `before` when not given. */
    cursor?: string | null,
  ): Row[] {
    const from = query.get('from');
    const to = query.get('to');
    const before = cursor === undefined ? query.get('before') : cursor;
    let kept = rows.filter(
      (row) =>
        (from === null || startOf(row) >= new Date(from).toISOString()) &&
        (to === null || startOf(row) <= new Date(to).toISOString()),
    );
    if (before !== null) {
      const index = kept.findIndex((row) => row.id === before);
      kept = index < 0 ? [] : kept.slice(index + 1);
    }
    return kept.slice(0, Number(query.get('limit') ?? 100));
  }

  // ---------- Audit ----------

  const audit: AuditEntryModel[] = [];
  /** The access token each entry is about, by the entry's id. */
  const auditedTokens = new Map<string, string>();
  const addAudit = (
    minutesAgo: number,
    action: (typeof AUDIT_ACTIONS)[number],
    actorKind: AuditEntryModel['actorKind'],
    actorName: string | null,
    cameraId: string | null,
    description: string,
    outcome: AuditEntryModel['outcome'] = 'done',
    count = 1,
  ) => {
    audit.push({
      id: `audit-${audit.length + 1}`,
      at: at(-minutesAgo * MINUTE_MS),
      actorKind,
      actorName,
      action,
      outcome,
      cameraId,
      description,
      count,
    });
  };
  // Twenty-six rows over two days, newest first: each kind of action shows at least once.
  addAudit(5, 'live_viewed', 'user', 'Ann', 'gate', 'Ann watched Gate, main stream.');
  addAudit(
    12,
    'playback_viewed',
    'user',
    'Ann',
    'yard',
    'Ann watched a recording of Yard, sub stream.',
  );
  addAudit(
    25,
    'access_refused',
    'user',
    'Ben',
    'yard',
    'Ben tried to open a recording of Yard and was refused.',
    'refused',
    4,
  );
  addAudit(
    40,
    'case_downloaded',
    'user',
    'Admin',
    null,
    'Admin downloaded the case Shed break-in.',
  );
  addAudit(45, 'clip_downloaded', 'user', 'Admin', 'gate', 'Admin downloaded a clip of Gate.');
  addAudit(
    55,
    'share_opened',
    'share',
    'Shed break-in',
    null,
    'A viewer opened the share link of Shed break-in.',
  );
  addAudit(
    70,
    'share_refused',
    'share',
    null,
    null,
    'A viewer was refused: the share link has expired.',
    'refused',
  );
  addAudit(
    90,
    'share_created',
    'user',
    'Admin',
    null,
    'Admin made a share link for Shed break-in.',
  );
  addAudit(
    100,
    'talk_session',
    'user',
    'Ann',
    'gate',
    'Ann talked through Gate for 8 s, over its ONVIF backchannel.',
  );
  addAudit(
    110,
    'talk_refused',
    'user',
    'Ben',
    'gate',
    'Ben was refused talking through Gate (no talk permission).',
    'refused',
  );
  addAudit(
    112,
    'alert_rule_changed',
    'user',
    'Admin',
    null,
    'Admin created the alert rule Gate at night.',
  );
  addAudit(114, 'armed_changed', 'user', 'Ann', null, 'Ann disarmed Bullseye.');
  addAudit(116, 'filter_changed', 'user', 'Admin', null, 'Admin created the filter Front door.');
  addAudit(
    117,
    'subscription_changed',
    'user',
    'Admin',
    null,
    'Admin subscribed Ann to the filter Front door.',
  );
  addAudit(
    118,
    'filter_rule_changed',
    'user',
    'Admin',
    null,
    'Admin added the urgency rule to the filter Front door.',
  );
  addAudit(
    119,
    'delivery_changed',
    'user',
    'Ann',
    null,
    'Ann changed how notices reach them: quiet hours.',
  );
  addAudit(
    119,
    'notice_tested',
    'user',
    'Ann',
    null,
    'Ann sent themselves a test notice of the filter Gate.',
  );
  addAudit(
    119,
    'module_data_deleted',
    'user',
    'Admin',
    null,
    'Admin deleted the data of a module.',
  );
  addAudit(
    119,
    'read_grant_issued',
    'user',
    'Admin',
    'gate',
    'Admin let the AI host read recordings of this camera for a re-index, for 6 hours.',
  );
  addAudit(
    119,
    'list_changed',
    'user',
    'Admin',
    null,
    'Admin put "Person C" on the list Staff of Face recognition.',
  );
  addAudit(
    119,
    'reindex_cancelled',
    'user',
    'Admin',
    'gate',
    'Admin cancelled re-analysing the footage of this camera for Licence plates; what it had done stays.',
  );
  addAudit(
    119,
    'identity_changed',
    'user',
    'Admin',
    null,
    'Admin renamed a person of Face recognition "Person C".',
  );
  addAudit(
    119,
    'identity_delete_started',
    'user',
    'Admin',
    null,
    'Admin started deleting "Person C" of Face recognition: their samples, their lists\' entries, their reviews and the faces of every sighting that named or suggested them.',
  );
  addAudit(
    119,
    'identity_deleted',
    'user',
    'Admin',
    null,
    'Admin deleted "Person C" of Face recognition, with their samples, their lists\' entries, their reviews and the faces of every sighting that named or suggested them; the events stay, as a deleted person\'s.',
  );
  addAudit(
    119,
    'identity_merged',
    'user',
    'Admin',
    null,
    'Admin merged a merged person into "Person A" of Face recognition: that person\'s samples (the best 20 kept), lists, reviews and sightings are theirs now, and filters of that person find them.',
  );
  addAudit(
    119,
    'model_changed',
    'user',
    'Admin',
    null,
    'Admin downloaded the model yolo11n: done.',
  );
  addAudit(
    119,
    'ptz_follow',
    'user',
    'Admin',
    'yard',
    'Admin started a follow of a person on Yard.',
  );
  addAudit(
    119,
    'footage_deleted',
    'user',
    'Admin',
    'nvt-3',
    'Admin deleted the footage of nvt-3, a deleted camera.',
  );
  addAudit(
    118,
    'update_requested',
    'user',
    'Admin',
    null,
    'Admin asked to update Bullseye from 0.1.0+3f9c2ab to 0.2.0 (request 01JDA2B3C4D5E6F7G8H9JKMNPQ).',
  );
  addAudit(
    117,
    'update_ended',
    'system',
    'Automatic updates',
    null,
    'The automatic update to Bullseye 0.2.0 was rolled back: 0.1.0 runs again, and 0.2.0 is not installed automatically again. (request 01JDA2B3C4D5E6F7G8H9JKMNPR)',
  );
  addAudit(
    116,
    'static_place_forgotten',
    'user',
    'Admin',
    'dune',
    'Admin forgot an on-screen text place on Dune of Licence plates.',
  );
  addAudit(
    119,
    'switched_mode',
    'user',
    'Admin',
    null,
    'Admin switched the mode to Away until 18:00.',
  );
  addAudit(120, 'share_revoked', 'user', 'Admin', null, 'Admin revoked a share link of Parcel.');
  addAudit(180, 'settings_changed', 'user', 'Admin', null, 'Admin changed the retention settings.');
  addAudit(240, 'mail_settings_changed', 'user', 'Admin', null, 'Admin changed the mail server.');
  addAudit(300, 'device_changed', 'user', 'Admin', 'yard', 'Admin renamed a camera to Yard.');
  addAudit(330, 'device_added', 'user', 'Admin', 'gantry', 'Admin added the camera Gantry.');
  addAudit(360, 'device_deleted', 'user', 'Admin', null, 'Admin removed the camera Cellar.');
  addAudit(
    420,
    'media_replaced',
    'user',
    'Admin',
    null,
    "Admin replaced the recorder's configuration.",
  );
  addAudit(600, 'user_created', 'user', 'Admin', null, 'Admin made the user Ben.');
  addAudit(610, 'invite_accepted', 'user', 'Ben', null, 'Ben accepted an invitation.');
  addAudit(615, 'invite_sent', 'user', 'Admin', null, 'Admin sent an invite to Ben.');
  addAudit(700, 'user_changed', 'user', 'Admin', null, 'Admin changed the access of Ann.');
  addAudit(900, 'user_deleted', 'user', 'Admin', null, 'Admin removed the user Carl.');
  addAudit(1000, 'password_changed', 'user', 'Ann', null, 'Ann changed her password.');
  addAudit(
    1200,
    'sign_in_refused',
    'user',
    'Admin',
    null,
    'Someone tried to sign in as Admin with a wrong password.',
    'refused',
    2,
  );
  addAudit(1300, 'sign_out', 'user', 'Ann', null, 'Ann signed out.');
  addAudit(1500, 'sign_in', 'user', 'Ann', null, 'Ann signed in.');
  addAudit(1800, 'sign_in', 'user', 'Admin', null, 'Admin signed in.');
  addAudit(2700, 'live_viewed', 'user', 'Ben', 'gate', 'Ben watched Gate, sub stream.');
  if (env.tokenLines !== undefined && env.tokenLines.length > 0) {
    for (const line of env.tokenLines) {
      addAudit(
        line.minutesAgo,
        line.action,
        line.actorKind,
        line.name,
        null,
        line.description,
        line.outcome,
      );
      auditedTokens.set(`audit-${String(audit.length)}`, line.tokenId);
    }
    audit.sort((a, b) => b.at.localeCompare(a.at));
  }

  // ---------- Notifications ----------

  const choices = new Map<string, Map<NotificationTrigger, { push: boolean; email: boolean }>>();
  const scopes = new Map<string, CameraScopeModel>();
  const pushDevices = new Map<string, PushDevice[]>();
  const mail: MailServer & { password: boolean } = {
    configured: false,
    host: '',
    port: 587,
    security: 'starttls',
    userName: '',
    passwordSet: false,
    fromAddress: '',
    password: false,
  };
  /** Never the password: only whether one is set. */
  const mailView = (): MailServer => ({
    configured: mail.configured,
    host: mail.host,
    port: mail.port,
    security: mail.security,
    userName: mail.userName,
    passwordSet: mail.passwordSet,
    fromAddress: mail.fromAddress,
  });
  const myDevices = () => pushDevices.get(currentId) ?? [];
  /** When a device's test last went, as the box's one gate per user: one every 10 s. */
  let lastDeviceTest: number | null = null;
  /** Each user's delivery settings; none: every channel for every level. */
  const deliveries = new Map<string, DeliverySettings>();
  /** Each user's own preferences, by user id: a user reads and writes only their own. */
  const preferences = new Map<string, Preferences>();
  const deliveryOf = (userId: string): DeliverySettings => {
    const stored = deliveries.get(userId);
    const paused = stored?.pausedUntil ?? null;
    const base: DeliverySettings = stored ?? {
      channels: {
        normal: ['push', 'email'],
        important: ['push', 'email'],
        critical: ['push', 'email'],
      },
      quietHours: null,
      timeZone: null,
      boxTimeZone: 'Europe/Berlin',
      pausedUntil: null,
      available: ['push', 'email'],
      unreachable: [],
    };
    const noMail = !mail.configured
      ? NOTICE_MAIL
      : users.find((one) => one.id === userId)?.email
        ? null
        : NOTICE_NO_ADDRESS;
    return {
      ...base,
      unreachable: [
        ...((pushDevices.get(userId) ?? []).length > 0
          ? []
          : [{ channel: 'push', reason: NOTICE_PUSH }]),
        ...(noMail === null ? [] : [{ channel: 'email', reason: noMail }]),
      ],
      pausedUntil: paused !== null && Date.parse(paused) > env.now ? paused : null,
    };
  };

  /**
   * Whether a camera-event row can notify, over the cameras the user may see (the server's
   * `NotificationsApi.ReachOf`): how many do not detect its type, how many detect it but do not
   * make it an Alert, and "off" only when that holds on every one. With no camera to see, the
   * global settings decide.
   */
  function reachOf(trigger: NotificationTrigger) {
    const none = {
      recordedOff: false,
      alertOff: false,
      cameras: 0,
      recordedOffCameras: 0,
      alertOffCameras: 0,
    };
    const dot = trigger.indexOf('.');
    if (dot < 0) return none;
    const source = trigger.slice(0, dot);
    const kind = trigger.slice(dot + 1);
    const detects = (cameraId: string | null) =>
      (cameraId === null
        ? env.recordsGlobally?.(source, kind)
        : env.recordsEvent?.(cameraId, source, kind)) !== false;
    const alerts = (cameraId: string | null) => env.countsEvent?.(cameraId, source, kind) !== false;
    const seen = (env.cameraIds?.() ?? []).filter(mayWatch);
    if (seen.length === 0) {
      const notDetected = !detects(null);
      return { ...none, recordedOff: notDetected, alertOff: !notDetected && !alerts(null) };
    }
    const recordedOffCameras = seen.filter((id) => !detects(id)).length;
    const alertOffCameras = seen.filter((id) => detects(id) && !alerts(id)).length;
    return {
      recordedOff: recordedOffCameras === seen.length,
      alertOff: alertOffCameras === seen.length,
      cameras: seen.length,
      recordedOffCameras,
      alertOffCameras,
    };
  }

  function rulesView() {
    const own = choices.get(currentId);
    const admin = isAdmin();
    const pushAvailable = myDevices().length > 0;
    const emailAvailable = mail.configured && current().email !== null;
    const reasons = [
      pushAvailable ? null : NOTICE_PUSH,
      emailAvailable ? null : !mail.configured ? NOTICE_MAIL : NOTICE_NO_ADDRESS,
    ].filter((reason) => reason !== null);
    const triggers: readonly NotificationTrigger[] = [
      ...NOTIFICATION_TRIGGERS,
      ...ALERT_RULE_TRIGGERS,
    ];
    const rules: NotificationRule[] = triggers
      .filter((trigger) => admin || !ADMIN_ONLY_TRIGGERS.includes(trigger))
      .map((trigger) => ({
        trigger,
        group: groupOf(trigger),
        ...(own?.get(trigger) ?? defaultChoice(trigger, admin)),
        pushAvailable,
        emailAvailable,
        unavailableReason: reasons.length === 0 ? null : reasons.join(' '),
        // An alert rule's row is not one event type: like the box's own rows, it has no reach to tell.
        ...(trigger.startsWith('alert_rule.') ? reachOf('camera_offline') : reachOf(trigger)),
        name: MOCK_ALERT_RULES.find((rule) => `alert_rule.${rule.id}` === trigger)?.name ?? null,
      }));
    return { rules, cameras: scopes.get(currentId) ?? ALL_CAMERAS };
  }

  // ---------- Cases ----------

  const cases: StoredCase[] = [];
  /** A share's token and the case it opens. `good` is the demo box's. */
  const tokens = new Map<string, { caseId: string; shareId: string }>([
    ['good', { caseId: 'shed-break-in', shareId: 'share-1' }],
  ]);
  const clip = (
    id: string,
    cameraId: string,
    stream: CaseClip['stream'],
    startOffset: number,
    minutes: number,
    note: string,
    eventId: string | null = null,
  ): CaseClip => ({
    id,
    cameraId,
    cameraName: nameOf(cameraId) ?? REMOVED_CAMERA,
    stream,
    start: at(startOffset),
    end: at(startOffset + minutes * MINUTE_MS),
    note,
    addedBy: 'Admin',
    addedAt: at(-3 * HOUR_MS),
    eventId,
  });
  cases.push(
    {
      id: 'shed-break-in',
      ownerId: 'you',
      title: 'Shed break-in',
      summary: 'The shed door was forced at night. Two cameras saw the person leave.',
      status: 'open',
      ownerName: 'Admin',
      createdAt: at(-5 * HOUR_MS),
      updatedAt: at(-2 * HOUR_MS),
      clips: [
        clip('clip-1', 'shed', 'main', -10 * HOUR_MS, 3, 'The door opens.', SHED_DOOR_EVENT),
        clip('clip-2', 'shed', 'sub', -10 * HOUR_MS + 5 * MINUTE_MS, 2, ''),
        clip('clip-3', 'gate', 'main', -10 * HOUR_MS + 8 * MINUTE_MS, 4, 'Leaves by the gate.'),
      ],
      shares: [
        {
          id: 'share-1',
          createdAt: at(-90 * MINUTE_MS),
          expiresAt: at(3 * DAY_MS),
          maxViewers: 3,
          viewers: 1,
          state: 'active',
        },
      ],
      canShare: true,
    },
    {
      id: 'parcel',
      ownerId: 'you',
      title: 'Parcel',
      summary: '',
      status: 'open',
      ownerName: 'Admin',
      createdAt: at(-DAY_MS),
      updatedAt: at(-DAY_MS),
      clips: [],
      shares: [],
      canShare: true,
    },
  );
  // Permissions layer 1: a case is its owner's; cases at manage (an admin too) reach every case.
  const myCases = () =>
    featureNow(CASES_FEATURE) === 'manage'
      ? cases
      : featureNow(CASES_FEATURE) === 'view'
        ? cases.filter((c) => c.ownerId === currentId)
        : [];
  const mayChangeCases = () => featureNow(CASES_FEATURE) !== 'none';
  const mayDeleteCase = (c: StoredCase) => myCases().includes(c);
  const shareState = (share: ShareLinkModel): ShareLinkModel['state'] =>
    share.state === 'active' && Date.parse(share.expiresAt) <= now ? 'expired' : share.state;
  const caseView = (c: StoredCase): Case => ({
    id: c.id,
    title: c.title,
    summary: c.summary,
    status: c.status,
    ownerName: c.ownerName,
    createdAt: c.createdAt,
    updatedAt: c.updatedAt,
    clips: c.clips,
    shares: c.shares.map((share) => ({ ...share, state: shareState(share) })),
    canShare:
      may('playbackDownload') &&
      c.clips.every((item) => inScope(current().viewScope, item.cameraId)),
    canEdit: mayDeleteCase(c),
    canDelete: mayDeleteCase(c),
  });
  const summaryOf = (c: StoredCase): CaseSummary => ({
    id: c.id,
    title: c.title,
    status: c.status,
    clipCount: c.clips.length,
    cameraIds: [...new Set(c.clips.map((item) => item.cameraId))].sort(),
    ownerName: c.ownerName,
    updatedAt: c.updatedAt,
    canDelete: mayDeleteCase(c),
  });
  /** A case the user may see, or the 404 the server gives for a case that is not theirs. */
  const withCase = <Result>(
    caseId: string,
    then: (c: StoredCase) => Answer<Result>,
  ): Answer<Result> => {
    if (!may('playback') || featureNow(CASES_FEATURE) === 'none') return forbidden();
    const found = myCases().find((c) => c.id === caseId);
    return found ? then(found) : notFound('The case was not found');
  };
  /** A change to a case: the cases feature at manage, as the box has it. */
  const changingCase = <Result>(
    caseId: string,
    then: (c: StoredCase) => Answer<Result>,
  ): Answer<Result> => withCase(caseId, (c) => (mayChangeCases() ? then(c) : forbidden()));
  const touch = (c: StoredCase) => {
    c.updatedAt = at(0);
  };
  function spanErrors(start: string, end: string): Answer<never> | null {
    const errors: FieldError[] = [];
    if (!isTime(start)) errors.push({ path: 'start', message: 'Must be an ISO 8601 time.' });
    if (!isTime(end)) errors.push({ path: 'end', message: 'Must be an ISO 8601 time.' });
    if (errors.length > 0) return invalid('The clip cannot be used as it is', errors);
    const length = Date.parse(end) - Date.parse(start);
    if (length < MIN_CLIP_MS || length > MAX_CLIP_MS) {
      return problem(422, 'A clip lasts 1 second to 6 hours', { type: PROBLEM_CLIP_TOO_LONG });
    }
    return null;
  }

  /** The case a share request opens, or the 403 the shared page shows. */
  function sharedCase(): { found: StoredCase; share: ShareLinkModel } | Answer<never> {
    const token = env.shareToken();
    const refused = problem(403, 'This link does not work', { type: PROBLEM_SHARE_NOT_VALID });
    if (token === 'full') {
      return problem(403, 'Every place of this link is taken', {
        type: PROBLEM_SHARE_VIEWERS_FULL,
      });
    }
    const target = token === null ? undefined : tokens.get(token);
    const found = cases.find((c) => c.id === target?.caseId);
    const share = found?.shares.find((s) => s.id === target?.shareId);
    if (!found || !share || shareState(share) !== 'active') return refused;
    return { found, share };
  }
  const isRefusal = (value: unknown): value is Answer<never> =>
    typeof value === 'object' && value !== null && 'kind' in value;

  // ---------- Time and clocks ----------

  const clockOf = (
    cameraId: string,
    state: CameraClock['state'],
    offsetMs: number | null,
    problemText: string | null = null,
    mode: CameraClock['mode'] = 'box',
  ): CameraClock => ({
    cameraId,
    mode,
    state,
    offsetMs,
    measuredAt: offsetMs === null ? null : at(-30_000),
    zoneTakenAs: state === 'in-sync' || state === 'drifting' ? 'posix-rule' : null,
    lastSetAt: state === 'in-sync' ? at(-DAY_MS) : null,
    problem: problemText,
  });
  const clocks = new Map<string, CameraClock>([
    ['gate', clockOf('gate', 'in-sync', 300)],
    ['yard', clockOf('yard', 'drifting', 12_400)],
    ['shed', clockOf('shed', 'refused', null, 'The camera refused the new time.')],
    // The box does not set this camera's time (its `clock.sync` is off): a sync is 409 `clock-sync-off`.
    ['gantry', clockOf('gantry', 'unmanaged', null, null, 'off')],
  ]);
  const clockFor = (cameraId: string): CameraClock =>
    clocks.get(cameraId) ?? clockOf(cameraId, 'in-sync', 0);
  const eventPaths: Readonly<Record<string, CameraEventPath>> = {
    // `profiles`: the ONVIF profiles each camera says it offers.
    gate: {
      path: 'pullpoint',
      state: 'receiving',
      lastEventAt: at(-10 * MINUTE_MS),
      reason: null,
      profiles: ['S', 'T'],
    },
    yard: {
      path: 'basic',
      state: 'receiving',
      lastEventAt: at(-4 * HOUR_MS),
      reason: null,
      profiles: ['S', 'T', 'M'],
    },
    shed: {
      path: 'none',
      state: 'none',
      lastEventAt: null,
      reason: 'This camera sends no events',
      profiles: null,
    },
    hall: { path: 'none', state: 'none', lastEventAt: null, reason: 'This camera sends no events' },
    // Added a moment ago: the box has not looked at it yet.
    gantry: { path: null, state: 'checking', lastEventAt: null, reason: null },
    // Beyond the box's camera limit for events: the box cannot check it, which is not "none".
    orchard: {
      path: null,
      state: 'blocked',
      lastEventAt: null,
      reason:
        'This server takes events from a limited number of cameras, and this one is beyond it.',
    },
  };

  // ---------- Handlers ----------

  const handlers: Phase1bHandlers = {
    'PUT session/password': (request) => {
      // The current password is the signed-in user's own.
      if (request.currentPassword !== passwords.get(currentId)) {
        return problem(422, 'The current password is wrong', { type: PROBLEM_SIGN_IN_REFUSED });
      }
      if (request.newPassword.length < PASSWORD_MIN) {
        return invalid('The password cannot be used', [
          {
            path: 'newPassword',
            message: `The password must have at least ${PASSWORD_MIN} characters.`,
          },
        ]);
      }
      passwords.set(currentId, request.newPassword);
      delete current().mustChangePassword;
      return noContent;
    },

    'GET users': () =>
      adminOnly(() =>
        ok(200, {
          items: [...users].sort((a, b) => a.name.localeCompare(b.name)).map(summary),
        }),
      ),

    'GET users/features': () => adminOnly(() => ok(200, { items: [...MOCK_FEATURES] })),

    'POST users': (request) =>
      adminOnly(() => {
        const errors: FieldError[] = [];
        const name = request.name.trim();
        if (name === '') errors.push({ path: 'name', message: 'Enter a name.' });
        else if (userNamed(name)) errors.push({ path: 'name', message: 'That name is taken.' });
        if (request.email && !request.email.includes('@')) {
          errors.push({ path: 'email', message: 'Enter an e-mail address.' });
        }
        if (request.password !== undefined && request.password.length < PASSWORD_MIN) {
          errors.push({
            path: 'password',
            message: `The password must have at least ${PASSWORD_MIN} characters.`,
          });
        }
        const permissions = presetPermissions(request.level, request.permissions);
        if (request.level === 'custom') errors.push(...nestingErrors(permissions));
        errors.push(...featureErrors(request.features));
        if (errors.length > 0) return invalid('The user cannot be made like this', errors);
        const user: StoredUser = {
          id: slug(name, (taken) => users.some((u) => u.id === taken)),
          name,
          email: request.email?.trim() || null,
          level: request.level,
          permissions,
          viewScope: request.level === 'full' ? ALL_CAMERAS : request.viewScope,
          editScope:
            request.level === 'full'
              ? ALL_CAMERAS
              : permissions.includes('editDeviceSettings')
                ? (request.editScope ?? NO_CAMERAS)
                : NO_CAMERAS,
          status: 'active',
          lastActiveAt: null,
          ...(request.level === 'full' || request.features === undefined
            ? {}
            : { chosen: { ...request.features } }),
        };
        users.push(user);
        if (request.password !== undefined) passwords.set(user.id, request.password);
        const invite = request.password === undefined ? makeInvite(user) : null;
        return ok(201, { user: summary(user), invite });
      }),

    'PATCH users/{userId}': (request, id) =>
      adminOnly(() => {
        const user = users.find((u) => u.id === id);
        if (!user) return notFound('The user was not found');
        const errors: FieldError[] = [];
        if (request.name !== undefined) {
          if (request.name.trim() === '') errors.push({ path: 'name', message: 'Enter a name.' });
          else if (userNamed(request.name, id)) {
            errors.push({ path: 'name', message: 'That name is taken.' });
          }
        }
        const level = request.level ?? user.level;
        const permissions = presetPermissions(level, request.permissions ?? user.permissions);
        if (level === 'custom') errors.push(...nestingErrors(permissions));
        errors.push(...featureErrors(request.features));
        if (errors.length > 0) return invalid('The user cannot be changed like this', errors);
        const losesAdmin = user.level === 'full' && (level !== 'full' || request.disabled === true);
        if (losesAdmin && !adminsLeft(id)) {
          return problem(409, 'The server needs an admin', { type: PROBLEM_LAST_ADMIN });
        }
        if (request.name !== undefined) user.name = request.name.trim();
        if (request.email !== undefined) user.email = request.email?.trim() || null;
        if (user.level === 'full' && level !== 'full') env.onAdminGone?.(id);
        user.level = level;
        user.permissions = permissions;
        applyFeatures(user, request.features);
        if (request.viewScope !== undefined) user.viewScope = request.viewScope;
        if (request.editScope !== undefined) user.editScope = request.editScope;
        if (request.disabled !== undefined) {
          user.status = request.disabled
            ? 'disabled'
            : user.inviteToken !== undefined
              ? 'invited'
              : 'active';
        }
        return ok(200, summary(user));
      }),

    'DELETE users/{userId}': (_request, id) =>
      adminOnly(() => {
        const index = users.findIndex((u) => u.id === id);
        const user = users[index];
        if (!user) return notFound('The user was not found');
        if (id === currentId) {
          return problem(409, 'You cannot delete yourself', {
            type: PROBLEM_CANNOT_DELETE_YOURSELF,
          });
        }
        if (user.level === 'full' && !adminsLeft(id)) {
          return problem(409, 'The server needs an admin', { type: PROBLEM_LAST_ADMIN });
        }
        if (user.inviteToken !== undefined) invites.delete(user.inviteToken);
        users.splice(index, 1);
        env.onAdminGone?.(id);
        return noContent;
      }),

    'POST users/{userId}/invite': (_request, id) =>
      adminOnly(() => {
        const user = users.find((u) => u.id === id);
        return user ? ok(200, makeInvite(user)) : notFound('The user was not found');
      }),

    'PUT users/{userId}/password': (request, id) =>
      adminOnly(() => {
        const user = users.find((u) => u.id === id);
        if (!user) return notFound('The user was not found');
        if (request.newPassword.length < PASSWORD_MIN) {
          return invalid('The password cannot be used', [
            {
              path: 'newPassword',
              message: `The password must have at least ${PASSWORD_MIN} characters.`,
            },
          ]);
        }
        // The user must change it at the next sign-in.
        passwords.set(id, request.newPassword);
        user.mustChangePassword = true;
        return noContent;
      }),

    'POST invites/inspect': (request) => {
      const invite = invites.get(request.token);
      const user = users.find((u) => u.id === invite?.userId);
      if (!invite || !user || Date.parse(invite.expiresAt) <= now) {
        return problem(404, 'This invitation does not work', { type: PROBLEM_INVITE_NOT_VALID });
      }
      return ok(200, { userName: user.name, expiresAt: invite.expiresAt });
    },

    'POST invites/accept': (request) => {
      const invite = invites.get(request.token);
      const user = users.find((u) => u.id === invite?.userId);
      if (!invite || !user || Date.parse(invite.expiresAt) <= now) {
        return problem(404, 'This invitation does not work', { type: PROBLEM_INVITE_NOT_VALID });
      }
      if (request.password.length < PASSWORD_MIN) {
        return invalid('The password cannot be used', [
          {
            path: 'password',
            message: `The password must have at least ${PASSWORD_MIN} characters.`,
          },
        ]);
      }
      invites.delete(request.token);
      passwords.set(user.id, request.password);
      delete user.inviteToken;
      user.status = 'active';
      user.lastActiveAt = at(0);
      currentId = user.id;
      env.signInAs(user.id);
      return noContent;
    },

    'GET events': (_request, _id, query) => {
      const errors = listingErrors(query);
      if (errors.length > 0) return invalid('The query cannot be used', errors);
      const source = query.get('source');
      const kind = query.get('kind');
      // One camera, or several (a grid's) in one paged query.
      const cameras = new Set(query.getAll('camera'));
      const severities = new Set(query.getAll('severity'));
      const notKinds = new Set(query.getAll('notKind'));
      const rows = events.filter(
        (event) =>
          (source === null || event.source === source) &&
          (kind === null || event.kind === kind) &&
          !notKinds.has(event.kind) &&
          (cameras.size === 0 || (event.cameraId !== null && cameras.has(event.cameraId))) &&
          (severities.size === 0 || severities.has(event.severity)),
      );
      // Like the server: read pages of `limit` rows, keep what the user may see, and stop after five
      // pages; a short page that stopped before the log ended names where, in `next`.
      const limit = Number(query.get('limit') ?? 100);
      const visible = new Set(visibleEvents().map((event) => event.id));
      const kept: BoxEventModel[] = [];
      let cursor = query.get('before');
      let more = false;
      for (let pageAt = 0; pageAt < 5 && kept.length < limit; pageAt++) {
        more = false;
        const raw = page(rows, new URLSearchParams(query), (event) => event.start, cursor);
        for (const event of raw) {
          if (visible.has(event.id) && kept.length < limit) kept.push(event);
        }
        if (raw.length < limit) break;
        cursor = raw[raw.length - 1]?.id ?? null;
        more = true;
      }
      return ok(200, {
        items: kept,
        ...(more && kept.length < limit && cursor !== null ? { next: cursor } : {}),
      });
    },

    'GET health/problems': () =>
      adminOnly(() =>
        ok(200, {
          items: events
            .filter((event) => event.source === 'system' && event.end === null)
            .sort((a, b) => b.start.localeCompare(a.start))
            .map((event) => ({
              event,
              dismissed: dismissedProblems.has(event.id) && event.severity !== 'error',
              count: event.count ?? 1,
              lostSeconds: event.lostSeconds ?? 0,
            })),
        }),
      ),

    'POST health/problems/{eventId}/dismiss': (_request, eventId) =>
      adminOnly(() => {
        const open = events.find(
          (event) => event.id === eventId && event.source === 'system' && event.end === null,
        );
        if (!open) return notFound('The open problem was not found');
        if (open.severity === 'error') {
          return problem(409, 'An error cannot be dismissed.', {
            type: PROBLEM_CANNOT_DISMISS_ERROR,
          });
        }
        dismissedProblems.add(open.id);
        return noContent;
      }),

    'GET events/counted': () =>
      ok(200, {
        items: (env.cameraIds?.() ?? [])
          .filter(mayWatch)
          .map((camera) => ({ camera, counted: env.countedOf?.(camera) ?? [] })),
      }),

    'GET events/kinds': () => {
      const seen = new Map<string, EventKind>();
      for (const event of visibleEvents()) {
        seen.set(`${event.source}\n${event.kind}`, {
          source: event.source,
          kind: event.kind,
          class: mockClassOf(event.source, event.kind),
        });
      }
      return ok(200, {
        items: [...seen.values()].sort(
          (a, b) => a.source.localeCompare(b.source) || a.kind.localeCompare(b.kind),
        ),
      });
    },

    'GET logs/audit': (_request, _id, query) =>
      adminOnly(() => {
        const errors = listingErrors(query);
        if (errors.length > 0) return invalid('The query cannot be used', errors);
        const actor = query.get('actor');
        const action = query.get('action');
        const outcome = query.get('outcome');
        const camera = query.get('camera');
        // As the server: a user's id, or a name exactly (case aside). An access token's id finds what was done to it too.
        const actorName =
          actor === null ? undefined : users.find((each) => each.id === actor)?.name;
        const rows = audit.filter(
          (row) =>
            (actor === null ||
              auditedTokens.get(row.id) === actor ||
              row.actorName?.toLowerCase() === (actorName ?? actor).toLowerCase()) &&
            (action === null || row.action === action) &&
            (outcome === null || row.outcome === outcome) &&
            (camera === null || row.cameraId === camera),
        );
        return ok(200, { items: page(rows, query, (row) => row.at) });
      }),

    'GET notifications/rules': () => ok(200, rulesView()),

    'PUT notifications/rules': (request) => {
      const known: readonly string[] = [...NOTIFICATION_TRIGGERS, ...ALERT_RULE_TRIGGERS];
      const errors: FieldError[] = [];
      for (const rule of request.rules) {
        if (!known.includes(rule.trigger)) {
          errors.push({ path: 'rules', message: 'That is not a trigger.' });
        } else if (!isAdmin() && ADMIN_ONLY_TRIGGERS.includes(rule.trigger)) {
          errors.push({ path: 'rules', message: 'Only an admin can choose that trigger.' });
        }
      }
      if (errors.length > 0) return invalid('The rules cannot be saved', errors);
      const own =
        choices.get(currentId) ?? new Map<NotificationTrigger, { push: boolean; email: boolean }>();
      for (const rule of request.rules)
        own.set(rule.trigger, { push: rule.push, email: rule.email });
      choices.set(currentId, own);
      scopes.set(currentId, request.cameras);
      return ok(200, rulesView());
    },

    'POST notifications/test': (request) => {
      if (request.channel === 'push') {
        const sent = myDevices().length;
        return ok(200, { sent, failed: 0, problem: sent === 0 ? NOTICE_PUSH : null });
      }
      if (!mail.configured) {
        return problem(422, NOTICE_MAIL, { type: PROBLEM_MAIL_NOT_CONFIGURED });
      }
      return current().email === null
        ? ok(200, { sent: 0, failed: 0, problem: NOTICE_NO_ADDRESS })
        : ok(200, { sent: 1, failed: 0, problem: null });
    },

    'GET notifications/push/key': () =>
      // Made up, and not a real point: 87 characters of base64url, as a real key has.
      ok(200, {
        publicKey: `B${'Mock'.repeat(21)}Mo`,
        // As the box: an admin's e-mail address, else the mail server's sender.
        contactSet:
          users.some((user) => user.level === 'full' && Boolean(user.email)) ||
          mail.fromAddress !== '',
      }),

    'GET notifications/push/subscriptions': () => ok(200, { items: myDevices() }),

    'POST notifications/push/subscriptions': (request) => {
      if (!request.endpoint.startsWith('https://')) {
        return problem(422, 'The server will not send to that address', {
          type: PROBLEM_PUSH_ENDPOINT_REFUSED,
        });
      }
      const device: PushDevice = {
        id: next('push'),
        label: request.label.trim() || 'This device',
        createdAt: at(0),
        lastDeliveredAt: null,
        failing: false,
      };
      pushDevices.set(currentId, [...myDevices(), device]);
      return ok(201, device);
    },

    'DELETE notifications/push/subscriptions/{subscriptionId}': (_request, id) => {
      if (!myDevices().some((device) => device.id === id)) {
        return notFound('The device was not found');
      }
      pushDevices.set(
        currentId,
        myDevices().filter((device) => device.id !== id),
      );
      return noContent;
    },

    'PATCH notifications/push/subscriptions/{subscriptionId}': (request, id) => {
      const device = myDevices().find((one) => one.id === id);
      if (!device) return notFound('The device was not found');
      const label = request.label.trim();
      if (label.length < 1 || label.length > 100) {
        return invalid('The device cannot be named like this', [
          { path: 'label', message: 'Name the device in 1 to 100 characters.' },
        ]);
      }
      const named = { ...device, label };
      pushDevices.set(
        currentId,
        myDevices().map((one) => (one.id === id ? named : one)),
      );
      return ok(200, named);
    },

    'POST notifications/push/subscriptions/{subscriptionId}/test': (_request, id) => {
      const device = myDevices().find((one) => one.id === id);
      if (!device) return notFound('The device was not found');
      if (lastDeviceTest !== null && env.now - lastDeviceTest < 10_000)
        return problem(429, 'A test was sent a moment ago', { type: PROBLEM_TOO_MANY_TESTS });
      lastDeviceTest = env.now;
      // It got through: as a real delivery does, it clears the device's "Not getting through".
      const reached = {
        ...device,
        lastDeliveredAt: new Date(env.now).toISOString(),
        failing: false,
      };
      pushDevices.set(
        currentId,
        myDevices().map((one) => (one.id === id ? reached : one)),
      );
      return ok(200, { sent: true, problem: null, device: reached });
    },

    'GET me/preferences': () =>
      ok(200, preferences.get(currentId) ?? { theme: null, language: null }),

    'PUT me/preferences': (request) => {
      const errors: FieldError[] = [];
      if (request.theme !== undefined && !['system', 'light', 'dark'].includes(request.theme)) {
        errors.push({ path: 'theme', message: 'Must be one of system, light, dark.' });
      }
      if (request.language !== undefined && request.language !== 'en') {
        errors.push({ path: 'language', message: 'Must be one of en.' });
      }
      if (errors.length > 0) return invalid('The preferences cannot be saved like this', errors);
      const before = preferences.get(currentId) ?? { theme: null, language: null };
      const saved: Preferences = {
        theme: request.theme ?? before.theme,
        language: request.language ?? before.language,
      };
      preferences.set(currentId, saved);
      return ok(200, saved);
    },

    'GET notifications/delivery': () => ok(200, deliveryOf(currentId)),

    'PUT notifications/delivery': (request) => {
      const errors: FieldError[] = [];
      const before = deliveryOf(currentId);
      const channels = { ...before.channels, ...request.channels };
      for (const level of NOTICE_LEVELS) {
        if (!channels[level].every((channel) => channel === 'push' || channel === 'email')) {
          errors.push({
            path: `channels.${level}`,
            message: 'Each channel must be push or email.',
          });
        }
        if (level === 'critical' && channels[level].length === 0) {
          errors.push({
            path: 'channels.critical',
            message: 'Critical notices keep at least one channel.',
          });
        }
      }
      const quietHours = request.quietHours ?? null;
      if (
        quietHours !== null &&
        (quietHours.length !== 7 || quietHours.some((day) => !/^[01]{24}$/.test(day)))
      ) {
        errors.push({
          path: 'quietHours',
          message: 'Must be seven days of 24 hours, each 0 or 1, Monday first.',
        });
      }
      if (errors.length > 0) return invalid('The settings cannot be saved like this', errors);
      deliveries.set(currentId, {
        channels,
        quietHours,
        timeZone: request.timeZone ?? null,
        boxTimeZone: before.boxTimeZone,
        pausedUntil: request.pausedUntil ?? null,
        available: before.available,
        unreachable: [],
      });
      return ok(200, deliveryOf(currentId));
    },

    'PUT notifications/email': (request) => {
      const email = request.email?.trim() || null;
      if (email !== null && !/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(email)) {
        return invalid('The address cannot be saved', [
          { path: 'email', message: 'Enter an e-mail address.' },
        ]);
      }
      if (
        email !== null &&
        users.some(
          (user) => user.id !== currentId && user.email?.toLowerCase() === email.toLowerCase(),
        )
      ) {
        return invalid('The address cannot be saved', [
          { path: 'email', message: 'This e-mail address is used by another user.' },
        ]);
      }
      current().email = email;
      return ok(200, { email });
    },

    'GET users/{userId}/delivery': (_request, id) =>
      adminOnly(() => {
        const user = users.find((one) => one.id === id);
        if (!user) return notFound('The user was not found');
        return ok(200, {
          delivery: deliveryOf(id),
          devices: pushDevices.get(id) ?? [],
          email: user.email,
        });
      }),

    'GET notifications/mail': () => adminOnly(() => ok(200, mailView())),

    'PUT notifications/mail': (request) =>
      adminOnly(() => {
        const errors: FieldError[] = [];
        if (request.host.trim() === '') errors.push({ path: 'host', message: 'Enter a host.' });
        if (!Number.isInteger(request.port) || request.port < 1 || request.port > 65_535) {
          errors.push({ path: 'port', message: 'The port must be 1 to 65535.' });
        }
        if (!request.fromAddress.includes('@')) {
          errors.push({ path: 'fromAddress', message: 'Enter an e-mail address.' });
        }
        if (errors.length > 0) return invalid('The mail server cannot be saved', errors);
        mail.configured = true;
        mail.host = request.host.trim();
        mail.port = request.port;
        mail.security = request.security;
        mail.userName = request.userName;
        mail.fromAddress = request.fromAddress.trim();
        // Absent or null keeps the stored password; an empty string clears it.
        if (request.password === '') mail.password = false;
        else if (request.password) mail.password = true;
        mail.passwordSet = mail.password;
        return ok(200, mailView());
      }),

    'DELETE notifications/mail': () =>
      adminOnly(() => {
        Object.assign(mail, {
          configured: false,
          host: '',
          port: 587,
          security: 'starttls',
          userName: '',
          passwordSet: false,
          fromAddress: '',
          password: false,
        });
        return noContent;
      }),

    'GET cases': () =>
      may('playback') && featureNow(CASES_FEATURE) !== 'none'
        ? ok(200, {
            items: myCases()
              .sort((a, b) => Date.parse(b.updatedAt) - Date.parse(a.updatedAt))
              .map(summaryOf),
          })
        : forbidden(),

    'POST cases': (request) => {
      if (!may('playback') || !mayChangeCases()) return forbidden();
      const title = request.title.trim();
      if (title === '' || title.length > 200) {
        return invalid('The case cannot be made like this', [
          { path: 'title', message: 'The title must have 1 to 200 characters.' },
        ]);
      }
      const made: StoredCase = {
        id: slug(title, (taken) => cases.some((c) => c.id === taken)),
        ownerId: currentId,
        title,
        summary: '',
        status: 'open',
        ownerName: current().name,
        createdAt: at(0),
        updatedAt: at(0),
        clips: [],
        shares: [],
        canShare: false,
      };
      cases.push(made);
      return ok(201, caseView(made));
    },

    'GET cases/{caseId}': (_request, id) => withCase(id, (c) => ok(200, caseView(c))),

    'PATCH cases/{caseId}': (request, id) =>
      changingCase(id, (c) => {
        if (request.title !== undefined && request.title.trim() === '') {
          return invalid('The case cannot be changed like this', [
            { path: 'title', message: 'The title must have 1 to 200 characters.' },
          ]);
        }
        if (request.title !== undefined) c.title = request.title.trim();
        if (request.summary !== undefined) c.summary = request.summary;
        if (request.status !== undefined) c.status = request.status;
        touch(c);
        return ok(200, caseView(c));
      }),

    'DELETE cases/{caseId}': (_request, id) =>
      changingCase(id, (c) => {
        if (!mayDeleteCase(c)) return forbidden();
        cases.splice(cases.indexOf(c), 1);
        return noContent;
      }),

    'POST cases/{caseId}/clips': (request, id) =>
      changingCase(id, (c) => {
        if (!cameraKnown(request.cameraId)) return notFound('The camera was not found');
        if (!mayWatch(request.cameraId) || !may('playback')) return forbidden();
        const refused = spanErrors(request.start, request.end);
        if (refused) return refused;
        if (c.clips.length >= MAX_CLIPS_PER_CASE) {
          return problem(422, 'This case holds as many clips as it may', {
            type: PROBLEM_CASE_FULL,
          });
        }
        const added: CaseClip = {
          id: next('clip'),
          cameraId: request.cameraId,
          cameraName: nameOf(request.cameraId) ?? request.cameraId,
          stream: request.stream,
          start: new Date(request.start).toISOString(),
          end: new Date(request.end).toISOString(),
          note: request.note ?? '',
          addedBy: current().name,
          addedAt: at(0),
          eventId: request.eventId ?? null,
        };
        c.clips.push(added);
        c.clips.sort((a, b) => Date.parse(a.start) - Date.parse(b.start));
        touch(c);
        return ok(201, added);
      }),

    'PATCH cases/{caseId}/clips/{clipId}': (request, id, query) =>
      changingCase(id, (c) => {
        const found = c.clips.find((item) => item.id === query.get('clipId'));
        if (!found) return notFound('The clip was not found');
        const refused = spanErrors(request.start ?? found.start, request.end ?? found.end);
        if (refused) return refused;
        if (request.note !== undefined) found.note = request.note;
        if (request.start !== undefined) found.start = new Date(request.start).toISOString();
        if (request.end !== undefined) found.end = new Date(request.end).toISOString();
        touch(c);
        return ok(200, found);
      }),

    'DELETE cases/{caseId}/clips/{clipId}': (_request, id, query) =>
      changingCase(id, (c) => {
        const index = c.clips.findIndex((item) => item.id === query.get('clipId'));
        const clip = c.clips[index];
        if (!clip) return notFound('The clip was not found');
        // A clip of a camera the user may not play back is an admin's to remove, as the box has it.
        if (!isAdmin() && !(mayWatch(clip.cameraId) && may('playback'))) return forbidden();
        c.clips.splice(index, 1);
        touch(c);
        return noContent;
      }),

    'POST cases/{caseId}/shares': (request, id) =>
      changingCase(id, (c) => {
        if (!caseView(c).canShare) return forbidden();
        const errors: FieldError[] = [];
        if (!(SHARE_DURATIONS as readonly string[]).includes(request.expiresIn)) {
          errors.push({ path: 'expiresIn', message: 'Choose 1h, 1d, 7d or 30d.' });
        }
        if (
          !Number.isInteger(request.maxViewers) ||
          request.maxViewers < 1 ||
          request.maxViewers > 6
        ) {
          errors.push({ path: 'maxViewers', message: 'The viewers must be 1 to 6.' });
        }
        if (errors.length > 0) return invalid('The link cannot be made like this', errors);
        const length = { '1h': HOUR_MS, '1d': DAY_MS, '7d': 7 * DAY_MS, '30d': 30 * DAY_MS }[
          request.expiresIn
        ];
        const share: ShareLinkModel = {
          id: next('share'),
          createdAt: at(0),
          expiresAt: at(length),
          maxViewers: request.maxViewers,
          viewers: 0,
          state: 'active',
        };
        const token = next('share-token');
        tokens.set(token, { caseId: c.id, shareId: share.id });
        c.shares.push(share);
        touch(c);
        return ok(201, { share, link: `${BASE}/#/share/${token}` });
      }),

    'DELETE cases/{caseId}/shares/{shareId}': (_request, id, query) =>
      changingCase(id, (c) => {
        const share = c.shares.find((item) => item.id === query.get('shareId'));
        if (!share) return notFound('The link was not found');
        share.state = 'revoked';
        touch(c);
        return noContent;
      }),

    'GET shared': () => {
      const opened = sharedCase();
      if (isRefusal(opened)) return opened;
      const { found, share } = opened;
      return ok(200, {
        title: found.title,
        summary: found.summary,
        expiresAt: share.expiresAt,
        // The camera's name now, as the server looks it up: never its id.
        clips: found.clips.map(({ id, cameraId, stream, start, end, note }) => ({
          id,
          cameraName: nameOf(cameraId) ?? REMOVED_CAMERA,
          stream,
          start,
          end,
          note,
        })),
      });
    },

    'GET shared/clips/{clipId}/segments': (_request, id) => {
      const opened = sharedCase();
      if (isRefusal(opened)) return opened;
      const shown = opened.found.clips.find((item) => item.id === id);
      if (!shown) return notFound('The clip was not found');
      const items: RecordedSegment[] = [];
      for (
        let start = Date.parse(shown.start);
        start < Date.parse(shown.end) && items.length < 120;
        start += MINUTE_MS
      ) {
        items.push({
          start: new Date(start).toISOString(),
          durationMs: MINUTE_MS,
          sizeBytes: 3_000_000,
          open: false,
          audio: null,
        });
      }
      return ok(200, { items });
    },

    'POST shared/download': () => {
      const opened = sharedCase();
      if (isRefusal(opened)) return opened;
      return ok(200, { url: `api/v1/shared/download?ticket=${next('ticket')}` });
    },

    'GET network': () =>
      adminOnly(() =>
        ok(200, {
          hostname: 'bullseye',
          inContainer: true,
          interfaces: [
            { name: 'eth0', up: true, mac: '02:00:5e:00:53:10', addresses: ['192.0.2.10'] },
            { name: 'lo', up: true, mac: null, addresses: ['127.0.0.1'] },
          ],
          gateways: ['192.0.2.1'],
          dnsServers: ['192.0.2.53'],
          httpsPort: 8443,
          httpPort: 8080,
          plainHttp: false,
          proxyMode: false,
          basePath: '/',
          trustedProxies: [],
          hostnames: ['bullseye.local'],
          certificateAddresses: ['192.0.2.10', 'bullseye.local'],
          publicUrl: null,
          certificate: 'local',
          localCa: {
            sha256: '3F1A9C0D52E7B86A4C11F0E9D27A3B5C6D8E9F0A1B2C3D4E5F60718293A4B5C6',
            subject: 'CN=Bullseye local CA 5e3a91c2',
            notBefore: '2026-10-27T08:00:00Z',
            notAfter: '2036-10-27T08:00:00Z',
          },
        }),
      ),

    'POST network/check': () =>
      adminOnly(() =>
        ok(200, {
          checks: [
            ...(['pushGoogle', 'pushMozilla', 'pushApple', 'pushMicrosoft'] as const).map(
              (target) =>
                target === 'pushApple'
                  ? { target, ok: false, detail: 'No answer within 5 s.' }
                  : { target, ok: true, detail: 'Answered in 120 ms.' },
            ),
            ...(mail.configured
              ? [{ target: 'mailServer', ok: true, detail: 'Answered in 80 ms.' }]
              : []),
          ],
        }),
      ),

    'GET time': () =>
      ok(200, {
        // The box's own time settings: the mock's settings store when it has one.
        ...(env.timeSettings?.() ?? {
          zone: 'Europe/Berlin',
          clockFormat: '24h',
          dateFormat: 'dmy',
        }),
        now: at(0),
        ntp: { server: 'ntp.example.com', state: 'ok', offsetMs: 40, answeredAt: at(-60_000) },
      }),

    'GET updates': () => adminOnly(() => ok(200, updatesNow())),

    // Check now finds 0.2.0, which the updater may install with one click.
    'POST updates/check': () =>
      adminOnly(() => {
        if (!updatesNow().check) return updateRefused('check-off', 'The version check is off');
        updates.lastCheck = at(0);
        updates.lastCheckResult = 'ok';
        // A development build is never offered a release.
        if (updates.note !== null) return ok(200, updatesNow());
        updates.available = {
          version: '0.2.0',
          notes: 'https://github.com/Homosanians/bullseye/releases/tag/v0.2.0',
          breaking: false,
          oneClick: true,
          manualReason: null,
          published: at(-4 * 86_400_000),
        };
        updates.manualSteps =
          '# In .env, beside docker-compose.yml:\nBULLSEYE_VERSION=0.2.0\n# Then, in that folder:\ndocker compose pull\ndocker compose up --detach';
        return ok(200, { ...updates });
      }),

    'POST updates/install': (request) =>
      adminOnly(() => {
        if (updates.note !== null)
          return updateRefused('development-build', 'This is a development build');
        const offered = updates.available;
        if (offered === null || offered.version !== request.target)
          return updateRefused('not-offered', 'That release is not on offer');
        if (!offered.oneClick)
          return updateRefused('manual-only', 'This release is installed by hand');
        if (updates.updater === 'busy')
          return updateRefused('pending', 'An update is already asked for');
        updates.updater = 'busy';
        updates.updaterStep = 'requested';
        addAudit(
          0,
          'update_requested',
          'user',
          'Admin',
          null,
          `Admin asked to update Bullseye from ${updates.running} to ${offered.version}.`,
        );
        return ok(200, updatesNow());
      }),

    'GET devices/{id}/clock': (_request, id) => {
      if (!cameraKnown(id)) return notFound('The device was not found');
      return mayWatch(id) ? ok(200, clockFor(id)) : forbidden();
    },

    'POST devices/{id}/clock/sync': (_request, id) => {
      if (!cameraKnown(id)) return notFound('The device was not found');
      if (!may('editDeviceSettings') || !inScope(current().editScope, id)) return forbidden();
      const before = clockFor(id);
      if (before.mode === 'off') {
        return problem(409, "This camera's clock is not set by the server", {
          type: PROBLEM_CLOCK_SYNC_OFF,
        });
      }
      // The camera yard takes the time; one that refuses or does not answer stays as it was.
      const after: CameraClock =
        before.state === 'refused' || before.state === 'unknown'
          ? before
          : {
              ...before,
              state: 'in-sync',
              offsetMs: 0,
              measuredAt: at(0),
              lastSetAt: at(0),
              problem: null,
            };
      clocks.set(id, after);
      return ok(200, after);
    },

    'GET devices/{id}/events': (_request, id) => {
      if (!cameraKnown(id)) return notFound('The device was not found');
      if (!mayWatch(id)) return forbidden();
      return ok(
        200,
        eventPaths[id] ?? { path: null, state: 'checking', lastEventAt: null, reason: null },
      );
    },

    // Every state of the strip once a day: a flapping morning, an hour of low quality only, a
    // camera down for 40 minutes and the gap before it came back.
    'GET devices/{id}/health': (_request, id, query) => {
      if (!cameraKnown(id)) return notFound('The device was not found');
      if (!mayWatch(id)) return forbidden();
      const range = query.get('range') ?? '24h';
      const days = range === '24h' ? 1 : range === '7d' ? 7 : range === '30d' ? 30 : null;
      if (days === null) {
        return invalid('The range is not valid', [
          { path: 'range', message: 'Must be 24h, 7d or 30d.' },
        ]);
      }
      const hour = 3_600_000;
      const from = now - days * 24 * hour;
      const day: [number, number, HealthSpan['state']][] = [
        [0, 6, 'recording'],
        [6, 6.5, 'flapping'],
        [6.5, 12, 'recording'],
        [12, 13, 'low_quality'],
        [13, 18, 'recording'],
        [18, 18.67, 'down'],
        [18.67, 18.75, 'gap'],
        [18.75, 24, 'recording'],
      ];
      const spans: HealthSpan[] = [];
      for (let d = 0; d < days; d += 1) {
        for (const [start, end, state] of day) {
          const last = spans.at(-1);
          const fromMs = from + (d * 24 + start) * hour;
          const toMs = from + (d * 24 + end) * hour;
          if (last !== undefined && last.state === state) last.to = new Date(toMs).toISOString();
          else
            spans.push({
              from: new Date(fromMs).toISOString(),
              to: new Date(toMs).toISOString(),
              state,
            });
        }
      }
      const mode = id === 'stairs' || id === 'cellar' ? 'never' : 'always';
      return ok(200, {
        from: new Date(from).toISOString(),
        to: new Date(now).toISOString(),
        mode,
        spans: mode === 'never' ? [] : spans,
        availabilityPercent: mode === 'never' ? null : 96.9,
        drops: mode === 'never' ? 0 : 7 * days,
        minutesLost: mode === 'never' ? 0 : 45 * days,
      });
    },
  };

  return {
    handlers,
    runningVersion: () => updates.running,
    me: () => {
      const user = current();
      return {
        id: user.id,
        name: user.name,
        email: user.email,
        level: user.level,
        permissions: [...user.permissions],
        isAdmin: user.level === 'full',
        mustChangePassword: user.mustChangePassword === true,
        playback: { eventLeadInSeconds: env.eventLeadInSeconds?.() ?? 2 },
        features: levelsOf(user),
      };
    },
    requirePasswordChange: (userId, required = true) => {
      const user = users.find((u) => u.id === userId);
      if (!user) return;
      if (required) user.mustChangePassword = true;
      else delete user.mustChangePassword;
    },
    resetUser: () => {
      currentId = startId;
    },
    isActiveAdmin: (userId) =>
      users.some((user) => user.id === userId && user.level === 'full' && user.status === 'active'),
    logToken: (line) => {
      const id = `audit-${String(audit.length + 1)}`;
      audit.unshift({
        id,
        at: new Date().toISOString(),
        actorKind: line.actorKind,
        actorName: line.name,
        action: line.action,
        outcome: line.outcome,
        cameraId: null,
        description: line.description,
        count: 1,
      });
      auditedTokens.set(id, line.tokenId);
    },
    mayWatch,
    userName: (userId) => users.find((user) => user.id === userId)?.name ?? null,
    maySeeEvent,
    mayPlayBack: (cameraId) => mayWatch(cameraId) && may('playback'),
    userId: () => currentId,
    userIds: () => users.map((user) => user.id),
    mayManageSystem: isAdmin,
    mayEditDevice: (cameraId) =>
      may('editDeviceSettings') && inScope(current().editScope, cameraId),
    cameraKinds: (cameraId) => {
      const seen = new Map<string, { source: string; kind: string }>();
      for (const event of events) {
        if (event.cameraId === null || (cameraId !== undefined && event.cameraId !== cameraId)) {
          continue;
        }
        seen.set(`${event.source}.${event.kind}`, { source: event.source, kind: event.kind });
      }
      for (const one of seenKinds) {
        if (cameraId !== undefined && one.cameraId !== cameraId) continue;
        seen.set(`${one.source}.${one.kind}`, { source: one.source, kind: one.kind });
      }
      return [...seen.values()];
    },
    cameraSays: (event) => {
      if (
        event.cameraId !== null &&
        env.recordsEvent?.(event.cameraId, event.source, event.kind) === false
      ) {
        const { cameraId, source, kind } = event;
        if (
          !seenKinds.some(
            (one) => one.cameraId === cameraId && one.source === source && one.kind === kind,
          )
        )
          seenKinds.push({ cameraId, source, kind });
        return false;
      }
      events.push(event);
      return true;
    },
  };
}
