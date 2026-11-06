import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { MOCK_ADMIN_PASSWORD, createMockControlPlane } from './mock';
import { mockIsCameraStatus } from './mockPhase1b';
import {
  PROBLEM_FORBIDDEN,
  PROBLEM_NOT_FOUND,
  PROBLEM_VALIDATION,
  type CameraScopeModel,
  type Zone,
} from './types';

const NOW = Date.parse('2026-10-24T12:00:00Z');
const ALL: CameraScopeModel = { kind: 'allExcept', cameras: [] };

function box(options: { as?: 'live' } = {}) {
  const plane = createMockControlPlane(NOW, options);
  return { plane, client: createApiClient({ fetch: plane.fetch }) };
}

async function problemOf(call: Promise<unknown>) {
  const error: unknown = await call.then(
    () => null,
    (reason: unknown) => reason,
  );
  if (!(error instanceof ApiError)) throw new Error('expected an ApiError');
  return error;
}

/** Signs in as a second view-only user, Cal, who sees every camera. */
async function signInAsCal(
  plane: ReturnType<typeof box>['plane'],
  client: ReturnType<typeof box>['client'],
) {
  const created = await client.createUser({ name: 'Cal', level: 'viewOnly', viewScope: ALL });
  const token = created.invite?.link.split('/#/invite/')[1] ?? '';
  plane.signOut();
  await client.acceptInvite(token, 'a-long-enough-password');
}

async function backToAdmin(client: ReturnType<typeof box>['client']) {
  await client.signOut();
  await client.signIn({ username: 'admin', password: MOCK_ADMIN_PASSWORD });
}

test('a false alarm keeps the alert in the wrong-detection dataset for its user and the clear empties it', async () => {
  const { client, plane } = box();
  await client.signIn({ username: 'admin', password: MOCK_ADMIN_PASSWORD });
  // Bullseye's own detection: only those are kept in the dataset.
  const row = (await client.getFeed('alerts', {}, { limit: 100 })).items.find(
    (one) => one.reviewItemId !== null && one.source === 'server_analytics',
  );
  if (row === undefined) throw new Error('expected an alert of our detector');
  const before = (await client.getIntelligence()).wrongDetections.count;
  expect(before).toBeGreaterThan(0);

  expect(await client.setFalseAlarm(row.id, true)).toEqual({ reviewed: true, recorded: true });
  expect((await client.getIntelligence()).wrongDetections.count).toBe(before + 1);
  // Another user's feed still has it unreviewed.
  await signInAsCal(plane, client);
  const theirs = (await client.getFeed('alerts', {}, { limit: 100 })).items.find(
    (one) => one.id === row.id,
  );
  expect(theirs?.reviewed).toBe(false);
  await backToAdmin(client);

  await client.setFalseAlarm(row.id, false);
  expect((await client.getIntelligence()).wrongDetections.count).toBe(before);
  await client.setFalseAlarm(row.id, true);
  await client.clearWrongDetections();
  expect((await client.getIntelligence()).wrongDetections).toEqual({ count: 0, bytes: 0 });
});

test('the mock gives a live-only user no way to clear the dataset or read intelligence', async () => {
  const { client } = box({ as: 'live' });

  expect((await problemOf(client.getIntelligence())).problem.type).toBe(PROBLEM_FORBIDDEN);
  expect((await problemOf(client.clearWrongDetections())).problem.type).toBe(PROBLEM_FORBIDDEN);
});

test('the mock intelligence shows a running host with figures per camera', async () => {
  const { client } = box();

  const status = await client.getIntelligence();

  expect(status.running).toBe(true);
  expect(status.device).toBe('openvino-gpu');
  expect(status.cameras.filter((camera) => camera.shedFramesHour === 120)).toHaveLength(1);
  expect(status.cameras.filter((camera) => camera.ptzAway).map((camera) => camera.camera)).toEqual([
    'yard',
  ]);
  expect(status.wrongDetections.count).toBeGreaterThan(0);
});

test('the mock gate has an alert zone and an exclude zone and the yard has none', async () => {
  const { client } = box();

  const gate = await client.getZones('gate');

  expect(gate.map((zone) => [zone.name, zone.kind])).toEqual([
    ['Gate', 'alert'],
    ['Street', 'exclude'],
  ]);
  expect(gate[0]?.labels).toEqual(['person']);
  expect(gate[0]?.schedule).toHaveLength(7);
  expect(await client.getZones('yard')).toEqual([]);
  expect((await problemOf(client.getZones('nope'))).problem.type).toBe(PROBLEM_NOT_FOUND);
});

test('the zone list round trips through put with every field', async () => {
  const { client } = box();
  const zone: Zone = {
    id: 'z-back',
    name: 'Back door',
    kind: 'alert',
    points: [
      { x: 0, y: 0 },
      { x: 1, y: 0 },
      { x: 0.5, y: 1 },
    ],
    labels: ['person', 'animal'],
    schedule: Array.from({ length: 7 }, () => '1'.repeat(24)),
    minBoxHeight: 12.5,
    color: 'status-danger',
  };

  const kept = await client.putZones('yard', [zone]);

  // A new alert zone makes its rule, whose labels and hours it then answers.
  const ruled = { ...zone, ruleId: expect.any(String) as string };
  expect(kept).toEqual([ruled]);
  expect(await client.getZones('yard')).toEqual([ruled]);
  const rule = (await client.listAlertRules()).find((one) => one.id === kept[0]?.ruleId);
  expect(rule).toMatchObject({ name: 'Back door', push: true });
  expect(rule?.conditions.labels.include).toEqual(['person', 'animal']);
  expect(await client.putZones('yard', [])).toEqual([]);
  expect(await client.getZones('yard')).toEqual([]);
  // Removing the zone removes its rule.
  expect((await client.listAlertRules()).some((one) => one.id === rule?.id)).toBe(false);
});

test('the mock refuses a zone list with each fault as a field error', async () => {
  const { client } = box();
  const base: Zone = {
    id: 'a',
    name: 'A',
    kind: 'alert',
    points: [
      { x: 0, y: 0 },
      { x: 1, y: 0 },
      { x: 1, y: 1 },
    ],
    labels: [],
    schedule: null,
    minBoxHeight: null,
    color: 'status-info',
  };
  const paths = async (zones: Zone[]) =>
    (await problemOf(client.putZones('yard', zones))).problem.errors?.map((error) => error.path);

  expect(await paths([{ ...base, points: base.points.slice(0, 2) }])).toEqual(['zones[0].points']);
  expect(await paths([{ ...base, points: [...base.points, { x: 1.5, y: 0 }] }])).toEqual([
    'zones[0].points',
  ]);
  expect(await paths([{ ...base, name: '' }])).toEqual(['zones[0].name']);
  expect(await paths([base, { ...base, id: 'b' }])).toEqual(['zones[1].name']);
  expect(await paths([{ ...base, kind: 'exclude', labels: ['person'] }])).toEqual([
    'zones[0].labels',
  ]);
  expect(await paths([{ ...base, schedule: ['1'] }])).toEqual(['zones[0].schedule']);
  expect(await paths([{ ...base, minBoxHeight: 31 }])).toEqual(['zones[0].minBoxHeight']);
  expect(
    await paths(
      Array.from({ length: 17 }, (_, at) => ({
        ...base,
        id: `z${String(at)}`,
        name: `Z${String(at)}`,
      })),
    ),
  ).toEqual(['zones']);
});

test('the mock lets a live-only user read the gate zones but not change them', async () => {
  const { client } = box({ as: 'live' });

  expect(await client.getZones('gate')).toHaveLength(2);
  expect((await problemOf(client.putZones('gate', []))).problem.type).toBe(PROBLEM_FORBIDDEN);
  expect((await problemOf(client.getZones('yard'))).problem.type).toBe(PROBLEM_FORBIDDEN);
});

test('the mock feed lists alerts with their rule, groups them and pages each row once', async () => {
  const { client } = box();
  await client.signIn({ username: 'admin', password: MOCK_ADMIN_PASSWORD });
  const first = await client.getFeed('alerts', {}, { limit: 100 });
  expect(first.items.length).toBeGreaterThan(0);
  expect(first.items.every((row) => row.show === 'alert' && row.ruleName !== undefined)).toBe(true);
  const total = (first.groups ?? []).reduce((sum, group) => sum + group.count, 0);
  const ids: string[] = [...first.items.map((row) => row.id)];
  let before = first.next;
  while (before !== undefined) {
    const page = await client.getFeed('alerts', {}, { limit: 100, before });
    ids.push(...page.items.map((row) => row.id));
    before = page.next;
  }
  expect(new Set(ids).size).toBe(total);
  expect(ids.length).toBe(total);
  const detections = await client.getFeed('detections');
  expect(
    detections.items.every((row) => row.show === 'detection' && row.ruleId === undefined),
  ).toBe(true);
});

test("the mock feed's All events leave out a camera's status reports, as the server's", async () => {
  const { client } = box();
  await client.signIn({ username: 'admin', password: MOCK_ADMIN_PASSWORD });
  const rows = [];
  let before: string | undefined;
  do {
    const page = await client.getFeed('all', {}, { limit: 100, before });
    rows.push(...page.items);
    before = page.next;
  } while (before !== undefined);
  expect(rows.some((row) => row.source === 'onvif_profile_t')).toBe(true);
  expect(rows.filter((row) => mockIsCameraStatus(row.source, row.kind ?? ''))).toEqual([]);
});

test('the mock marks an alert reviewed and False alarm undoes back to unreviewed', async () => {
  const { client } = box();
  await client.signIn({ username: 'admin', password: MOCK_ADMIN_PASSWORD });
  const before = await client.getUnreviewedCount();
  // A stored item's alert: the demo's camera events are listed too, but only stored alerts are marked.
  const row = (await client.getFeed('alerts', {}, { limit: 100 })).items.find(
    (one) => one.reviewItemId !== null,
  );
  if (row === undefined) throw new Error('expected an alert');

  await client.setAlertReviewed(row.id, true);
  expect((await client.getUnreviewedCount()).count).toBe(before.count - 1);
  await client.setAlertReviewed(row.id, false);
  expect(await client.setFalseAlarm(row.id, true)).toEqual({ reviewed: true, recorded: true });
  expect((await client.getUnreviewedCount()).count).toBe(before.count - 1);
  await client.setFalseAlarm(row.id, false);
  expect((await client.getUnreviewedCount()).count).toBe(before.count);
  expect((await client.getAlertWhy(row.id)).ruleId).toBe(row.ruleId);
});

test('the mock keeps each user their own views, named once whatever the case', async () => {
  const { client } = box();
  await client.signIn({ username: 'admin', password: MOCK_ADMIN_PASSWORD });
  const street = await client.createFeedView({
    name: 'Street',
    filter: { zones: { include: [], leaveOut: [{ name: 'Street', id: null }] } },
  });
  const gate = await client.createFeedView({
    name: 'Gate',
    filter: { cameras: { include: ['gate'], leaveOut: [] } },
  });
  expect((await problemOf(client.createFeedView({ name: 'STREET' }))).problem.type).toBe(
    PROBLEM_VALIDATION,
  );

  const ordered = await client.orderFeedViews([gate.id, street.id]);

  expect(ordered.map((view) => view.name)).toEqual(['Gate', 'Street']);
  await client.deleteFeedView(street.id);
  expect((await client.listFeedViews()).map((view) => view.id)).toEqual([gate.id]);
});
