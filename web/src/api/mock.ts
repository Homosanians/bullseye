/*
 * An in-memory stand-in for the control plane, used by `npm run dev`, by the unit
 * tests and by the e2e build. It answers the same requests the real API will, so
 * the UI code above the client does not know the difference. All data is made up.
 */
import type { Fetch } from './client';
import type {
  Adoption,
  Device,
  DeviceKind,
  DiscoveredCamera,
  ProblemDetails,
  StreamProfile,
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

const DISCOVERED: (DiscoveredCamera & { kind: DeviceKind; profiles: StreamProfile[] })[] = [
  {
    id: 'found-barn',
    name: 'Barn',
    model: 'Bullet 4K',
    address: '192.168.1.61',
    kind: 'bullet',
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
    profiles: [profile('profile_1', 'Main stream', 'H.264', 1920, 1080, 25)],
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

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status < 400 ? 'application/json' : 'application/problem+json' },
  });
}

function problem(status: number, title: string, extra: Partial<ProblemDetails> = {}): Response {
  return json(status, { type: 'about:blank', title, status, ...extra } satisfies ProblemDetails);
}

function defaultRoles(profiles: StreamProfile[]) {
  const byPixels = [...profiles].sort((a, b) => b.width * b.height - a.width * a.height);
  const main = byPixels[0];
  const sub = byPixels[byPixels.length - 1];
  if (!main || !sub) throw new Error('A camera without profiles cannot be adopted');
  return { mainProfileToken: main.token, subProfileToken: sub.token };
}

/** A `fetch` that never touches the network. Each call returns a fresh, independent box. */
export function createMockFetch(now: number = Date.now()): Fetch {
  const devices = seedDevices(now);
  const adoptions = new Map<string, Adoption>();
  let nextAdoption = 1;

  const undiscovered = () =>
    DISCOVERED.filter((camera) => !devices.some((d) => d.id === camera.id));

  function route(method: string, path: string, body: unknown): Response {
    if (method === 'GET' && path === 'devices') {
      return json(200, { items: devices });
    }

    if (method === 'GET' && path === 'discovery/cameras') {
      return json(200, {
        items: undiscovered().map(({ id, name, model, address }) => ({ id, name, model, address })),
      });
    }

    if (method === 'POST' && path === 'adoptions') {
      const request = body as { cameraId?: string; username?: string; password?: string };
      const camera = undiscovered().find((candidate) => candidate.id === request.cameraId);
      if (!camera) return problem(404, 'The camera is no longer available');
      if (request.username !== MOCK_ONVIF_USERNAME || request.password !== MOCK_ONVIF_PASSWORD) {
        return problem(401, 'The camera refused the login', {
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
        camera: {
          id: camera.id,
          name: camera.name,
          model: camera.model,
          address: camera.address,
        },
        profiles: camera.profiles,
        roles: defaultRoles(camera.profiles),
      };
      adoptions.set(adoption.id, adoption);
      return json(201, adoption);
    }

    const match = /^adoptions\/([^/]+)\/(roles|confirm)$/.exec(path);
    const adoption = match?.[1] ? adoptions.get(decodeURIComponent(match[1])) : undefined;
    if (match && !adoption) return problem(404, 'The adoption was not found');

    if (adoption && method === 'PUT' && match?.[2] === 'roles') {
      const roles = body as Adoption['roles'];
      const known = (token: string) => adoption.profiles.some((p) => p.token === token);
      if (!known(roles.mainProfileToken) || !known(roles.subProfileToken)) {
        return problem(400, 'Unknown stream profile');
      }
      adoption.roles = {
        mainProfileToken: roles.mainProfileToken,
        subProfileToken: roles.subProfileToken,
      };
      return json(200, adoption);
    }

    if (adoption && method === 'POST' && match?.[2] === 'confirm') {
      const kind = DISCOVERED.find((camera) => camera.id === adoption.camera.id)?.kind ?? 'bullet';
      const created = device(
        adoption.camera.id,
        kind,
        adoption.camera.name,
        adoption.camera.model,
        adoption.camera.address,
        null,
      );
      devices.push(created);
      adoptions.delete(adoption.id);
      return json(201, created);
    }

    return problem(404, 'Not found');
  }

  return (input, init) => {
    const path = /(?:^|\/)api\/v1\/(.*)$/.exec(input)?.[1] ?? '';
    const body: unknown = typeof init?.body === 'string' ? JSON.parse(init.body) : undefined;
    // Answer on a later task, as a network would, so loading states are real.
    return new Promise((resolve) => {
      setTimeout(() => {
        resolve(route(init?.method ?? 'GET', path, body));
      }, 0);
    });
  };
}
