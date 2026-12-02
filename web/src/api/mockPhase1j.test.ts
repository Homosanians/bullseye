import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { createMockControlPlane } from './mock';
import { createMockPhase1j } from './mockPhase1j';
import {
  PROBLEM_FORBIDDEN,
  PROBLEM_LIVE_VIEW_CHANGED,
  PROBLEM_NOT_FOUND,
  PROBLEM_VALIDATION,
  type LiveView,
  type SaveLiveViewRequest,
} from './types';

const NOW = Date.parse('2026-10-24T12:00:00Z');
const CYCLE = { on: false, seconds: 10 };

function box(options: { as?: 'live' } = {}) {
  const plane = createMockControlPlane(NOW, options);
  return createApiClient({ fetch: plane.fetch });
}

async function problemOf(call: Promise<unknown>) {
  const error: unknown = await call.then(
    () => null,
    (reason: unknown) => reason,
  );
  if (!(error instanceof ApiError)) throw new Error('expected an ApiError');
  return error;
}

const saveOf = (
  view: LiveView,
  change: Partial<SaveLiveViewRequest> = {},
): SaveLiveViewRequest => ({
  name: view.name,
  shared: view.shared,
  layout: view.layout,
  slots: view.slots,
  cycle: view.cycle,
  revision: view.revision,
  ...change,
});

const NEW_VIEW: SaveLiveViewRequest = {
  name: 'Mine',
  shared: false,
  layout: { kind: 'fixed', preset: '2x1', pages: 1 },
  slots: ['yard', null],
  cycle: CYCLE,
};

test('the admin has two private views and the shared Outside, and the order starts yard then gate', async () => {
  const { views, order } = await box().listLiveViews();

  expect(views.map((view) => [view.name, view.shared, view.mine, view.mayEdit])).toEqual([
    ['Front', false, true, true],
    ['Rotate', false, true, true],
    ['Outside', true, false, true],
  ]);
  const front = views[0];
  expect(front?.layout).toEqual({ kind: 'fixed', preset: '2x2', pages: 1 });
  expect(front?.slots).toEqual(['gate', null, 'yard', null]);
  expect(views[1]).toMatchObject({ layout: { kind: 'auto' }, cycle: { on: true, seconds: 5 } });
  const outside = views[2];
  expect(outside?.layout).toEqual({ kind: 'fixed', preset: '1+5', pages: 2 });
  expect(outside?.slots[0]).toBe('gantry');
  expect(outside?.slots[1]).toBe('gate');
  expect(outside?.slots[7]).toBe('yard');
  expect(outside?.slots.filter((slot) => slot !== null)).toHaveLength(3);
  expect(order.slice(0, 3)).toEqual(['yard', 'gate', 'hall']);
  expect(new Set(order).size).toBe(order.length);
});

test('the mock gives a live only user empty slots where the shared view holds cameras outside their scope', async () => {
  const { views, order } = await box({ as: 'live' }).listLiveViews();

  expect(views.map((view) => view.name)).toEqual(['Outside']);
  const outside = views[0];
  expect(outside?.slots).toHaveLength(12);
  expect(outside?.slots.filter((slot) => slot !== null)).toEqual(['gate']);
  expect(outside?.slots[1]).toBe('gate');
  expect(outside?.slots[0]).toBeNull();
  expect(outside).toMatchObject({ mine: false, mayEdit: false, ownerName: 'Admin' });
  expect(order).toEqual(['gate']);
});

test('the mock gives a user who may watch every camera the shared view whole', () => {
  const plane = createMockPhase1jFor('ann');
  const outside = plane.list().views.find((view) => view.name === 'Outside');

  expect(outside?.slots[0]).toBe('gantry');
  expect(outside?.slots[7]).toBe('yard');
  expect(plane.list().views.map((view) => view.name)).toEqual(['Hall and porch', 'Outside']);
});

test('the mock refuses a shared view from a user who is not an admin', async () => {
  const client = box({ as: 'live' });

  const created = await problemOf(
    client.createLiveView({ ...NEW_VIEW, shared: true, slots: ['gate', null] }),
  );
  expect(created.problem.type).toBe(PROBLEM_FORBIDDEN);

  const { views } = await client.listLiveViews();
  const outside = views[0];
  if (!outside) throw new Error('no view');
  expect((await problemOf(client.saveLiveView(outside.id, saveOf(outside)))).problem.type).toBe(
    PROBLEM_FORBIDDEN,
  );
  expect((await problemOf(client.deleteLiveView(outside.id))).problem.type).toBe(PROBLEM_FORBIDDEN);

  // A private view of their own is fine, and sharing it is not.
  const own = await client.createLiveView({ ...NEW_VIEW, slots: ['gate', null] });
  expect(own).toMatchObject({ shared: false, mine: true, mayEdit: true });
  const sharing = await problemOf(client.saveLiveView(own.id, saveOf(own, { shared: true })));
  expect(sharing.problem.type).toBe(PROBLEM_FORBIDDEN);
});

test('the mock refuses a stale revision with live view changed and keeps the stored view', async () => {
  const client = box();
  const { views } = await client.listLiveViews();
  const front = views[0];
  if (!front) throw new Error('no view');

  const saved = await client.saveLiveView(front.id, saveOf(front, { name: 'Front door' }));
  expect(saved.revision).toBe(front.revision + 1);

  const stale = await problemOf(client.saveLiveView(front.id, saveOf(front, { name: 'Lost' })));
  expect(stale.problem.type).toBe(PROBLEM_LIVE_VIEW_CHANGED);
  expect(stale.problem.status).toBe(409);
  const after = (await client.listLiveViews()).views.find((view) => view.id === front.id);
  expect(after).toMatchObject({ name: 'Front door', revision: saved.revision });
});

test('the mock answers a hidden camera in a save exactly as an unknown camera', async () => {
  const client = box({ as: 'live' });
  const hidden = await problemOf(client.createLiveView({ ...NEW_VIEW, slots: ['yard', null] }));
  const unknown = await problemOf(client.createLiveView({ ...NEW_VIEW, slots: ['nowhere', null] }));

  expect(hidden.problem.type).toBe(PROBLEM_VALIDATION);
  expect(hidden.problem.status).toBe(422);
  expect(hidden.problem.errors).toEqual([{ path: 'slots[0]', message: 'No such camera.' }]);
  expect(hidden.problem).toEqual(unknown.problem);
});

test('the mock order leaves out cameras the user may not watch and keeps the rest in the saved order', async () => {
  const client = box();
  const saved = await client.saveLiveOrder(['porch', 'nowhere', 'gate']);
  expect(saved).toEqual({ order: ['porch', 'gate'] });
  expect((await client.listLiveViews()).order.slice(0, 3)).toEqual(['porch', 'gate', 'yard']);

  const duplicate = await problemOf(client.saveLiveOrder(['gate', 'gate']));
  expect(duplicate.problem.errors).toEqual([
    { path: 'order[1]', message: 'This camera is already in the list.' },
  ]);

  const ben = box({ as: 'live' });
  expect(await ben.saveLiveOrder(['yard', 'gate'])).toEqual({ order: ['gate'] });
});

test('the mock checks a fixed view for its slot count, a duplicate camera and the name', async () => {
  const client = box();
  const wrongCount = await problemOf(
    client.createLiveView({ ...NEW_VIEW, slots: ['yard', null, null] }),
  );
  expect(wrongCount.problem.errors).toEqual([
    { path: 'slots', message: 'Must have 2 slots for this preset and these pages.' },
  ]);
  const twice = await problemOf(client.createLiveView({ ...NEW_VIEW, slots: ['yard', 'yard'] }));
  expect(twice.problem.errors).toEqual([
    { path: 'slots[1]', message: 'This camera is already in the view.' },
  ]);
  const taken = await problemOf(client.createLiveView({ ...NEW_VIEW, name: 'front' }));
  expect(taken.problem.errors).toEqual([
    { path: 'name', message: 'You already have a view of this name.' },
  ]);
  const empty = await problemOf(client.createLiveView({ ...NEW_VIEW, name: '  ' }));
  expect(empty.problem.errors).toEqual([{ path: 'name', message: 'Must be 1 to 60 characters.' }]);
  const auto = await problemOf(
    client.createLiveView({ ...NEW_VIEW, layout: { kind: 'auto' }, slots: ['yard', null] }),
  );
  expect(auto.problem.errors).toEqual([
    { path: 'slots', message: 'An automatic view has no empty slots.' },
  ]);
});

test('a duplicate is a private copy, and a view that is not readable is not found', async () => {
  const client = box();
  const { views } = await client.listLiveViews();
  const outside = views.find((view) => view.shared);
  if (!outside) throw new Error('no shared view');

  const copy = await client.duplicateLiveView(outside.id);
  expect(copy).toMatchObject({ name: 'Outside (copy)', shared: false, mine: true, revision: 1 });
  expect(copy.slots).toEqual(outside.slots);

  expect((await problemOf(client.duplicateLiveView('0'.repeat(32)))).problem.type).toBe(
    PROBLEM_NOT_FOUND,
  );
  await client.deleteLiveView(copy.id);
  expect((await problemOf(client.deleteLiveView(copy.id))).problem.type).toBe(PROBLEM_NOT_FOUND);
});

test('an admin who stops sharing a view makes it their own private view', async () => {
  const client = box();
  const outside = (await client.listLiveViews()).views.find((view) => view.shared);
  if (!outside) throw new Error('no shared view');

  const made = await client.saveLiveView(outside.id, saveOf(outside, { shared: false }));

  expect(made).toMatchObject({ shared: false, mine: true, ownerName: null });
});

/** The live views mock on its own, with a made-up signed-in user, for the user the box cannot sign in as. */
function createMockPhase1jFor(userId: 'ann') {
  const cameras = ['cellar', 'dune', 'gantry', 'gate', 'hall', 'orchard', 'porch', 'yard'];
  const plane = createMockPhase1j({
    now: NOW,
    cameraIds: () => cameras,
    mayWatch: () => true,
    me: () => ({
      id: userId,
      name: 'Ann',
      email: null,
      level: 'viewOnly',
      permissions: ['live'],
      isAdmin: false,
      mustChangePassword: false,
    }),
    userName: (id) => (id === 'you' ? 'Admin' : id === 'ann' ? 'Ann' : null),
  });
  return {
    list: () => {
      const answer = plane.handlers['GET live-views'](undefined, '', new URLSearchParams());
      if (answer.kind !== 'ok') throw new Error('expected an answer');
      return answer.body;
    },
  };
}
