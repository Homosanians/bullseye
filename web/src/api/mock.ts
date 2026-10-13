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
  PROBLEM_CAMERA_LOGIN_REFUSED,
  PROBLEM_CAMERA_UNREACHABLE,
  type Adoption,
  type ApiRoutes,
  type Device,
  type DeviceKind,
  type DiscoveredCamera,
  type ProblemDetails,
  type RouteKey,
  type StreamProfile,
} from './types';

/** The only login the simulated cameras accept. Test values, not real credentials. */
export const MOCK_ONVIF_USERNAME = 'onvif';
export const MOCK_ONVIF_PASSWORD = 'sim-camera-1';

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;

function seedDevices(now: number): Device[] {
  const ago = (ms: number) => new Date(now - ms).toISOString();
  return [
    device('gate', 'bullet', 'Gate', 'Bullet 4K', '192.168.1.21', ago(4 * MINUTE)),
    device('yard', 'dome', 'Yard', 'Dome 2K', '192.168.1.22', ago(31 * MINUTE)),
    device('hall', 'turret', 'Hall', 'Turret 2K', '192.168.1.23', ago(2 * HOUR), {
      linkQuality: 'good',
      recordingMode: 'events',
    }),
    device('porch', 'doorbell', 'Porch', 'Doorbell HD', '192.168.1.24', ago(3 * HOUR)),
    device('workshop', 'dome', 'Workshop', 'Dome 2K', '192.168.1.25', ago(26 * HOUR), {
      status: 'offline',
      linkQuality: null,
    }),
    device('gantry', 'bullet', 'Gantry', 'Bullet 4K', '192.168.1.26', ago(5 * HOUR), {
      linkQuality: 'poor',
    }),
    device('dune', 'bullet', 'Dune', 'Bullet 2K', '192.168.1.27', ago(47 * MINUTE)),
    device('cellar', 'turret', 'Cellar', 'Turret HD', '192.168.1.28', null, {
      status: 'connecting',
      linkQuality: null,
      recordingMode: 'never',
    }),
    device('stairs', 'dome', 'Stairs', 'Dome HD', '192.168.1.29', ago(9 * HOUR), {
      recordingMode: 'events',
    }),
    device('orchard', 'bullet', 'Orchard', 'Bullet 4K', '192.168.1.30', ago(75 * HOUR), {
      linkQuality: 'good',
    }),
  ];
}

function device(
  id: string,
  kind: DeviceKind,
  name: string,
  model: string,
  address: string,
  lastEventAt: string | null,
  overrides: Partial<Device> = {},
): Device {
  return {
    id,
    kind,
    name,
    status: 'online',
    model,
    address,
    linkQuality: 'excellent',
    lastEventAt,
    recordingMode: 'always',
    ...overrides,
  };
}

interface SimulatedCamera extends DiscoveredCamera {
  kind: DeviceKind;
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
    kind: 'bullet',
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
    kind: 'dome',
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
    kind: 'turret',
    discoverable: true,
    profiles: [profile('profile_1', 'Main stream', 'H.264', 1920, 1080, 25)],
  },
  {
    id: 'found-quay',
    name: 'Quay',
    model: 'Dome 2K',
    address: '10.0.8.15',
    kind: 'dome',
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

function defaultRoles(profiles: StreamProfile[]) {
  const byPixels = [...profiles].sort((a, b) => b.width * b.height - a.width * a.height);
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
  ) => Answer<ApiRoutes[Key]['response']>;
};

function ok<Body>(status: 200 | 201, body: Body): Answer<Body> {
  return { kind: 'ok', status, body };
}

function problem(
  status: number,
  title: string,
  extra: Partial<ProblemDetails> = {},
): Answer<never> {
  return { kind: 'problem', problem: { type: 'about:blank', title, status, ...extra } };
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

export interface MockControlPlane {
  /** A `fetch` that never touches the network. */
  fetch: Fetch;
  /** Ids of the adoptions that are neither confirmed nor cancelled, for tests. */
  openAdoptions(): string[];
}

/** Each call returns a fresh, independent box. */
export function createMockControlPlane(now: number = Date.now()): MockControlPlane {
  const devices = seedDevices(now);
  const adoptions = new Map<string, Adoption>();
  let nextAdoption = 1;

  const notAdopted = () => CAMERAS.filter((camera) => !devices.some((d) => d.id === camera.id));
  const missing = () => problem(404, 'The adoption was not found');

  const handlers: MockHandlers = {
    'GET devices': () => ok(200, { items: devices }),

    'GET discovery/cameras': () =>
      ok(200, {
        items: notAdopted()
          .filter((camera) => camera.discoverable)
          .map(toDiscovered),
      }),

    'POST discovery/probe': (request) => {
      const address = request.address.trim().toLowerCase();
      const camera = notAdopted().find((candidate) => candidate.address === address);
      return camera
        ? ok(200, toDiscovered(camera))
        : problem(422, 'No camera answered at that address', {
            type: PROBLEM_CAMERA_UNREACHABLE,
            detail: 'Check the address, and that this box can reach the camera.',
          });
    },

    'POST adoptions': (request) => {
      const camera = notAdopted().find((candidate) => candidate.id === request.cameraId);
      if (!camera) return problem(404, 'The camera is no longer available');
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

    'PUT adoptions/{id}/roles': (request, id) => {
      const adoption = adoptions.get(id);
      if (!adoption) return missing();
      const known = (token: string) => adoption.profiles.some((p) => p.token === token);
      if (!known(request.mainProfileToken) || !known(request.subProfileToken)) {
        return problem(400, 'Unknown stream profile');
      }
      adoption.roles = {
        mainProfileToken: request.mainProfileToken,
        subProfileToken: request.subProfileToken,
      };
      return ok(200, adoption);
    },

    'POST adoptions/{id}/confirm': (_request, id) => {
      const adoption = adoptions.get(id);
      if (!adoption) return missing();
      const kind = CAMERAS.find((camera) => camera.id === adoption.camera.id)?.kind ?? 'bullet';
      const { camera } = adoption;
      const created = device(camera.id, kind, camera.name, camera.model, camera.address, null);
      devices.push(created);
      adoptions.delete(id);
      return ok(201, created);
    },

    'DELETE adoptions/{id}': (_request, id) => {
      if (!adoptions.delete(id)) return missing();
      return { kind: 'ok', status: 204, body: undefined };
    },
  };

  // "PUT adoptions/{id}/roles" becomes the method and a pattern for the path.
  const routes = (Object.keys(handlers) as RouteKey[]).map((key) => {
    const [method = '', template = ''] = key.split(' ');
    return { key, method, pattern: new RegExp(`^${template.replace('{id}', '([^/]+)')}$`) };
  });

  function answer(method: string, path: string, body: unknown): Answer<unknown> {
    for (const route of routes) {
      const match = route.method === method ? route.pattern.exec(path) : null;
      if (!match) continue;
      // The wire carries no types: this is where the request body is trusted to fit its route.
      const handle = handlers[route.key] as (request: unknown, id: string) => Answer<unknown>;
      return handle(body, decodeURIComponent(match[1] ?? ''));
    }
    return problem(404, 'Not found');
  }

  return {
    openAdoptions: () => [...adoptions.keys()],
    fetch: (input, init) => {
      const path = /(?:^|\/)api\/v1\/(.*)$/.exec(input)?.[1] ?? '';
      const body: unknown = typeof init?.body === 'string' ? JSON.parse(init.body) : undefined;
      // Answer on a later task, as a network would, so loading states are real.
      return new Promise((resolve) => {
        setTimeout(() => {
          resolve(toResponse(answer(init?.method ?? 'GET', path, body)));
        }, 0);
      });
    },
  };
}

export function createMockFetch(now?: number): Fetch {
  return createMockControlPlane(now).fetch;
}
