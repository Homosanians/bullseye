/*
 * An in-memory stand-in for the control plane, used by `npm run dev`, by the unit
 * tests and by the e2e build. It answers the same requests the real API will, so
 * the UI code above the client does not know the difference. All data is made up.
 *
 * The handlers are typed by `ApiRoutes`: an answer that diverges from types.ts,
 * or a route without a handler, does not compile.
 */
import type { UpdatesDemoState } from './mockUpdates';
import type { Fetch } from './client';
import { createMockEncoders } from './mockEncoders';
import { mockCatalogResponse } from './mockI18n';
import { mockStreamStats } from './mockStats';
import { createMockPhase1b, forbidden } from './mockPhase1b';
import { createMockPhase1j } from './mockPhase1j';
import { createMockModes } from './mockModes';
import { createMockAccessTokens } from './mockAccessTokens';
import { createMockPhase1f } from './mockPhase1f';
import { modelTasksOf } from './mockModels';
import { createMockReplay } from './mockReplay';
import { createMockPhase1c } from './mockPhase1c';
import { createMockPhase1d } from './mockPhase1d';
import { createMockFilters } from './mockFilters';
import { createMockSystem } from './mockSystem';
import { createMockPhase1e, segmentAudioOf } from './mockPhase1e';
import { mockWaitingForReturn } from './mockFollow';
import { createMockPtz, switchedOffCaps, type MockHolder, type PtzOutcome } from './mockPtz';
import { allocateBudgets } from './retentionShare';
import { createMockSettings, type MockSettingsAnswer } from './mockSettings';
import { rowEvent } from '../feed/feedRows';
import {
  type AccessRight,
  PROBLEM_CAMERA_SETTINGS_REFUSED,
  type PtzCapabilities,
  type SettingData,
  PROBLEM_ADOPTION_NOT_TESTED,
  PROBLEM_CAMERA_EXISTS,
  PROBLEM_CAMERA_NOT_DELETED,
  PROBLEM_CAMERA_LOGIN_REFUSED,
  PROBLEM_CAMERA_NO_STREAM,
  PROBLEM_CAMERA_CERTIFICATE_UNTRUSTED,
  PROBLEM_CAMERA_UNREACHABLE,
  PROBLEM_CERTIFICATE_NOT_SHOWN,
  PROBLEM_NOT_FOUND,
  PROBLEM_PASSWORD_CHANGE_REQUIRED,
  PROBLEM_SCAN_RUNNING,
  PROBLEM_SESSION_REQUIRED,
  PROBLEM_SETTINGS_CHANGED,
  PROBLEM_SETTINGS_UNREADABLE,
  PROBLEM_BEYOND_PRESET,
  PROBLEM_SETUP_DONE,
  PROBLEM_SIGN_IN_REFUSED,
  PROBLEM_VALIDATION,
  PROBLEM_AUTOTRACK_OFF,
  ROUTES,
  COVERAGE_MAX_RANGE_MS,
  FOOTAGE_MAX_COUNT,
  STREAM_ROLES,
  type Adoption,
  type AutotrackOffReason,
  type BoxEventModel,
  type CountedType,
  type ApiRoutes,
  type CameraCertificate,
  type DeletedCamera,
  type DeletedCameraFootage,
  type Device,
  type DeviceStream,
  type DiscoveredCamera,
  type FieldError,
  type FilterCondition,
  type HealthAlert,
  type Permission,
  type PortTried,
  type ProblemDetails,
  type RecordedSegment,
  type RouteKey,
  type Scan,
  type Session,
  type Settings,
  type StreamProfile,
  type StreamEstimate,
  type StreamRole,
  type StreamTestResult,
  type FeatureLevel,
  type ModuleInfo,
  type PrivacyPreset,
  type PrivacyPresets,
} from './types';
import {
  MOCK_ADMIN_PASSWORD,
  MOCK_ADMIN_USERNAME,
  MOCK_ONVIF_PASSWORD,
  MOCK_ONVIF_USERNAME,
  MOCK_STALL_AGO_MS,
  MOCK_STALL_MS,
} from './mockConstants';

export {
  MOCK_ADMIN_PASSWORD,
  MOCK_ADMIN_USERNAME,
  MOCK_ONVIF_PASSWORD,
  MOCK_ONVIF_USERNAME,
  MOCK_STALL_AGO_MS,
  MOCK_STALL_MS,
};

/**
 * The jurisdiction presets a module's folder gives the mock (`mockPrivacy.ts`, `MOCK_PRIVACY_PRESETS`),
 * found by file so the core names no module; none when no module gives them.
 */
const MOCK_PRIVACY_PRESETS: PrivacyPreset[] = Object.entries(
  import.meta.glob<{ MOCK_PRIVACY_PRESETS?: PrivacyPresets }>('../modules/*/mockPrivacy.ts', {
    eager: true,
  }),
)
  .sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
  .flatMap(([, module]) => module.MOCK_PRIVACY_PRESETS?.presets ?? []);

/** The settings each module's folder gives the demo to start from (`mockSamples.ts`), by its folder. */
const MODULE_SAMPLES = Object.entries(
  import.meta.glob<{ SAMPLE_SETTINGS?: Readonly<Record<string, SettingData>> }>(
    '../modules/*/mockSamples.ts',
    { eager: true },
  ),
).map(([path, module]) => ({ id: path.split('/').at(-2) ?? '', settings: module.SAMPLE_SETTINGS }));

/** What those modules' samples set, for `MockOptions.settings`. */
export function sampleSettingsOf(ids: readonly string[]): Record<string, SettingData> {
  return Object.assign(
    {},
    ...MODULE_SAMPLES.filter(({ id }) => ids.includes(id)).map(({ settings }) => settings),
  ) as Record<string, SettingData>;
}

/** How long a camera just adopted shows as connecting in the mock. */
const CONNECTING_MS = 3000;

/**
 * What the retired `events.counted` held on the mock box when it converted: the camera's
 * analytics, our detector and tamper. Its "Camera alarms" filter (mockFilters) holds the same kinds.
 */
const COUNTED_AT_CONVERSION: readonly { source: string; kind?: string }[] = [
  { source: 'onvif_profile_m' },
  { source: 'server_analytics' },
  { source: 'onvif_profile_t', kind: 'tamper' },
];

const countedAsConverted = (source: string, kind: string) =>
  COUNTED_AT_CONVERSION.some(
    (item) => item.source === source && (item.kind === undefined || item.kind === kind),
  );

/** What the server can send today: every device is a camera, with no link quality or event. */
function seedDevices(): Device[] {
  return [
    device('gate', 'Gate', 'Bullet 4K', '192.0.2.21'),
    device('yard', 'Yard', 'Dome 2K', '192.0.2.22'),
    device('hall', 'Hall', 'Turret 2K', '192.0.2.23'),
    device('porch', 'Porch', 'Doorbell HD', '192.0.2.24'),
    device('workshop', 'Workshop', 'Dome 2K', '192.0.2.25', { status: 'unreachable' }),
    device('gantry', 'Gantry', 'Bullet 4K', '192.0.2.26'),
    device('dune', 'Dune', 'Bullet 2K', '192.0.2.27'),
    device('cellar', 'Cellar', 'Turret HD', '192.0.2.28', {
      status: 'connecting',
      statusReason:
        'This camera was sending video and stopped. Bullseye keeps trying to reconnect.',
      recordingMode: 'never',
    }),
    device('stairs', 'Stairs', 'Dome HD', '192.0.2.29', { recordingMode: 'never' }),
    device('orchard', 'Orchard', 'Bullet 4K', '192.0.2.30'),
  ];
}

function device(
  id: string,
  name: string,
  model: string,
  address: string,
  overrides: Partial<Device> = {},
): Device {
  return {
    id,
    kind: 'camera',
    name,
    status: 'online',
    model,
    address,
    linkQuality: null,
    lastEventAt: null,
    recordingMode: 'always',
    streams: [
      stream('main', 'hvc1.1.6.L150.90', 3840, 2160, 20, 2, 6000),
      stream('sub', 'avc1.64001E', 640, 360, 15, 2, 500),
    ],
    ...overrides,
  };
}

function stream(
  role: StreamRole,
  codec: string,
  width: number,
  height: number,
  frameRate: number,
  gopSeconds: number,
  bitrateKbps: number,
): DeviceStream {
  return { role, state: 'receiving', codec, width, height, frameRate, gopSeconds, bitrateKbps };
}

interface SimulatedCamera extends DiscoveredCamera {
  /** False for a camera on another subnet: multicast discovery misses it, its address finds it. */
  discoverable: boolean;
  /** The port of its ONVIF service. */
  port: number;
  profiles: StreamProfile[];
  /** The self-signed certificate of a camera served over HTTPS, which the box does not trust by itself. */
  presents?: CameraCertificate;
  /** A camera that answers ONVIF and lists only a snapshot profile: the login passes, no stream can be had. */
  noStream?: boolean;
}

/** The certificate the mock's HTTPS camera presents. Made up. */
export const MOCK_CAMERA_CERTIFICATE: CameraCertificate = {
  sha256: '3F1A9C0B7D2E4F6081A2B3C4D5E6F708192A3B4C5D6E7F8091A2B3C4D5E6F708',
  subject: 'CN=Loft camera, O=Simulated',
  notBefore: '2026-01-01T00:00:00.000Z',
  notAfter: '2036-01-01T00:00:00.000Z',
};

/** The certificate an adopted camera presents once `changeDeviceCertificate` changed it. Made up. */
export const MOCK_CHANGED_CERTIFICATE: CameraCertificate = {
  sha256: 'A07C55E1B2D3C4F5061728394A5B6C7D8E9F0A1B2C3D4E5F60718293A4B5C6D7',
  subject: 'CN=Loft camera, O=Simulated',
  notBefore: '2026-10-01T00:00:00.000Z',
  notAfter: '2036-10-01T00:00:00.000Z',
};

/** The ports a probe without a port tries, in order, as the server does; the last two HTTPS. */
export const MOCK_KNOWN_PORTS = [80, 8080, 8000, 8899, 2020, 5000, 6688, 10080, 443, 8443];

/** How many polls of `GET discovery/scan` a scan of the mock takes to end. */
export const MOCK_SCAN_POLLS = 2;

const CAMERAS: SimulatedCamera[] = [
  {
    id: 'found-barn',
    name: 'Barn',
    model: 'Bullet 4K',
    address: '192.0.2.61',
    discoverable: true,
    port: 80,
    profiles: [
      profile('profile_1', 'Main stream', 'H.265', 3840, 2160, 20),
      profile('profile_2', 'Sub stream', 'H.264', 640, 360, 15),
      profile('profile_3', 'Third stream', 'H.264', 1280, 720, 20),
    ],
  },
  {
    id: 'found-attic',
    name: 'Attic',
    model: 'Dome 2K',
    address: '192.0.2.62',
    discoverable: true,
    port: 80,
    profiles: [
      profile('profile_1', 'Main stream', 'H.264', 2560, 1440, 25),
      profile('profile_2', 'Sub stream', 'H.264', 704, 480, 12),
    ],
  },
  {
    id: 'found-shed',
    name: 'Shed',
    model: 'Turret HD',
    address: '192.0.2.63',
    discoverable: true,
    port: 80,
    profiles: [profile('profile_1', 'Main stream', 'H.264', 1920, 1080, 25)],
  },
  {
    id: 'found-quay',
    name: 'Quay',
    model: 'Dome 2K',
    address: '198.51.100.15',
    discoverable: false,
    port: 80,
    profiles: [
      profile('profile_1', 'Main stream', 'H.264', 2560, 1440, 25),
      profile('profile_2', 'Sub stream', 'H.264', 640, 360, 15),
    ],
  },
  {
    // ONVIF on a usual port other than 80: its address alone finds it.
    id: 'found-gate',
    name: 'Gate',
    model: 'Bullet 2K',
    address: '198.51.100.20',
    discoverable: false,
    port: 8899,
    profiles: [profile('profile_1', 'Main stream', 'H.264', 2560, 1440, 25)],
  },
  {
    // ONVIF on a port no camera is looked for on: only a scan of its ports finds it.
    id: 'found-pier',
    name: 'Pier',
    model: 'Turret HD',
    address: '198.51.100.30',
    discoverable: false,
    port: 34567,
    profiles: [profile('profile_1', 'Main stream', 'H.264', 1920, 1080, 25)],
  },
  {
    // ONVIF over HTTPS with a self-signed certificate: trusted on first use.
    id: 'found-loft',
    name: 'Loft',
    model: 'Dome 2K',
    address: '198.51.100.40',
    discoverable: false,
    port: 443,
    secure: true,
    presents: MOCK_CAMERA_CERTIFICATE,
    profiles: [
      profile('profile_1', 'Main stream', 'H.264', 2560, 1440, 25),
      profile('profile_2', 'Sub stream', 'H.264', 640, 360, 15),
    ],
  },
  {
    // A Dahua-shaped camera: ONVIF over HTTPS on 443, one H.265 main profile named as Dahua names it.
    // Another subnet than the others, so that the scans of 198.51.100.0/24 stay as they were.
    id: 'found-dahua',
    name: 'Dahua',
    model: 'DH-IPC-SIM-H265',
    address: '203.0.113.10',
    discoverable: false,
    port: 443,
    secure: true,
    presents: MOCK_CAMERA_CERTIFICATE,
    profiles: [
      profile('MediaProfile00000', 'MediaProfile_Channel1_MainStream', 'H.265', 1280, 720, 25),
    ],
  },
  {
    // Answers ONVIF and takes the login, and lists a snapshot profile only: no stream can be had.
    id: 'found-snapshot',
    name: 'Snapshot',
    model: 'Snap 1',
    address: '203.0.113.20',
    discoverable: false,
    port: 80,
    noStream: true,
    profiles: [profile('snap', 'Snapshot', 'JPEG', 640, 360, 1)],
  },
];

/** What the server answers, 422, when the camera lists no stream this box can record. */
const NO_STREAM_PROBLEM: Partial<ProblemDetails> = {
  type: PROBLEM_CAMERA_NO_STREAM,
  title: 'The camera has no H.264 or H.265 stream',
  detail:
    "None of the streams it lists is H.264 or H.265, the only video this server records. Change the video format of a stream in the camera's settings, or add the camera by its stream addresses.",
  profiles: [
    {
      token: 'snap',
      reason: 'NotRecordableCodec',
      detail: 'profile snap reports the video codec JPEG, which is not H.264 or H.265',
    },
  ],
};

/** What one port of a simulated host answers, in the server's words. */
function portTried(port: number, onvif: boolean): PortTried {
  return {
    port,
    secure: port === 443 || port === 8443,
    answer: onvif ? 'onvif' : 'nothing',
    words: onvif ? `Port ${port} answers ONVIF.` : `Nothing answered on port ${port}.`,
  };
}

/** The server's sentence for ports that answered nothing: "80, 8080 and 8000 (3 ports)". */
function nothingOn(ports: number[]): string {
  if (ports.length === 1) return `Nothing answered on port ${String(ports[0])}.`;
  const words = ports.map(String);
  return `Nothing answered on ${words.slice(0, -1).join(', ')} and ${words[words.length - 1] ?? ''} (${String(ports.length)} ports).`;
}

/**
 * A local IPv4 address of the kinds the mock knows: private ones, and the documentation ranges
 * (192.0.2.0/24, 198.51.100.0/24, 203.0.113.0/24) that the mock's example cameras live in.
 */
const isPrivate = (address: string) =>
  /^(10|192\.168|172\.(1[6-9]|2\d|3[01])|192\.0\.2|198\.51\.100|203\.0\.113)\./.test(address);

/** The /16 to /32 network of a range such as "198.51.100.0/24", or null. */
function parseRange(range: string): { base: number; prefix: number } | null {
  const match = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?:\/(\d{1,2}))?$/.exec(range.trim());
  if (!match) return null;
  const parts = match.slice(1, 5).map(Number);
  const prefix = match[5] === undefined ? 24 : Number(match[5]);
  if (parts.some((part) => part > 255) || prefix < 16 || prefix > 32) return null;
  const number = parts.reduce((sum, part) => sum * 256 + part, 0);
  const size = 2 ** (32 - prefix);
  const base = number - (number % size);
  const dotted = (n: number) => [n >>> 24, (n >>> 16) & 255, (n >>> 8) & 255, n & 255].join('.');
  // Judged at its first and last address, as the server does.
  if (!isPrivate(dotted(base)) || !isPrivate(dotted(base + size - 1))) return null;
  return { base, prefix };
}

function inRange(address: string, range: { base: number; prefix: number }): boolean {
  const number = address.split('.').reduce((sum, part) => sum * 256 + Number(part), 0);
  return number >= range.base && number < range.base + 2 ** (32 - range.prefix);
}

function profile(
  token: string,
  name: string,
  codec: string,
  width: number,
  height: number,
  frameRate: number,
): StreamProfile {
  return { token, name, codec, width, height, frameRate };
}

function toDiscovered({
  id,
  name,
  model,
  address,
  port,
  secure,
}: SimulatedCamera): DiscoveredCamera {
  return { id, name, model, address, port, secure: secure === true };
}

const pixels = (profile: StreamProfile) => (profile.width ?? 0) * (profile.height ?? 0);

function defaultRoles(profiles: StreamProfile[]) {
  const byPixels = [...profiles].sort((a, b) => pixels(b) - pixels(a));
  const main = byPixels[0];
  const sub = byPixels[byPixels.length - 1];
  if (!main || !sub) throw new Error('A camera without profiles cannot be adopted');
  return { mainProfileToken: main.token, subProfileToken: sub.token };
}

// ---------- Typed answers ----------

type Answer<Body> =
  | { kind: 'ok'; status: 200 | 201 | 202 | 204; body: Body }
  | { kind: 'problem'; problem: ProblemDetails };

/** One handler per route, each bound to that route's request and response types. */
export type MockHandlers = {
  [Key in RouteKey]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

function ok<Body>(status: 200 | 201 | 202, body: Body): Answer<Body> {
  return { kind: 'ok', status, body };
}

const noContent: Answer<undefined> = { kind: 'ok', status: 204, body: undefined };

function problem(
  status: number,
  title: string,
  extra: Partial<ProblemDetails> = {},
): Answer<never> {
  return { kind: 'problem', problem: { type: 'about:blank', title, status, ...extra } };
}

const notFound = (title: string) => problem(404, title, { type: PROBLEM_NOT_FOUND });

function invalid(title: string, errors: FieldError[]): Answer<never> {
  return problem(422, title, { type: PROBLEM_VALIDATION, errors });
}

/**
 * `GET devices/{id}/clip`: the one route that answers bytes. The mock has no footage, so the file
 * is a few bytes of a box header; the range is checked as the server checks it.
 */
function clipResponse(deviceId: string, target: string): Response {
  const query = new URLSearchParams(target.slice(target.indexOf('?') + 1));
  const from = Date.parse(query.get('from') ?? '');
  const to = Date.parse(query.get('to') ?? '');
  if (!Number.isFinite(from) || !Number.isFinite(to) || to <= from || to - from > 30 * 60_000) {
    return toResponse(
      invalid('The query is not valid', [
        { path: 'to', message: 'A clip is at most 30 minutes long.' },
      ]),
    );
  }
  const at = new Date(from)
    .toISOString()
    .replace(/[:T]/g, '-')
    .slice(0, 19)
    .replace(/-(\d\d)-(\d\d)$/, '$1$2');
  return new Response(new Uint8Array([0, 0, 0, 8, 0x66, 0x72, 0x65, 0x65]), {
    status: 200,
    headers: {
      'Content-Type': 'video/mp4',
      // As the server names it: a clip of the sub stream says so.
      'Content-Disposition': `attachment; filename="${deviceId}-${at}${query.get('stream') === 'sub' ? '-sub' : ''}.mp4"`,
      'X-Bullseye-Stream': query.get('stream') === 'sub' ? 'sub' : 'main',
    },
  });
}

function toResponse(answer: Answer<unknown>): Response {
  if (answer.kind === 'problem') {
    return new Response(JSON.stringify(answer.problem), {
      status: answer.problem.status,
      headers: { 'Content-Type': 'application/problem+json' },
    });
  }
  if (answer.status === 204) return new Response(null, { status: 204 });
  return new Response(JSON.stringify(answer.body), {
    status: answer.status,
    headers: { 'Content-Type': 'application/json' },
  });
}

/** What the media core would report for a codec the camera names, as MediaSource wants it. */
function mediaSourceCodec(codec: string | null): string | null {
  if (codec === null) return null;
  return /265|hevc/i.test(codec) ? 'hvc1.1.6.L150.90' : 'avc1.64001E';
}

/** "Old Cam" gives "old-cam"; a taken id gets "-2", "-3", and so on. */
function uniqueId(name: string, taken: (id: string) => boolean): string {
  const slug =
    name
      .toLowerCase()
      .replace(/[^a-z0-9]+/g, '-')
      .replace(/^-+|-+$/g, '') || 'camera';
  let candidate = slug;
  for (let number = 2; taken(candidate); number++) candidate = `${slug}-${number}`;
  return candidate;
}

/** An rtsp:// link with a host, and no login where the server cannot take it out: the path or the fragment. */
const isRtsp = (address: string) =>
  /^rtsp:\/\/[^@/\s]+(\/\S*)?$/.test(address) &&
  !/[;/&#](password|passwd|pwd|pass)=/i.test(address.replace(/\?[^#]*/, ''));
const RTSP_MESSAGE =
  'Must be an rtsp:// address, with no login in its path: put the login in the login fields, or before the host (rtsp://user:password@host/…).';
/** The server refuses rtsps:// until RTSPS ingest exists. */
const RTSPS_MESSAGE = 'RTSPS streams are not supported yet; use rtsp://.';
/** Why an address is refused: rtsps:// has its own answer, anything else the rule `otherwise`. */
const complaintAbout = (address: string, otherwise: string) =>
  /^rtsps:\/\//i.test(address) ? RTSPS_MESSAGE : otherwise;

const HOUR_MS = 3_600_000;
const SEGMENT_MS = 60_000;
const MAX_RANGE_MS = COVERAGE_MAX_RANGE_MS;
const YEAR_2000 = Date.UTC(2000, 0, 1);
const NAME_LIMIT = 64;
/** The server's limit for a camera's name when it is renamed (`CameraStore.MaxNameLength`). */
const DEVICE_NAME_LIMIT = 200;
const LOGIN_ADDRESS_RULE = 'Must be an rtsp:// address with a host.';

export interface MockControlPlane {
  /** A `fetch` that never touches the network. */
  fetch: Fetch;
  /** Ids of the adoptions that are neither confirmed nor cancelled, for tests. */
  openAdoptions(): string[];
  /** Ends the session, as an expired cookie does, for tests. */
  signOut(): void;
  /**
   * Has a user (`you`, `ann`, `ben`, or one made) change their password first, for tests and the
   * gallery: the session's `me.mustChangePassword` is true, and every route but `GET session`,
   * `PUT session/password` and `DELETE session` answers 403 `password-change-required` for them.
   */
  requirePasswordChange(userId: string, required?: boolean): void;
  /** Has a program use an access token, as its first request that is let in does, for tests. */
  useAccessToken(tokenId: string): void;
  /** Has the program of an access token ask for a right the token does not have, for tests. */
  refuseAccessToken(tokenId: string, right: AccessRight): void;
  /**
   * Has someone else hold a PTZ camera (`yard` or `orchard`) for a number of seconds, so that its writes answer
   * 409 `PROBLEM_PTZ_BUSY`, for tests.
   */
  holdPtz(cameraId: string, by: MockHolder, seconds: number): void;
  /**
   * What a PTZ camera was told by moves and nudges, after the box applied the camera's axis settings (swap and invert), in order, for tests.
   */
  ptzTold(
    cameraId: string,
  ): readonly { pan: number; tilt: number; zoom: number; kind: 'move' | 'nudge' }[];
  /**
   * Makes the stored settings hold something unreadable, until a save discards it, for tests:
   * the global layer, or one camera's.
   */
  corruptSettings(cameraId?: string): void;
  /**
   * Makes health report an alert about one camera, as the control plane does for a camera whose
   * login cannot be opened (`camera-needs-login`) or that the recorder refused, for tests and the
   * demo. The message defaults to the server's kind of sentence; one alert per camera and kind.
   */
  raiseCameraAlert(
    cameraId: string,
    kind: string,
    message?: string,
    severity?: HealthAlert['severity'],
  ): void;
  /** Takes back every alert about the camera. */
  clearCameraAlerts(cameraId: string): void;
  /** Makes a camera go offline, come back or connect, as the media core reports it, for tests. */
  setDeviceStatus(cameraId: string, status: Device['status']): void;
  /**
   * Makes a camera reached over HTTPS present another certificate than its trusted one, as the
   * box sees when the camera's certificate changed: the device offers it and health warns
   * (`camera-certificate-changed`), for tests and the demo.
   */
  changeDeviceCertificate(cameraId: string): void;
  /**
   * A camera says an event, as the server's ingest takes it: kept in the log unless its kind is
   * switched off for the camera. True when it was kept (and so is also said on the events socket).
   */
  cameraSays(event: BoxEventModel): boolean;
  /**
   * Makes the box refuse the certificate a camera has pinned, because the camera's setting requires
   * a trusted one: the device "offers" the very certificate it has, and health warns
   * `camera-certificate-untrusted`, not a change.
   */
  refuseDeviceCertificate(cameraId: string): void;
}

/** What the server says for the camera alerts the mock raises, without naming any address. */
const CERTIFICATE_KINDS = new Set(['camera-certificate-changed', 'camera-certificate-untrusted']);

const ALERT_MESSAGES: Readonly<Record<string, string>> = {
  'camera-needs-login':
    'The login of this camera cannot be opened. It is not recorded until its login is entered again.',
  'camera-refused': 'The recorder refused this camera: its stream could not be opened.',
  'camera-not-recorded': 'The recorder does not record this camera yet.',
};

/** Each call returns a fresh, independent box. */
export interface MockOptions {
  /**
   * How footage ages out when nothing says: the server's default is `space`. A test of the fixed
   * days starts from `days`.
   */
  retentionStrategy?: 'space' | 'days';
  /**
   * How event footage is kept when nothing says: the server's default is `share` (the Standard preset). A test of event
   * footage kept with continuous footage, as a server that saved the old Standard, starts from `off`.
   */
  eventMode?: 'off' | 'days' | 'share';
  /**
   * This many cameras (the seed has 10): more for a browser test of a grid taller than the screen,
   * fewer (the seed's first) for a small grid.
   */
  cameras?: number;
  /** `live` makes the box sign in as `ben`, a live-only user who sees one camera, to try that experience; `view` as `ann`, View only on every camera (no PTZ). */
  as?: 'live' | 'view';
  /**
   * Feature levels the signed-in user is given at start (`?features=faces:view`), to try a
   * module's screen as a user other than an admin; the ids come from the address.
   */
  features?: Readonly<Record<string, FeatureLevel>>;
  /** How many events the demo holds over its 30 days (1200 unless asked), to try a busy box. */
  events?: number;
  /** Licence plate re-analysis runs the demo starts with, to try paging them (none unless asked). */
  reindexRuns?: number;
  /**
   * Built-in time settings that differ from the server's, for the demo and the browser tests: the
   * box then shows times the way the browser does until the Time page changes them.
   */
  timeDefaults?: { zone: string; clockFormat: '24h' | '12h'; dateFormat: 'dmy' | 'mdy' | 'ymd' };
  /**
   * Model tasks the demo's catalogue has beyond its own, for a test of a module whose models the
   * catalogue does not have yet: without them such a module is not available, as on the box.
   */
  catalogued?: readonly string[];
  /**
   * Modules whose models the demo has, catalogued and installed (`?modules=`): the demo can then
   * switch on a module whose models the catalogue does not have yet, and its screens are drawn.
   */
  modelsFor?: readonly string[];
  /** Public filters with a Mode condition are there from the start. */
  modeFilters?: boolean;
  /** Global settings that are saved from the start, as a PATCH takes them (`sampleSettingsOf`). */
  settings?: Readonly<Record<string, SettingData | null>>;
  /** The worker that reads a Smart search sentence is away: a sentence it never read is answered with `textNotRead`. */
  smartSearchWorkerAway?: boolean;
  /** No text model reads a Smart search sentence (a fresh install): a sentence it never read is answered `model_missing`. */
  smartSearchModelMissing?: boolean;
  /** Modules beyond the built-in ones (plates, faces, detection), answered by `GET modules` as given. */
  modules?: readonly ModuleInfo[];
  /**
   * Whether the demo box detects on its last camera (true unless asked): false is a box where
   * detection is off on every camera, so its screens are not drawn.
   */
  detection?: boolean;
  /**
   * `demo` starts with an access token of each kind (`?tokens=demo`): in use, soon at its end, of the mode alone, expired. None unless asked.
   * `team` adds a second administrator, `cleo`, with tokens of their own (`?tokens=team`).
   */
  accessTokens?: 'demo' | 'team';
  /** A new access token is first used this many ms after it was made (`?tokenUsed=<ms>`), to see its dialog say so. */
  accessTokenUsedAfterMs?: number;
  /** Its program is refused the mode this many ms after it was made (`?tokenRefused=<ms>`). */
  accessTokenRefusedAfterMs?: number;
  /**
   * The segment being written grows with the clock: coverage reaches the moment it is asked, as a
   * recording camera's does, instead of the moment the box was made.
   */
  growing?: boolean;
  /** How the demo's updates start (`?updates=<state>`, `mockUpdates.ts`): not checked yet when absent. */
  updates?: UpdatesDemoState;
  /**
   * Three cameras more (`?varied=1`), as real ones are: long names, long ONVIF models and other
   * resolutions, to try a narrow list and a sort by resolution. The seed's ten stay as they are.
   */
  varied?: boolean;
  /**
   * Retention as a box that has run a while (`?retention=demo`): events kept in a share of the space, and Gate's
   * regular high quality capped at 12 h, so the Retention page shows footage at its limit, events not yet full and
   * one capped cell.
   */
  retentionDemo?: boolean;
  /**
   * A camera of the seed added twenty minutes ago (`?justAdded=<camera id>`): its retention estimate is the early one, from
   * its live bitrate, until an hour is measured. A camera adopted in the demo is estimated so for its first hour too.
   */
  justAdded?: string;
}

/** The cameras `varied` adds after the seed's ten. */
function variedDevices(): Device[] {
  const streams = (width: number, height: number) => [
    stream('main', 'hvc1.1.6.L150.90', width, height, 20, 2, 4000),
    stream('sub', 'avc1.64001E', 640, 360, 15, 2, 500),
  ];
  return [
    device('front-garden', 'Front garden by the old gate', 'DS-2CD2387G2P-LSU/SL', '192.0.2.31', {
      streams: streams(2560, 1440),
    }),
    device('dock', 'Dock', 'IPC-HDW5842TM-ASE-0280B', '192.0.2.32', {
      streams: streams(1920, 1080),
    }),
    device('shed-roof', 'Shed roof', 'RLC-811A', '192.0.2.33', {
      streams: [stream('main', 'avc1.64001E', 640, 480, 15, 2, 500)],
    }),
  ];
}

export function createMockControlPlane(
  now: number = Date.now(),
  options: MockOptions = {},
): MockControlPlane {
  const devices = seedDevices();
  if (options.varied) devices.push(...variedDevices());
  // A browser test of a small grid keeps the seed's first cameras; their events stay in the log.
  if (options.cameras !== undefined && options.cameras > 0) devices.splice(options.cameras);
  // A browser test of a long grid asks for more cameras than the seed has.
  for (let at = devices.length + 1; at <= (options.cameras ?? 0); at += 1) {
    devices.push(
      device(`cam${String(at)}`, `Camera ${String(at)}`, 'Bullet 2K', `192.0.2.${String(at)}`),
    );
  }
  const adoptions = new Map<string, Adoption>();
  /** When a camera was added, for its first hour: its retention estimate is the early one until then. */
  const addedAt = new Map<string, number>();
  if (options.justAdded !== undefined) addedAt.set(options.justAdded, now - 20 * 60_000);
  /** The measured streams of each adoption whose current roles passed their test. */
  const tested = new Map<string, StreamTestResult[]>();
  /**
   * How a camera added by address behaves in its test, chosen by a documentation-range host in
   * one of the typed addresses: 192.0.2.99 makes the sub stream (the main, for a camera with one
   * stream) refuse its login, 192.0.2.98 gives a 6 s keyframe interval, 192.0.2.97 fails the
   * test with every stream connected.
   */
  const quirks = new Map<string, 'refused' | 'slow' | 'nokeyframe'>();
  /** A module's switch refused while it is not available yet: the modules' word, once they exist below. */
  let unavailableSwitch: (path: string, value: unknown) => string | null = () => null;
  // Made below with the modules: a module's refusals of its own filter conditions.
  let conditionErrors: (condition: FilterCondition) => FieldError[] = () => [];
  /** The global layer and one per camera. A path that is absent inherits; a null is "unset here". */
  const settingsStore = createMockSettings(
    (id) => devices.some((device) => device.id === id),
    {
      ...(options.retentionStrategy ? { 'retention.strategy': options.retentionStrategy } : {}),
      ...(options.eventMode ? { 'retention.event_mode': options.eventMode } : {}),
      ...(options.timeDefaults
        ? {
            'time.zone': options.timeDefaults.zone,
            'time.clock_format': options.timeDefaults.clockFormat,
            'time.date_format': options.timeDefaults.dateFormat,
          }
        : {}),
    },
    // Read when the settings are answered, after the events below exist.
    (cameraId) => phase1b.cameraKinds(cameraId),
    // A module's switch while it is not available yet, read when a change is saved.
    (path, value) => unavailableSwitch(path, value),
    MOCK_PRIVACY_PRESETS,
  );
  let nextAdoption = 1;
  let signedIn = true;
  /** Alerts about cameras, in the order they were raised. */
  let cameraAlerts: HealthAlert[] = [];
  const findDevice = (id: string) => devices.find((candidate) => candidate.id === id);
  /** The share token of the request being answered, from its `X-Bullseye-Share` header. */
  let shareToken: string | null = null;
  /** The routes of people, events, the audit log, notifications, cases, network, time. */
  const accessTokens = createMockAccessTokens({
    now,
    me: () => phase1b.me(),
    cameraIds: () => devices.map((device) => device.id),
    makerActive: (userId) => phase1b.isActiveAdmin(userId),
    log: (line) => {
      phase1b.logToken(line);
    },
    demo: options.accessTokens ?? null,
    usedAfterMs: options.accessTokenUsedAfterMs ?? null,
    refusedAfterMs: options.accessTokenRefusedAfterMs ?? null,
  });
  const phase1b = createMockPhase1b({
    now,
    tokenLines: accessTokens.lines,
    team: options.accessTokens === 'team',
    onAdminGone: accessTokens.revokeMadeBy,
    cameraName: (cameraId) => findDevice(cameraId)?.name ?? null,
    shareToken: () => shareToken,
    adminPassword: MOCK_ADMIN_PASSWORD,
    timeSettings: () => {
      const zone = settingsStore.globalValue('time.zone');
      const clock = settingsStore.globalValue('time.clock_format');
      const date = settingsStore.globalValue('time.date_format');
      return {
        zone: typeof zone === 'string' ? zone : 'UTC',
        clockFormat: clock === '12h' ? '12h' : '24h',
        dateFormat: date === 'mdy' || date === 'ymd' ? date : 'dmy',
      };
    },
    signInAs: () => {
      signedIn = true;
    },
    recordsGlobally: (source, kind) =>
      settingsStore.globalValue(`events.record.${source}.${kind}`) !== false,
    ...(options.events !== undefined ? { extraEvents: options.events } : {}),
    cameraIds: () =>
      devices.filter((device) => device.kind === 'camera').map((device) => device.id),
    countsEvent: (_cameraId, source, kind) => countedAsConverted(source, kind),
    // The mock box converted its Alert column into "Camera alarms": the retired list is empty.
    countedOf: (): CountedType[] => [],
    recordsEvent: (cameraId, source, kind) =>
      settingsStore.cameraValue(cameraId, `events.record.${source}.${kind}`) !== false,
    eventLeadInSeconds: () => {
      const seconds = settingsStore.globalValue('playback.event_lead_in');
      return typeof seconds === 'number' ? seconds : 3;
    },
    ...(options.as === undefined ? {} : { as: options.as }),
    ...(options.features === undefined ? {} : { features: options.features }),
    ...(options.updates === undefined ? {} : { updates: options.updates }),
    updatesCheck: () => settingsStore.globalValue('updates.check') !== false,
    updatesChannel: () =>
      settingsStore.globalValue('updates.channel') === 'staging' ? 'staging' : 'stable',
    updatesAuto: () => {
      const auto = settingsStore.globalValue('updates.auto');
      return auto === 'off' || auto === 'install' ? auto : 'notify';
    },
  });
  // ?retention=demo (saved once the event log it reads exists).
  if (options.retentionDemo) {
    settingsStore.updateGlobal({
      values: { 'retention.event_mode': 'share', 'retention.event_quality': 'split' },
    });
    settingsStore.updateCamera('gate', { values: { 'retention.cap_regular_hq': 12 } });
  }

  if (options.settings) settingsStore.updateGlobal({ values: options.settings });

  /** The routes of event search and footage days. Their visibility is `mockPhase1b`'s own. */
  /** The box's zone, as its settings say. */
  const boxZone = () => {
    const zone = settingsStore.globalValue('time.zone');
    return typeof zone === 'string' ? zone : 'UTC';
  };
  const phase1c = createMockPhase1c({
    now,
    // Made below with the modules: their read events and their text and lists.
    moduleSearch: () => phase1f.moduleSearch(),
    // Made below: the review feed's events, which a notice's link may name.
    feedEvent: (eventId) => {
      const row = phase1d.feedEvent(eventId);
      return row === undefined
        ? null
        : {
            event: rowEvent(row),
            details: {
              rule: null,
              objectClass: row.label,
              confidence: row.score,
              timeSource: null,
              objectId: row.objectId,
            },
          };
    },
    maySeeEvent: (event) => phase1b.maySeeEvent(event),
    mayPlayBack: (cameraId) => phase1b.mayPlayBack(cameraId),
    ...(options.events !== undefined ? { eventCount: options.events } : {}),
    // Made below: asked only when a search names a filter.
    savedFilter: (filterId, event) => filters.passes(filterId, event),
    zone: () => boxZone(),
  });

  /** The routes of zones, the review feed and intelligence. Their visibility is `mockPhase1b`'s own. */
  const phase1d = createMockPhase1d({
    now,
    // `mockPhase1b` has no camera-only check; its event rule is the one for a camera's events.
    maySeeCamera: (cameraId) =>
      phase1b.maySeeEvent({ cameraId, source: 'server_analytics', kind: 'review' }),
    mayPlayBack: (cameraId) => phase1b.mayPlayBack(cameraId),
    mayEditDevice: (cameraId) => phase1b.mayEditDevice(cameraId),
    mayManageSystem: () => phase1b.mayManageSystem(),
    userId: () => phase1b.userId(),
    hasCamera: (cameraId) => findDevice(cameraId) !== undefined,
    cameraEvents: () => phase1c.events(),
    zone: () => boxZone(),
    savedFilter: (filterId, event) => filters.passes(filterId, event),
    savedCritical: (filterId) => filters.critical(filterId),
    zoneUsers: (cameraId, zone) => filters.zoneUsers(cameraId, zone),
    countsEvent: (_cameraId, source, kind) => countedAsConverted(source, kind),
    detectionModel: () => {
      const model = settingsStore.globalValue('detection.model');
      return typeof model === 'string' ? model : 'yolo26n';
    },
    globalSetting: (path) => settingsStore.globalValue(path),
  });

  /** The filters routes: the built-ins, `mockPhase1d`'s rules and views as filters, and its own. */
  const filters = createMockFilters({
    now,
    modeFilters: options.modeFilters === true,
    userId: () => phase1b.userId(),
    moduleGroups: () => phase1f.filterGroups(),
    isAdmin: () => phase1b.me().isAdmin,
    maySeeCamera: (cameraId) =>
      phase1b.maySeeEvent({ cameraId, source: 'server_analytics', kind: 'review' }),
    alertRules: () => phase1d.alertRules(),
    feedViews: () => phase1d.feedViews(),
    cameraEvents: () => phase1c.events(),
    eventFacts: (eventId) => {
      const row = phase1d.feedEvent(eventId);
      return row === undefined
        ? phase1c.eventFacts(eventId)
        : {
            cameraId: row.cameraId,
            source: row.source,
            kind: row.kind ?? row.label ?? '',
            label: row.label,
            score: row.score,
            start: row.start,
            zones: row.zones,
          };
    },
    userName: () => phase1b.me().name,
    userIds: () => phase1b.userIds(),
    zoneName: (zoneId) => phase1d.zoneName(zoneId),
    cameraName: (cameraId) => findDevice(cameraId)?.name,
    waitingForReturn: mockWaitingForReturn,
    conditionErrors: (condition) => conditionErrors(condition),
    followsEverything: (cameraId) =>
      settingsStore.cameraValue(cameraId, 'autotrack.follow_everything') === true,
    setFollowsEverything: (cameraId, on) => {
      if ((settingsStore.cameraValue(cameraId, 'autotrack.follow_everything') === true) === on)
        return;
      settingsStore.updateCamera(
        cameraId,
        on
          ? { values: { 'autotrack.follow_everything': true } }
          : { inherit: ['autotrack.follow_everything'] },
      );
    },
    // As the box's follow rule check: the camera's own words first.
    followRefusal: (cameraId) => {
      const name = findDevice(cameraId)?.name ?? cameraId;
      if (settingsStore.cameraValue(cameraId, 'autotrack.enabled') !== true)
        return `Autotrack is off for ${name}. Switch on Autotrack in the camera's PTZ settings first.`;
      if (settingsStore.cameraValue(cameraId, 'detection.enabled') !== true)
        return `Detection is off for ${name}, so there is nothing to follow. Switch on detection for the camera first.`;
      if (!ptzCaps(cameraId).hasPtz) return `${name} has no PTZ that moves, so it cannot follow.`;
      return null;
    },
  });

  /** The System page's route: administrators only (`mockPhase1b` gives them every right). */
  const system = createMockSystem({
    now,
    mayChangeSystemSettings: () => phase1b.mayManageSystem(),
    version: () => phase1b.runningVersion(),
  });

  /** The audio routes: what a camera's streams carry as audio, and the audio encoder. */
  const phase1e = createMockPhase1e({
    now,
    hasCamera: (cameraId) => findDevice(cameraId) !== undefined,
    mayWatch: (cameraId) => phase1b.mayWatch(cameraId),
    mayEditDevice: (cameraId) => phase1b.mayEditDevice(cameraId),
  });

  /** When each device just adopted was added: it stays connecting for CONNECTING_MS. */
  const connectingSince = new Map<string, number>();
  /** Device id to the id of the simulated camera it was adopted from. */
  const adopted = new Map<string, string>();
  const isAdopted = (cameraId: string) => [...adopted.values()].includes(cameraId);
  const notAdopted = () => CAMERAS.filter((camera) => !isAdopted(camera.id));
  /** The box's one scan: running or the last one. A scan ends after `MOCK_SCAN_POLLS` polls. */
  let scan: (Scan & { polls: number; found: SimulatedCamera[]; result: string }) | null = null;
  /** Cameras a network scan found: listed with the discovered ones. */
  const foundByScans = new Set<string>();
  const scanView = (): Scan => {
    if (!scan) throw new Error('No scan');
    const { kind, state, done, total, cameras, message, openPorts } = scan;
    return { kind, state, done, total, cameras, message, openPorts };
  };
  /** Cameras being added whose certificate the user trusted. */
  const trustedNew = new Set<string>();
  const trustOnFirstUse = (cameraId?: string) =>
    (cameraId === undefined
      ? settingsStore.globalValue('cameras.tls_trust')
      : settingsStore.cameraValue(cameraId, 'cameras.tls_trust')) !== 'require_trusted';
  /** The server's answer for an HTTPS camera whose certificate the box does not trust. */
  const certificateProblem = (camera: SimulatedCamera): Answer<never> =>
    trustOnFirstUse()
      ? problem(422, "Check the camera's certificate", {
          type: PROBLEM_CAMERA_CERTIFICATE_UNTRUSTED,
          detail:
            "The camera answers over HTTPS with a certificate this server does not know yet. Compare its fingerprint with the one the camera's own web page or label shows; once you trust it, Bullseye accepts only this certificate from the camera.",
          cameraId: camera.id,
          certificate: camera.presents ?? null,
          canTrust: true,
          changed: false,
        })
      : problem(422, "The camera's certificate is not trusted", {
          type: PROBLEM_CAMERA_CERTIFICATE_UNTRUSTED,
          detail:
            'The camera answers over HTTPS with a certificate from no authority this server trusts, and Settings require a trusted certificate, so it cannot be added this way.',
          hints: [
            'Give the camera a certificate from an authority this server trusts.',
            'Or set Certificate trust to "Trust on first use" in Settings › Cameras, then check the camera\'s fingerprint here.',
            "Or give the camera's plain HTTP ONVIF port, if it has one.",
          ],
          cameraId: camera.id,
          certificate: camera.presents ?? null,
          canTrust: false,
          changed: false,
        });
  const notShown = (certificate: CameraCertificate | null) =>
    problem(409, 'That is not the certificate the camera presents', {
      type: PROBLEM_CERTIFICATE_NOT_SHOWN,
      detail:
        "Nothing was trusted. Check the fingerprint shown now and trust it if it is the camera's.",
      certificate,
    });
  const untrustedSecure = (camera: SimulatedCamera) =>
    camera.presents !== undefined && !trustedNew.has(camera.id);
  const missing = () => notFound('The adoption was not found');
  const deviceMissing = () => notFound('The device was not found');
  const deletedCameraMissing = () => notFound('The deleted camera was not found');
  const deletedCameraExists = () =>
    problem(409, 'This camera is not deleted', { type: PROBLEM_CAMERA_NOT_DELETED });
  /** The cameras' video encoders (wizard step 6). The router puts a route's `{role}` in the query. */
  const encoders = createMockEncoders();
  // The video codec set by hand per device stream (`id:role`).
  const videoByHand = new Map<string, string>();
  const roleOf = (query: URLSearchParams): 'main' | 'sub' =>
    query.get('role') === 'sub' ? 'sub' : 'main';
  /** The cameras' PTZ. The router puts a route's `{key}` in the query. */
  const ptz = createMockPtz(undefined, () => (signedIn ? phase1b.me().name : null));
  /** A camera's PTZ as the box answers it: switched off (`ptz.enabled`), a camera that reports PTZ counts as fixed. */
  const ptzCaps = (cameraId: string): PtzCapabilities => {
    const caps = ptz.capabilities(cameraId);
    return caps.hasPtz && settingsStore.cameraValue(cameraId, 'ptz.enabled') === false
      ? switchedOffCaps(caps)
      : caps;
  };
  /** Why the camera may not follow, as the box says it (409 with `reason`); null when it may. The setting is said first. */
  const autotrackOff = (cameraId: string): Answer<never> | null => {
    const off = (reason: AutotrackOffReason, title: string, detail: string) =>
      problem(409, title, { type: PROBLEM_AUTOTRACK_OFF, detail, reason });
    if (ptzCaps(cameraId).hasPtz && ptzCaps(cameraId).noWayHome === true) {
      return off(
        'no_way_home',
        "This camera can't follow",
        "It can't say where it points and its own home did not pass the test, so Bullseye could not bring it back.",
      );
    }
    if (settingsStore.cameraValue(cameraId, 'autotrack.enabled') !== true) {
      return off(
        'autotrack_off',
        'Autotrack is off for this camera',
        "Switch on Autotrack in the camera's PTZ settings to follow with it.",
      );
    }
    if (settingsStore.cameraValue(cameraId, 'detection.enabled') !== true) {
      return off(
        'detection_off',
        'Detection is off for this camera',
        'Autotrack follows what the detector finds. Switch on detection for the camera first.',
      );
    }
    if (!ptzCaps(cameraId).hasPtz) {
      return off(
        'no_ptz',
        'This camera has no PTZ that moves',
        'Autotrack needs a camera that turns by steps or continuously.',
      );
    }
    if (ptzCaps(cameraId).offer.follow === false) {
      return off(
        'cannot_turn',
        "This camera can't turn, so it can't follow",
        'It has no pan or tilt move that turns it.',
      );
    }
    return null;
  };
  const ptzAnswer = <Body>(outcome: PtzOutcome<Body>): Answer<Body> =>
    outcome.kind === 'ok'
      ? ok(200, outcome.body)
      : problem(outcome.status, outcome.title, {
          type: outcome.type,
          ...(outcome.detail === undefined ? {} : { detail: outcome.detail }),
          ...(outcome.errors === undefined ? {} : { errors: outcome.errors }),
          ...(outcome.extras as Partial<ProblemDetails> | undefined),
        });
  const tuned = (outcome: ReturnType<typeof encoders.apply>) => {
    if (outcome.kind === 'invalid')
      return invalid('The request cannot be used as it is', outcome.errors);
    if (outcome.kind === 'refused') {
      return problem(422, 'The camera did not take these settings', {
        type: PROBLEM_CAMERA_SETTINGS_REFUSED,
        detail: outcome.detail,
      });
    }
    return ok(200, outcome.applied);
  };

  const session = (): Session => {
    if (!signedIn) return { state: 'signedOut', userName: null, me: null };
    const me = phase1b.me();
    return { state: 'signedIn', userName: me.name, me, version: phase1b.runningVersion() };
  };

  /** A settings answer of the store as the API's answer. */
  const settingsAnswer = (result: MockSettingsAnswer): Answer<Settings> => {
    if (result.status === 200 && result.body) return ok(200, result.body);
    if (result.problem === 'not-found') return deviceMissing();
    if (result.problem === 'changed') {
      return problem(409, 'The settings were changed by someone else', {
        type: PROBLEM_SETTINGS_CHANGED,
      });
    }
    if (result.problem === 'unreadable') {
      return problem(409, 'Some stored settings cannot be read', {
        type: PROBLEM_SETTINGS_UNREADABLE,
      });
    }
    if (result.problem === 'beyond-preset') {
      return problem(409, 'Beyond the jurisdiction preset', {
        type: PROBLEM_BEYOND_PRESET,
        errors: result.errors ?? [],
      });
    }
    return invalid('A setting cannot be saved', result.errors ?? []);
  };

  /** The space limit as the settings make it: bytes when set, else a share of the volume. */
  const FILESYSTEM_BYTES = 4e12;
  const configuredLimit = () => {
    const bytes = settingsStore.globalValue('storage.space_limit_bytes');
    const share = Number(settingsStore.globalValue('storage.space_limit_percent') ?? 90);
    return typeof bytes === 'number' ? bytes : (FILESYSTEM_BYTES * share) / 100;
  };
  const limitBytes = () => Math.min(FILESYSTEM_BYTES, configuredLimit());

  // A camera deleted a week ago whose footage has not aged out yet: it records nothing and is named
  // as it was, so the storage bar says "Bakery (deleted)".
  const DELETED_CAMERA: DeletedCamera = {
    cameraId: 'bakery',
    name: 'Bakery',
    deletedAt: new Date(now - 7 * 24 * HOUR_MS).toISOString(),
  };
  const DELETED_FOOTAGE: StreamEstimate[] = (['main', 'sub'] as const).map((role) => ({
    cameraId: DELETED_CAMERA.cameraId,
    stream: role,
    budgetBytes: 0,
    usedBytes: role === 'main' ? 4.6e11 : 9e10,
    bytesPerDay: null,
    estimatedDays: null,
    oldest: new Date(now - 12 * 24 * HOUR_MS).toISOString(),
    // A deleted camera's footage has no budget and goes first for space, as the recorder plans it.
    settled: false,
  }));
  /** Whether "Delete footage" took the deleted camera's footage: its row and its part of the bar go. */
  let deletedFootageGone = false;
  /** Whether recordings are read by this id: a camera's, or the deleted camera's while its footage is kept. */
  const playable = (id: string) =>
    devices.some((candidate) => candidate.id === id) ||
    (id === DELETED_CAMERA.cameraId && !deletedFootageGone);
  const deletedFootage = (dryRun: boolean): DeletedCameraFootage => {
    const bytes = deletedFootageGone
      ? 0
      : DELETED_FOOTAGE.reduce((total, stream) => total + stream.usedBytes, 0);
    return {
      cameraId: DELETED_CAMERA.cameraId,
      name: DELETED_CAMERA.name ?? DELETED_CAMERA.cameraId,
      deletedBytes: bytes,
      deletedSegments: bytes === 0 ? 0 : 7_200,
      keptBytes: 0,
      keptSegments: 0,
      cases: 0,
      leftBytes: dryRun ? bytes : 0,
    };
  };

  /**
   * The event footage a stream keeps under its camera's event mode, as the recorder
   * counts it: null when the mode keeps none of the stream's; in fixed days the stream's days of
   * it, in a share its part of what the stream holds; never more than the tenth of the footage
   * that is an event's.
   */
  const eventFootageKept = (
    cameraId: string,
    role: 'main' | 'sub',
    used: number,
    eventsPerDay: number,
  ): number | null => {
    const mode = settingsStore.cameraValue(cameraId, 'retention.event_mode');
    const quality = settingsStore.cameraValue(cameraId, 'retention.event_quality');
    const covered =
      (mode === 'days' || mode === 'share') &&
      (quality === 'hq' ? role === 'main' : quality === 'lq' ? role === 'sub' : true);
    if (!covered) return null;
    const cap =
      mode === 'days'
        ? eventsPerDay *
          Number(
            settingsStore.cameraValue(
              cameraId,
              role === 'main' ? 'retention.event_hq_days' : 'retention.event_lq_days',
            ) ?? 30,
          )
        : (used *
            Number(settingsStore.cameraValue(cameraId, 'retention.event_space_percent') ?? 20)) /
          100;
    return Math.min(used / 10, cap);
  };

  /**
   * The automatic retention's figures for each stream, as the recorder works them
   * out: the limit shared between the cameras (same days, or same space), each camera's part
   * split between its streams by its high quality share (of the history, or of the space), and the days
   * that holds at the stream's bitrate.
   */
  /** A stream's regular cap in days (`retention.cap_regular_hq`, `cap_regular_lq`), or no cap. */
  const regularCap = (cameraId: string, role: string): number => {
    const cap = settingsStore.cameraValue(
      cameraId,
      role === 'main' ? 'retention.cap_regular_hq' : 'retention.cap_regular_lq',
    );
    return typeof cap === 'number' ? cap / 24 : Number.POSITIVE_INFINITY;
  };

  const streamEstimates = (): StreamEstimate[] => {
    const perDay = (kbps: number | null) => ((kbps ?? 0) * 1000 * 86_400) / 8;
    const rated = devices
      .map((device) => ({
        id: device.id,
        streams: device.streams.filter((stream) => stream.bitrateKbps !== null),
      }))
      .filter((camera) => camera.streams.length > 0)
      .toSorted((a, b) => a.id.localeCompare(b.id));
    const sharing =
      settingsStore.globalValue('retention.camera_sharing') === 'equal_space'
        ? 'equal_space'
        : 'equal_time';
    const budgets = allocateBudgets(
      rated.map((camera) => {
        const rateOf = (role: string) => {
          const stream = camera.streams.find((s) => s.role === role);
          return stream ? perDay(stream.bitrateKbps) : null;
        };
        return {
          id: camera.id,
          main: rateOf('main'),
          sub: rateOf('sub'),
          hasRate: true,
          share: Number(settingsStore.cameraValue(camera.id, 'retention.high_quality_share') ?? 30),
          split:
            settingsStore.cameraValue(camera.id, 'retention.quality_split') === 'space'
              ? 'space'
              : 'time',
        };
      }),
      limitBytes(),
      sharing,
    );
    return rated.flatMap((camera) =>
      camera.streams
        .toSorted((a, b) => (a.role === b.role ? 0 : a.role === 'main' ? -1 : 1))
        .map((stream): StreamEstimate => {
          const rate = perDay(stream.bitrateKbps);
          const given = budgets.get(camera.id);
          const own = (stream.role === 'main' ? given?.main : given?.sub) ?? 0;
          const days = own / rate;
          // A regular cap keeps no more than its age of footage (Gate's 12 h of high quality is not 259 GB).
          const used = Math.round(Math.min(own * 0.92, rate * regularCap(camera.id, stream.role)));
          const kept = eventFootageKept(camera.id, stream.role, used, rate / 10);
          const added = addedAt.get(camera.id);
          if (added !== undefined && now - added < HOUR_MS) {
            // Under an hour of footage: the early estimate from its live bitrate, its event part the other cameras'.
            return {
              cameraId: camera.id,
              stream: stream.role,
              budgetBytes: Math.round(own),
              usedBytes: Math.round((rate * (now - added)) / 86_400_000),
              bytesPerDay: Math.round(rate),
              estimatedDays: Math.round(days * 100) / 100,
              oldest: new Date(added).toISOString(),
              settled: false,
              eventBytesPerDay: Math.round(rate / 10),
              eventUsedBytes: kept === null ? null : 0,
              eventOldest: null,
              continuousOldest: new Date(added).toISOString(),
              provisional: true,
            };
          }
          return {
            cameraId: camera.id,
            stream: stream.role,
            budgetBytes: Math.round(own),
            usedBytes: used,
            bytesPerDay: Math.round(rate),
            estimatedDays: Math.round(days * 100) / 100,
            // Twelve days of footage at most, and no older than a regular cap lets it be.
            oldest: new Date(
              now - Math.min(days, 12, regularCap(camera.id, stream.role)) * 86_400_000,
            ).toISOString(),
            continuousOldest: new Date(
              now - Math.min(days, 12, regularCap(camera.id, stream.role)) * 86_400_000,
            ).toISOString(),
            settled: false,
            // A tenth of what each stream records is event footage.
            eventBytesPerDay: Math.round(rate / 10),
            eventUsedBytes: kept === null ? null : Math.round(kept),
            eventOldest:
              kept === null || kept === 0
                ? null
                : // The demo box has run twelve days: its events are younger than its oldest regular footage.
                  new Date(now - Math.min(kept / (rate / 10), 11.5) * 86_400_000).toISOString(),
          };
        }),
    );
  };

  // Footage for the last six hours, with a gap of almost ten minutes two hours ago. The last
  // segment is still being written: it started twenty seconds ago.
  const iso = (ms: number) => new Date(ms).toISOString();
  const recorded: [number, number][] = [
    [now - 6 * HOUR_MS, now - 2 * HOUR_MS],
    [now - 110 * SEGMENT_MS - 20_000, now],
  ];
  // The gap begins with forty seconds the disk was too slow to take, of the main stream; the
  // rest of it the camera was away, which leaves a hole and no drop.
  const dropped: [number, number][] = [[now - 2 * HOUR_MS, now - 2 * HOUR_MS + 40_000]];
  // One camera also kept a day of footage two weeks ago, the oldest on the box: the live
  // dashboard says "14d 1h".
  const archived: Record<string, [number, number][]> = {
    orchard: [[now - (14 * 24 + 1) * HOUR_MS - 19 * 60_000, now - 13 * 24 * HOUR_MS]],
  };
  const footageOf = (id: string): [number, number][] => [...(archived[id] ?? []), ...recorded];
  // A stall of the main stream alone: the connection stayed up, the stream said nothing, and its
  // coverage is split there. Sub is whole.
  const stalled: [number, number][] = [
    [now - MOCK_STALL_AGO_MS, now - MOCK_STALL_AGO_MS + MOCK_STALL_MS],
  ];
  /** `ranges` with the stalls cut out, which is how main's coverage reads. */
  const withoutStalls = (ranges: [number, number][]): [number, number][] =>
    ranges.flatMap(([start, end]) => {
      const left: [number, number][] = [];
      let from = start;
      for (const [cutStart, cutEnd] of stalled) {
        if (cutEnd <= from || cutStart >= end) continue;
        if (cutStart > from) left.push([from, cutStart]);
        from = Math.max(from, cutEnd);
      }
      if (from < end) left.push([from, end]);
      return left;
    });

  /**
   * Reads `from` and `to` of a query. Like the server, it reports one error, and the UI must not
   * rely on its path: a time that cannot be read, or a range that is backwards, longer than 31
   * days or from before the year 2000.
   */
  function readRange(query: URLSearchParams): { from: number; to: number; errors: FieldError[] } {
    const from = Date.parse(query.get('from') ?? '');
    const to = Date.parse(query.get('to') ?? '');
    const errors: FieldError[] = [];
    if (Number.isNaN(from) || Number.isNaN(to)) {
      errors.push({
        path: 'from',
        message: 'from and to must be times such as 2026-10-13T08:00:00Z.',
      });
    } else if (to <= from || to - from > MAX_RANGE_MS || from < YEAR_2000) {
      errors.push({ path: 'to', message: 'to must be after from, and at most 31 days after it.' });
    }
    return { from, to, errors };
  }

  /** Reads `stream`, the moment named `field` and `count` of a footage lookup, as the server does. */
  function readLookup(
    query: URLSearchParams,
    field: 'after' | 'before',
  ): { role: StreamRole; at: number; count: number; errors: FieldError[] } {
    const errors: FieldError[] = [];
    const role = STREAM_ROLES.find((candidate) => candidate === query.get('stream')) ?? 'main';
    if (!STREAM_ROLES.some((candidate) => candidate === query.get('stream'))) {
      errors.push({ path: 'stream', message: 'Must be main or sub.' });
    }
    const at = Date.parse(query.get(field) ?? '');
    if (errors.length === 0 && (Number.isNaN(at) || at < YEAR_2000)) {
      errors.push({
        path: field,
        message: `${field} must be a time such as 2026-10-13T08:00:00Z, in the year 2000 or later.`,
      });
    }
    const asked = query.get('count');
    const count = asked === null ? 1 : Number(asked);
    if (
      errors.length === 0 &&
      (!/^[0-9]+$/.test(asked ?? '1') || count < 1 || count > FOOTAGE_MAX_COUNT)
    ) {
      errors.push({
        path: 'count',
        message: `Must be a whole number from 1 to ${FOOTAGE_MAX_COUNT}.`,
      });
    }
    return { role, at, count, errors };
  }

  /** `ranges` (oldest first) with the stream's drops cut out, as the media core answers a lookup. */
  const withoutDrops = (ranges: [number, number][], role: StreamRole): [number, number][] =>
    role !== 'main'
      ? ranges
      : withoutStalls(
          ranges.flatMap(([start, end]) => {
            const left: [number, number][] = [];
            let from = start;
            for (const [cutStart, cutEnd] of dropped) {
              if (cutEnd <= from || cutStart >= end) continue;
              if (cutStart > from) left.push([from, cutStart]);
              from = Math.max(from, cutEnd);
            }
            if (from < end) left.push([from, end]);
            return left;
          }),
        );

  /** The routes of live views and the order of All cameras. */
  const phase1j = createMockPhase1j({
    now,
    cameraIds: () => devices.map((device) => device.id),
    mayWatch: (cameraId) => phase1b.mayWatch(cameraId),
    me: () => phase1b.me(),
    userName: (userId) => phase1b.userName(userId),
  });

  /** Home and Away: the active mode, a switch and the weekly schedule, on the box's clock. */
  const modes = createMockModes({
    me: () => phase1b.me(),
    zone: () => {
      const zone = settingsStore.globalValue('time.zone');
      return typeof zone === 'string' ? zone : 'UTC';
    },
    // Set up as suggested writes through the mock's own filter routes, as the server's stores do.
    suggested: {
      cameraIds: () => devices.map((device) => device.id),
      list: () => {
        const listed = filters.handlers['GET filters'](undefined, '', new URLSearchParams());
        return listed.kind === 'ok' ? listed.body.filters : [];
      },
      make: (name, conditions, keepsFootage) => {
        const query = new URLSearchParams();
        const made = filters.handlers['POST filters'](
          { name, visibility: 'public', conditions },
          '',
          query,
        );
        if (made.kind !== 'ok') return null;
        const id = made.body.id;
        if (keepsFootage)
          filters.handlers['POST filters/{id}/rules']({ kind: 'keep_footage' }, id, query);
        filters.handlers['PUT filters/{id}/subscription']({ channels: null, nudge: 0 }, id, query);
        return id;
      },
    },
  });

  // The demo box detects on its last camera, so detection's screens are drawn; a test
  // asks for a box where it is off on every camera. Seeded once the event log exists, which a
  // settings answer reads.
  const detector = devices.at(-1);
  if (options.detection !== false && detector) {
    settingsStore.updateCamera(detector.id, { values: { 'detection.enabled': true } });
  }

  /** The models of the modules the demo starts on (`?modules=`): catalogued and present. */
  const demoTasks = modelTasksOf(options.modelsFor ?? []);
  /** The routes of the modules, the tier-2 backlog, plates and re-index. */
  const phase1f = createMockPhase1f({
    now,
    cameraIds: () => devices.map((device) => device.id),
    cameraName: (cameraId) => devices.find((device) => device.id === cameraId)?.name,
    mayPlayBack: (cameraId) => phase1b.mayPlayBack(cameraId),
    isAdmin: () => phase1b.me().isAdmin,
    featureLevel: (feature) => phase1b.me().features?.[feature] ?? 'none',
    userName: () => phase1b.me().name,
    setGlobal: (path, value) => {
      settingsStore.updateGlobal({ values: { [path]: value } });
    },
    globalValue: (path) => settingsStore.globalValue(path),
    cameraValue: (cameraId, path) => settingsStore.cameraValue(cameraId, path),
    modelsPresent: (tasks) =>
      tasks.every((task) => phase1d.modelsPresent([task]) || demoTasks.includes(task)),
    modelsCatalogued: (tasks) =>
      tasks.every(
        (task) =>
          phase1d.modelsCatalogued([task]) ||
          (options.catalogued ?? []).includes(task) ||
          demoTasks.includes(task),
      ),
    smartSearchWorkerAway: () => options.smartSearchWorkerAway === true,
    smartSearchModelMissing: () => options.smartSearchModelMissing === true,
    modelsMissing: (tasks) =>
      phase1d.modelsMissing(tasks).filter((need) => !demoTasks.includes(need.task)),
    moduleModels: phase1d.moduleModels,
    ...(options.modules ? { extraModules: options.modules } : {}),
    ...(options.reindexRuns ? { reindexRuns: options.reindexRuns } : {}),
    // A list is born with its filter: public, named as the list. Its list_match
    // condition is the box's; the mock's filter holds the plate reads.
    listFilter: {
      make: (module, name, kind) => {
        const id = filters.ofModule.make(module, name, {
          version: 1,
          all: [{ kind: 'kind', include: [kind], leaveOut: [] }],
        });
        // Whoever makes a list follows it, as on the server.
        filters.handlers['PUT filters/{id}/subscription'](
          { channels: null, nudge: 0 },
          id,
          new URLSearchParams(),
        );
        return id;
      },
      rename: filters.ofModule.rename,
      drop: filters.ofModule.drop,
    },
  });
  unavailableSwitch = (path, value) => phase1f.unavailableSwitch(path, value);
  conditionErrors = (condition) => phase1f.conditionErrors(condition);

  /** The analysis replay: its canned trace plays on the replay's socket (src/video/mockLive.ts). */
  const replay = createMockReplay({
    now,
    cameraIds: () => devices.map((device) => device.id),
    mayPlayBack: (cameraId) => phase1b.mayPlayBack(cameraId),
    isAdmin: () => phase1b.me().isAdmin,
    userName: () => phase1b.me().name,
    globalValue: (path) => settingsStore.globalValue(path),
    cameraValue: (cameraId, path) => settingsStore.cameraValue(cameraId, path),
  });

  const handlers: MockHandlers = {
    ...phase1b.handlers,
    ...phase1j.handlers,
    ...modes.handlers,
    ...accessTokens.handlers,
    ...phase1f.handlers,
    ...replay.handlers,
    ...phase1c.handlers,
    ...phase1d.handlers,
    ...phase1e.handlers,
    ...filters.handlers,
    ...system.handlers,

    'GET session': () => ok(200, session()),

    'POST setup': () =>
      problem(409, 'The first account exists already', { type: PROBLEM_SETUP_DONE }),

    'POST session': (request) => {
      if (request.username !== MOCK_ADMIN_USERNAME || request.password !== MOCK_ADMIN_PASSWORD) {
        return problem(422, 'The user name or password is wrong', {
          type: PROBLEM_SIGN_IN_REFUSED,
        });
      }
      signedIn = true;
      return ok(200, session());
    },

    'DELETE session': () => {
      signedIn = false;
      phase1b.resetUser();
      return noContent;
    },

    'GET devices': () => {
      // A camera just adopted is connecting for a few seconds, then online, as a real one is.
      for (const [id, since] of connectingSince) {
        const found = devices.find((candidate) => candidate.id === id);
        if (found && found.status === 'connecting' && Date.now() - since >= CONNECTING_MS) {
          found.status = 'online';
          connectingSince.delete(id);
        }
      }
      return ok(200, {
        items: devices.map((device) => ({
          ...device,
          privacyMasks: phase1d.privacyMasksOf(device.id),
        })),
      });
    },

    'DELETE devices/{id}': (_request, id) => {
      const index = devices.findIndex((candidate) => candidate.id === id);
      if (index < 0) return deviceMissing();
      devices.splice(index, 1);
      adopted.delete(id);
      settingsStore.forget(id);
      cameraAlerts = cameraAlerts.filter((alert) => alert.cameraId !== id);
      return noContent;
    },

    'PATCH devices/{id}': (request, id) => {
      const found = findDevice(id);
      if (!found) return deviceMissing();
      // As the server: a blank name, or one over 200 characters, is refused; the name is kept as sent.
      if (request.name.trim() === '' || request.name.length > DEVICE_NAME_LIMIT) {
        return invalid('The camera cannot be renamed like this', [
          {
            path: 'name',
            message: `A camera's name is not empty and at most ${DEVICE_NAME_LIMIT} characters long.`,
          },
        ]);
      }
      found.name = request.name;
      return ok(200, found);
    },

    'PUT devices/{id}/login': (request, id) => {
      if (!findDevice(id)) return deviceMissing();
      // No message repeats what was sent: an address may hold what works like a password.
      const errors: FieldError[] = [];
      if (request.mainAddress === '') {
        errors.push({ path: 'mainAddress', message: "The main stream's address is needed." });
      } else if (!isRtsp(request.mainAddress)) {
        errors.push({
          path: 'mainAddress',
          message: complaintAbout(request.mainAddress, LOGIN_ADDRESS_RULE),
        });
      }
      if (request.subAddress !== null && request.subAddress !== '' && !isRtsp(request.subAddress)) {
        errors.push({
          path: 'subAddress',
          message: complaintAbout(request.subAddress, LOGIN_ADDRESS_RULE),
        });
      }
      if (request.username === '' && request.password !== '') {
        errors.push({
          path: 'username',
          message:
            'A password needs a user name; leave both empty for a camera that asks for no login.',
        });
      }
      if (errors.length > 0) return invalid('The login cannot be saved like this', errors);
      cameraAlerts = cameraAlerts.filter(
        (alert) => !(alert.cameraId === id && alert.kind === 'camera-needs-login'),
      );
      return noContent;
    },

    'POST devices/{id}/certificate': (request, id) => {
      const found = findDevice(id);
      if (!found) return deviceMissing();
      if (!trustOnFirstUse(id)) {
        return problem(422, 'This camera needs a certificate the server trusts', {
          type: PROBLEM_CAMERA_CERTIFICATE_UNTRUSTED,
          detail:
            'Its certificate trust setting requires a certificate from an authority this server trusts, so a fingerprint cannot be trusted instead.',
          hints: [
            'Give the camera a certificate the server trusts.',
            'Or set its certificate trust to "Trust on first use" in the camera\'s settings.',
          ],
          canTrust: false,
        });
      }
      const offered = found.offeredCertificate ?? null;
      if (offered === null || offered.sha256 !== request.sha256) return notShown(offered);
      found.certificate = offered;
      found.offeredCertificate = null;
      cameraAlerts = cameraAlerts.filter(
        (alert) => !(alert.cameraId === id && CERTIFICATE_KINDS.has(alert.kind)),
      );
      return ok(200, found);
    },

    'GET devices/{id}/coverage': (_request, id, query) => {
      if (!playable(id)) return deviceMissing();
      const { from, to, errors } = readRange(query);
      if (errors.length > 0) return invalid('The range is not valid', errors);
      const within = (ranges: [number, number][]) =>
        ranges
          .filter(([start, end]) => end > from && start < to)
          .map(([start, end]) => ({
            start: iso(Math.max(start, from)),
            end: iso(Math.min(end, to)),
          }));
      const footage = footageOf(id).map(([start, end]): [number, number] => [
        start,
        options.growing === true && end === now ? Math.max(now, Date.now()) : end,
      ]);
      const whole = within(footage);
      const split = within(withoutStalls(footage));
      return ok(200, {
        streams: STREAM_ROLES.map((role) => ({ role, ranges: role === 'main' ? split : whole })),
        drops: dropped
          .filter(([start, end]) => end > from && start < to)
          .map(([start, end]) => ({
            role: 'main' as const,
            start: iso(start),
            end: iso(end),
            cause: 'writerBehind',
          })),
      });
    },

    // Both streams record the same stretches here; the drops are main's, and are cut out of it.
    'GET devices/{id}/footage/next': (_request, id, query) => {
      if (!playable(id)) return deviceMissing();
      const { role, at, count, errors } = readLookup(query, 'after');
      if (errors.length > 0) return invalid('The query is not valid', errors);
      const clipped = footageOf(id)
        .filter(([, end]) => end > at)
        .map(([start, end]): [number, number] => [Math.max(start, at), end]);
      const items = withoutDrops(clipped, role)
        .slice(0, count)
        .map(([start, end]) => ({ start: iso(start), end: iso(end) }));
      return ok(200, { items });
    },

    'GET devices/{id}/footage/previous': (_request, id, query) => {
      if (!playable(id)) return deviceMissing();
      const { role, at, count, errors } = readLookup(query, 'before');
      if (errors.length > 0) return invalid('The query is not valid', errors);
      const clipped = footageOf(id)
        .filter(([start]) => start < at)
        .map(([start, end]): [number, number] => [start, Math.min(end, at)]);
      const items = withoutDrops(clipped, role)
        .slice(-count)
        .map(([start, end]) => ({ start: iso(start), end: iso(end) }));
      return ok(200, { items });
    },

    'GET devices/{id}/footage/extent': (_request, id) => {
      if (!playable(id)) return deviceMissing();
      const footage = footageOf(id);
      const first = footage[0];
      const last = footage.at(-1);
      return ok(200, {
        streams:
          first && last
            ? STREAM_ROLES.map((role) => ({ role, start: iso(first[0]), end: iso(last[1]) }))
            : [],
      });
    },

    'GET devices/{id}/segments': (_request, id, query) => {
      if (!playable(id)) return deviceMissing();
      const { from, to, errors } = readRange(query);
      const role = STREAM_ROLES.find((candidate) => candidate === query.get('stream'));
      if (role === undefined) {
        errors.unshift({ path: 'stream', message: 'stream must be main or sub.' });
      }
      if (errors.length > 0) return invalid('The query is not valid', errors);
      const items: RecordedSegment[] = [];
      for (const [start, end] of footageOf(id)) {
        for (let at = start; at < end; at += SEGMENT_MS) {
          if (at + SEGMENT_MS <= from || at >= to) continue;
          const open = at + SEGMENT_MS > end && end === now;
          items.push({
            start: iso(at),
            durationMs: Math.min(SEGMENT_MS, end - at),
            sizeBytes: role === 'main' ? 45_000_000 : 3_750_000,
            open,
            audio: segmentAudioOf(id, at),
          });
        }
      }
      return ok(200, { items, indexIncomplete: false });
    },

    // With multicast discovery off only what scans found is listed.
    'GET discovery/cameras': () =>
      ok(200, {
        items: notAdopted()
          .filter(
            (camera) =>
              (camera.discoverable && settingsStore.globalValue('discovery.multicast') !== false) ||
              foundByScans.has(camera.id),
          )
          .map(toDiscovered),
      }),

    'POST discovery/probe': (request) => {
      const typed = request.address.trim().toLowerCase();
      const [host = '', typedPort] = typed.split(':');
      if (host === '') {
        return invalid('Give an address', [
          { path: 'address', message: 'Give the camera address.' },
        ]);
      }
      const inAddress = typedPort === undefined ? undefined : Number(typedPort);
      const port = request.port ?? inAddress;
      if (
        port !== undefined &&
        (!Number.isInteger(port) ||
          port < 1 ||
          port > 65535 ||
          (inAddress !== undefined && inAddress !== port))
      ) {
        return invalid('The request cannot be used as it is', [
          {
            path: 'port',
            message: 'Give a port from 1 to 65535, or leave it empty to try the usual ONVIF ports.',
          },
        ]);
      }
      const camera = CAMERAS.find((candidate) => candidate.address === host);
      const ports = port === undefined ? MOCK_KNOWN_PORTS : [port];
      const tried: PortTried[] = [];
      for (const candidate of ports) {
        const onvif = camera?.port === candidate;
        tried.push(portTried(candidate, onvif));
        if (onvif) break;
      }
      if (camera && tried.some((answer) => answer.answer === 'onvif')) {
        if (isAdopted(camera.id)) {
          return problem(409, 'The camera is a device already', { type: PROBLEM_CAMERA_EXISTS });
        }
        if (untrustedSecure(camera)) return certificateProblem(camera);
        return ok(200, {
          ...toDiscovered(camera),
          tried,
          certificate: camera.presents && trustedNew.has(camera.id) ? camera.presents : null,
        });
      }
      return problem(422, 'No camera answered at that address', {
        type: PROBLEM_CAMERA_UNREACHABLE,
        detail: nothingOn(ports),
        hints:
          port === undefined
            ? [
                'Check the address, that ONVIF is switched on in the camera, and that this server can reach it.',
                "If the camera's ONVIF service is on another port, give that port, or scan this camera's ports.",
              ]
            : [
                'Check the address and the port, that ONVIF is switched on in the camera, and that this server can reach it.',
              ],
        tried,
      });
    },

    'POST discovery/cameras/{cameraId}/certificate': (request, cameraId) => {
      const camera = notAdopted().find((candidate) => candidate.id === cameraId);
      if (!camera?.presents) return notFound('The camera was not found');
      if (!trustOnFirstUse()) return certificateProblem(camera);
      if (request.sha256 !== camera.presents.sha256) return notShown(camera.presents);
      trustedNew.add(camera.id);
      return ok(200, { ...toDiscovered(camera), certificate: camera.presents });
    },

    // Settings › Finding cameras: the range set there is the one suggested.
    'GET discovery/networks': () => {
      const range = settingsStore.globalValue('discovery.network_scan_range');
      return ok(200, {
        suggested: typeof range === 'string' && range !== '' ? range : '198.51.100.0/24',
        networks: ['172.18.0.0/24'],
        cameraNetworks: ['198.51.100.0/24'],
        inContainer: true,
        multicast: settingsStore.globalValue('discovery.multicast') !== false,
        scanOnOpen: settingsStore.globalValue('discovery.network_scan') === true,
        networkScan: settingsStore.globalValue('discovery.network_scan') === true,
      });
    },

    'POST discovery/scan': (request) => {
      if (scan?.state === 'running') {
        return problem(409, 'A scan is running already', {
          type: PROBLEM_SCAN_RUNNING,
          detail: 'The server runs one scan at a time. Wait for it, or cancel it first.',
        });
      }
      if (request.kind === 'ports') {
        const host = (request.address ?? '').trim();
        if (!isPrivate(host) || host.includes(':')) {
          return invalid('The request cannot be used as it is', [
            {
              path: 'address',
              message:
                'The server only reaches cameras on your local network: a private address (such as 192.168.x.x or 10.x.x.x) or a name that resolves to one.',
            },
          ]);
        }
        const camera = notAdopted().find((candidate) => candidate.address === host);
        scan = {
          kind: 'ports',
          state: 'running',
          done: 0,
          total: 65535,
          cameras: [],
          message: null,
          openPorts: null,
          polls: 0,
          found: camera ? [camera] : [],
          result: camera
            ? `Found ONVIF on port ${String(camera.port)}.`
            : 'No port is open on that address. Check that the camera is on and that this server can reach it.',
        };
        return ok(202, scanView());
      }
      const listed = (request.range ?? '').split(',').map((part) => part.trim());
      const ranges = listed.map(parseRange);
      const addresses = ranges.reduce((sum, one) => sum + (one ? 2 ** (32 - one.prefix) : 0), 0);
      if (ranges.some((one) => !one) || listed.length > 16 || addresses > 65536) {
        return invalid('The request cannot be used as it is', [
          {
            path: 'range',
            message:
              'Give a local IPv4 network such as 192.0.2.0/24, or several separated by commas. Each is at most a /16 (65536 addresses), and together they cover at most 65536.',
          },
        ]);
      }
      const found = notAdopted().filter(
        (camera) =>
          !camera.discoverable &&
          ranges.some((one) => one && inRange(camera.address, one)) &&
          MOCK_KNOWN_PORTS.includes(camera.port),
      );
      const size = addresses;
      scan = {
        kind: 'network',
        state: 'running',
        done: 0,
        total: Math.max(size - 2 * ranges.length, 1),
        cameras: [],
        message: null,
        openPorts: null,
        polls: 0,
        found,
        result:
          found.length === 0
            ? `No ONVIF camera answered among ${String(size - 2 * ranges.length)} addresses.`
            : found.length === 1
              ? 'Found 1 camera.'
              : `Found ${String(found.length)} cameras.`,
      };
      return ok(202, scanView());
    },

    'GET discovery/scan': () => {
      if (!scan) return notFound('A scan was not found');
      if (scan.state === 'running') {
        scan.polls += 1;
        scan.done = Math.min(scan.total, Math.round((scan.total * scan.polls) / MOCK_SCAN_POLLS));
        if (scan.polls >= MOCK_SCAN_POLLS) {
          scan.state = 'done';
          scan.cameras = scan.found.map(toDiscovered);
          scan.message = scan.result;
          if (scan.kind === 'ports') {
            scan.openPorts = scan.found.length > 0 ? [554, ...scan.found.map((c) => c.port)] : [];
          } else {
            for (const camera of scan.found) foundByScans.add(camera.id);
          }
        }
      }
      return ok(200, scanView());
    },

    'DELETE discovery/scan': () => {
      if (scan?.state === 'running') {
        scan.state = 'cancelled';
        scan.message = 'The scan was cancelled.';
      }
      return noContent;
    },

    'POST adoptions': (request) => {
      if (isAdopted(request.cameraId)) {
        return problem(409, 'The camera is a device already', { type: PROBLEM_CAMERA_EXISTS });
      }
      const camera = notAdopted().find((candidate) => candidate.id === request.cameraId);
      if (!camera) return notFound('The camera is no longer available');
      // The handshake refuses the certificate before the login is sent.
      if (untrustedSecure(camera)) return certificateProblem(camera);
      if (request.username !== MOCK_ONVIF_USERNAME || request.password !== MOCK_ONVIF_PASSWORD) {
        return problem(422, 'The camera refused the login', {
          type: PROBLEM_CAMERA_LOGIN_REFUSED,
          detail: 'Check the user name and password, then the usual causes:',
          hints: [
            'ONVIF is switched off on the camera',
            'The camera needs a separate ONVIF user',
            'The camera expects a different authentication mode',
          ],
        });
      }
      if (camera.noStream) {
        return problem(422, 'The camera has no H.264 or H.265 stream', NO_STREAM_PROBLEM);
      }
      const adoption: Adoption = {
        id: `adoption-${nextAdoption++}`,
        camera: toDiscovered(camera),
        profiles: camera.profiles,
        roles: defaultRoles(camera.profiles),
      };
      adoptions.set(adoption.id, adoption);
      return ok(201, adoption);
    },

    'POST adoptions/manual': (request) => {
      const errors: FieldError[] = [
        ...(request.name.trim() === '' || request.name.trim().length > NAME_LIMIT
          ? [{ path: 'name', message: `Give the camera a name of up to ${NAME_LIMIT} characters.` }]
          : []),
        ...(isRtsp(request.mainAddress)
          ? []
          : [{ path: 'mainAddress', message: complaintAbout(request.mainAddress, RTSP_MESSAGE) }]),
        ...(request.subAddress === null || isRtsp(request.subAddress)
          ? []
          : [{ path: 'subAddress', message: complaintAbout(request.subAddress, RTSP_MESSAGE) }]),
      ];
      if (errors.length > 0) return invalid('The camera cannot be added like this', errors);
      const unknown = { codec: null, width: null, height: null, frameRate: null };
      const profiles: StreamProfile[] = [
        { token: 'manual-main', name: 'Main stream', ...unknown },
        ...(request.subAddress === null
          ? []
          : [{ token: 'manual-sub', name: 'Sub stream', ...unknown }]),
      ];
      const number = nextAdoption++;
      const adoption: Adoption = {
        id: `adoption-${number}`,
        camera: {
          id: `manual-${number}`,
          name: request.name.trim(),
          model: 'Added by address',
          address: new URL(request.mainAddress).hostname,
        },
        profiles,
        roles: {
          mainProfileToken: 'manual-main',
          subProfileToken: request.subAddress === null ? 'manual-main' : 'manual-sub',
        },
      };
      adoptions.set(adoption.id, adoption);
      const quirk = [request.mainAddress, request.subAddress ?? ''].find((address) =>
        /^rtsps?:\/\/192\.0\.2\.9[789]([:/]|$)/.test(address),
      );
      if (quirk?.includes('192.0.2.99')) quirks.set(adoption.id, 'refused');
      if (quirk?.includes('192.0.2.98')) quirks.set(adoption.id, 'slow');
      if (quirk?.includes('192.0.2.97')) quirks.set(adoption.id, 'nokeyframe');
      return ok(201, adoption);
    },

    'PUT adoptions/{id}/roles': (request, id) => {
      const adoption = adoptions.get(id);
      if (!adoption) return missing();
      const known = (token: string) => adoption.profiles.some((p) => p.token === token);
      // One error for either token, under mainProfileToken, as the server reports it.
      if (!known(request.mainProfileToken) || !known(request.subProfileToken)) {
        return invalid('Unknown stream profile', [
          { path: 'mainProfileToken', message: 'The camera has no such stream profile.' },
        ]);
      }
      const changed =
        adoption.roles.mainProfileToken !== request.mainProfileToken ||
        adoption.roles.subProfileToken !== request.subProfileToken;
      adoption.roles = {
        mainProfileToken: request.mainProfileToken,
        subProfileToken: request.subProfileToken,
      };
      // What was tested is no longer what will be recorded; the same roles keep the test.
      if (changed) tested.delete(id);
      return ok(200, adoption);
    },

    'POST adoptions/{id}/test': (_request, id) => {
      const adoption = adoptions.get(id);
      if (!adoption) return missing();
      const measured = (role: StreamRole, token: string): StreamTestResult => {
        const found = adoption.profiles.find((candidate) => candidate.token === token);
        return {
          role,
          connected: true,
          codec: found?.codec ?? 'H.264',
          width: found?.width ?? 1920,
          height: found?.height ?? 1080,
          frameRate: found?.frameRate ?? 25,
          gopSeconds: 2,
          bitrateKbps: role === 'main' ? 6000 : 500,
          problem: null,
        };
      };
      const { mainProfileToken, subProfileToken } = adoption.roles;
      // A camera whose main and sub are one profile has one stream.
      const streams = [
        measured('main', mainProfileToken),
        ...(subProfileToken === mainProfileToken ? [] : [measured('sub', subProfileToken)]),
      ];
      const quirk = quirks.get(id);
      if (quirk === 'slow') for (const stream of streams) stream.gopSeconds = 6;
      if (quirk === 'refused') {
        const failing = streams[streams.length - 1];
        if (failing) {
          Object.assign(failing, {
            connected: false,
            codec: null,
            width: null,
            height: null,
            frameRate: null,
            gopSeconds: null,
            bitrateKbps: null,
            problem: 'The camera refused the login for this stream.',
          });
        }
      }
      const passed = quirk !== 'refused' && quirk !== 'nokeyframe';
      if (passed) tested.set(id, streams);
      else tested.delete(id);
      const kilobitsPerSecond = streams.reduce((sum, result) => sum + (result.bitrateKbps ?? 0), 0);
      return ok(200, {
        streams,
        storageBytesPerDay: passed ? (kilobitsPerSecond * 1000 * 86_400) / 8 : null,
        passed,
      });
    },

    'POST adoptions/{id}/confirm': (request, id) => {
      const adoption = adoptions.get(id);
      if (!adoption) return missing();
      const measured = tested.get(id);
      if (!measured) {
        return problem(409, 'Test the streams before recording starts', {
          type: PROBLEM_ADOPTION_NOT_TESTED,
        });
      }
      const { camera } = adoption;
      const manual = camera.id.startsWith('manual-');
      if (!manual && isAdopted(camera.id)) {
        return problem(409, 'The camera is a device already', { type: PROBLEM_CAMERA_EXISTS });
      }
      // The device id is a slug of the name, numbered on collision, for both ways in.
      const storedName = request?.name?.trim() || camera.name;
      const deviceId = uniqueId(storedName, (taken) => devices.some((d) => d.id === taken));
      const created = device(deviceId, storedName, camera.model, camera.address, {
        streams: measured.map((result) => ({
          role: result.role,
          state: 'receiving',
          codec: mediaSourceCodec(result.codec),
          width: result.width,
          height: result.height,
          frameRate: result.frameRate,
          gopSeconds: result.gopSeconds,
          bitrateKbps: result.bitrateKbps,
        })),
      });
      const simulated = CAMERAS.find((candidate) => candidate.id === camera.id);
      if (simulated?.presents) created.certificate = simulated.presents;
      created.status = 'connecting';
      connectingSince.set(deviceId, Date.now());
      addedAt.set(deviceId, Date.now());
      devices.push(created);
      if (!manual) adopted.set(deviceId, camera.id);
      adoptions.delete(id);
      tested.delete(id);
      quirks.delete(id);
      return ok(201, created);
    },

    'DELETE adoptions/{id}': (_request, id) => {
      if (!adoptions.delete(id)) return missing();
      tested.delete(id);
      quirks.delete(id);
      return noContent;
    },

    'GET settings': () => ok(200, settingsStore.getGlobal()),

    'PATCH settings': (request) => settingsAnswer(settingsStore.updateGlobal(request)),

    'GET devices/{id}/settings': (_request, id) => settingsAnswer(settingsStore.getCamera(id)),

    'PATCH devices/{id}/settings': (request, id) => {
      // As the box: Everything takes a filter's place in the camera's Follow automatically, never stands beside it.
      const followedBy = findDevice(id) ? filters.followFilterName(id) : null;
      if (request.values?.['autotrack.follow_everything'] === true && followedBy !== null) {
        const name = findDevice(id)?.name ?? id;
        return invalid('The request cannot be used as it is', [
          {
            path: 'autotrack.follow_everything',
            message: `${name} follows by ${followedBy}. Choose Everything in the camera's Follow automatically, which takes the filter's place.`,
          },
        ]);
      }
      // As the box: continuous autotrack moves only on a camera whose response measurement found them (a fact, not a setting).
      if (request.values?.['autotrack.move_mode'] === 'continuous' && findDevice(id)) {
        const found = ptz.continuousMeasured(id);
        if (found !== true) {
          return invalid('The request cannot be used as it is', [
            {
              path: 'autotrack.move_mode',
              message:
                found === null
                  ? "This camera's response has not been measured. Measure it in the camera's PTZ settings first; until then autotrack moves it in steps."
                  : 'The response measurement found no continuous moves on this camera, so autotrack moves it in steps.',
            },
          ]);
        }
      }
      const result = settingsStore.updateCamera(id, request);
      // The idle time a PTZ camera goes home after is what the uses of its home position tell.
      const after = request.values?.['ptz.return_home_after'];
      if (result.status === 200 && typeof after === 'number') {
        ptz.setReturnHomeAfter(id, after);
      }
      // Autotrack's return point is a use of its preset.
      const returnPreset = request.values?.['autotrack.return_preset'];
      if (result.status === 200 && (typeof returnPreset === 'string' || returnPreset === null)) {
        ptz.setReturnPreset(id, returnPreset);
      }
      if (result.status === 200 && request.inherit?.includes('autotrack.return_preset') === true) {
        ptz.setReturnPreset(id, null);
      }
      // The axes are applied by the box, so the mock camera follows what is saved for it.
      if (result.status === 200) {
        const axes: Partial<Record<'swap' | 'invertPan' | 'invertTilt', boolean>> = {};
        const swap = request.values?.['ptz.swap_axes'];
        const invertPan = request.values?.['ptz.invert_pan'];
        const invertTilt = request.values?.['ptz.invert_tilt'];
        if (typeof swap === 'boolean') axes.swap = swap;
        if (typeof invertPan === 'boolean') axes.invertPan = invertPan;
        if (typeof invertTilt === 'boolean') axes.invertTilt = invertTilt;
        for (const path of request.inherit ?? []) {
          if (path === 'ptz.swap_axes') axes.swap = false;
          if (path === 'ptz.invert_pan') axes.invertPan = false;
          if (path === 'ptz.invert_tilt') axes.invertTilt = false;
        }
        if (Object.keys(axes).length > 0) ptz.setAxes(id, axes);
        // The click-to-move shares the camera's calibration measures (unset: the built-in ones).
        for (const axis of ['pan', 'tilt'] as const) {
          const path = `ptz.view_${axis}_share`;
          const share = request.values?.[path];
          if (typeof share === 'number') ptz.setShares(id, { [axis]: share });
          if (request.inherit?.includes(path) === true) ptz.setShares(id, { [axis]: null });
        }
      }
      return settingsAnswer(result);
    },

    'GET devices/{id}/streams/{role}/stats': (_request, id, query) => {
      const device = findDevice(id);
      if (!device) return deviceMissing();
      const role = roleOf(query);
      const stream = device.streams.find((candidate) => candidate.role === role);
      return stream
        ? ok(200, mockStreamStats(stream, Date.now(), phase1e.streamAudio(id, stream.role)))
        : notFound('The stream was not found');
    },

    'GET devices/{id}/streams/{role}/encoder': (_request, id, query) => {
      if (!devices.some((candidate) => candidate.id === id)) return deviceMissing();
      const role = roleOf(query);
      return ok(200, {
        ...encoders.read(`device:${id}`, role),
        videoByHand: videoByHand.get(`${id}:${role}`) ?? null,
      });
    },

    'PUT devices/{id}/streams/{role}/encoder': (request, id, query) => {
      if (!devices.some((candidate) => candidate.id === id)) return deviceMissing();
      const role = roleOf(query);
      const outcome = encoders.apply(`device:${id}`, role, request);
      // A codec the camera took is the stream's hand choice: the wanted codecs leave it alone.
      if (
        outcome.kind === 'applied' &&
        request.encoding &&
        !outcome.applied.differences.some((difference) => difference.field === 'encoding')
      ) {
        videoByHand.set(`${id}:${role}`, request.encoding);
      }
      return tuned(outcome);
    },

    'DELETE devices/{id}/streams/{role}/encoder/by-hand': (_request, id, query) => {
      if (!devices.some((candidate) => candidate.id === id)) return deviceMissing();
      videoByHand.delete(`${id}:${roleOf(query)}`);
      return noContent;
    },

    'GET adoptions/{id}/streams/{role}/encoder': (_request, id, query) => {
      if (!adoptions.has(id)) return notFound('The adoption was not found');
      return ok(200, encoders.read(`adoption:${id}`, roleOf(query)));
    },

    'PUT adoptions/{id}/streams/{role}/encoder': (request, id, query) => {
      if (!adoptions.has(id)) return notFound('The adoption was not found');
      return tuned(encoders.apply(`adoption:${id}`, roleOf(query), request));
    },

    'GET devices/{id}/ptz/capabilities': (_request, id) =>
      findDevice(id) ? ok(200, ptzCaps(id)) : deviceMissing(),

    'POST devices/{id}/ptz/move': (request, id) =>
      findDevice(id) ? ptzAnswer(ptz.move(id, request)) : deviceMissing(),

    'POST devices/{id}/ptz/stop': (_request, id) =>
      findDevice(id) ? ptzAnswer(ptz.stop(id)) : deviceMissing(),

    'POST devices/{id}/ptz/center': (request, id) =>
      findDevice(id) ? ptzAnswer(ptz.center(id, request)) : deviceMissing(),

    'POST devices/{id}/ptz/zoom': (request, id) =>
      findDevice(id) ? ptzAnswer(ptz.zoom(id, request)) : deviceMissing(),

    'POST devices/{id}/ptz/nudge': (request, id) =>
      findDevice(id) ? ptzAnswer(ptz.nudge(id, request)) : deviceMissing(),

    'GET devices/{id}/ptz/presets': (_request, id) =>
      findDevice(id) ? ptzAnswer(ptz.presets(id)) : deviceMissing(),

    'POST devices/{id}/ptz/presets': (request, id) =>
      findDevice(id) ? ptzAnswer(ptz.save(id, request.name, request.slot)) : deviceMissing(),

    'PATCH devices/{id}/ptz/presets/{key}': (request, id, query) =>
      findDevice(id)
        ? ptzAnswer(ptz.rename(id, query.get('key') ?? '', request.name))
        : deviceMissing(),

    'DELETE devices/{id}/ptz/presets/{key}': (_request, id, query) =>
      findDevice(id)
        ? ptzAnswer(ptz.remove(id, query.get('key') ?? '', query.get('force') === 'true'))
        : deviceMissing(),

    'POST devices/{id}/ptz/presets/{key}/rewrite': (_request, id, query) =>
      findDevice(id)
        ? ptzAnswer(ptz.rewrite(id, query.get('key') ?? '', query.get('force') === 'true'))
        : deviceMissing(),

    'POST devices/{id}/ptz/presets/{key}/go': (_request, id, query) =>
      findDevice(id) ? ptzAnswer(ptz.go(id, query.get('key') ?? '')) : deviceMissing(),

    'POST devices/{id}/ptz/home/go': (_request, id) =>
      findDevice(id) ? ptzAnswer(ptz.goHome(id)) : deviceMissing(),

    'POST devices/{id}/ptz/home/set': (_request, id, query) =>
      findDevice(id) ? ptzAnswer(ptz.setHome(id, query.get('force') === 'true')) : deviceMissing(),

    'POST devices/{id}/ptz/self-test': (request, id) =>
      findDevice(id) ? ptzAnswer(ptz.selfTest(id, request.consent)) : deviceMissing(),

    'POST devices/{id}/ptz/calibration/start': (_request, id) =>
      findDevice(id) ? ptzAnswer(ptz.calibrationStart(id)) : deviceMissing(),

    'POST devices/{id}/ptz/calibration/step': (request, id) =>
      findDevice(id) ? ptzAnswer(ptz.calibrationStep(id, request)) : deviceMissing(),

    'POST devices/{id}/ptz/calibration/point': (request, id) => {
      if (!findDevice(id)) return deviceMissing();
      const outcome = ptz.calibrationPoint(id, request);
      // The box stores what it measured in the camera's own setting, which Settings then shows.
      if (outcome.kind === 'ok') {
        settingsStore.updateCamera(id, {
          values: { [`ptz.view_${outcome.body.axis}_share`]: outcome.body.share },
        });
      }
      return ptzAnswer(outcome);
    },

    'POST devices/{id}/ptz/response/measure': (_request, id) =>
      findDevice(id) ? ptzAnswer(ptz.measureResponse(id)) : deviceMissing(),

    'POST devices/{id}/ptz/steps/reset': (_request, id) =>
      findDevice(id) ? ptzAnswer(ptz.resetSteps(id)) : deviceMissing(),

    'POST devices/{id}/ptz/follow': (request, id) => {
      if (!findDevice(id)) return deviceMissing();
      // As the box: the point is checked before why the camera may not follow.
      const errors: FieldError[] = [];
      if (!(request.x >= 0 && request.x <= 1)) {
        errors.push({ path: 'x', message: 'x is a point of the picture, 0 to 1 from the left.' });
      }
      if (!(request.y >= 0 && request.y <= 1)) {
        errors.push({ path: 'y', message: 'y is a point of the picture, 0 to 1 from the top.' });
      }
      if (errors.length > 0) return invalid('The request cannot be used as it is', errors);
      const off = autotrackOff(id);
      return off ?? ptzAnswer(ptz.follow(id, request));
    },

    'POST devices/{id}/ptz/follow/stop': (_request, id) => {
      if (!findDevice(id)) return deviceMissing();
      const stopped = ptz.stopFollow(id);
      return stopped.kind === 'ok' ? noContent : ptzAnswer(stopped);
    },

    'GET devices/{id}/ptz/follow': (_request, id) =>
      findDevice(id) ? ptzAnswer(ptz.followState(id)) : deviceMissing(),

    'POST devices/{id}/ptz/calibration/end': (_request, id) => {
      if (!findDevice(id)) return deviceMissing();
      const outcome = ptz.calibrationEnd(id);
      return outcome.kind === 'ok' ? noContent : ptzAnswer(outcome);
    },

    'GET health/ready': () => ok(200, { ready: true, mediaCore: 'answers' }),

    'GET deleted-cameras': () =>
      ok(200, { items: deletedFootageGone ? [] : [{ ...DELETED_CAMERA }] }),

    'GET deleted-cameras/{id}/footage': (_request, id) => {
      if (findDevice(id)) return deletedCameraExists();
      if (id !== DELETED_CAMERA.cameraId || deletedFootageGone) return deletedCameraMissing();
      return ok(200, deletedFootage(true));
    },

    'DELETE deleted-cameras/{id}/footage': (_request, id) => {
      if (findDevice(id)) return deletedCameraExists();
      if (id !== DELETED_CAMERA.cameraId || deletedFootageGone) return deletedCameraMissing();
      const done = deletedFootage(false);
      deletedFootageGone = true;
      return ok(200, done);
    },

    'GET health': () =>
      ok(200, {
        status: cameraAlerts.some((alert) => alert.severity === 'error')
          ? 'error'
          : cameraAlerts.length > 0
            ? 'warning'
            : 'ok',
        alerts: cameraAlerts.map((alert) => ({ ...alert })),
        storage: {
          limitBytes: limitBytes(),
          usedBytes: 1.2e12,
          filesystemBytes: FILESYSTEM_BYTES,
          // The cameras' measured bitrates fill 1.2 TB in 13.7 days.
          reachDays: Math.round((limitBytes() / 1.2e12) * 13.7),
          totalDays: Number(settingsStore.globalValue('retention.total_days') ?? 30),
          limitedByFreeSpace: configuredLimit() > FILESYSTEM_BYTES,
          strategy: settingsStore.globalValue('retention.strategy') === 'days' ? 'days' : 'space',
          // Under fixed days the recorder reports the rates only: no budget and no estimate.
          streams:
            settingsStore.globalValue('retention.strategy') === 'days'
              ? streamEstimates().map((stream) => ({
                  ...stream,
                  budgetBytes: 0,
                  estimatedDays: null,
                }))
              : [...streamEstimates(), ...(deletedFootageGone ? [] : DELETED_FOOTAGE)],
          deletedCameras:
            settingsStore.globalValue('retention.strategy') === 'days' || deletedFootageGone
              ? []
              : [DELETED_CAMERA],
        },
      }),
  };

  // "PUT adoptions/{id}/roles" becomes the method and a pattern for the path. Routes with fewer
  // parameters are tried first, so "adoptions/manual" is never taken for an adoption's id.
  const routes = ROUTES.map((key) => {
    const [method = '', template = ''] = key.split(' ');
    return {
      key,
      method,
      // The names of the route's parameters, in order: the first is the handler's `id`.
      names: [...template.matchAll(/\{(\w+)\}/g)].map((found) => found[1] ?? ''),
      pattern: new RegExp(`^${template.replace(/\{\w+\}/g, '([^/]+)')}$`),
    };
  }).sort((a, b) => a.names.length - b.names.length);

  /** The routes a user who must change their password may still use. */
  const PASSWORD_CHANGE_OK: readonly RouteKey[] = [
    'GET session',
    'PUT session/password',
    'DELETE session',
  ];

  /** The routes that answer without a session. */
  const OPEN: readonly RouteKey[] = [
    'GET session',
    'POST session',
    'POST setup',
    'POST invites/inspect',
    'POST invites/accept',
    'GET shared',
    'GET shared/clips/{clipId}/segments',
    'POST shared/download',
    'GET health/ready',
  ];

  /** What a PTZ route needs of a user who is no admin, or null for a route that is not PTZ's. */
  function ptzNeeds(key: string): Permission | 'admin' | null {
    if (!key.includes(' devices/{id}/ptz/')) return null;
    if (key.endsWith('/self-test')) return 'admin';
    const moves = ['/capabilities', '/move', '/stop', '/center', '/zoom', '/nudge', '/go'];
    if (key === 'GET devices/{id}/ptz/presets' || moves.some((end) => key.endsWith(end))) {
      return 'ptz';
    }
    return 'editDeviceSettings';
  }

  function answer(method: string, target: string, body: unknown): Answer<unknown> {
    const [path = '', search = ''] = target.split('?');
    for (const route of routes) {
      const match = route.method === method ? route.pattern.exec(path) : null;
      if (!match) continue;
      if (!signedIn && !OPEN.includes(route.key)) {
        return problem(401, 'Sign in to go on', { type: PROBLEM_SESSION_REQUIRED });
      }
      if (signedIn && phase1b.me().mustChangePassword && !PASSWORD_CHANGE_OK.includes(route.key)) {
        return problem(403, 'Change your password first', {
          type: PROBLEM_PASSWORD_CHANGE_REQUIRED,
        });
      }
      // PTZ as the box decides it: moving needs Ptz, the setup needs editing, the self-test an admin.
      const needs = ptzNeeds(route.key);
      if (needs !== null) {
        const me = phase1b.me();
        if (!me.isAdmin && (needs === 'admin' || !me.permissions.includes(needs))) {
          return forbidden();
        }
      }
      // The wire carries no types: this is where the request body is trusted to fit its route.
      const handle = handlers[route.key] as (
        request: unknown,
        id: string,
        query: URLSearchParams,
      ) => Answer<unknown>;
      const query = new URLSearchParams(search);
      // The parameters after the first (`…/streams/{role}/encoder`, `{key}`, `{clipId}`, …) are
      // handed over in the query, under their names.
      route.names.slice(1).forEach((name, index) => {
        const value = match[index + 2];
        if (value !== undefined) query.set(name, decodeURIComponent(value));
      });
      return handle(body, decodeURIComponent(match[1] ?? ''), query);
    }
    return problem(404, 'Not found', { type: PROBLEM_NOT_FOUND });
  }

  return {
    openAdoptions: () => [...adoptions.keys()],
    holdPtz: (cameraId, by, seconds) => {
      ptz.hold(cameraId, by, seconds);
    },
    ptzTold: (cameraId) => ptz.told(cameraId),
    signOut: () => {
      signedIn = false;
      phase1b.resetUser();
    },
    requirePasswordChange: (userId, required) => {
      phase1b.requirePasswordChange(userId, required);
    },
    useAccessToken: accessTokens.use,
    refuseAccessToken: accessTokens.refuse,
    corruptSettings: (cameraId) => {
      settingsStore.corrupt(cameraId);
    },
    raiseCameraAlert: (cameraId, kind, message, severity = 'error') => {
      cameraAlerts = [
        ...cameraAlerts.filter((alert) => !(alert.cameraId === cameraId && alert.kind === kind)),
        {
          kind,
          severity,
          message: message ?? ALERT_MESSAGES[kind] ?? 'Something is wrong with this camera.',
          cameraId,
          since: new Date(now).toISOString(),
        },
      ];
    },
    clearCameraAlerts: (cameraId) => {
      cameraAlerts = cameraAlerts.filter((alert) => alert.cameraId !== cameraId);
    },
    setDeviceStatus: (cameraId, status) => {
      const found = findDevice(cameraId);
      if (found) found.status = status;
    },
    refuseDeviceCertificate: (cameraId) => {
      const found = findDevice(cameraId);
      if (!found) return;
      found.certificate ??= MOCK_CAMERA_CERTIFICATE;
      found.offeredCertificate = found.certificate;
      cameraAlerts = [
        ...cameraAlerts.filter(
          (alert) => alert.cameraId !== cameraId || !CERTIFICATE_KINDS.has(alert.kind),
        ),
        {
          kind: 'camera-certificate-untrusted',
          severity: 'warning',
          message:
            'The setting requires a certificate from an authority this server trusts, and this camera presents another one, so Bullseye does not connect to its ONVIF service. Recording goes on. Give the camera a trusted certificate, or set its certificate trust to "Trust on first use" in the camera\'s settings.',
          cameraId,
          since: new Date(now).toISOString(),
        },
      ];
    },
    changeDeviceCertificate: (cameraId) => {
      const found = findDevice(cameraId);
      if (!found) return;
      found.certificate ??= MOCK_CAMERA_CERTIFICATE;
      found.offeredCertificate =
        found.certificate.sha256 === MOCK_CHANGED_CERTIFICATE.sha256
          ? MOCK_CAMERA_CERTIFICATE
          : MOCK_CHANGED_CERTIFICATE;
      cameraAlerts = [
        ...cameraAlerts.filter(
          (alert) => !(alert.cameraId === cameraId && alert.kind === 'camera-certificate-changed'),
        ),
        {
          kind: 'camera-certificate-changed',
          severity: 'warning',
          message:
            "The camera presents another HTTPS certificate than the one you trusted, so Bullseye does not connect to its ONVIF service with it. Recording goes on. Compare the fingerprints in the camera's settings.",
          cameraId,
          since: new Date(now).toISOString(),
        },
      ];
    },
    cameraSays: (event) => {
      if (!phase1b.cameraSays(event)) return false;
      // Kept for the search too, as the server's one store would.
      phase1c.hold(event);
      return true;
    },
    fetch: (input, init) => {
      const target = /(?:^|\/)api\/v1\/(.*)$/.exec(input)?.[1] ?? '';
      // A file (a model's upload, a test picture) or a form (a photo's pixels) comes as it is; every other body is JSON.
      const body: unknown =
        typeof init?.body === 'string'
          ? JSON.parse(init.body)
          : init?.body instanceof Blob || init?.body instanceof FormData
            ? init.body
            : undefined;
      // Answer on a later task, as a network would, so loading states are real.
      const sharing = new Headers(init?.headers).get('X-Bullseye-Share');
      const clip = /^devices\/([^/?]+)\/clip\?/.exec(target);
      if (clip) return Promise.resolve(clipResponse(decodeURIComponent(clip[1] ?? ''), target));
      const catalog = mockCatalogResponse(target);
      if (catalog) return Promise.resolve(catalog);
      return new Promise((resolve) => {
        setTimeout(() => {
          shareToken = sharing;
          resolve(toResponse(answer(init?.method ?? 'GET', target, body)));
        }, 0);
      });
    },
  };
}

export function createMockFetch(now?: number): Fetch {
  return createMockControlPlane(now).fetch;
}
