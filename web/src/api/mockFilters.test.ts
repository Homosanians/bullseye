import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { MOCK_ADMIN_PASSWORD, createMockControlPlane } from './mock';
import {
  FILTER_ALL_EVENTS_ID,
  FILTER_DETECTIONS_ID,
  PROBLEM_BUILTIN_RULE,
  PROBLEM_FILTER_IN_USE,
  PROBLEM_FORBIDDEN,
  PROBLEM_RULE_EXISTS,
  PROBLEM_RULES_PUBLIC_ONLY,
  PROBLEM_VALIDATION,
  type CameraScopeModel,
} from './types';

const NOW = Date.parse('2026-11-06T12:00:00Z');
const ALL: CameraScopeModel = { kind: 'allExcept', cameras: [] };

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

test('the mock lists the built-ins, its rules as public filters and a view as its owner’s private filter', async () => {
  const { client } = box();
  await client.signIn({ username: 'admin', password: MOCK_ADMIN_PASSWORD });
  const view = await client.createFeedView({
    name: 'Gate cars',
    filter: { cameras: { include: ['gate'], leaveOut: [] } },
  });
  const rules = await client.listAlertRules();

  const { filters } = await client.listFilters();

  expect(filters.slice(0, 2).map((filter) => filter.id)).toEqual([
    FILTER_ALL_EVENTS_ID,
    FILTER_DETECTIONS_ID,
  ]);
  for (const rule of rules)
    expect(filters.find((filter) => filter.id === rule.id)?.visibility).toBe('public');
  expect(filters.find((filter) => filter.id === view.id)?.visibility).toBe('private');
  expect(filters.map((filter) => filter.builtIn)).toContain('system:access_token_expiring');
  expect(await problemOf(client.deleteFilter(FILTER_ALL_EVENTS_ID))).toMatchObject({
    status: 409,
    type: PROBLEM_BUILTIN_RULE,
  });
  expect(await problemOf(client.deleteFilter(view.id))).toMatchObject({
    status: 409,
    type: PROBLEM_FILTER_IN_USE,
  });
});

test('the mock keeps a made filter, raises its revision on a conditions change, and places it', async () => {
  const { client } = box();
  await client.signIn({ username: 'admin', password: MOCK_ADMIN_PASSWORD });

  const made = await client.createFilter({ name: 'Door', visibility: 'public' });
  const renamed = await client.updateFilter(made.id, { name: 'Front door' });
  const changed = await client.updateFilter(made.id, {
    name: 'Front door',
    conditions: { version: 1, all: [{ kind: 'camera', include: ['gate'], leaveOut: [] }] },
  });
  const places = await client.putFilterPlaces({
    places: [{ filterId: made.id, pinned: true }, { filterId: FILTER_ALL_EVENTS_ID }],
  });

  expect([made.revision, renamed.revision, changed.revision]).toEqual([1, 1, 2]);
  expect(places.map((place) => [place.filterId, place.pinned])).toEqual([
    [made.id, true],
    [FILTER_ALL_EVENTS_ID, false],
  ]);
  expect((await client.listFilters()).filters[0]?.id).toBe(made.id);
  expect((await client.previewFilter(made.id)).count).toBeGreaterThanOrEqual(0);
  expect(await client.previewFilterDraft(changed.conditions ?? { version: 1, all: [] })).toEqual(
    await client.previewFilter(made.id),
  );
  expect(
    await problemOf(client.updateFilter(made.id, { name: 'Front door', visibility: 'private' })),
  ).toMatchObject({ status: 422, type: PROBLEM_VALIDATION });
});

test('the mock keeps one subscription per user and filter, and rules are an admin’s one of a kind', async () => {
  const { client, plane } = box();
  await client.signIn({ username: 'admin', password: MOCK_ADMIN_PASSWORD });
  const door = await client.createFilter({ name: 'Door', visibility: 'public' });
  const privateOne = await client.createFilter({ name: 'Private' });
  expect(
    await problemOf(client.addFilterRule(privateOne.id, { kind: 'keep_footage' })),
  ).toMatchObject({
    status: 409,
    type: PROBLEM_RULES_PUBLIC_ONLY,
  });

  expect(await client.getMyFilterSubscription(door.id)).toBeNull();
  const first = await client.putMyFilterSubscription(door.id, { channels: ['push'] });
  const second = await client.putMyFilterSubscription(door.id, {
    channels: ['push', 'email'],
    level: 'critical',
  });
  expect(second.id).toBe(first.id);
  expect((await client.getMyFilterSubscription(door.id))?.level).toBe('critical');
  await client.addFilterRule(door.id, { kind: 'urgency', params: { level: 'critical' } });
  expect(await problemOf(client.addFilterRule(door.id, { kind: 'urgency' }))).toMatchObject({
    status: 409,
    type: PROBLEM_RULE_EXISTS,
  });
  const [rule] = await client.listFilterRules(door.id);
  if (!rule) throw new Error('expected the rule');
  expect((await client.changeFilterRule(door.id, rule.id, { on: false })).on).toBe(false);
  await client.removeFilterRule(door.id, rule.id);
  expect(await client.listFilterRules(door.id)).toEqual([]);

  // A view-only user makes private filters, never public ones, and reads no rules.
  const created = await client.createUser({ name: 'Cal', level: 'viewOnly', viewScope: ALL });
  const token = created.invite?.link.split('/#/invite/')[1] ?? '';
  plane.signOut();
  await client.acceptInvite(token, 'a-long-enough-password');
  expect(
    await problemOf(client.createFilter({ name: 'Mine', visibility: 'public' })),
  ).toMatchObject({
    status: 403,
    type: PROBLEM_FORBIDDEN,
  });
  await client.createFilter({ name: 'Mine' });
  expect((await client.listFilters()).others).toBeUndefined();
  expect(await problemOf(client.listFilterRules(door.id))).toMatchObject({ status: 403 });
  expect((await client.getNoticeLog()).items).toEqual([]);
});

test('a saved filter may carry a note (F5b, add-only): absent, null or a string, never anything else', async () => {
  const { isSavedFilter } = await import('./shapes');
  const filter = {
    id: 'v-door',
    name: 'Door at the gate',
    visibility: 'private',
    builtIn: null,
    ownerUserId: 'usera',
    createdBy: 'usera',
    conditions: { version: 1, all: [] },
    revision: 1,
    created: '2026-11-06T09:00:00Z',
    updated: '2026-11-06T09:00:00Z',
    hiddenCameras: 0,
  };
  expect(isSavedFilter(filter)).toBe(true);
  expect(isSavedFilter({ ...filter, note: null })).toBe(true);
  expect(
    isSavedFilter({ ...filter, note: 'Rule limit removed: open the Front door filter instead.' }),
  ).toBe(true);
  expect(isSavedFilter({ ...filter, note: 3 })).toBe(false);
});

test('the mock explains an event in a saved filter: each condition re-checked, a stateful one counted at the time', async () => {
  const { client } = box();
  await client.signIn({ username: 'admin', password: MOCK_ADMIN_PASSWORD });
  const made = await client.createFilter({
    name: 'Gate at the door',
    visibility: 'private',
    conditions: {
      version: 1,
      all: [
        { kind: 'camera', include: ['gate'], leaveOut: [] },
        { kind: 'dwell', zones: [{ name: 'Porch' }], seconds: 30 },
      ],
    },
  });
  const { items } = await client.searchEvents({ cameras: ['gate'], limit: 1 });
  const event = items[0]?.event;
  if (event === undefined) throw new Error('expected an event on gate');

  const explain = await client.explainEvent(event.id, made.id);

  expect(explain.filter.id).toBe(made.id);
  expect(explain.conditions.map((line) => line.state)).toEqual(['matched', 'counted_at_the_time']);
  expect((await problemOf(client.explainEvent('no-such-event', made.id))).status).toBe(404);
  expect((await problemOf(client.explainEvent(event.id, 'no-such-filter'))).status).toBe(404);
});

test('the mock keeps a follow rule as the box does: a covered camera that may follow, one filter per camera, the card moving it', async () => {
  const { client } = box();
  await client.signIn({ username: 'admin', password: MOCK_ADMIN_PASSWORD });
  const yardPeople = await client.createFilter({
    name: 'Yard people',
    visibility: 'public',
    conditions: { version: 1, all: [{ kind: 'camera', include: ['yard'], leaveOut: [] }] },
  });
  const gateOnly = await client.createFilter({
    name: 'Gate only',
    visibility: 'public',
    conditions: { version: 1, all: [{ kind: 'camera', include: ['gate'], leaveOut: [] }] },
  });

  // Autotrack off: refused in the camera's own words.
  const off = await problemOf(
    client.addFilterRule(yardPeople.id, { kind: 'ptz_autotrack', params: { camera_id: 'yard' } }),
  );
  expect(off).toMatchObject({ status: 422, type: PROBLEM_VALIDATION });
  expect(off.errors?.[0]?.message).toMatch(/^Autotrack is off for Yard\./);

  await client.updateCameraSettings('yard', {
    values: { 'autotrack.enabled': true, 'detection.enabled': true },
  });
  const leftOut = await problemOf(
    client.addFilterRule(gateOnly.id, { kind: 'ptz_autotrack', params: { camera_id: 'yard' } }),
  );
  expect(leftOut.errors?.[0]?.message).toMatch(/^This filter leaves out Yard/);

  const card = await client.setCameraFollowRule('yard', { filterId: yardPeople.id });
  expect(card).toMatchObject({ filterId: yardPeople.id, filterName: 'Yard people', on: true });
  expect(card.filters.map((choice) => choice.name)).toContain('Yard people');
  expect(card.filters.map((choice) => choice.name)).not.toContain('Gate only');
  expect((await client.listFilterRules(yardPeople.id))[0]).toMatchObject({
    kind: 'ptz_autotrack',
    params: { camera_id: 'yard' },
  });

  // A built-in is never offered and never takes the rule: its rules card is not drawn.
  expect(card.filters.map((choice) => choice.name)).not.toContain('Detections');
  const builtIn = await problemOf(
    client.setCameraFollowRule('yard', { filterId: FILTER_DETECTIONS_ID }),
  );
  expect(builtIn.errors?.[0]?.message).toMatch(/^Detections is built in/);

  // The camera follows by one filter: another through the filter's route is refused; the card moves it.
  const anyone = await client.createFilter({ name: 'Anyone', visibility: 'public' });
  expect(
    await problemOf(
      client.addFilterRule(anyone.id, {
        kind: 'ptz_autotrack',
        params: { camera_id: 'yard' },
      }),
    ),
  ).toMatchObject({ status: 409, type: PROBLEM_RULE_EXISTS });
  await client.setCameraFollowRule('yard', { filterId: anyone.id });
  expect(await client.listFilterRules(yardPeople.id)).toEqual([]);
  expect(await client.listFilterRules(anyone.id)).toHaveLength(1);
  expect((await client.setCameraFollowRule('yard', { filterId: null })).filterId).toBeNull();
  expect(await client.listFilterRules(anyone.id)).toEqual([]);
});

test('the mock keeps Everything as the box does: the camera setting in a filter rule place, never beside one', async () => {
  const { client } = box();
  await client.signIn({ username: 'admin', password: MOCK_ADMIN_PASSWORD });
  const yardPeople = await client.createFilter({
    name: 'Yard people',
    visibility: 'public',
    conditions: { version: 1, all: [{ kind: 'camera', include: ['yard'], leaveOut: [] }] },
  });

  // Autotrack off: refused in the camera's own words, nothing kept.
  const off = await problemOf(
    client.setCameraFollowRule('yard', { filterId: null, everything: true }),
  );
  expect(off.errors?.[0]?.message).toMatch(/^Autotrack is off for Yard\./);
  expect((await client.getCameraFollowRule('yard')).everything).toBe(false);

  await client.updateCameraSettings('yard', {
    values: { 'autotrack.enabled': true, 'detection.enabled': true },
  });
  await client.setCameraFollowRule('yard', { filterId: yardPeople.id });

  // Everything takes the filter's place: the rule goes, the camera's setting is on, and a read says so.
  const everything = await client.setCameraFollowRule('yard', { filterId: null, everything: true });
  expect(everything).toMatchObject({ everything: true, filterId: null, ruleId: null });
  expect(await client.listFilterRules(yardPeople.id)).toEqual([]);
  expect((await client.getCameraFollowRule('yard')).everything).toBe(true);
  const stored = (await client.getCameraSettings('yard')).values.find(
    (value) => value.path === 'autotrack.follow_everything',
  );
  expect(stored).toMatchObject({ value: true, source: 'camera' });

  // A filter's own rules card cannot add a follow of the camera beside it.
  const beside = await problemOf(
    client.addFilterRule(yardPeople.id, { kind: 'ptz_autotrack', params: { camera_id: 'yard' } }),
  );
  expect(beside).toMatchObject({ status: 409, title: 'Yard follows everything' });

  // Both at once is no choice; a filter chosen turns Everything off; so does Off.
  expect(
    (
      await problemOf(
        client.setCameraFollowRule('yard', { filterId: yardPeople.id, everything: true }),
      )
    ).status,
  ).toBe(422);
  const chosen = await client.setCameraFollowRule('yard', { filterId: yardPeople.id });
  expect(chosen).toMatchObject({ everything: false, filterId: yardPeople.id });
  await client.setCameraFollowRule('yard', { filterId: null, everything: true });
  const none = await client.setCameraFollowRule('yard', { filterId: null });
  expect(none).toMatchObject({ everything: false, filterId: null });
  expect(
    (await client.getCameraSettings('yard')).values.find(
      (value) => value.path === 'autotrack.follow_everything',
    )?.source,
  ).not.toBe('camera');
});
