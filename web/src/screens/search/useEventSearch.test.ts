import { expect, test } from 'vitest';
import type { EventHit } from '../../api/types';
import { allCamerasChange, allCamerasState } from './SearchFilters';
import { KEEP_MAX, mergeTop } from './useEventSearch';

const T0 = Date.parse('2026-10-24T12:00:00Z');

function hit(id: string, secondsAgo: number): EventHit {
  return {
    event: {
      id,
      source: 'onvif_profile_t',
      kind: 'motion',
      cameraId: 'gate',
      severity: 'info',
      start: new Date(T0 - secondsAgo * 1000).toISOString(),
      end: null,
      message: 'Gate: motion',
    },
  } as unknown as EventHit;
}

const ids = (items: readonly EventHit[]) => items.map((item) => item.event.id);
const held = (items: EventHit[], next: string | null = 'cursor') => ({
  items,
  next,
  total: { count: items.length, more: false },
  capped: false,
  fresh: new Set<string>(),
});

test('the newest page puts what is new in by its start, keeps the rest and takes the new count', () => {
  const before = held([hit('a', 10), hit('b', 20), hit('c', 30)]);
  const after = mergeTop(before, {
    // A late event, older than the newest one held, goes in at its place, not on top.
    items: [hit('new', 1), hit('a', 10), hit('late', 15)],
    next: 'other',
    total: { count: 5, more: false },
  });
  expect(ids(after.items)).toEqual(['new', 'a', 'late', 'b', 'c']);
  expect([...after.fresh]).toEqual(['new', 'late']);
  expect(after.total).toEqual({ count: 5, more: false });
  // The pages already loaded go on from where they were.
  expect(after.next).toBe('cursor');
});

test('a newest page with nothing new changes only the count', () => {
  const before = held([hit('a', 10), hit('b', 20)]);
  const after = mergeTop(before, { items: [hit('a', 10)], total: { count: 2, more: false } });
  expect(after.items).toBe(before.items);
  expect(after.fresh.size).toBe(0);
});

test('a full newest page that is all new starts the list over, since what lies under it is not known', () => {
  const before = held([hit('a', 100)]);
  const after = mergeTop(before, { items: [hit('x', 1), hit('y', 2)], next: 'y' });
  expect(ids(after.items)).toEqual(['x', 'y']);
  expect(after.next).toBe('y');
});

test('no more than the kept most stay, and the list says it is capped', () => {
  const items = Array.from({ length: KEEP_MAX }, (_, index) =>
    hit(`old-${String(index)}`, index + 10),
  );
  const after = mergeTop(held(items), { items: [hit('new', 1), items[0] as EventHit], next: 'n' });
  expect(after.items).toHaveLength(KEEP_MAX);
  expect(after.items[0]?.event.id).toBe('new');
  expect(after.capped).toBe(true);
  expect(after.next).toBeNull();
});

const cameras = [{ id: 'gate' }, { id: 'yard' }, { id: 'door' }];

test('all cameras is clear with none ticked, mixed with some and ticked with every one', () => {
  expect(allCamerasState(cameras, [])).toBe('none');
  expect(allCamerasState(cameras, ['yard'])).toBe('some');
  expect(allCamerasState(cameras, ['door', 'gate', 'yard'])).toBe('all');
  // A camera the address names that the server does not list does not tick it.
  expect(allCamerasState(cameras, ['ghost'])).toBe('none');
  expect(allCamerasState([], [])).toBe('none');
});

test('a click on all cameras ticks every camera unless all are ticked, which clears them', () => {
  expect(allCamerasChange(cameras, [])).toEqual(['gate', 'yard', 'door']);
  expect(allCamerasChange(cameras, ['yard'])).toEqual(['yard', 'gate', 'door']);
  expect(allCamerasChange(cameras, ['gate', 'yard', 'door'])).toEqual([]);
});
