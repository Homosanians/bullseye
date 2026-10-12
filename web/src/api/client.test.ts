import { expect, test, vi } from 'vitest';
import { ApiError, createApiClient } from './client';
import { MOCK_ONVIF_PASSWORD, MOCK_ONVIF_USERNAME, createMockFetch } from './mock';

const NOW = Date.parse('2026-10-12T12:00:00Z');
const mocked = () => createApiClient({ fetch: createMockFetch(NOW) });

test('lists the devices', async () => {
  const devices = await mocked().listDevices();

  expect(devices.map((device) => device.name)).toContain('Gate');
  expect(devices[0]).toMatchObject({ id: 'gate', status: 'online', recordingMode: 'always' });
});

test('adopts a discovered camera: login, roles, confirm', async () => {
  const api = mocked();
  const [camera] = await api.listDiscoveredCameras();
  expect(camera).toMatchObject({ name: 'Barn' });

  const adoption = await api.startAdoption({
    cameraId: 'found-barn',
    username: MOCK_ONVIF_USERNAME,
    password: MOCK_ONVIF_PASSWORD,
  });
  // The default is the highest resolution as main and the lowest as sub.
  expect(adoption.roles).toEqual({ mainProfileToken: 'profile_1', subProfileToken: 'profile_2' });

  const assigned = await api.assignRoles(adoption.id, {
    mainProfileToken: 'profile_1',
    subProfileToken: 'profile_3',
  });
  expect(assigned.roles.subProfileToken).toBe('profile_3');

  const device = await api.confirmAdoption(adoption.id);
  expect(device).toMatchObject({ id: 'found-barn', name: 'Barn' });
  expect((await api.listDevices()).map((d) => d.name)).toContain('Barn');
  expect((await api.listDiscoveredCameras()).map((c) => c.name)).not.toContain('Barn');
});

test('a wrong password is a 401 with the usual causes', async () => {
  const error: unknown = await mocked()
    .startAdoption({ cameraId: 'found-barn', username: MOCK_ONVIF_USERNAME, password: 'nope' })
    .catch((caught: unknown) => caught);

  expect(error).toBeInstanceOf(ApiError);
  expect((error as ApiError).status).toBe(401);
  expect((error as ApiError).problem.title).toBe('The camera refused the login');
  expect((error as ApiError).problem.hints).toHaveLength(3);
});

test('sends JSON to a path relative to the page, so a base path keeps working', async () => {
  const fetch = vi.fn(() => Promise.resolve(Response.json({ items: [] })));
  await createApiClient({ fetch }).listDevices();

  expect(fetch).toHaveBeenCalledWith(
    'api/v1/devices',
    expect.objectContaining({ method: 'GET', headers: { Accept: 'application/json' } }),
  );
});

test('an error without problem details still becomes an ApiError', async () => {
  const fetch = () => Promise.resolve(new Response('<html>Bad gateway</html>', { status: 502 }));

  await expect(createApiClient({ fetch }).listDevices()).rejects.toMatchObject({
    name: 'ApiError',
    status: 502,
  });
});
