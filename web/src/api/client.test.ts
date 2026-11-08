import { expect, test, vi } from 'vitest';
import { ApiError, MalformedResponseError, NetworkError, createApiClient } from './client';
import {
  MOCK_ONVIF_PASSWORD,
  MOCK_ONVIF_USERNAME,
  createMockControlPlane,
  type MockHandlers,
} from './mock';
import {
  PROBLEM_CAMERA_LOGIN_REFUSED,
  PROBLEM_CAMERA_UNREACHABLE,
  PROBLEM_SESSION_REQUIRED,
  PROBLEM_SIGN_IN_REFUSED,
  PROBLEM_TOO_MANY_ATTEMPTS,
  PROBLEM_VALIDATION,
} from './types';

const NOW = Date.parse('2026-10-12T12:00:00Z');

function mocked() {
  const box = createMockControlPlane(NOW);
  return { box, api: createApiClient({ fetch: box.fetch }) };
}

const answering = (response: () => Response) =>
  createApiClient({ fetch: () => Promise.resolve(response()) });

const LOGIN = { username: MOCK_ONVIF_USERNAME, password: MOCK_ONVIF_PASSWORD };

test('lists the devices', async () => {
  const devices = await mocked().api.listDevices();

  expect(devices.map((device) => device.name)).toContain('Gate');
  expect(devices[0]).toMatchObject({ id: 'gate', status: 'online', recordingMode: 'always' });
});

test('adopts a discovered camera: login, roles, confirm', async () => {
  const { api, box } = mocked();
  const [camera] = await api.listDiscoveredCameras();
  expect(camera).toMatchObject({ name: 'Barn' });

  const adoption = await api.startAdoption({ cameraId: 'found-barn', ...LOGIN });
  // The default is the highest resolution as main and the lowest as sub.
  expect(adoption.roles).toEqual({ mainProfileToken: 'profile_1', subProfileToken: 'profile_2' });
  expect(box.openAdoptions()).toEqual([adoption.id]);

  const assigned = await api.assignRoles(adoption.id, {
    mainProfileToken: 'profile_1',
    subProfileToken: 'profile_3',
  });
  expect(assigned.roles.subProfileToken).toBe('profile_3');

  // Recording starts only after the streams were tested.
  await api.testAdoption(adoption.id);
  const device = await api.confirmAdoption(adoption.id);
  expect(device).toMatchObject({ id: 'barn', name: 'Barn', kind: 'camera' });
  expect(box.openAdoptions()).toEqual([]);
  expect((await api.listDevices()).map((d) => d.name)).toContain('Barn');
  expect((await api.listDiscoveredCameras()).map((c) => c.name)).not.toContain('Barn');
});

test('a login the camera refuses is a 422 with its own problem type, not a 401', async () => {
  const error: unknown = await mocked()
    .api.startAdoption({ cameraId: 'found-barn', username: MOCK_ONVIF_USERNAME, password: 'no' })
    .catch((caught: unknown) => caught);

  expect(error).toBeInstanceOf(ApiError);
  expect((error as ApiError).status).toBe(422);
  expect((error as ApiError).problem.type).toBe(PROBLEM_CAMERA_LOGIN_REFUSED);
  expect((error as ApiError).problem.hints).toHaveLength(3);
});

test('cancelling an adoption removes it from the server', async () => {
  const { api, box } = mocked();
  const adoption = await api.startAdoption({ cameraId: 'found-barn', ...LOGIN });

  await expect(api.cancelAdoption(adoption.id)).resolves.toBeUndefined();

  expect(box.openAdoptions()).toEqual([]);
  await expect(api.confirmAdoption(adoption.id)).rejects.toMatchObject({ status: 404 });
  // The camera is free to be adopted again.
  expect((await api.listDiscoveredCameras()).map((c) => c.name)).toContain('Barn');
});

test('finds a camera by address, and says so when nothing answers', async () => {
  const { api } = mocked();

  await expect(api.probeCamera({ address: '198.51.100.15' })).resolves.toMatchObject({
    name: 'Quay',
    address: '198.51.100.15',
  });
  await expect(api.probeCamera({ address: '198.51.100.99' })).rejects.toMatchObject({
    status: 422,
    problem: { type: PROBLEM_CAMERA_UNREACHABLE },
  });

  const adoption = await api.startAdoption({ cameraId: 'found-quay', ...LOGIN });
  expect(adoption.camera.name).toBe('Quay');
});

test('sends JSON to a path relative to the page, so a base path keeps working', async () => {
  const fetch = vi.fn(() => Promise.resolve(Response.json({ items: [] })));
  await createApiClient({ fetch }).listDevices();

  expect(fetch).toHaveBeenCalledWith(
    'api/v1/devices',
    expect.objectContaining({ method: 'GET', headers: { Accept: 'application/json' } }),
  );
});

test('fills the id into the path, escaped', async () => {
  const fetch = vi.fn(() => Promise.resolve(new Response(null, { status: 204 })));
  await createApiClient({ fetch }).cancelAdoption('a/b');

  expect(fetch).toHaveBeenCalledWith(
    'api/v1/adoptions/a%2Fb',
    expect.objectContaining({ method: 'DELETE' }),
  );
});

test('a failed fetch is a NetworkError that keeps the cause', async () => {
  const cause = new TypeError('Failed to fetch');
  const api = createApiClient({ fetch: () => Promise.reject(cause) });

  const error: unknown = await api.listDevices().catch((caught: unknown) => caught);

  expect(error).toBeInstanceOf(NetworkError);
  expect((error as NetworkError).cause).toBe(cause);
});

test('a 2xx that is not JSON is a MalformedResponseError', async () => {
  const api = answering(() => new Response('<html>Welcome</html>', { status: 200 }));

  await expect(api.listDevices()).rejects.toBeInstanceOf(MalformedResponseError);
});

test('a 2xx list without items is a MalformedResponseError', async () => {
  await expect(answering(() => Response.json({})).listDevices()).rejects.toBeInstanceOf(
    MalformedResponseError,
  );
  await expect(
    answering(() => Response.json({ items: 'none' })).listDiscoveredCameras(),
  ).rejects.toBeInstanceOf(MalformedResponseError);
});

test('a 2xx with an item of the wrong shape is a MalformedResponseError', async () => {
  const api = answering(() => Response.json({ items: [{ id: 'gate', name: 7 }] }));

  await expect(api.listDevices()).rejects.toBeInstanceOf(MalformedResponseError);
});

test('an adoption without profiles is a MalformedResponseError', async () => {
  const api = answering(() => Response.json({ id: 'adoption-1', camera: {} }, { status: 201 }));

  await expect(api.startAdoption({ cameraId: 'x', ...LOGIN })).rejects.toBeInstanceOf(
    MalformedResponseError,
  );
});

test('an error without problem details still becomes an ApiError', async () => {
  const api = answering(() => new Response('<html>Bad gateway</html>', { status: 502 }));

  await expect(api.listDevices()).rejects.toMatchObject({
    name: 'ApiError',
    status: 502,
    problem: { type: 'about:blank', title: 'The server answered 502' },
  });
});

test('problem fields of the wrong type are dropped, the rest is kept', async () => {
  const api = answering(() =>
    Response.json(
      { type: 5, title: 'Refused', detail: ['no'], hints: 'check the cable', status: 'x' },
      { status: 422 },
    ),
  );

  const error: unknown = await api.listDevices().catch((caught: unknown) => caught);

  expect((error as ApiError).problem).toEqual({
    type: 'about:blank',
    title: 'Refused',
    status: 422,
  });
});

test('hints that are not all strings are dropped', async () => {
  const api = answering(() =>
    Response.json({ title: 'Refused', hints: ['one', 2] }, { status: 422 }),
  );

  const error: unknown = await api.listDevices().catch((caught: unknown) => caught);

  expect((error as ApiError).problem.hints).toBeUndefined();
});

test('a mock answer that diverges from the API types does not compile', () => {
  const diverging: Pick<MockHandlers, 'GET devices'> = {
    // @ts-expect-error: a device needs more than an id; the route map must reject this answer.
    'GET devices': () => ({ kind: 'ok', status: 200, body: { items: [{ id: 'gate' }] } }),
  };
  // The check is the directive above: the type check fails if that line stops being an error.
  expect(diverging).toBeDefined();
});

function serving(status: number, body: unknown, seen: string[] = []) {
  return {
    seen,
    fetch: (input: string, init?: RequestInit) => {
      seen.push(`${init?.method ?? 'GET'} ${input}`);
      return Promise.resolve(
        new Response(body === undefined ? null : JSON.stringify(body), {
          status,
          headers: {
            'Content-Type': status < 400 ? 'application/json' : 'application/problem+json',
          },
        }),
      );
    },
  };
}

const RANGE = { from: '2026-10-13T08:00:00.000Z', to: '2026-10-13T09:00:00.000Z' };

test('a query is sent encoded after the path', async () => {
  const server = serving(200, { items: [] });
  const client = createApiClient({ fetch: server.fetch });

  await client.listSegments('gate', { stream: 'sub', ...RANGE });

  expect(server.seen).toEqual([
    'GET api/v1/devices/gate/segments?stream=sub&from=2026-10-13T08%3A00%3A00.000Z&to=2026-10-13T09%3A00%3A00.000Z',
  ]);
});

test('a 401 tells the app that the session is gone, and still fails the call', async () => {
  const onSessionLost = vi.fn();
  const server = serving(401, { type: PROBLEM_SESSION_REQUIRED, title: 'Sign in', status: 401 });
  const client = createApiClient({ fetch: server.fetch, onSessionLost });

  await expect(client.listDevices()).rejects.toBeInstanceOf(ApiError);
  expect(onSessionLost).toHaveBeenCalledTimes(1);
});

test('a refused sign-in is not a lost session', async () => {
  const onSessionLost = vi.fn();
  const server = serving(422, { type: PROBLEM_SIGN_IN_REFUSED, title: 'Wrong', status: 422 });
  const client = createApiClient({ fetch: server.fetch, onSessionLost });

  await expect(client.signIn({ username: 'a', password: 'b' })).rejects.toBeInstanceOf(ApiError);
  expect(onSessionLost).not.toHaveBeenCalled();
});

test('video addresses stay on the page origin and use the socket scheme for live', () => {
  const client = createApiClient({ fetch: serving(200, {}).fetch });

  expect(client.liveUrl('gate', 'sub')).toBe('ws://localhost:3000/api/v1/devices/gate/live/sub');
  expect(client.previewUrl('adoption 1', 'main')).toBe(
    'ws://localhost:3000/api/v1/adoptions/adoption%201/preview/main',
  );
  expect(client.segmentUrl('gate', 'main', '2026-10-13T08:00:00.250Z')).toBe(
    'api/v1/devices/gate/recordings/main/1791878400250.mp4',
  );
});

test('a segment address needs a real start time', () => {
  const client = createApiClient({ fetch: serving(200, {}).fetch });

  expect(() => client.segmentUrl('gate', 'main', 'yesterday')).toThrow(RangeError);
});

test('a device without its streams is not what the API promises', async () => {
  const device = {
    id: 'gate',
    kind: 'camera',
    name: 'Gate',
    status: 'online',
    model: 'Bullet',
    address: '192.0.2.21',
    linkQuality: null,
    lastEventAt: null,
    recordingMode: 'always',
  };
  const client = createApiClient({ fetch: serving(200, { items: [device] }).fetch });

  await expect(client.listDevices()).rejects.toThrow('not what the API promises');
});

test('the field errors of a validation problem reach the caller', async () => {
  const server = serving(422, {
    type: PROBLEM_VALIDATION,
    title: 'Cannot save',
    status: 422,
    errors: [{ path: 'retention.total_days', message: 'Too small.' }],
  });
  const client = createApiClient({ fetch: server.fetch });

  const error: unknown = await client
    .updateSettings({ values: {} })
    .catch((caught: unknown) => caught);

  expect((error as ApiError).problem.errors).toEqual([
    { path: 'retention.total_days', message: 'Too small.' },
  ]);
});

test('a malformed errors member is left out of the problem', async () => {
  const server = serving(422, { type: PROBLEM_VALIDATION, title: 'x', status: 422, errors: [1] });
  const client = createApiClient({ fetch: server.fetch });

  const error: unknown = await client
    .updateSettings({ values: {} })
    .catch((caught: unknown) => caught);

  expect((error as ApiError).problem.errors).toBeUndefined();
});

test.each([
  ['health without alerts', { status: 'ok', storage: null }],
  ['health with an unknown status', { status: 'fine', alerts: [], storage: null }],
  ['health with no storage member', { status: 'ok', alerts: [] }],
])('%s is not what the API promises', async (_name, body) => {
  const client = createApiClient({ fetch: serving(200, body).fetch });

  await expect(client.getHealth()).rejects.toBeInstanceOf(MalformedResponseError);
});

test('coverage with a time that is not a time is not what the API promises', async () => {
  const body = { streams: [{ role: 'main', ranges: [{ start: 'x', end: 'y' }] }], drops: [] };
  const client = createApiClient({ fetch: serving(200, body).fetch });

  await expect(client.getCoverage('gate', RANGE)).rejects.toBeInstanceOf(MalformedResponseError);
});

test('a drop says why, and a cause this build does not know is still a drop', async () => {
  const drop = { role: 'main', start: '2026-10-13T08:00:00Z', end: '2026-10-13T08:00:04Z' };
  const known = { streams: [], drops: [{ ...drop, cause: 'writerBehind' }] };
  const unknown = { streams: [], drops: [{ ...drop, cause: 'cosmicRay' }] };
  const without = { streams: [], drops: [drop] };

  expect(
    (await createApiClient({ fetch: serving(200, known).fetch }).getCoverage('gate', RANGE)).drops,
  ).toEqual(known.drops);
  expect(
    (await createApiClient({ fetch: serving(200, unknown).fetch }).getCoverage('gate', RANGE))
      .drops,
  ).toEqual(unknown.drops);
  await expect(
    createApiClient({ fetch: serving(200, without).fetch }).getCoverage('gate', RANGE),
  ).rejects.toBeInstanceOf(MalformedResponseError);
});

test('the footage lookups send their query and give the ranges, and the extent its streams', async () => {
  const range = { start: '2026-10-13T08:00:00.000Z', end: '2026-10-13T09:00:00.000Z' };
  const next = serving(200, { items: [range] });
  const previous = serving(200, { items: [] });
  const extent = serving(200, { streams: [{ role: 'sub', ...range }] });

  expect(
    await createApiClient({ fetch: next.fetch }).nextFootage('gate', {
      stream: 'main',
      after: RANGE.from,
      count: 2,
    }),
  ).toEqual([range]);
  expect(
    await createApiClient({ fetch: previous.fetch }).previousFootage('gate', {
      stream: 'sub',
      before: RANGE.to,
    }),
  ).toEqual([]);
  expect(await createApiClient({ fetch: extent.fetch }).getFootageExtent('gate')).toEqual({
    streams: [{ role: 'sub', ...range }],
  });
  expect(next.seen).toEqual([
    'GET api/v1/devices/gate/footage/next?stream=main&after=2026-10-13T08%3A00%3A00.000Z&count=2',
  ]);
  expect(previous.seen).toEqual([
    'GET api/v1/devices/gate/footage/previous?stream=sub&before=2026-10-13T09%3A00%3A00.000Z',
  ]);
  expect(extent.seen).toEqual(['GET api/v1/devices/gate/footage/extent']);
});

test('an extent without a role, or a footage range that is not a time, is not what the API promises', async () => {
  const range = { start: '2026-10-13T08:00:00.000Z', end: '2026-10-13T09:00:00.000Z' };
  await expect(
    createApiClient({ fetch: serving(200, { streams: [range] }).fetch }).getFootageExtent('gate'),
  ).rejects.toBeInstanceOf(MalformedResponseError);
  await expect(
    createApiClient({
      fetch: serving(200, { items: [{ start: 'x', end: 'y' }] }).fetch,
    }).nextFootage('gate', { stream: 'main', after: RANGE.from }),
  ).rejects.toBeInstanceOf(MalformedResponseError);
});

test('settings with an unknown source are not what the API promises', async () => {
  const entry = { path: 'a', value: 1, source: 'cloud', unit: '', description: '' };
  const client = createApiClient({ fetch: serving(200, { values: [entry], revision: 1 }).fetch });

  await expect(client.getSettings()).rejects.toBeInstanceOf(MalformedResponseError);
});

test('settings may hold lists, an unset optional value and a revision', async () => {
  const values = [
    { path: 'events.counted', value: [{ source: 'server_motion' }, 'x'], source: 'global' },
    { path: 'retention.max_days', value: null, source: 'global' },
  ].map((item) => ({ ...item, unit: '', description: '' }));
  const client = createApiClient({ fetch: serving(200, { values, revision: 4 }).fetch });

  expect((await client.getSettings()).revision).toBe(4);
});

test.each([
  ['no revision', { values: [] }],
  [
    'a list of numbers',
    {
      revision: 1,
      values: [{ path: 'a', value: [1], source: 'global', unit: '', description: '' }],
    },
  ],
])('settings with %s are not what the API promises', async (_name, body) => {
  const client = createApiClient({ fetch: serving(200, body).fetch });

  await expect(client.getSettings()).rejects.toBeInstanceOf(MalformedResponseError);
});

test('the camera of a field error reaches the caller', async () => {
  const server = serving(422, {
    type: PROBLEM_VALIDATION,
    title: 'Cannot save',
    status: 422,
    errors: [{ path: 'retention.high_quality_days', message: 'Too long.', cameraId: 'gate' }],
  });
  const client = createApiClient({ fetch: server.fetch });

  const error: unknown = await client
    .updateSettings({ values: {} })
    .catch((caught: unknown) => caught);

  expect((error as ApiError).problem.errors?.[0]?.cameraId).toBe('gate');
});

test('a session in a made-up state is not what the API promises', async () => {
  const client = createApiClient({
    fetch: serving(200, { state: 'locked', userName: null }).fetch,
  });

  await expect(client.getSession()).rejects.toBeInstanceOf(MalformedResponseError);
});

test('calls that answer 204 go to their routes', async () => {
  const seen: string[] = [];
  const client = createApiClient({ fetch: serving(204, undefined, seen).fetch });

  await client.signOut();
  await client.deleteDevice('front gate');
  await client.replaceDeviceLogin('front gate', {
    username: 'viewer',
    password: 'made-up',
    mainAddress: 'rtsp://192.0.2.10/main',
    subAddress: null,
  });

  expect(seen).toEqual([
    'DELETE api/v1/session',
    'DELETE api/v1/devices/front%20gate',
    'PUT api/v1/devices/front%20gate/login',
  ]);
});

test('a rename sends the name and answers the device, whose unknown kind is a camera', async () => {
  const sent: { url: string; method?: string; body?: unknown }[] = [];
  const client = createApiClient({
    fetch: (url, init) => {
      sent.push({
        url,
        method: init?.method,
        body: JSON.parse(typeof init?.body === 'string' ? init.body : 'null'),
      });
      return Promise.resolve(
        Response.json({
          id: 'gate',
          kind: 'periscope',
          name: 'Front gate',
          status: 'online',
          model: 'Bullet 4K',
          address: '192.0.2.21',
          linkQuality: null,
          lastEventAt: null,
          recordingMode: 'always',
          streams: [],
        }),
      );
    },
  });

  const device = await client.renameDevice('gate', { name: 'Front gate' });

  expect(sent).toEqual([
    { url: 'api/v1/devices/gate', method: 'PATCH', body: { name: 'Front gate' } },
  ]);
  expect(device.name).toBe('Front gate');
  expect(device.kind).toBe('camera');
});

test('the wait of a 429 is kept on the error, in seconds', async () => {
  const tooMany = (retryAfter?: string) =>
    createApiClient({
      fetch: () =>
        Promise.resolve(
          Response.json(
            { type: PROBLEM_TOO_MANY_ATTEMPTS, title: 'Wait', status: 429 },
            { status: 429, headers: retryAfter === undefined ? {} : { 'Retry-After': retryAfter } },
          ),
        ),
    });
  const waitOf = async (client: ReturnType<typeof tooMany>) => {
    const error: unknown = await client
      .signIn({ username: 'a', password: 'b' })
      .catch((caught: unknown) => caught);
    return (error as ApiError).retryAfterSeconds;
  };

  expect(await waitOf(tooMany('120'))).toBe(120);
  expect(await waitOf(tooMany())).toBeUndefined();
  expect(await waitOf(tooMany('Wed, 21 Oct 2026 07:28:00 GMT'))).toBeUndefined();
});

const DEVICE = {
  id: 'gate',
  kind: 'camera',
  name: 'Gate',
  status: 'online',
  model: 'Bullet',
  address: '192.0.2.21',
  linkQuality: null,
  lastEventAt: null,
  recordingMode: 'always',
  streams: [
    {
      role: 'main',
      state: 'receiving',
      codec: null,
      width: null,
      height: null,
      frameRate: null,
      gopSeconds: null,
      bitrateKbps: null,
    },
  ],
};

test('a device kind this build does not know is shown as a camera, not refused', async () => {
  const client = createApiClient({
    fetch: serving(200, { items: [{ ...DEVICE, kind: 'ptz-dome' }] }).fetch,
  });

  expect((await client.listDevices()).map((device) => device.kind)).toEqual(['camera']);
});

test('a status this build does not know is passed on as it came, to be shown grey', async () => {
  const client = createApiClient({
    fetch: serving(200, { items: [{ ...DEVICE, status: 'asleep' }] }).fetch,
  });

  expect((await client.listDevices()).map((device) => device.status)).toEqual(['asleep']);
});

test('any other unknown enum value is not what the API promises', async () => {
  for (const change of [{ recordingMode: 'sometimes' }, { statusReason: 7 }]) {
    const client = createApiClient({
      fetch: serving(200, { items: [{ ...DEVICE, ...change }] }).fetch,
    });

    await expect(client.listDevices()).rejects.toBeInstanceOf(MalformedResponseError);
  }
});

test('a stream in a state nobody knows is not what the API promises', async () => {
  const stream = { ...DEVICE.streams[0], state: 'dreaming' };
  const client = createApiClient({
    fetch: serving(200, { items: [{ ...DEVICE, streams: [stream] }] }).fetch,
  });

  await expect(client.listDevices()).rejects.toBeInstanceOf(MalformedResponseError);
});

test('a stream test that is not the promised shape is refused', async () => {
  const result = {
    role: 'main',
    connected: true,
    codec: null,
    width: null,
    height: null,
    frameRate: null,
    gopSeconds: null,
    bitrateKbps: null,
    problem: null,
  };
  const good = { streams: [result], storageBytesPerDay: null, passed: true };
  const bad = [
    { ...good, passed: 'yes' },
    { ...good, storageBytesPerDay: undefined },
    { ...good, streams: [{ ...result, role: 'third' }] },
    { ...good, streams: [{ ...result, problem: 3 }] },
  ];

  const accepted = await createApiClient({ fetch: serving(200, good).fetch }).testAdoption('a');
  expect(accepted.passed).toBe(true);
  for (const body of bad) {
    const client = createApiClient({ fetch: serving(200, body).fetch });

    await expect(client.testAdoption('a')).rejects.toBeInstanceOf(MalformedResponseError);
  }
});

test('a segment answer without audio is read as no audio', async () => {
  const old = { start: '2026-10-13T08:00:00.000Z', durationMs: 60000, sizeBytes: 1, open: false };
  const client = createApiClient({ fetch: serving(200, { items: [old] }).fetch });

  const [segment] = await client.listSegments('a', { stream: 'main', ...RANGE });

  expect(segment?.audio).toBeNull();
});

test('a segment list the box says may be incomplete is passed on as such, and a whole one is not', async () => {
  const one = {
    start: '2026-10-13T08:00:00.000Z',
    durationMs: 60000,
    sizeBytes: 1,
    open: false,
    audio: null,
  };
  const partial = await createApiClient({
    fetch: serving(200, { items: [one], indexIncomplete: true }).fetch,
  }).listSegments('a', { stream: 'main', ...RANGE });
  const whole = await createApiClient({
    fetch: serving(200, { items: [one], indexIncomplete: false }).fetch,
  }).listSegments('a', { stream: 'main', ...RANGE });

  expect(partial).toHaveLength(1);
  expect(partial.indexIncomplete).toBe(true);
  expect(whole.indexIncomplete).toBeUndefined();
  await expect(
    createApiClient({
      fetch: serving(200, { items: [one], indexIncomplete: 'yes' }).fetch,
    }).listSegments('a', { stream: 'main', ...RANGE }),
  ).rejects.toBeInstanceOf(MalformedResponseError);
});

test('a segment that is not the promised shape is refused', async () => {
  const good = {
    start: '2026-10-13T08:00:00.000Z',
    durationMs: 60000,
    sizeBytes: 1,
    open: false,
    audio: null,
  };
  const bad = [
    { ...good, start: 'noon' },
    { ...good, open: 'no' },
    { ...good, durationMs: null },
    { ...good, sizeBytes: undefined },
    { ...good, audio: { codec: 'mp4a.40.2' } },
  ];
  const query = { stream: 'main', ...RANGE } as const;

  const accepted = await createApiClient({
    fetch: serving(200, { items: [good] }).fetch,
  }).listSegments('a', query);
  expect(accepted).toHaveLength(1);
  for (const body of bad) {
    const client = createApiClient({ fetch: serving(200, { items: [body] }).fetch });

    await expect(client.listSegments('a', query)).rejects.toBeInstanceOf(MalformedResponseError);
  }
});

test("a camera's settings are read and changed at the device's own address", async () => {
  const seen: string[] = [];
  const answer = { values: [], revision: 2 };
  const client = createApiClient({ fetch: serving(200, answer, seen).fetch });

  await client.getCameraSettings('gate 1');
  await client.updateCameraSettings('gate 1', { inherit: ['retention.total_days'] });

  expect(seen).toEqual([
    'GET api/v1/devices/gate%201/settings',
    'PATCH api/v1/devices/gate%201/settings',
  ]);
});

const METRICS_NOW = Date.parse('2026-11-02T12:00:00Z');

test('getSystemMetrics asks for the range and since', async () => {
  const sent: string[] = [];
  const box = createMockControlPlane(METRICS_NOW);
  const api = createApiClient({
    fetch: (input, init) => {
      sent.push(input);
      return box.fetch(input, init);
    },
  });

  await api.getSystemMetrics('6h');
  await api.getSystemMetrics('1h', 1_700_000_000_000);

  expect(sent).toEqual([
    'api/v1/system/metrics?range=6h',
    'api/v1/system/metrics?range=1h&since=1700000000000',
  ]);
});

test('a malformed answer is refused', async () => {
  const api = answering(
    () =>
      new Response(JSON.stringify({ nowUnixMs: 1, cameras: 'none' }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      }),
  );

  await expect(api.getSystemMetrics('1h')).rejects.toBeInstanceOf(MalformedResponseError);
});
