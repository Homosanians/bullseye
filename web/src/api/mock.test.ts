import { expect, test, vi } from 'vitest';
import { ApiError, createApiClient } from './client';
import { settingDefault } from './settingDefaults';
import {
  MOCK_ADMIN_PASSWORD,
  MOCK_ADMIN_USERNAME,
  MOCK_ONVIF_PASSWORD,
  MOCK_ONVIF_USERNAME,
  MOCK_STALL_AGO_MS,
  MOCK_STALL_MS,
  createMockControlPlane,
  sampleSettingsOf,
} from './mock';
import {
  PROBLEM_ADOPTION_NOT_TESTED,
  PROBLEM_CAMERA_EXISTS,
  PROBLEM_CAMERA_UNREACHABLE,
  PROBLEM_NOT_FOUND,
  PROBLEM_SESSION_REQUIRED,
  PROBLEM_SETTINGS_CHANGED,
  PROBLEM_SETTINGS_UNREADABLE,
  PROBLEM_SETUP_DONE,
  PROBLEM_SIGN_IN_REFUSED,
  PROBLEM_VALIDATION,
  ROUTES,
  type Settings,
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
  expect(await client.getSession()).toMatchObject({
    state: 'signedIn',
    userName: 'Admin',
    me: { id: 'you', isAdmin: true },
  });

  plane.signOut();

  expect(await client.getSession()).toEqual({ state: 'signedOut', userName: null, me: null });
  expect((await problemOf(client.listDevices())).type).toBe(PROBLEM_SESSION_REQUIRED);
  expect(
    await client.signIn({ username: MOCK_ADMIN_USERNAME, password: MOCK_ADMIN_PASSWORD }),
  ).toMatchObject({ state: 'signedIn', userName: 'Admin' });
  expect(await client.listDevices()).toHaveLength(10);
});

test('a wrong password is a 422, and the first account exists already', async () => {
  const { plane, client } = box();
  plane.signOut();

  const refused = await problemOf(client.signIn({ username: MOCK_ADMIN_USERNAME, password: 'no' }));
  expect([refused.status, refused.type]).toEqual([422, PROBLEM_SIGN_IN_REFUSED]);

  const done = await problemOf(client.setUp({ username: 'a', password: 'b', setupCode: 'c' }));
  expect([done.status, done.type]).toEqual([409, PROBLEM_SETUP_DONE]);
});

test('signing out ends the session, and signing out without one is a 401 like any other call', async () => {
  const { client } = box();

  await client.signOut();

  expect(await client.getSession()).toEqual({ state: 'signedOut', userName: null, me: null });
  expect((await problemOf(client.signOut())).type).toBe(PROBLEM_SESSION_REQUIRED);
});

test('every route but the open ones answers 401 without a session, and the client says so once', async () => {
  const { plane } = box();
  const onSessionLost = vi.fn();
  const client = createApiClient({ fetch: plane.fetch, onSessionLost });
  plane.signOut();
  const OPEN: string[] = [
    'GET session',
    'POST setup',
    'POST session',
    'POST invites/inspect',
    'POST invites/accept',
    'GET shared',
    'GET shared/clips/{clipId}/segments',
    'POST shared/download',
    // The container's health check: no session (HealthApi).
    'GET health/ready',
  ];

  for (const key of ROUTES.filter((route) => !OPEN.includes(route))) {
    const [method = '', template = ''] = key.split(' ');
    const response = await plane.fetch(`api/v1/${template.replace(/\{\w+\}/g, 'x')}`, { method });
    const body = (await response.json()) as { type: string };
    expect([key, response.status, body.type]).toEqual([key, 401, PROBLEM_SESSION_REQUIRED]);
  }

  await problemOf(client.listDevices());
  expect(onSessionLost).toHaveBeenCalledTimes(1);
});

test('the seed holds only what the server can send', async () => {
  const { client } = box();

  const devices = await client.listDevices();

  expect(devices.map((device) => device.kind)).toEqual(devices.map(() => 'camera'));
  expect(devices.every((device) => device.linkQuality === null)).toBe(true);
  expect(devices.every((device) => device.lastEventAt === null)).toBe(true);
  expect(devices.every((device) => ['always', 'never'].includes(device.recordingMode))).toBe(true);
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

test('assigning other roles voids the test, and the same roles keep it', async () => {
  const { client } = box();
  const adoption = await client.startAdoption({ cameraId: 'found-barn', ...ONVIF });
  await client.testAdoption(adoption.id);

  await client.assignRoles(adoption.id, adoption.roles);
  await client.assignRoles(adoption.id, adoption.roles);
  await client.assignRoles(adoption.id, {
    mainProfileToken: 'profile_3',
    subProfileToken: 'profile_2',
  });

  expect((await problemOf(client.confirmAdoption(adoption.id))).type).toBe(
    PROBLEM_ADOPTION_NOT_TESTED,
  );
});

test('roles that keep the tested streams keep the test', async () => {
  const { client } = box();
  const adoption = await client.startAdoption({ cameraId: 'found-barn', ...ONVIF });
  await client.testAdoption(adoption.id);

  await client.assignRoles(adoption.id, adoption.roles);

  expect((await client.confirmAdoption(adoption.id)).id).toBe('barn');
});

test('an unknown stream profile is one error under mainProfileToken', async () => {
  const { client } = box();
  const adoption = await client.startAdoption({ cameraId: 'found-barn', ...ONVIF });

  const refused = await problemOf(
    client.assignRoles(adoption.id, { mainProfileToken: 'x', subProfileToken: 'y' }),
  );

  expect(refused.type).toBe(PROBLEM_VALIDATION);
  expect(refused.errors?.map((error) => error.path)).toEqual(['mainProfileToken']);
});

test('a confirmed adoption is a device, and the camera cannot be adopted a second time', async () => {
  const { client } = box();
  const adoption = await client.startAdoption({ cameraId: 'found-barn', ...ONVIF });
  const second = await client.startAdoption({ cameraId: 'found-barn', ...ONVIF });
  await client.testAdoption(adoption.id);
  await client.testAdoption(second.id);
  await client.confirmAdoption(adoption.id);

  const again = await problemOf(client.startAdoption({ cameraId: 'found-barn', ...ONVIF }));
  expect([again.status, again.type]).toEqual([409, PROBLEM_CAMERA_EXISTS]);
  const late = await problemOf(client.confirmAdoption(second.id));
  expect([late.status, late.type]).toEqual([409, PROBLEM_CAMERA_EXISTS]);
  expect((await problemOf(client.testAdoption('adoption-99'))).type).toBe(PROBLEM_NOT_FOUND);
});

test('probing a camera that is a device already is a 409, an empty address a validation problem', async () => {
  const { client } = box();
  const adoption = await client.startAdoption({ cameraId: 'found-quay', ...ONVIF });
  await client.testAdoption(adoption.id);
  await client.confirmAdoption(adoption.id);

  const exists = await problemOf(client.probeCamera({ address: '198.51.100.15' }));
  expect([exists.status, exists.type]).toEqual([409, PROBLEM_CAMERA_EXISTS]);
  const empty = await problemOf(client.probeCamera({ address: ' ' }));
  expect(empty.type).toBe(PROBLEM_VALIDATION);
  expect(empty.errors?.map((error) => error.path)).toEqual(['address']);
  expect((await problemOf(client.probeCamera({ address: '203.0.113.9' }))).type).toBe(
    PROBLEM_CAMERA_UNREACHABLE,
  );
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

test('rtsps addresses are refused until RTSPS ingest exists, and a name over 64 characters is not', async () => {
  const { client } = box();
  const request = {
    name: 'Secure',
    mainAddress: 'rtsp://192.0.2.81/main',
    subAddress: null,
    username: '',
    password: '',
  };

  const refused = await problemOf(
    client.startManualAdoption({ ...request, mainAddress: 'rtsps://192.0.2.81/main' }),
  );
  expect(refused.errors).toEqual([
    { path: 'mainAddress', message: 'RTSPS streams are not supported yet; use rtsp://.' },
  ]);
  expect((await client.startManualAdoption(request)).camera.address).toBe('192.0.2.81');

  const long = await problemOf(client.startManualAdoption({ ...request, name: 'x'.repeat(65) }));
  expect(long.errors?.map((error) => error.path)).toEqual(['name']);
  await client.startManualAdoption({ ...request, name: 'x'.repeat(64) });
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
  // Times are instants: compare them as numbers, never as strings.
  const starts = segments.map((segment) => Date.parse(segment.start));
  expect(starts).toEqual([...starts].sort((a, b) => a - b));
});

test('the gap begins with footage the disk was too slow to take, and the drop lies in the gap', async () => {
  const { client } = box();
  const from = new Date(NOW - 3 * HOUR).toISOString();
  const to = new Date(NOW).toISOString();

  const coverage = await client.getCoverage('gate', { from, to });
  expect(coverage.drops).toEqual([
    {
      role: 'main',
      start: new Date(NOW - 2 * HOUR).toISOString(),
      end: new Date(NOW - 2 * HOUR + 40_000).toISOString(),
      cause: 'writerBehind',
    },
  ]);
  const main = coverage.streams.find((stream) => stream.role === 'main')?.ranges ?? [];
  const [drop] = coverage.drops;
  expect(main.some((range) => Date.parse(range.end) > Date.parse(drop?.start ?? ''))).toBe(true);
  expect(
    main.every(
      (range) =>
        Date.parse(range.end) <= Date.parse(drop?.start ?? '') ||
        Date.parse(range.start) >= Date.parse(drop?.end ?? ''),
    ),
  ).toBe(true);
  // Outside the range asked for, there is none.
  const later = await client.getCoverage('gate', { from: new Date(NOW - HOUR).toISOString(), to });
  expect(later.drops).toEqual([]);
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
  // Which field the error names is not promised on these routes.
  expect(missing.type).toBe(PROBLEM_VALIDATION);
  expect(missing.errors?.length).toBeGreaterThan(0);
});

test('a coverage range over 31 days, or from before the year 2000, is refused', async () => {
  const { client } = box();
  const to = new Date(NOW).toISOString();

  const long = await problemOf(
    client.getCoverage('gate', {
      from: new Date(NOW - 31 * 24 * HOUR - 1).toISOString(),
      to,
    }),
  );
  const old = await problemOf(
    client.getCoverage('gate', {
      from: '1999-12-31T23:00:00.000Z',
      to: '2000-01-02T00:00:00.000Z',
    }),
  );
  const fine = await client.getCoverage('gate', {
    from: new Date(NOW - 31 * 24 * HOUR).toISOString(),
    to,
  });

  expect([long.type, old.type]).toEqual([PROBLEM_VALIDATION, PROBLEM_VALIDATION]);
  expect(long.errors?.[0]?.message).toContain('31 days');
  expect(fine.streams).toHaveLength(2);
});

test('the stall of the main stream splits main’s coverage and leaves sub whole', async () => {
  const { client } = box();
  const iso = (ms: number) => new Date(ms).toISOString();
  const coverage = await client.getCoverage('gate', { from: iso(NOW - 7 * HOUR), to: iso(NOW) });
  const of = (role: string) => coverage.streams.find((stream) => stream.role === role)?.ranges;

  const stallStart = NOW - MOCK_STALL_AGO_MS;
  expect(of('sub')?.[0]).toEqual({ start: iso(NOW - 6 * HOUR), end: iso(NOW - 2 * HOUR) });
  expect(of('main')?.slice(0, 2)).toEqual([
    { start: iso(NOW - 6 * HOUR), end: iso(stallStart) },
    { start: iso(stallStart + MOCK_STALL_MS), end: iso(NOW - 2 * HOUR) },
  ]);
});

test('next and previous footage are the nearest ranges either way, and the extent the oldest and newest', async () => {
  const { client } = box();
  const iso = (ms: number) => new Date(ms).toISOString();
  // The gap two hours ago, as coverage has it.
  const coverage = await client.getCoverage('gate', { from: iso(NOW - 3 * HOUR), to: iso(NOW) });
  const [, resumes] = coverage.streams.find((stream) => stream.role === 'sub')?.ranges ?? [];

  const next = await client.nextFootage('gate', {
    stream: 'sub',
    after: iso(NOW - 2 * HOUR + 60_000),
  });
  expect(next).toEqual([{ start: resumes?.start, end: iso(NOW) }]);
  const previous = await client.previousFootage('gate', {
    stream: 'main',
    before: iso(NOW - 2 * HOUR + 60_000),
  });
  // Main stalled once, 5 h 23 min ago: its footage before the gap is split there.
  expect(previous).toEqual([
    { start: iso(NOW - MOCK_STALL_AGO_MS + MOCK_STALL_MS), end: iso(NOW - 2 * HOUR) },
  ]);
  // Inside footage: from the moment on, and up to it.
  expect(await client.nextFootage('gate', { stream: 'sub', after: iso(NOW - 3 * HOUR) })).toEqual([
    { start: iso(NOW - 3 * HOUR), end: iso(NOW - 2 * HOUR) },
  ]);
  expect(
    await client.nextFootage('gate', { stream: 'sub', after: iso(NOW - 3 * HOUR), count: 2 }),
  ).toHaveLength(2);
  expect(await client.nextFootage('gate', { stream: 'sub', after: iso(NOW + HOUR) })).toEqual([]);
  expect(
    await client.previousFootage('gate', { stream: 'sub', before: iso(NOW - 7 * HOUR) }),
  ).toEqual([]);

  // A month back is one request too: no range cap.
  expect(
    await client.nextFootage('orchard', { stream: 'main', after: iso(NOW - 40 * 24 * HOUR) }),
  ).toHaveLength(1);

  const extent = await client.getFootageExtent('orchard');
  expect(extent.streams.map((stream) => stream.role)).toEqual(['main', 'sub']);
  expect(Date.parse(extent.streams[0]?.start ?? '')).toBeLessThan(NOW - 14 * 24 * HOUR);
  expect(extent.streams[0]?.end).toBe(iso(NOW));
});

test('a footage lookup checks its stream, its moment and its count', async () => {
  const { client } = box();
  const after = new Date(NOW).toISOString();
  const pathOf = async (promise: Promise<unknown>) =>
    (await problemOf(promise)).errors?.map((error) => error.path);

  expect(await pathOf(client.nextFootage('gate', { stream: 'third' as 'main', after }))).toEqual([
    'stream',
  ]);
  expect(await pathOf(client.nextFootage('gate', { stream: 'main', after: 'soon' }))).toEqual([
    'after',
  ]);
  expect(
    await pathOf(
      client.previousFootage('gate', { stream: 'main', before: '1999-12-31T00:00:00Z' }),
    ),
  ).toEqual(['before']);
  expect(await pathOf(client.nextFootage('gate', { stream: 'main', after, count: 0 }))).toEqual([
    'count',
  ]);
  expect(await pathOf(client.nextFootage('gate', { stream: 'main', after, count: 11 }))).toEqual([
    'count',
  ]);
  await client.nextFootage('gate', { stream: 'main', after, count: 10 });
  expect((await problemOf(client.getFootageExtent('nope'))).type).toBe(PROBLEM_NOT_FOUND);
});

test('settings are validated, and a good change is returned with its source', async () => {
  const { client } = box();

  const bad = await problemOf(client.updateSettings({ values: { 'retention.total_days': 0 } }));
  expect(bad.type).toBe(PROBLEM_VALIDATION);
  expect(bad.errors).toEqual([
    { path: 'retention.total_days', message: 'Must be between 1 and 100000 days.' },
  ]);

  const settings = await client.updateSettings({ values: { 'retention.total_days': 14 } });
  expect(settings.values.find((value) => value.path === 'retention.total_days')).toMatchObject({
    value: 14,
    source: 'global',
  });

  const reset = await client.updateSettings({ inherit: ['retention.total_days'] });
  expect(reset.values.find((value) => value.path === 'retention.total_days')).toMatchObject({
    value: 30,
    source: 'default',
  });
});

const entry = (settings: Settings, path: string) =>
  settings.values.find((value) => value.path === path);

test('a null is a value of an optional setting and a refusal for any other', async () => {
  const { client } = box();

  const refused = await problemOf(
    client.updateSettings({ values: { 'retention.total_days': null } }),
  );
  const unset = await client.updateSettings({ values: { 'retention.max_days': null } });

  expect(refused.type).toBe(PROBLEM_VALIDATION);
  expect(refused.errors?.map((error) => error.path)).toEqual(['retention.total_days']);
  expect(entry(unset, 'retention.max_days')).toMatchObject({ value: null, source: 'global' });
});

test('an optional setting has three states which stay apart', async () => {
  const { client } = box();
  const state = async () => entry(await client.getSettings(), 'retention.max_days');

  expect(await state()).toMatchObject({ value: null, source: 'default' });
  await client.updateSettings({ values: { 'retention.max_days': 7 } });
  expect(await state()).toMatchObject({ value: 7, source: 'global' });
  await client.updateSettings({ values: { 'retention.max_days': null } });
  expect(await state()).toMatchObject({ value: null, source: 'global' });
  await client.updateSettings({ inherit: ['retention.max_days'] });
  expect(await state()).toMatchObject({ value: null, source: 'default' });
});

test('a list setting is replaced as a whole, and the retired Alert list is refused as unknown', async () => {
  const { client } = box();

  await client.updateSettings({ values: { 'camera.prefer.video_codecs': ['H265', 'H264'] } });
  const saved = await client.updateSettings({ values: { 'camera.prefer.video_codecs': ['H264'] } });

  expect(entry(saved, 'camera.prefer.video_codecs')).toMatchObject({
    value: ['H264'],
    source: 'global',
  });
  // `events.counted` became the "Camera alarms" filters; the setting is gone.
  const refused = await problemOf(
    client.updateSettings({ values: { 'events.counted': [{ source: 'server_motion' }] } }),
  );
  expect(refused.errors?.map((error) => error.path)).toEqual(['events.counted']);
});

test('a path cannot be set and inherited in one request, and an unknown path cannot be inherited', async () => {
  const { client } = box();

  const both = await problemOf(
    client.updateSettings({
      values: { 'retention.total_days': 7 },
      inherit: ['retention.total_days', 'nothing.here'],
    }),
  );

  expect(both.type).toBe(PROBLEM_VALIDATION);
  expect(both.errors?.map((error) => error.path)).toEqual(['retention.total_days', 'nothing.here']);
});

test('the revision moves with a change, and a save from an old revision is refused whole', async () => {
  const { client } = box();
  const first = await client.getSettings();

  const changed = await client.updateSettings({
    values: { 'retention.total_days': 14 },
    revision: first.revision,
  });
  const same = await client.updateSettings({ values: { 'retention.total_days': 14 } });
  const stale = await problemOf(
    client.updateSettings({ values: { 'retention.total_days': 21 }, revision: first.revision }),
  );

  expect(changed.revision).toBeGreaterThan(first.revision);
  expect(same.revision).toBe(changed.revision);
  expect(stale.type).toBe(PROBLEM_SETTINGS_CHANGED);
  expect(entry(await client.getSettings(), 'retention.total_days')?.value).toBe(14);
});

test('a layer with unreadable parts is not saved over unless the caller says so', async () => {
  const { plane, client } = box();
  plane.corruptSettings();

  const refused = await problemOf(
    client.updateSettings({ values: { 'retention.total_days': 14 } }),
  );
  const forced = await client.updateSettings({
    values: { 'retention.total_days': 14 },
    discardUnreadable: true,
  });
  const later = await client.updateSettings({ values: { 'retention.total_days': 15 } });

  expect(refused.type).toBe(PROBLEM_SETTINGS_UNREADABLE);
  expect(entry(forced, 'retention.total_days')?.value).toBe(14);
  expect(entry(later, 'retention.total_days')?.value).toBe(15);
});

test('a refusal never repeats what was submitted', async () => {
  const { client } = box();
  const submitted = 'hunter2-not-a-number';

  const refused = await problemOf(
    client.updateSettings({
      values: { 'retention.total_days': submitted, 'other.path': submitted },
    }),
  );

  expect(JSON.stringify(refused)).not.toContain(submitted);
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

test('each scope lists only what may be set there, and a camera inherits until it overrides', async () => {
  const { client } = box();

  const global = await client.getSettings();
  const camera = await client.getCameraSettings('gate');
  const paths = (settings: Settings) => settings.values.map((value) => value.path);

  // The catalog's 114 box-wide settings (with the two session limits, smart search's seven, the detection group with its motion lookback and second look, the plates module's five, the analysis replay's three, the event lead-in, face recognition's six with its global high margin, the version check's three, automatic updates' three, the three weaker-detection settings and autotrack's eight that are not per camera only, the four retention caps, less the decoder the mock does not list, and less the retired `events.counted` and the retired analysis budget's four), then a row per camera event type the server's cameras have sent (`events.record.<source>.<kind>`).
  expect(paths(global).filter((path) => !path.startsWith('events.record.'))).toHaveLength(131);
  expect(paths(global)).not.toContain('events.counted');
  // Face calibration's high margin is box-wide only, as in the server's catalogue.
  expect(paths(global)).toContain('faces.high_margin');
  // The plate formats, an ordered list, are a box's setting a camera can override.
  expect(paths(global)).toContain('plates.formats');
  expect(paths(camera)).toContain('plates.formats');
  // The move mode depends on the camera, so it is a camera's setting only.
  expect(paths(global)).not.toContain('ptz.move_mode');
  expect(paths(camera)).toContain('ptz.move_mode');
  // So do autotrack's move mode and its return point; its other settings are a box's a camera can override.
  for (const path of ['autotrack.move_mode', 'autotrack.return_preset']) {
    expect(paths(global)).not.toContain(path);
    expect(paths(camera)).toContain(path);
  }
  expect(paths(global)).toContain('autotrack.enabled');
  expect(paths(camera)).toContain('autotrack.enabled');
  // So do the shares its click-to-move calibration measures.
  for (const path of ['ptz.view_pan_share', 'ptz.view_tilt_share']) {
    expect(paths(global)).not.toContain(path);
    expect(paths(camera)).toContain(path);
  }
  // The PTZ control, the speed of its buttons and the axis corrections are a box's setting a camera can override.
  for (const path of [
    'ptz.pad',
    'ptz.button_speed',
    'ptz.swap_axes',
    'ptz.invert_pan',
    'ptz.invert_tilt',
  ]) {
    expect(paths(global)).toContain(path);
    expect(paths(camera)).toContain(path);
  }
  expect(paths(global)).toContain('storage.space_limit_percent');
  expect(paths(global)).not.toContain('alerts.disabled_rules');
  expect(paths(camera)).toContain('retention.total_days');
  // The strategy is the box's (one disk, one strategy); the share and the age limit are a camera's too.
  expect(paths(global)).toContain('retention.strategy');
  expect(paths(camera)).not.toContain('retention.strategy');
  expect(paths(camera)).toContain('retention.high_quality_share');
  expect(paths(camera)).toContain('retention.max_days');
  // Certificate trust is global with a per-camera override; how cameras are found is global only.
  expect(paths(camera)).toContain('cameras.tls_trust');
  expect(paths(camera)).not.toContain('discovery.multicast');
  // Live quality has a per-camera override; seamless tiles are global only.
  expect(paths(camera)).toContain('liveview.quality');
  expect(paths(camera)).toContain('liveview.fit');
  expect(paths(camera)).not.toContain('liveview.labels');
  expect(paths(camera)).not.toContain('liveview.dim_when_catching_up');
  expect(paths(camera)).not.toContain('liveview.thumbnails_follow_playback');
  expect(paths(camera)).toContain('cameras.timestamps');
  expect(paths(camera)).not.toContain('liveview.seamless_tiles');
  // The PTZ return-home time is global with a per-camera override.
  expect(paths(camera)).toContain('ptz.return_home_after');
  expect(paths(camera)).not.toContain('storage.space_limit_percent');
  expect(paths(camera)).not.toContain('recording.segment_length');
  // The down delay and the camera clock have a camera override; the rest is global only.
  expect(paths(camera)).toContain('health.stream_down_after');
  // Recording health: the group thresholds are global only.
  expect(paths(camera)).not.toContain('health.group_count');
  expect(paths(camera)).not.toContain('health.group_window');
  expect(paths(camera)).toContain('clock.sync');
  for (const global_only of [
    'network.public_url',
    'logs.audit_days',
    'logs.event_days',
    'sessions.idle_limit',
    'sessions.longest',
    'api.requests_per_minute',
    'api.images_at_once',
    'api.streams_per_token',
    'clock.ntp_server',
    'time.zone',
    'time.clock_format',
    'time.date_format',
  ]) {
    expect(paths(camera)).not.toContain(global_only);
  }

  await client.updateSettings({ values: { 'retention.total_days': 21 } });
  expect(entry(await client.getCameraSettings('gate'), 'retention.total_days')).toMatchObject({
    value: 21,
    source: 'global',
  });
  const own = await client.updateCameraSettings('gate', {
    values: { 'retention.total_days': 7 },
    revision: camera.revision,
  });
  expect(entry(own, 'retention.total_days')).toMatchObject({ value: 7, source: 'camera' });
  expect(own.revision).toBeGreaterThan(camera.revision);
  expect(entry(await client.getCameraSettings('yard'), 'retention.total_days')?.value).toBe(21);
  expect((await client.getSettings()).revision).toBe(global.revision + 1);
});

test('a camera refuses a global-only setting, and an unknown camera is not found', async () => {
  const { client } = box();

  const refused = await problemOf(
    client.updateCameraSettings('gate', { values: { 'storage.space_limit_percent': 50 } }),
  );
  const missing = await problemOf(client.getCameraSettings('nowhere'));
  const missingPatch = await problemOf(client.updateCameraSettings('nowhere', {}));

  expect(refused.errors).toEqual([
    { path: 'storage.space_limit_percent', message: 'This setting cannot be set on a camera.' },
  ]);
  expect([missing.status, missingPatch.status]).toEqual([404, 404]);
});

test('unset for a camera and inherit for a camera are different states', async () => {
  const { client } = box();
  await client.updateSettings({ values: { 'retention.max_days': 60 } });

  const unset = await client.updateCameraSettings('gate', {
    values: { 'retention.max_days': null },
  });
  expect(entry(unset, 'retention.max_days')).toMatchObject({ value: null, source: 'camera' });
  const inherited = await client.updateCameraSettings('gate', {
    inherit: ['retention.max_days'],
  });
  expect(entry(inherited, 'retention.max_days')).toMatchObject({ value: 60, source: 'global' });
});

test('a global change that breaks a camera override names the camera; a camera problem has none', async () => {
  const { client } = box();
  await client.updateCameraSettings('gate', {
    values: { 'retention.tiered': true, 'retention.high_quality_days': 20 },
  });

  const global = await problemOf(client.updateSettings({ values: { 'retention.total_days': 10 } }));
  const own = await problemOf(
    client.updateCameraSettings('yard', {
      values: { 'retention.tiered': true, 'retention.high_quality_days': 40 },
    }),
  );
  const alone = await problemOf(
    client.updateSettings({
      values: { 'retention.tiered': true, 'retention.high_quality_days': 31 },
    }),
  );

  expect(global.errors).toEqual([
    {
      path: 'retention.high_quality_days',
      message: 'The high-quality days must not be more than the total days.',
      cameraId: 'gate',
    },
  ]);
  expect(own.errors?.[0]?.cameraId).toBeNull();
  // The global contradiction is reported once, not again for each camera that inherits it.
  expect(alone.errors?.map((error) => error.cameraId)).toEqual([null]);
});

test('log rules are listed and not changeable', async () => {
  const { client } = box();
  const refused = await problemOf(client.updateSettings({ values: { 'system.log_rules': [] } }));
  expect(refused.errors?.[0]?.path).toBe('system.log_rules');
});

test('a camera layer has its own revision and its own unreadable state', async () => {
  const { plane, client } = box();
  plane.corruptSettings('gate');

  const camera = await client.getCameraSettings('gate');
  expect(camera.unreadable).toBe(true);
  expect((await client.getSettings()).unreadable).toBe(false);
  const refused = await problemOf(
    client.updateCameraSettings('gate', { values: { 'retention.total_days': 9 } }),
  );
  expect(refused.type).toBe(PROBLEM_SETTINGS_UNREADABLE);
  const stale = await problemOf(
    client.updateCameraSettings('gate', {
      values: { 'retention.total_days': 9 },
      revision: camera.revision + 5,
    }),
  );
  expect(stale.type).toBe(PROBLEM_SETTINGS_CHANGED);
});

test('the space limit in the health answer follows the percent and the bytes', async () => {
  const { client } = box();
  expect((await client.getHealth()).storage?.limitBytes).toBe(3.6e12);
  await client.updateSettings({ values: { 'storage.space_limit_percent': 50 } });
  expect((await client.getHealth()).storage?.limitBytes).toBe(2e12);
  await client.updateSettings({ values: { 'storage.space_limit_bytes': 1e12 } });
  expect((await client.getHealth()).storage?.limitBytes).toBe(1e12);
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

test('a rename changes the name and keeps the id; an empty or long name is refused at name', async () => {
  const { client } = box();

  const renamed = await client.renameDevice('gate', { name: 'Front gate' });

  expect(renamed).toMatchObject({ id: 'gate', name: 'Front gate' });
  expect((await client.listDevices()).find((device) => device.id === 'gate')?.name).toBe(
    'Front gate',
  );
  for (const name of ['', '   ', 'x'.repeat(201)]) {
    const refused = await problemOf(client.renameDevice('gate', { name }));
    expect(refused.type).toBe(PROBLEM_VALIDATION);
    expect(refused.errors?.map((entry) => entry.path)).toEqual(['name']);
  }
  expect((await problemOf(client.renameDevice('nobody', { name: 'A' }))).type).toBe(
    PROBLEM_NOT_FOUND,
  );
});

test('a camera that needs its login is given it again, and the alert goes', async () => {
  const { plane, client } = box();
  plane.raiseCameraAlert('workshop', 'camera-needs-login');

  const before = await client.getHealth();
  expect(before.status).toBe('error');
  expect(before.alerts).toEqual([
    expect.objectContaining({ kind: 'camera-needs-login', cameraId: 'workshop' }),
  ]);

  await client.replaceDeviceLogin('workshop', {
    username: 'viewer',
    password: 'made-up-1',
    mainAddress: 'rtsp://192.0.2.10:554/main',
    subAddress: 'rtsp://192.0.2.10/sub',
  });

  expect((await client.getHealth()).alerts).toEqual([]);
  expect((await client.getHealth()).status).toBe('ok');
});

test('a login with bad addresses or a password without a user name is refused field by field, without the values', async () => {
  const { client } = box();
  const secret = 'made-up-secret';

  const refused = await problemOf(
    client.replaceDeviceLogin('gate', {
      username: '',
      password: secret,
      mainAddress: `rtsp://viewer:${secret}@192.0.2.10/main`,
      subAddress: 'http://192.0.2.10/sub',
    }),
  );

  expect(refused.type).toBe(PROBLEM_VALIDATION);
  expect(refused.errors?.map((entry) => entry.path)).toEqual([
    'mainAddress',
    'subAddress',
    'username',
  ]);
  expect(JSON.stringify(refused)).not.toContain(secret);
  expect(
    (
      await problemOf(
        client.replaceDeviceLogin('gate', {
          username: '',
          password: '',
          mainAddress: '',
          subAddress: null,
        }),
      )
    ).errors?.map((entry) => entry.path),
  ).toEqual(['mainAddress']);
  expect(
    (
      await problemOf(
        client.replaceDeviceLogin('nobody', {
          username: '',
          password: '',
          mainAddress: 'rtsp://192.0.2.10/main',
          subAddress: null,
        }),
      )
    ).type,
  ).toBe(PROBLEM_NOT_FOUND);
});

test('camera alerts are kept by camera, a refusal is an error, and a removed camera takes its alerts', async () => {
  const { plane, client } = box();
  plane.raiseCameraAlert('cellar', 'camera-refused', 'The recorder refused version 7: no codec.');
  plane.raiseCameraAlert('gate', 'stream-stopped', undefined, 'warning');

  const health = await client.getHealth();
  expect(health.status).toBe('error');
  expect(health.alerts.map((alert) => [alert.kind, alert.cameraId, alert.severity])).toEqual([
    ['camera-refused', 'cellar', 'error'],
    ['stream-stopped', 'gate', 'warning'],
  ]);
  expect(health.alerts[0]?.message).toBe('The recorder refused version 7: no codec.');

  await client.deleteDevice('cellar');
  expect((await client.getHealth()).alerts.map((alert) => alert.cameraId)).toEqual(['gate']);
  expect((await client.getHealth()).status).toBe('warning');

  plane.clearCameraAlerts('gate');
  expect((await client.getHealth()).alerts).toEqual([]);
});

test('a camera added at a documentation-range address fails its test in the way the address says', async () => {
  const { client } = box();
  const add = (sub: string) =>
    client.startManualAdoption({
      name: 'Old cam',
      mainAddress: 'rtsp://192.0.2.80/main',
      subAddress: sub,
      username: '',
      password: '',
    });

  const refused = await add('rtsp://192.0.2.99/sub');
  const refusedTest = await client.testAdoption(refused.id);
  expect(refusedTest.passed).toBe(false);
  expect(refusedTest.storageBytesPerDay).toBeNull();
  expect(refusedTest.streams.map((stream) => stream.connected)).toEqual([true, false]);
  expect(refusedTest.streams[1]?.problem).toBe('The camera refused the login for this stream.');
  expect((await problemOf(client.confirmAdoption(refused.id))).type).toBe(
    PROBLEM_ADOPTION_NOT_TESTED,
  );

  const slow = await client.testAdoption((await add('rtsp://192.0.2.98/sub')).id);
  expect(slow.passed).toBe(true);
  expect(slow.streams.map((stream) => stream.gopSeconds)).toEqual([6, 6]);

  const silent = await client.testAdoption((await add('rtsp://192.0.2.97/sub')).id);
  expect(silent.passed).toBe(false);
  expect(silent.streams.every((stream) => stream.connected && stream.problem === null)).toBe(true);

  const ordinary = await client.testAdoption((await add('rtsp://192.0.2.81/sub')).id);
  expect(ordinary.passed).toBe(true);
});

test('events only is saved globally and per camera, a camera override beating the global value', async () => {
  const { client } = box();

  await client.updateSettings({ values: { 'recording.mode': 'events_only' } });
  await client.updateCameraSettings('gate', { values: { 'recording.mode': 'always' } });

  expect(entry(await client.getSettings(), 'recording.mode')?.value).toBe('events_only');
  expect(entry(await client.getCameraSettings('gate'), 'recording.mode')?.value).toBe('always');
});

test('a hold window under two minutes is refused', async () => {
  const { client } = box();

  const refused = await problemOf(client.updateSettings({ values: { 'events.hold_window': 119 } }));
  await client.updateSettings({ values: { 'events.hold_window': 120 } });

  expect(refused.errors?.map((error) => error.path)).toEqual(['events.hold_window']);
  expect(entry(await client.getSettings(), 'events.hold_window')?.value).toBe(120);
});

test('every setting the mock lists has a built-in default in the shared copy', async () => {
  const { client } = box();
  for (const value of (await client.getSettings()).values) {
    expect(settingDefault(value.path), value.path).not.toBeUndefined();
    expect(value.value).toEqual(settingDefault(value.path));
  }
});

test('the event kinds the cameras sent are listed on/off, and a camera follows the global value until it has its own', async () => {
  const { client } = box();
  const motion = 'events.record.onvif_profile_t.motion';
  const of = (settings: Settings, path: string) =>
    settings.values.find((value) => value.path === path);

  expect(of(await client.getSettings(), motion)).toMatchObject({
    value: true,
    source: 'default',
    unit: 'on/off',
  });
  await client.updateSettings({ values: { [motion]: false } });
  expect(of(await client.getCameraSettings('gate'), motion)).toMatchObject({
    value: false,
    source: 'global',
  });
  await client.updateCameraSettings('gate', { values: { [motion]: true } });
  expect(of(await client.getCameraSettings('gate'), motion)).toMatchObject({
    value: true,
    source: 'camera',
  });
  await client.updateCameraSettings('gate', { inherit: [motion] });
  expect(of(await client.getCameraSettings('gate'), motion)).toMatchObject({
    value: false,
    source: 'global',
  });
  await expect(
    client.updateSettings({ values: { 'events.record.system.camera_offline': false } }),
  ).rejects.toThrow();
  // A camera's status report the camera sent is always recorded: never listed, and refused.
  const load = 'events.record.onvif_profile_t.vendor.Monitoring/ProcessorUsage';
  expect(of(await client.getCameraSettings('gate'), load)).toBeUndefined();
  expect(of(await client.getSettings(), load)).toBeUndefined();
  await expect(client.updateSettings({ values: { [load]: false } })).rejects.toThrow();
});

test('the health, network, log and time settings keep the server levels and refuse what the server refuses', async () => {
  const { client } = box();
  const paths = (await client.getSettings()).values.map((value) => value.path);
  expect(paths).toEqual(
    expect.arrayContaining([
      'health.stream_down_after',
      'network.public_url',
      'logs.audit_days',
      'logs.event_days',
      'clock.sync',
      'clock.ntp_server',
      'time.zone',
      'time.clock_format',
      'time.date_format',
    ]),
  );

  for (const [path, value] of [
    ['health.stream_down_after', 9],
    ['logs.audit_days', 29],
    ['logs.event_days', 6],
    ['sessions.idle_limit', 3599],
    ['sessions.longest', 31_536_001],
    ['api.requests_per_minute', 9],
    ['api.images_at_once', 9],
    ['api.streams_per_token', 33],
    ['network.public_url', 'http://x.example'],
    ['network.public_url', 'https://user:pw@x.example'],
    ['clock.ntp_server', 'x.example:123'],
    ['time.zone', 'Mars/Base'],
    ['clock.sync', 'auto'],
  ] as const) {
    const bad = await problemOf(client.updateSettings({ values: { [path]: value } }));
    expect(bad.errors?.map((error) => error.path)).toEqual([path]);
    expect(JSON.stringify(bad.errors)).not.toContain('pw');
  }

  const saved = await client.updateSettings({
    values: { 'network.public_url': 'https://nvr.example/' },
  });
  expect(entry(saved, 'network.public_url')?.value).toBe('https://nvr.example');
});

test("the mock box starts with the settings it is given, a module's samples among them", async () => {
  const samples = sampleSettingsOf(['plates']);
  expect(Object.keys(samples)).not.toHaveLength(0);
  const settings = { ...samples, 'playback.event_lead_in': 7 };
  const { fetch } = createMockControlPlane(NOW, { settings });
  const { values } = await createApiClient({ fetch }).getSettings();
  // Each as it was given: one the box refuses would leave all of them out.
  for (const [path, value] of Object.entries(settings)) {
    expect(values.find((one) => one.path === path)?.value).toEqual(value);
  }
});

test('a module that is not asked for gives no samples', () => {
  expect(sampleSettingsOf([])).toEqual({});
});
