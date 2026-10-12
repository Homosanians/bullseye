import { expect, test, vi } from 'vitest';
import { ApiError, MalformedResponseError, NetworkError, createApiClient } from './client';
import {
  MOCK_ONVIF_PASSWORD,
  MOCK_ONVIF_USERNAME,
  createMockControlPlane,
  type MockHandlers,
} from './mock';
import { PROBLEM_CAMERA_LOGIN_REFUSED, PROBLEM_CAMERA_UNREACHABLE } from './types';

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

  const device = await api.confirmAdoption(adoption.id);
  expect(device).toMatchObject({ id: 'found-barn', name: 'Barn' });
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

  await expect(api.probeCamera({ address: '10.0.8.15' })).resolves.toMatchObject({
    name: 'Quay',
    address: '10.0.8.15',
  });
  await expect(api.probeCamera({ address: '10.0.8.99' })).rejects.toMatchObject({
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
