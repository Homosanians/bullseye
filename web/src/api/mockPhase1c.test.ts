import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { createMockControlPlane } from './mock';
import { PROBLEM_MEDIA_UNAVAILABLE, PROBLEM_VALIDATION, type EventHit } from './types';

const NOW = Date.parse('2026-10-24T12:00:00Z');
const DAY = 86_400_000;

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

test('the mock search filters by camera source and type and pages by the last id with no row twice', async () => {
  const client = box();

  const cameras = await client.searchEvents({ cameras: ['yard', 'gantry'], limit: 200 });
  expect(cameras.items.length).toBeGreaterThan(0);
  expect(cameras.items.every((hit) => ['yard', 'gantry'].includes(hit.event.cameraId ?? ''))).toBe(
    true,
  );

  const alarms = await client.searchEvents({ sources: ['onvif_profile_t'], limit: 200 });
  expect(alarms.items.length).toBeGreaterThan(0);
  expect(alarms.items.every((hit) => hit.event.source === 'onvif_profile_t')).toBe(true);

  const people = await client.searchEvents({ types: ['onvif_profile_m.person'], limit: 200 });
  expect(people.items.length).toBeGreaterThan(0);
  expect(
    people.items.every(
      (hit) => hit.event.source === 'onvif_profile_m' && hit.event.kind === 'person',
    ),
  ).toBe(true);

  // Page through everything, 50 at a time.
  const seen: EventHit[] = [];
  let before: string | undefined;
  for (let pages = 0; pages < 100; pages++) {
    const answer = await client.searchEvents({ limit: 50, ...(before ? { before } : {}) });
    seen.push(...answer.items);
    if (answer.next === undefined) break;
    before = answer.next;
  }
  const ids = seen.map((hit) => hit.event.id);
  expect(new Set(ids).size).toBe(ids.length);
  const starts = seen.map((hit) => Date.parse(hit.event.start));
  expect(starts).toEqual([...starts].sort((a, b) => b - a));
  expect(ids.length).toBeGreaterThan(1000);
});

test('the mock answers one event by its id as the search does, and 404 for one not kept or not the user’s', async () => {
  const client = box();
  const [first] = (await client.searchEvents({ cameras: ['yard'], limit: 1 })).items;
  if (first === undefined) throw new Error('no yard event');
  expect(await client.getEventHit(first.event.id)).toEqual(first);
  expect((await problemOf(client.getEventHit('no-such-event'))).status).toBe(404);
  // A live-only user sees the front gate only: a yard event is answered as not kept.
  expect((await problemOf(box({ as: 'live' }).getEventHit(first.event.id))).status).toBe(404);
});

test('the mock answers an alert’s event by its id too, as its push names it', async () => {
  const client = box();
  const row = (await client.getFeed('alerts')).items.find((item) => item.eventId !== null);
  if (row?.eventId == null) throw new Error('no alert row');
  const hit = await client.getEventHit(row.eventId);
  expect(hit.event).toMatchObject({ id: row.eventId, cameraId: row.cameraId, start: row.start });
});

test('the mock search gives a live-only user only front gate events and marks them not allowed', async () => {
  const client = box({ as: 'live' });

  const answer = await client.searchEvents({ limit: 200 });

  expect(answer.items.length).toBeGreaterThan(0);
  // Front gate's own detections only.
  expect(answer.items.every((hit) => hit.event.cameraId === 'gate')).toBe(true);
  expect(answer.items.some((hit) => hit.event.cameraId === 'gate')).toBe(true);
  expect(answer.items.every((hit) => hit.footage === 'not-allowed')).toBe(true);
});

test('the mock search finds detections only, and drops the diagnostics an address names', async () => {
  const client = box();
  const isDiagnostic = (hit: EventHit) =>
    hit.event.source === 'system' || hit.event.kind.startsWith('vendor.Monitoring');

  const all = await client.searchEvents({ limit: 200 });
  const system = await client.searchEvents({ sources: ['system'], limit: 200 });
  const status = await client.searchEvents({
    types: ['system.storage_problem', 'onvif_profile_t.vendor.Monitoring/ProcessorUsage'],
    limit: 200,
  });
  const camera = await client.searchEvents({ sources: ['onvif_profile_t'], limit: 200 });

  expect(all.items.length).toBeGreaterThan(0);
  expect(all.items.some(isDiagnostic)).toBe(false);
  // Only diagnostics asked for: dropped, so it is the default.
  expect(system.total).toEqual(all.total);
  expect(status.total).toEqual(all.total);
  expect(camera.items.some(isDiagnostic)).toBe(false);
});

test('a search finds an event that overlaps the range and not one that ended before it', async () => {
  const client = box();
  const all = (await client.searchEvents({ limit: 200, cameras: ['yard'] })).items;
  const open = all.find((hit) => hit.event.end === null);
  const closed = all.find((hit) => hit.event.end !== null);
  if (!open || !closed) throw new Error('the mock has no open or no closed yard hit');

  // `from` after the open event began: still found, for it has not ended.
  const afterOpen = new Date(Date.parse(open.event.start) + 1000).toISOString();
  const found = await client.searchEvents({ cameras: ['yard'], from: afterOpen, limit: 200 });
  expect(found.items.map((hit) => hit.event.id)).toContain(open.event.id);

  // `from` after the closed event ended: not found.
  const afterClosed = new Date(Date.parse(closed.event.end ?? '') + 1).toISOString();
  const missed = await client.searchEvents({ cameras: ['yard'], from: afterClosed, limit: 200 });
  expect(missed.items.map((hit) => hit.event.id)).not.toContain(closed.event.id);

  // `to` is exclusive: an event that starts at `to` is not found.
  const atTo = await client.searchEvents({
    cameras: ['yard'],
    from: '2026-09-01T00:00:00Z',
    to: closed.event.start,
    limit: 200,
  });
  expect(atTo.items.map((hit) => hit.event.id)).not.toContain(closed.event.id);
});

test('a source and a type together are a union', async () => {
  const client = box();

  const { items } = await client.searchEvents({
    sources: ['onvif_profile_t'],
    types: ['onvif_profile_m.person'],
    limit: 200,
  });

  expect(items.some((hit) => hit.event.source === 'onvif_profile_t')).toBe(true);
  expect(items.some((hit) => hit.event.kind === 'person')).toBe(true);
  expect(
    items.every(
      (hit) =>
        hit.event.source === 'onvif_profile_t' ||
        `${hit.event.source}.${hit.event.kind}` === 'onvif_profile_m.person',
    ),
  ).toBe(true);
});

test('front gate footage days cover seven days', async () => {
  const client = box();

  const { days } = await client.getFootageDays('gate', {
    from: '2026-09-25',
    to: '2026-10-24',
  });

  const withFootage = days.filter((day) => day.streams.some((stream) => stream.recordedMs > 0));
  expect(withFootage).toHaveLength(7);
});

test('the mock count stops at a thousand and says there are more', async () => {
  const client = box();

  const first = await client.searchEvents({ limit: 1 });
  expect(first.total).toEqual({ count: 1000, more: true });

  const narrow = await client.searchEvents({
    cameras: ['yard'],
    types: ['onvif_profile_m.person'],
  });
  expect(narrow.total?.more).toBe(false);
  expect(narrow.total?.count).toBeLessThan(1000);

  const second = await client.searchEvents({ limit: 1, before: first.next ?? '' });
  expect(second.total).toBeUndefined();
});

test('the mock marks old front gate hits expired and the open ones not', async () => {
  const client = box();

  const { items } = await client.searchEvents({ cameras: ['gate'], limit: 200 });

  const weekAgo = NOW - 7 * DAY;
  const old = items.filter((hit) => hit.event.end !== null && Date.parse(hit.event.end) < weekAgo);
  expect(old.length).toBeGreaterThan(0);
  expect(old.every((hit) => hit.footage === 'expired')).toBe(true);
  expect(
    items.filter((hit) => hit.event.end === null).every((hit) => hit.footage !== 'expired'),
  ).toBe(true);
  const shed = await client.searchEvents({ cameras: ['shed'], limit: 20 });
  expect(shed.items.every((hit) => hit.footage === 'unknown')).toBe(true);
});

test('a type without a dot is a 422 on type', async () => {
  const client = box();

  const error = await problemOf(client.searchEvents({ types: ['person'] }));

  expect(error.problem).toMatchObject({ status: 422, type: PROBLEM_VALIDATION });
  expect(error.problem.errors).toEqual([
    {
      path: 'type',
      message: 'Must be a source and a kind, such as onvif_profile_m.person.',
    },
  ]);
});

test('the mock search refuses a limit, a camera and a range the contract refuses', async () => {
  const client = box();

  const limit = await problemOf(client.searchEvents({ limit: 201 }));
  expect(limit.problem.errors?.[0]).toMatchObject({ path: 'limit' });
  const camera = await problemOf(client.searchEvents({ cameras: ['Not A Camera'] }));
  expect(camera.problem.errors?.[0]).toMatchObject({
    path: 'camera',
    message: 'Must be a camera id.',
  });
  const range = await problemOf(
    client.searchEvents({ from: '2026-10-02T00:00:00Z', to: '2026-10-01T00:00:00Z' }),
  );
  expect(range.problem.errors?.[0]).toMatchObject({ path: 'to', message: 'Must be after from.' });
  const none = await client.searchEvents({ cameras: ['no-such-camera'] });
  expect(none.items).toEqual([]);
});

test('the mock footage days of yard show three holes and dropped time on one day', async () => {
  const client = box();

  const { zone, days } = await client.getFootageDays('yard', {
    from: '2026-09-25',
    to: '2026-10-24',
  });

  expect(zone).toBe('UTC');
  expect(days).toHaveLength(30);
  const holey = days.filter((day) => day.streams.some((stream) => stream.holes > 0));
  expect(holey).toHaveLength(1);
  expect(holey[0]?.streams.find((stream) => stream.role === 'main')).toMatchObject({
    holes: 3,
    droppedMs: 120_000,
  });
  expect(days.every((day) => day.streams.length === 2)).toBe(true);
});

test('the mock footage days of gantry miss one day and keep only the sub stream on another', async () => {
  const client = box();

  const { days } = await client.getFootageDays('gantry', { from: '2026-10-20', to: '2026-10-24' });

  const recorded = (date: string, role: 'main' | 'sub') =>
    days.find((day) => day.date === date)?.streams.find((stream) => stream.role === role)
      ?.recordedMs ?? -1;
  expect(recorded('2026-10-21', 'main')).toBe(0);
  expect(recorded('2026-10-21', 'sub')).toBe(0);
  expect(recorded('2026-10-22', 'main')).toBe(0);
  expect(recorded('2026-10-22', 'sub')).toBeGreaterThan(0);
  expect(recorded('2026-10-23', 'main')).toBeGreaterThan(0);
});

test('the mock footage days answer 503 for shed, 404 for no camera and 422 for a long range', async () => {
  const client = box();

  expect(
    (await problemOf(client.getFootageDays('shed', { from: '2026-10-23', to: '2026-10-24' })))
      .problem,
  ).toMatchObject({ status: 503, type: PROBLEM_MEDIA_UNAVAILABLE });
  expect(
    (await problemOf(client.getFootageDays('nowhere', { from: '2026-10-23', to: '2026-10-24' })))
      .problem.status,
  ).toBe(404);
  const long = await problemOf(
    client.getFootageDays('yard', { from: '2026-09-01', to: '2026-10-24' }),
  );
  expect(long.problem).toMatchObject({ status: 422, type: PROBLEM_VALIDATION });
  const bad = await problemOf(
    client.getFootageDays('yard', { from: '2026-13-45', to: '2026-10-24' }),
  );
  expect(bad.problem.errors?.[0]).toMatchObject({ path: 'from' });
});

test('the mock footage days are forbidden to a user who may not play back', async () => {
  const client = box({ as: 'live' });

  const error = await problemOf(
    client.getFootageDays('gate', { from: '2026-10-23', to: '2026-10-24' }),
  );

  expect(error.problem.status).toBe(403);
});
