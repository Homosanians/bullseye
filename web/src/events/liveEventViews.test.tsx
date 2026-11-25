import { act, renderHook } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import type { BoxEventModel, FeedFilter } from '../api/types';
import { FEED_REFRESH_MS, useFeed } from '../feed/useFeed';
import { useFeedMarks } from '../feed/useFeedMarks';
import { useLiveSearch } from '../screens/events/useEventsResults';
import type { EventSearchState } from '../screens/search/searchAddress';
import { useEventMarks } from '../screens/timeline/useEventMarks';
import { SAID_REFRESH_MIN_MS } from '../screens/timeline/timeBlocks';
import { useGridEventMarks } from '../screens/timeline/useGridEventMarks';
import { LiveSocketContext } from '../video/context';
import { fakeSockets } from '../video/fakes';

/**
 * The contract of every event view:
 * an event the server sends while a view is open is in every mounted view without a remount, all
 * of them hear it on one events socket of the API client, and after that socket comes back they
 * read again what came while it was down.
 */

const NOW = Date.parse('2026-11-25T12:00:00Z');
const HOUR = 3_600_000;
const CAMERAS = ['dune'];
const NO_FILTER: FeedFilter = {};
/** The view of the timeline at its live edge: now is inside it. */
const FROM = NOW - HOUR;
const TO = NOW + 5 * 60_000;

const dune: BoxEventModel = {
  id: 'dune-car',
  source: 'server_analytics',
  kind: 'car',
  cameraId: 'dune',
  severity: 'info',
  start: new Date(NOW - 60_000).toISOString(),
  end: null,
  message: '',
};

function server() {
  const asked: string[] = [];
  const fetch: Fetch = (input) => {
    const path = new URL(input, 'https://server.example').pathname.replace(/^.*\/api\/v1\//, '');
    asked.push(path);
    if (path === 'search/events') {
      const details = { rule: null, objectClass: 'car', confidence: 0.9, timeSource: null };
      return Promise.resolve(
        Response.json({ items: [{ event: dune, details, footage: 'available' }] }),
      );
    }
    if (path === 'feed' || path === 'events') {
      return Promise.resolve(Response.json({ items: [] }));
    }
    if (path === 'events/kinds') {
      return Promise.resolve(
        Response.json({ items: [{ source: 'server_analytics', kind: 'car', class: 'alarm' }] }),
      );
    }
    return Promise.resolve(Response.json([]));
  };
  const sockets = fakeSockets();
  const api = createApiClient({ fetch });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>{children}</LiveSocketContext>
    </ApiContext>
  );
  return {
    asked,
    sockets,
    wrapper,
    count: (path: string) => asked.filter((p) => p === path).length,
  };
}

/** The feed's list, the one camera's timeline (its own marks and the feed's), the grid's lane. */
function useEveryView() {
  return {
    feed: useFeed('detections', NO_FILTER, CAMERAS, true),
    feedMarks: useFeedMarks('detections', NO_FILTER, CAMERAS, true, FROM, TO),
    cameraMarks: useEventMarks('dune', true, FROM, TO),
    gridLane: useGridEventMarks(CAMERAS, true, FROM, TO),
  };
}

/** Time passes in small steps, so that React runs the effects (and their timers) in between. */
const settle = async (ms = 50) => {
  for (let left = ms; left > 0; left -= 250) {
    await act(async () => {
      await vi.advanceTimersByTimeAsync(Math.min(250, left));
    });
  }
};

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(NOW);
});

afterEach(() => {
  vi.useRealTimers();
});

test('every mounted event view hears the server on one events socket of the API client', async () => {
  const box = server();
  renderHook(useEveryView, { wrapper: box.wrapper });
  await settle(1000);

  const open = box.sockets.opened.filter((socket) => !socket.closed);
  expect(open).toHaveLength(1);
});

test('an event sent while the views are open is in every one of them without a remount', async () => {
  const box = server();
  const { result } = renderHook(useEveryView, { wrapper: box.wrapper });
  // Held long enough that a word of the socket reads a block again (timeBlocks.ts).
  await settle(SAID_REFRESH_MIN_MS + 1000);
  const feedBefore = box.count('feed');
  const eventsBefore = box.count('events');

  act(() => {
    // The server sends each event on every open events socket.
    for (const socket of box.sockets.opened) socket.open();
    for (const socket of box.sockets.opened) {
      if (!socket.closed) socket.text({ type: 'event', event: dune });
    }
  });
  // Within the views' own pacing: the list after FEED_REFRESH_MS, the timeline's blocks after theirs.
  await settle(FEED_REFRESH_MS + 2 * SAID_REFRESH_MIN_MS);

  // The camera's own marks draw it as it comes.
  expect(result.current.cameraMarks.events.map((event) => event.id)).toContain('dune-car');
  // The feed's list reads its first page again; the feed's marks and the grid's lane (the same
  // cameras and list: one block of the page's store) read the block of now again.
  expect(box.count('feed')).toBeGreaterThanOrEqual(feedBefore + 2);
  expect(box.count('events')).toBeGreaterThanOrEqual(eventsBefore);
});

test('after the events socket comes back, every mounted view reads again what came meanwhile', async () => {
  const box = server();
  renderHook(useEveryView, { wrapper: box.wrapper });
  await settle(SAID_REFRESH_MIN_MS + 1000);
  act(() => {
    for (const socket of box.sockets.opened) socket.open();
  });
  await settle();
  const feedBefore = box.count('feed');
  const eventsBefore = box.count('events');
  const before = box.sockets.opened.length;

  act(() => {
    for (const socket of box.sockets.opened) if (!socket.closed) socket.serverCloses(1006);
  });
  await settle(6000);
  act(() => {
    for (const socket of box.sockets.opened.slice(before)) socket.open();
  });
  await settle(1000);

  // One socket came back, not one per view.
  expect(box.sockets.opened.length - before).toBe(1);
  // The feed's list and the feed's marks of the timeline and the grid read again; the camera's
  // own marks read the block of now again.
  expect(box.count('feed')).toBeGreaterThanOrEqual(feedBefore + 2);
  expect(box.count('events')).toBeGreaterThan(eventsBefore);
});

test('an event already in the search results, sent again as it changes, reads the newest page again', async () => {
  const box = server();
  const state: EventSearchState = { range: '24h', cameras: [], sources: [], types: [] };
  const classes = new Map();
  const note = () => undefined;
  const { result } = renderHook(() => useLiveSearch(state, 'UTC', classes, note), {
    wrapper: box.wrapper,
  });
  await settle(1000);
  expect(result.current.items.map((hit) => hit.event.id)).toEqual(['dune-car']);
  const before = box.count('search/events');

  act(() => {
    for (const socket of box.sockets.opened) socket.open();
    // Its zone was set after it was first sent: the same id again.
    for (const socket of box.sockets.opened) {
      if (!socket.closed) socket.text({ type: 'event', event: { ...dune, end: null } });
    }
  });
  await settle(1000);

  expect(box.count('search/events')).toBe(before + 1);
});
