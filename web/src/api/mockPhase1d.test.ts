import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { MOCK_ADMIN_PASSWORD, createMockControlPlane } from './mock';
import {
  PROBLEM_FORBIDDEN,
  PROBLEM_NOT_FOUND,
  PROBLEM_VALIDATION,
  type CameraScopeModel,
  type ReviewItemModel,
  type Zone,
} from './types';

const NOW = Date.parse('2026-10-24T12:00:00Z');
const DAY = 86_400_000;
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

/** Every item of the feed, 200 at a time. */
async function allItems(client: ReturnType<typeof box>['client']): Promise<ReviewItemModel[]> {
  const items: ReviewItemModel[] = [];
  let before: string | undefined;
  for (let pages = 0; pages < 20; pages++) {
    const page = await client.listReview({ limit: 200, ...(before ? { before } : {}) });
    items.push(...page.items);
    if (page.next === undefined) break;
    before = page.next;
  }
  return items;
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

test('the mock review feed holds 200 items over 7 days and about a fifth are alerts', async () => {
  const { client } = box();

  const items = await allItems(client);

  expect(items).toHaveLength(200);
  const oldest = Date.parse(items.at(-1)?.start ?? '');
  expect(NOW - oldest).toBeLessThanOrEqual(7 * DAY);
  const starts = items.map((item) => Date.parse(item.start));
  expect(starts).toEqual([...starts].sort((a, b) => b - a));
  expect(new Set(items.map((item) => item.id)).size).toBe(200);
  const alerts = items.filter((item) => item.severity === 'alert').length;
  expect(alerts).toBeGreaterThan(20);
  expect(alerts).toBeLessThan(70);
});

test('the mock review page gives a live-only user only front gate items', async () => {
  const { client } = box({ as: 'live' });

  const items = await allItems(client);

  expect(items.length).toBeGreaterThan(0);
  expect(items.every((item) => item.camera === 'gate')).toBe(true);
  const other = (await box().client.listReview({ limit: 200 })).items.find(
    (item) => item.camera !== 'gate',
  );
  expect(other).toBeDefined();
  expect((await problemOf(client.getReviewItem(other?.id ?? ''))).problem.type).toBe(
    PROBLEM_NOT_FOUND,
  );
});

test('the unreviewed feed keeps its place when the last card of a page is marked reviewed', async () => {
  const { client } = box();
  const first = await client.listReview({ reviewed: 'unreviewed', limit: 10 });
  const last = first.items.at(-1);
  expect(first.next).toBe(last?.id);

  await client.setReviewed(last?.id ?? '', true);
  const second = await client.listReview({
    reviewed: 'unreviewed',
    limit: 10,
    before: first.next ?? '',
  });

  expect(second.items).toHaveLength(10);
  expect(second.items[0]?.id).toBe('rev-0011');
});

test('the mock review filters by severity reviewed state and camera', async () => {
  const { client } = box();
  const all = await allItems(client);

  const alerts = (await client.listReview({ filter: 'alerts', limit: 200 })).items;
  const detections = (await client.listReview({ filter: 'detections', limit: 200 })).items;
  const yard = (await client.listReview({ cameras: ['yard', 'gantry'], limit: 200 })).items;

  expect(alerts.every((item) => item.severity === 'alert')).toBe(true);
  expect(detections.every((item) => item.severity === 'detection')).toBe(true);
  expect(alerts.length + detections.length).toBe(all.length);
  expect(yard.length).toBeGreaterThan(0);
  expect(yard.every((item) => ['yard', 'gantry'].includes(item.camera))).toBe(true);
  expect((await problemOf(client.listReview({ limit: 0 }))).problem.type).toBe(PROBLEM_VALIDATION);
});

test('the mock marks an item reviewed for one user and not for another', async () => {
  const { client, plane } = box();
  const first = (await client.listReview({ limit: 3 })).items;
  const [one, two, three] = first.map((item) => item.id);

  await client.setReviewed(one ?? '', true);
  expect(await client.markReviewed([two ?? '', 'rev-nope'])).toEqual({ marked: 1 });
  const mine = await client.listReview({ reviewed: 'unreviewed', limit: 200 });
  expect(mine.items.map((item) => item.id)).not.toContain(one);
  expect(mine.items.map((item) => item.id)).not.toContain(two);
  expect(mine.items.map((item) => item.id)).toContain(three);
  expect((await client.getReviewItem(one ?? '')).item.reviewed).toBe(true);

  await signInAsCal(plane, client);
  expect((await client.getReviewItem(one ?? '')).item.reviewed).toBe(false);
  const theirs = await client.listReview({ reviewed: 'unreviewed', limit: 200 });
  expect(theirs.items.map((item) => item.id)).toContain(one);

  await backToAdmin(client);
  await client.setReviewed(one ?? '', false);
  expect((await client.getReviewItem(one ?? '')).item.reviewed).toBe(false);
});

test('the mock never pools two sources in an item labels', async () => {
  const { client } = box();
  const page = await client.listReview({ limit: 200 });
  let both = 0;

  for (const { id } of page.items) {
    const { item, objects } = await client.getReviewItem(id);
    const counted = new Map<string, number>();
    for (const object of objects) {
      const key = `${object.source}|${object.label}`;
      counted.set(key, (counted.get(key) ?? 0) + 1);
    }
    expect(item.labels.map((entry) => `${entry.source}|${entry.label}`).sort()).toEqual(
      [...counted.keys()].sort(),
    );
    for (const entry of item.labels) {
      expect(entry.count).toBe(counted.get(`${entry.source}|${entry.label}`));
    }
    expect(objects.length).toBeGreaterThanOrEqual(1);
    expect(objects.length).toBeLessThanOrEqual(3);
    if (new Set(objects.map((object) => object.source)).size === 2) both += 1;
  }
  expect(both).toBeGreaterThan(0);
});

test('the mock links objects of two sources and each link is held by both ends', async () => {
  const { client } = box();
  const page = await client.listReview({ limit: 200 });
  let linked = 0;

  for (const { id } of page.items) {
    const { objects } = await client.getReviewItem(id);
    for (const object of objects) {
      for (const link of object.links) {
        const other = objects.find((candidate) => candidate.id === link.objectId);
        expect(other).toBeDefined();
        expect(other?.source).not.toBe(object.source);
        expect(other?.links.map((back) => back.objectId)).toContain(object.id);
        linked += 1;
      }
      expect(object.path.length).toBeGreaterThan(0);
      if (object.source === 'server_analytics') {
        expect(object.model).not.toBeNull();
        expect(object.modelVersion).not.toBeNull();
      } else {
        expect(object.model).toBeNull();
      }
    }
  }
  expect(linked).toBeGreaterThan(0);
});

test('the mock marks an item as a wrong detection for one user and the clear empties it', async () => {
  const { client, plane } = box();
  const [target] = (await client.listReview({ limit: 1 })).items;
  const id = target?.id ?? '';

  await client.setWrongDetection(id, true);
  expect((await client.getReviewItem(id)).item.wrong).toBe(true);
  expect((await client.listReview({ limit: 1 })).items[0]?.wrong).toBe(true);
  const before = (await client.getIntelligence()).wrongDetections.count;

  await signInAsCal(plane, client);
  expect((await client.getReviewItem(id)).item.wrong).toBe(false);
  await backToAdmin(client);

  await client.setWrongDetection(id, false);
  expect((await client.getReviewItem(id)).item.wrong).toBe(false);
  await client.setWrongDetection(id, true);
  await client.clearWrongDetections();
  expect((await client.getReviewItem(id)).item.wrong).toBe(false);
  const status = await client.getIntelligence();
  expect(status.wrongDetections).toEqual({ count: 0, bytes: 0 });
  expect(before).toBeGreaterThan(0);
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

  expect(kept).toEqual([zone]);
  expect(await client.getZones('yard')).toEqual([zone]);
  expect(await client.putZones('yard', [])).toEqual([]);
  expect(await client.getZones('yard')).toEqual([]);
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
