import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import {
  MOCK_ADMIN_PASSWORD,
  MOCK_ADMIN_USERNAME,
  MOCK_ONVIF_PASSWORD,
  MOCK_ONVIF_USERNAME,
  createMockControlPlane,
} from './mock';
import {
  PROBLEM_ADOPTION_NOT_TESTED,
  PROBLEM_CAMERA_EXISTS,
  PROBLEM_NOT_FOUND,
  PROBLEM_SESSION_REQUIRED,
  PROBLEM_SETUP_DONE,
  PROBLEM_SIGN_IN_REFUSED,
  PROBLEM_VALIDATION,
} from './types';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const HOUR = 3_600_000;

function box() {
  const plane = createMockControlPlane(NOW);
  return { plane, client: createApiClient({ fetch: plane.fetch }) };
}

async function problemOf(call: Promise<unknown>) {
  const error: unknown = await call.then(
    () => null,
    (reason: unknown) => reason,
  );
  if (!(error instanceof ApiError)) throw new Error('expected an ApiError');
  return error.problem;
}

const ONVIF = { username: MOCK_ONVIF_USERNAME, password: MOCK_ONVIF_PASSWORD };

test('the mock starts signed in, and signed out it answers 401 to everything but the session', async () => {
  const { plane, client } = box();
  expect(await client.getSession()).toEqual({ state: 'signedIn', userName: 'Admin' });

  plane.signOut();

  expect(await client.getSession()).toEqual({ state: 'signedOut', userName: null });
  expect((await problemOf(client.listDevices())).type).toBe(PROBLEM_SESSION_REQUIRED);
  expect(
    await client.signIn({ username: MOCK_ADMIN_USERNAME, password: MOCK_ADMIN_PASSWORD }),
  ).toEqual({ state: 'signedIn', userName: 'Admin' });
  expect(await client.listDevices()).toHaveLength(10);
});

test('a wrong password is a 422, and the first account exists already', async () => {
  const { plane, client } = box();
  plane.signOut();

  const refused = await problemOf(client.signIn({ username: MOCK_ADMIN_USERNAME, password: 'no' }));
  expect([refused.status, refused.type]).toEqual([422, PROBLEM_SIGN_IN_REFUSED]);

  const done = await problemOf(client.setUp({ username: 'a', password: 'b' }));
  expect([done.status, done.type]).toEqual([409, PROBLEM_SETUP_DONE]);
});

test('signing out ends the session, and signing out again is not an error', async () => {
  const { client } = box();

  await client.signOut();
  await client.signOut();

  expect(await client.getSession()).toEqual({ state: 'signedOut', userName: null });
});

test('an adoption must be tested before it is confirmed, and the test reports both streams', async () => {
  const { client } = box();
  const adoption = await client.startAdoption({ cameraId: 'found-barn', ...ONVIF });

  expect((await problemOf(client.confirmAdoption(adoption.id))).type).toBe(
    PROBLEM_ADOPTION_NOT_TESTED,
  );

  const result = await client.testAdoption(adoption.id);
  expect(result.passed).toBe(true);
  expect(result.streams.map((stream) => [stream.role, stream.connected, stream.codec])).toEqual([
    ['main', true, 'H.265'],
    ['sub', true, 'H.264'],
  ]);

  const device = await client.confirmAdoption(adoption.id);
  expect(device.streams.map((stream) => stream.role)).toEqual(['main', 'sub']);
});

test('assigning other roles voids the test', async () => {
  const { client } = box();
  const adoption = await client.startAdoption({ cameraId: 'found-barn', ...ONVIF });
  await client.testAdoption(adoption.id);

  await client.assignRoles(adoption.id, {
    mainProfileToken: 'profile_3',
    subProfileToken: 'profile_2',
  });

  expect((await problemOf(client.confirmAdoption(adoption.id))).type).toBe(
    PROBLEM_ADOPTION_NOT_TESTED,
  );
});

test('a confirmed adoption is a device, and the camera cannot be adopted a second time', async () => {
  const { client } = box();
  const adoption = await client.startAdoption({ cameraId: 'found-barn', ...ONVIF });
  await client.testAdoption(adoption.id);
  await client.confirmAdoption(adoption.id);

  const again = await problemOf(client.startAdoption({ cameraId: 'found-barn', ...ONVIF }));

  expect([again.status, again.type]).toEqual([409, PROBLEM_CAMERA_EXISTS]);
  expect((await problemOf(client.testAdoption('adoption-99'))).type).toBe(PROBLEM_NOT_FOUND);
});

test('a camera can be added by its stream addresses, and its profile facts are unknown', async () => {
  const { client } = box();

  const adoption = await client.startManualAdoption({
    name: 'Old cam',
    mainAddress: 'rtsp://192.0.2.80/main',
    subAddress: null,
    username: '',
    password: '',
  });

  expect(adoption.profiles).toEqual([
    {
      token: 'manual-main',
      name: 'Main stream',
      codec: null,
      width: null,
      height: null,
      frameRate: null,
    },
  ]);
  expect(adoption.roles).toEqual({
    mainProfileToken: 'manual-main',
    subProfileToken: 'manual-main',
  });

  const result = await client.testAdoption(adoption.id);
  expect(result.streams.map((stream) => stream.role)).toEqual(['main']);
  const device = await client.confirmAdoption(adoption.id);
  expect(device).toMatchObject({ id: 'old-cam', kind: 'camera' });
  expect(device.streams.map((stream) => stream.role)).toEqual(['main']);
});

test('an address with a login in it, or not rtsp, is refused field by field', async () => {
  const { client } = box();

  const refused = await problemOf(
    client.startManualAdoption({
      name: ' ',
      mainAddress: 'rtsp://user:secret@192.0.2.80/main',
      subAddress: 'http://192.0.2.80/sub',
      username: '',
      password: '',
    }),
  );

  expect(refused.type).toBe(PROBLEM_VALIDATION);
  expect(refused.errors?.map((error) => error.path)).toEqual(['name', 'mainAddress', 'subAddress']);
  expect(JSON.stringify(refused)).not.toContain('secret');
});

test('coverage has a gap, and the segments of a range lie inside it', async () => {
  const { client } = box();
  const from = new Date(NOW - 3 * HOUR).toISOString();
  const to = new Date(NOW).toISOString();

  const coverage = await client.getCoverage('gate', { from, to });
  const sub = coverage.streams.find((stream) => stream.role === 'sub');
  expect(sub?.ranges).toHaveLength(2);

  const segments = await client.listSegments('gate', { stream: 'sub', from, to });
  expect(segments.length).toBeGreaterThan(100);
  expect(segments.every((segment) => segment.durationMs === 60_000 || segment.open)).toBe(true);
  expect(segments.filter((segment) => segment.open)).toHaveLength(1);
  const open = segments.find((segment) => segment.open);
  expect(Date.parse(open?.start ?? '') + (open?.durationMs ?? 0)).toBeLessThanOrEqual(NOW);
  const starts = segments.map((segment) => segment.start);
  expect(starts).toEqual([...starts].sort());
});

test('coverage and segments of a device that does not exist are 404', async () => {
  const { client } = box();
  const range = { from: new Date(NOW - HOUR).toISOString(), to: new Date(NOW).toISOString() };

  expect((await problemOf(client.getCoverage('nope', range))).type).toBe(PROBLEM_NOT_FOUND);
  expect((await problemOf(client.listSegments('nope', { stream: 'main', ...range }))).type).toBe(
    PROBLEM_NOT_FOUND,
  );
});

test('a range that is missing or backwards is a validation problem', async () => {
  const { client } = box();
  const later = new Date(NOW).toISOString();
  const earlier = new Date(NOW - HOUR).toISOString();

  const backwards = await problemOf(client.getCoverage('gate', { from: later, to: earlier }));
  expect(backwards.type).toBe(PROBLEM_VALIDATION);
  const missing = await problemOf(client.getCoverage('gate', { from: 'soon', to: later }));
  expect(missing.errors?.map((error) => error.path)).toEqual(['from']);
});

test('settings are validated, and a good change is returned with its source', async () => {
  const { client } = box();

  const bad = await problemOf(client.updateSettings({ values: { 'retention.total_days': 0 } }));
  expect(bad.type).toBe(PROBLEM_VALIDATION);
  expect(bad.errors).toEqual([
    { path: 'retention.total_days', message: 'retention.total_days must be at least 1.' },
  ]);

  const settings = await client.updateSettings({ values: { 'retention.total_days': 14 } });
  expect(settings.values.find((value) => value.path === 'retention.total_days')).toMatchObject({
    value: 14,
    source: 'global',
  });

  const reset = await client.updateSettings({ values: { 'retention.total_days': null } });
  expect(reset.values.find((value) => value.path === 'retention.total_days')).toMatchObject({
    value: 30,
    source: 'default',
  });
});

test('a rejected settings change changes nothing, even its good part', async () => {
  const { client } = box();

  await problemOf(
    client.updateSettings({
      values: { 'retention.total_days': 7, 'storage.space_limit_percent': 0 },
    }),
  );

  const settings = await client.getSettings();
  expect(settings.values.find((value) => value.path === 'retention.total_days')?.source).toBe(
    'default',
  );
});

test('the health answer follows the retention setting', async () => {
  const { client } = box();
  await client.updateSettings({ values: { 'retention.total_days': 14 } });

  const health = await client.getHealth();

  expect(health.status).toBe('ok');
  expect(health.storage?.totalDays).toBe(14);
});

test('a deleted device is gone from the list', async () => {
  const { client } = box();

  await client.deleteDevice('gate');

  expect((await client.listDevices()).map((device) => device.id)).not.toContain('gate');
  expect((await problemOf(client.deleteDevice('gate'))).type).toBe(PROBLEM_NOT_FOUND);
});
