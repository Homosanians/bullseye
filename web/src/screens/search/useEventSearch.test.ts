import { eventReaderOf } from '../../events/liveEvents';
import { act, renderHook, waitFor } from '@testing-library/react';
import { expect, test } from 'vitest';
import type { ApiClient, FeedPageQuery } from '../../api/client';
import type { EventHit, EventSearchQuery, EventSearchResponse } from '../../api/types';
import { FAKE_DETECTIONS } from '../../feed/feedFakeBox';
import { clipWindowOf } from './clipWindow';
import {
  eventMatches,
  hitOfRow,
  mergeTop,
  PAGE_SIZE,
  searchPage,
  useEventSearch,
} from './useEventSearch';
import type { EventSearchState } from './searchAddress';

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

test('a refresh of the top past five hundred keeps every result and the way to the next page', () => {
  const items = Array.from({ length: 500 }, (_, index) => hit(`old-${String(index)}`, index + 10));
  const after = mergeTop(held(items), { items: [hit('new', 1), items[0] as EventHit], next: 'n' });
  expect(after.items).toHaveLength(501);
  expect(after.items[0]?.event.id).toBe('new');
  expect(after.next).toBe('cursor');
});

test('load more goes on past five hundred: each page once, by the cursor, nothing skipped', async () => {
  const PAGES = 12;
  const all = PAGES * PAGE_SIZE;
  const asked: (string | undefined)[] = [];
  const api = {
    searchEvents: (query: EventSearchQuery): Promise<EventSearchResponse> => {
      asked.push(query.before);
      // Numbered newest first; the cursor is the id of the last one given.
      const start = query.before === undefined ? 0 : Number(query.before.slice(2)) + 1;
      const items = Array.from({ length: Math.min(PAGE_SIZE, all - start) }, (_, offset) =>
        hit(`n-${String(start + offset)}`, start + offset + 1),
      );
      const end = start + items.length;
      return Promise.resolve({ items, ...(end < all ? { next: `n-${String(end - 1)}` } : {}) });
    },
  } as unknown as ApiClient;
  const state: EventSearchState = { range: '30d', cameras: [], sources: [], types: [] };
  const { result } = renderHook(() => useEventSearch(eventReaderOf(api), state, 'UTC'));
  await waitFor(() => {
    expect(result.current.items).toHaveLength(PAGE_SIZE);
  });
  for (let page = 2; page <= PAGES; page++) {
    expect(result.current.hasMore).toBe(true);
    act(() => {
      result.current.more();
    });
    expect(result.current.loadingMore).toBe(true);
    await waitFor(() => {
      expect(result.current.items).toHaveLength(page * PAGE_SIZE);
    });
  }
  expect(ids(result.current.items)).toEqual(
    Array.from({ length: all }, (_, index) => `n-${String(index)}`),
  );
  expect(asked).toEqual([
    undefined,
    ...Array.from({ length: PAGES - 1 }, (_, page) => `n-${String((page + 1) * PAGE_SIZE - 1)}`),
  ]);
  expect(result.current.hasMore).toBe(false);
  expect(result.current.loadingMore).toBe(false);
});

test("a feed row (a filter's or Detections') plays in its camera's own pre-roll and post-roll", () => {
  const [detection] = FAKE_DETECTIONS;
  if (detection?.end == null) throw new Error('no detection');
  const row = { ...detection, preRollMs: 2000, postRollMs: 20_000 };
  const end = Date.parse(detection.end);
  const hit = hitOfRow(row);

  expect([hit.preRollMs, hit.postRollMs]).toEqual([2000, 20_000]);
  const clip = clipWindowOf(hit, end + 3_600_000);
  expect([clip.fromMs, clip.toMs]).toEqual([Date.parse(row.start) - 2000, end + 20_000]);
});

test('a row from an older box that sends no rolls keeps the built-in ones', () => {
  const [detection] = FAKE_DETECTIONS;
  if (detection === undefined) throw new Error('no detection');
  const hit = hitOfRow(detection);

  expect('preRollMs' in hit || 'postRollMs' in hit).toBe(false);
});

test('a feed row found on a second look says so in its details', () => {
  const [detection] = FAKE_DETECTIONS;
  if (detection === undefined) throw new Error('no detection');

  expect(hitOfRow({ ...detection, foundLater: true }).details.foundLater).toBe(true);
  expect('foundLater' in hitOfRow(detection).details).toBe(false);
});

test('a new event matches a search with hours only when it is in them', () => {
  const state = {
    range: '24h' as const,
    cameras: [],
    sources: [],
    types: [],
    timeOfDay: { from: '20:00', to: '02:30' },
  };
  const event = (start: string) => ({
    id: 'e',
    source: 'onvif_profile_t',
    kind: 'motion',
    cameraId: 'gate',
    severity: 'info' as const,
    start,
    end: null,
    message: 'Gate: motion',
  });
  const night = Date.parse('2026-10-24T21:00:00Z');
  expect(eventMatches(event('2026-10-24T21:00:00Z'), state, night, 'UTC')).toBe(true);
  const noon = Date.parse('2026-10-24T12:00:00Z');
  expect(eventMatches(event('2026-10-24T12:00:00Z'), state, noon, 'UTC')).toBe(false);
});

test('Alerts and Detections ask the feed for the hours too', async () => {
  const asked: FeedPageQuery[] = [];
  const api = {
    getFeed: (_show: string, _filter: unknown, page: FeedPageQuery) => {
      asked.push(page);
      return Promise.resolve({ items: [] });
    },
  } as unknown as ApiClient;
  await searchPage(
    eventReaderOf(api),
    { show: 'detections' },
    {
      to: '2026-10-24T12:00:00.000Z',
      timeOfDayFrom: '20:00',
      timeOfDayTo: '02:30',
    },
  );
  expect(asked[0]).toMatchObject({ timeOfDayFrom: '20:00', timeOfDayTo: '02:30' });
});

test('an event that arrives while the search changes comes into the new search once it lands', async () => {
  // The server's events: each ask answers what it held when it was asked.
  const stored = [hit('a', 10), hit('b', 20)];
  let land: (() => void) | null = null;
  const api = {
    searchEvents: (query: EventSearchQuery): Promise<EventSearchResponse> => {
      const page = { items: [...stored].sort((x, y) => startOf(y) - startOf(x)) };
      // The new search's first page is asked before the event comes, and lands after it.
      if ((query.sources ?? []).length > 0 && land === null) {
        return new Promise((resolve) => {
          land = () => {
            resolve(page);
          };
        });
      }
      return Promise.resolve(page);
    },
  } as unknown as ApiClient;
  const startOf = (one: EventHit) => Date.parse(one.event.start);
  const first: EventSearchState = { range: '30d', cameras: [], sources: [], types: [] };
  const second: EventSearchState = { ...first, sources: ['onvif_profile_t'] };
  const { result, rerender } = renderHook(
    ({ state }: { state: EventSearchState }) => useEventSearch(eventReaderOf(api), state, 'UTC'),
    { initialProps: { state: first } },
  );
  await waitFor(() => {
    expect(ids(result.current.items)).toEqual(['a', 'b']);
  });
  rerender({ state: second });
  expect(land).not.toBeNull();
  stored.push(hit('new', 1));
  act(() => {
    result.current.refreshTop();
  });
  await act(async () => {
    land?.();
    await Promise.resolve();
  });
  expect(result.current.stale).toBe(false);
  await waitFor(() => {
    expect(ids(result.current.items)).toEqual(['new', 'a', 'b']);
  });
});
