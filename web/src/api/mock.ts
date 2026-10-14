/*
 * An in-memory stand-in for the control plane, used by `npm run dev`, by the unit
 * tests and by the e2e build. It answers the same requests the real API will, so
 * the UI code above the client does not know the difference. All data is made up.
 *
 * The handlers are typed by `ApiRoutes`: an answer that diverges from types.ts,
 * or a route without a handler, does not compile.
 */
import type { Fetch } from './client';
import {
  PROBLEM_ADOPTION_NOT_TESTED,
  PROBLEM_CAMERA_EXISTS,
  PROBLEM_CAMERA_LOGIN_REFUSED,
  PROBLEM_CAMERA_UNREACHABLE,
  PROBLEM_NOT_FOUND,
  PROBLEM_SESSION_REQUIRED,
  PROBLEM_SETTINGS_CHANGED,
  PROBLEM_SETTINGS_UNREADABLE,
  PROBLEM_SETUP_DONE,
  PROBLEM_SIGN_IN_REFUSED,
  PROBLEM_VALIDATION,
  ROUTES,
  STREAM_ROLES,
  type Adoption,
  type ApiRoutes,
  type Device,
  type DeviceStream,
  type DiscoveredCamera,
  type FieldError,
  type ProblemDetails,
  type RecordedSegment,
  type RouteKey,
  type Session,
  type SettingData,
  type Settings,
  type StreamProfile,
  type StreamRole,
  type StreamTestResult,
} from './types';

/** The only login the simulated cameras accept. Test values, not real credentials. */
export const MOCK_ONVIF_USERNAME = 'onvif';
export const MOCK_ONVIF_PASSWORD = 'sim-camera-1';

/** The mock's only account. Test values, not real credentials. */
export const MOCK_ADMIN_USERNAME = 'admin';
export const MOCK_ADMIN_PASSWORD = 'sim-admin-1';

interface MockSetting {
  path: string;
  fallback: SettingData | null;
  /** True for a setting that may be unset (null) as a value of its own. */
  optional?: boolean;
  unit: string;
  description: string;
  /** Returns what is wrong with a value. The text never repeats the value. */
  check: (value: SettingData) => FieldError[];
}

const atLeast = (path: string, min: number) => (value: SettingData) =>
  typeof value === 'number' && Number.isInteger(value) && value >= min
    ? []
    : [{ path, message: `${path} must be at least ${min}.` }];

const COUNTED_SOURCES = ['onvif_profile_t', 'onvif_profile_m', 'server_motion', 'server_analytics'];

/** `events.counted` is a list of `{ source, kind? }`; each source must be one of the four. */
function checkCounted(value: SettingData): FieldError[] {
  const path = 'events.counted';
  if (!Array.isArray(value)) return [{ path, message: `${path} must be a list.` }];
  return value.flatMap((item, index) =>
    typeof item === 'object' && COUNTED_SOURCES.includes(String(item.source))
      ? []
      : [
          {
            path: `${path}[${index}].source`,
            message: `${path}[${index}].source is not a source.`,
          },
        ],
  );
}

const SETTINGS: MockSetting[] = [
  {
    path: 'retention.total_days',
    fallback: 30,
    unit: 'days',
    description: 'How long anything recorded is kept.',
    check: atLeast('retention.total_days', 1),
  },
  {
    path: 'retention.event_days',
    fallback: null,
    optional: true,
    unit: 'days',
    description: 'How long footage of events is kept; unset keeps it as long as everything else.',
    check: atLeast('retention.event_days', 1),
  },
  {
    path: 'storage.space_limit_percent',
    fallback: 90,
    unit: 'percent',
    description: 'Space limit as a share of the recordings volume; 1 to 100.',
    check: (value) =>
      typeof value === 'number' && value >= 1 && value <= 100
        ? []
        : [
            {
              path: 'storage.space_limit_percent',
              message: 'storage.space_limit_percent must be between 1 and 100.',
            },
          ],
  },
  {
    path: 'events.counted',
    fallback: [{ source: 'onvif_profile_m' }, { source: 'server_analytics' }],
    unit: '',
    description: 'Which events protect footage from deletion; the list is replaced as a whole.',
    check: checkCounted,
  },
];

/** What the server can send in Phase 1: every device is a camera, with no link quality or event. */
function seedDevices(): Device[] {
  return [
    device('gate', 'Gate', 'Bullet 4K', '192.168.1.21'),
    device('yard', 'Yard', 'Dome 2K', '192.168.1.22'),
    device('hall', 'Hall', 'Turret 2K', '192.168.1.23'),
    device('porch', 'Porch', 'Doorbell HD', '192.168.1.24'),
    device('workshop', 'Workshop', 'Dome 2K', '192.168.1.25', { status: 'offline' }),
    device('gantry', 'Gantry', 'Bullet 4K', '192.168.1.26'),
    device('dune', 'Dune', 'Bullet 2K', '192.168.1.27'),
    device('cellar', 'Cellar', 'Turret HD', '192.168.1.28', {
      status: 'connecting',
      recordingMode: 'never',
    }),
    device('stairs', 'Stairs', 'Dome HD', '192.168.1.29', { recordingMode: 'never' }),
    device('orchard', 'Orchard', 'Bullet 4K', '192.168.1.30'),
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
  profiles: StreamProfile[];
}

const CAMERAS: SimulatedCamera[] = [
  {
    id: 'found-barn',
    name: 'Barn',
    model: 'Bullet 4K',
    address: '192.168.1.61',
    discoverable: true,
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
    address: '192.168.1.62',
    discoverable: true,
    profiles: [
      profile('profile_1', 'Main stream', 'H.264', 2560, 1440, 25),
      profile('profile_2', 'Sub stream', 'H.264', 704, 480, 12),
    ],
  },
  {
    id: 'found-shed',
    name: 'Shed',
    model: 'Turret HD',
    address: '192.168.1.63',
    discoverable: true,
    profiles: [profile('profile_1', 'Main stream', 'H.264', 1920, 1080, 25)],
  },
  {
    id: 'found-quay',
    name: 'Quay',
    model: 'Dome 2K',
    address: '10.0.8.15',
    discoverable: false,
    profiles: [
      profile('profile_1', 'Main stream', 'H.264', 2560, 1440, 25),
      profile('profile_2', 'Sub stream', 'H.264', 640, 360, 15),
    ],
  },
];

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

function toDiscovered({ id, name, model, address }: SimulatedCamera): DiscoveredCamera {
  return { id, name, model, address };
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
  | { kind: 'ok'; status: 200 | 201 | 204; body: Body }
  | { kind: 'problem'; problem: ProblemDetails };

/** One handler per route, each bound to that route's request and response types. */
export type MockHandlers = {
  [Key in RouteKey]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

function ok<Body>(status: 200 | 201, body: Body): Answer<Body> {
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

const isRtsp = (address: string) => /^rtsps?:\/\/[^@/\s]+(\/\S*)?$/.test(address);
const RTSP_MESSAGE = 'Must be an rtsp:// or rtsps:// address without a login in it.';

const HOUR_MS = 3_600_000;
const SEGMENT_MS = 60_000;
const MAX_RANGE_MS = 400 * 24 * HOUR_MS;
const YEAR_2000 = Date.UTC(2000, 0, 1);
const NAME_LIMIT = 64;

export interface MockControlPlane {
  /** A `fetch` that never touches the network. */
  fetch: Fetch;
  /** Ids of the adoptions that are neither confirmed nor cancelled, for tests. */
  openAdoptions(): string[];
  /** Ends the session, as an expired cookie does, for tests. */
  signOut(): void;
  /** Makes the stored settings hold something unreadable, until a save discards it, for tests. */
  corruptSettings(): void;
}

/** Each call returns a fresh, independent box. */
export function createMockControlPlane(now: number = Date.now()): MockControlPlane {
  const devices = seedDevices();
  const adoptions = new Map<string, Adoption>();
  /** The measured streams of each adoption whose current roles passed their test. */
  const tested = new Map<string, StreamTestResult[]>();
  /**
   * How a camera added by address behaves in its test, chosen by a documentation-range host in
   * one of the typed addresses: 192.0.2.99 makes the sub stream (the main, for a camera with one
   * stream) refuse its login, 192.0.2.98 gives a 6 s keyframe interval, 192.0.2.97 fails the
   * test with every stream connected.
   */
  const quirks = new Map<string, 'refused' | 'slow' | 'nokeyframe'>();
  /** The global layer. A path that is absent inherits; a null is "unset here". */
  const globalSettings = new Map<string, SettingData | null>();
  let settingsRevision = 1;
  let settingsUnreadable = false;
  let nextAdoption = 1;
  let signedIn = true;

  /** Device id to the id of the simulated camera it was adopted from. */
  const adopted = new Map<string, string>();
  const isAdopted = (cameraId: string) => [...adopted.values()].includes(cameraId);
  const notAdopted = () => CAMERAS.filter((camera) => !isAdopted(camera.id));
  const missing = () => notFound('The adoption was not found');
  const deviceMissing = () => notFound('The device was not found');

  const session = (): Session =>
    signedIn ? { state: 'signedIn', userName: 'Admin' } : { state: 'signedOut', userName: null };

  const settings = (): Settings => ({
    values: SETTINGS.map(({ path, fallback, unit, description }) => ({
      path,
      value: globalSettings.has(path) ? (globalSettings.get(path) ?? null) : fallback,
      source: globalSettings.has(path) ? 'global' : 'default',
      unit,
      description,
    })),
    revision: settingsRevision,
    unreadable: settingsUnreadable,
  });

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

  /**
   * Reads `from` and `to` of a query. Like the server, it reports one error, and the UI must not
   * rely on its path: a time that cannot be read, or a range that is backwards, longer than 400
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
      errors.push({ path: 'to', message: 'to must be after from, and at most 400 days after it.' });
    }
    return { from, to, errors };
  }

  const handlers: MockHandlers = {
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
      return noContent;
    },

    'GET devices': () => ok(200, { items: devices }),

    'DELETE devices/{id}': (_request, id) => {
      const index = devices.findIndex((candidate) => candidate.id === id);
      if (index < 0) return deviceMissing();
      devices.splice(index, 1);
      adopted.delete(id);
      return noContent;
    },

    'GET devices/{id}/coverage': (_request, id, query) => {
      if (!devices.some((candidate) => candidate.id === id)) return deviceMissing();
      const { from, to, errors } = readRange(query);
      if (errors.length > 0) return invalid('The range is not valid', errors);
      const ranges = recorded
        .filter(([start, end]) => end > from && start < to)
        .map(([start, end]) => ({
          start: iso(Math.max(start, from)),
          end: iso(Math.min(end, to)),
        }));
      return ok(200, {
        streams: STREAM_ROLES.map((role) => ({ role, ranges })),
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

    'GET devices/{id}/segments': (_request, id, query) => {
      if (!devices.some((candidate) => candidate.id === id)) return deviceMissing();
      const { from, to, errors } = readRange(query);
      const role = STREAM_ROLES.find((candidate) => candidate === query.get('stream'));
      if (role === undefined) {
        errors.unshift({ path: 'stream', message: 'stream must be main or sub.' });
      }
      if (errors.length > 0) return invalid('The query is not valid', errors);
      const items: RecordedSegment[] = [];
      for (const [start, end] of recorded) {
        for (let at = start; at < end; at += SEGMENT_MS) {
          if (at + SEGMENT_MS <= from || at >= to) continue;
          const open = at + SEGMENT_MS > end && end === now;
          items.push({
            start: iso(at),
            durationMs: Math.min(SEGMENT_MS, end - at),
            sizeBytes: role === 'main' ? 45_000_000 : 3_750_000,
            open,
          });
        }
      }
      return ok(200, { items });
    },

    'GET discovery/cameras': () =>
      ok(200, {
        items: notAdopted()
          .filter((camera) => camera.discoverable)
          .map(toDiscovered),
      }),

    'POST discovery/probe': (request) => {
      const address = request.address.trim().toLowerCase();
      if (address === '') {
        return invalid('Give an address', [
          { path: 'address', message: 'Give the camera address.' },
        ]);
      }
      const camera = CAMERAS.find((candidate) => candidate.address === address);
      if (camera && isAdopted(camera.id)) {
        return problem(409, 'The camera is a device already', { type: PROBLEM_CAMERA_EXISTS });
      }
      return camera
        ? ok(200, toDiscovered(camera))
        : problem(422, 'No camera answered at that address', {
            type: PROBLEM_CAMERA_UNREACHABLE,
            detail: 'Check the address, and that this box can reach the camera.',
          });
    },

    'POST adoptions': (request) => {
      if (isAdopted(request.cameraId)) {
        return problem(409, 'The camera is a device already', { type: PROBLEM_CAMERA_EXISTS });
      }
      const camera = notAdopted().find((candidate) => candidate.id === request.cameraId);
      if (!camera) return notFound('The camera is no longer available');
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
        ...(isRtsp(request.mainAddress) ? [] : [{ path: 'mainAddress', message: RTSP_MESSAGE }]),
        ...(request.subAddress === null || isRtsp(request.subAddress)
          ? []
          : [{ path: 'subAddress', message: RTSP_MESSAGE }]),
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

    'POST adoptions/{id}/confirm': (_request, id) => {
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
      // The device id is a slug of the name, numbered on collision (D17), for both ways in.
      const deviceId = uniqueId(camera.name, (taken) => devices.some((d) => d.id === taken));
      const created = device(deviceId, camera.name, camera.model, camera.address, {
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

    'GET settings': () => ok(200, settings()),

    'PATCH settings': (request) => {
      const values = Object.entries(request.values ?? {});
      const inherit = request.inherit ?? [];
      if (request.revision !== undefined && request.revision !== settingsRevision) {
        return problem(409, 'The settings were changed by someone else', {
          type: PROBLEM_SETTINGS_CHANGED,
        });
      }
      if (settingsUnreadable && request.discardUnreadable !== true) {
        return problem(409, 'Some stored settings cannot be read', {
          type: PROBLEM_SETTINGS_UNREADABLE,
        });
      }
      // No message here repeats a submitted value: free text may hold something pasted by mistake.
      const errors: FieldError[] = [
        ...values.flatMap(([path, value]) => {
          const known = SETTINGS.find((candidate) => candidate.path === path);
          if (!known) return [{ path, message: `${path} is not a setting.` }];
          if (inherit.includes(path)) {
            return [
              { path, message: `${path} cannot be set and returned to the default at once.` },
            ];
          }
          if (value === null) {
            return known.optional
              ? []
              : [{ path, message: `${path} cannot be unset; return it to the default instead.` }];
          }
          return known.check(value);
        }),
        ...inherit
          .filter((path) => !SETTINGS.some((candidate) => candidate.path === path))
          .map((path) => ({ path, message: `${path} is not a setting.` })),
      ];
      if (errors.length > 0) return invalid('A setting cannot be saved', errors);

      const before = JSON.stringify([...globalSettings]);
      for (const [path, value] of values) globalSettings.set(path, value);
      for (const path of inherit) globalSettings.delete(path);
      if (settingsUnreadable || JSON.stringify([...globalSettings]) !== before)
        settingsRevision += 1;
      settingsUnreadable = false;
      return ok(200, settings());
    },

    'GET health': () =>
      ok(200, {
        status: 'ok',
        alerts: [],
        storage: {
          limitBytes: 3.6e12,
          usedBytes: 1.2e12,
          filesystemBytes: 3.9e12,
          reachDays: 41,
          totalDays: Number(globalSettings.get('retention.total_days') ?? 30),
        },
      }),
  };

  // "PUT adoptions/{id}/roles" becomes the method and a pattern for the path. Routes without a
  // parameter are tried first, so "adoptions/manual" is never taken for an adoption's id.
  const routes = ROUTES.map((key) => {
    const [method = '', template = ''] = key.split(' ');
    return { key, method, pattern: new RegExp(`^${template.replace('{id}', '([^/]+)')}$`) };
  }).sort((a, b) => Number(a.key.includes('{')) - Number(b.key.includes('{')));

  /** The routes that answer without a session. */
  const OPEN: readonly RouteKey[] = ['GET session', 'POST session', 'POST setup'];

  function answer(method: string, target: string, body: unknown): Answer<unknown> {
    const [path = '', search = ''] = target.split('?');
    for (const route of routes) {
      const match = route.method === method ? route.pattern.exec(path) : null;
      if (!match) continue;
      if (!signedIn && !OPEN.includes(route.key)) {
        return problem(401, 'Sign in to go on', { type: PROBLEM_SESSION_REQUIRED });
      }
      // The wire carries no types: this is where the request body is trusted to fit its route.
      const handle = handlers[route.key] as (
        request: unknown,
        id: string,
        query: URLSearchParams,
      ) => Answer<unknown>;
      return handle(body, decodeURIComponent(match[1] ?? ''), new URLSearchParams(search));
    }
    return problem(404, 'Not found', { type: PROBLEM_NOT_FOUND });
  }

  return {
    openAdoptions: () => [...adoptions.keys()],
    signOut: () => {
      signedIn = false;
    },
    corruptSettings: () => {
      settingsUnreadable = true;
    },
    fetch: (input, init) => {
      const target = /(?:^|\/)api\/v1\/(.*)$/.exec(input)?.[1] ?? '';
      const body: unknown = typeof init?.body === 'string' ? JSON.parse(init.body) : undefined;
      // Answer on a later task, as a network would, so loading states are real.
      return new Promise((resolve) => {
        setTimeout(() => {
          resolve(toResponse(answer(init?.method ?? 'GET', target, body)));
        }, 0);
      });
    },
  };
}

export function createMockFetch(now?: number): Fetch {
  return createMockControlPlane(now).fetch;
}
