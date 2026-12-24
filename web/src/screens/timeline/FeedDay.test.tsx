import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { BoxEventModel, FeedRow } from '../../api/types';
import { FAKE_NOW, fakeFeedBox } from '../../feed/feedFakeBox';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { TimeScroller } from '../TimeScroller';

/*
 * The Feed tab follows the day played: paused or playing on another day, the
 * list opens on that day at once, in one ask, and a move to another day asks for that day at once.
 * It never reads every newer page first, and it never heads the list with Today:
 * the newer days are read as the user scrolls up, the rows in view staying put, and a live
 * arrival waits above until the user scrolls up or goes back to live.
 */

const HOUR = 3_600_000;
// FAKE_NOW is Thu 5 Nov 2026, 12:00 UTC.
const SUN_1_NOV = Date.parse('2026-11-01T10:30:30Z');
const TUE_3_NOV = Date.parse('2026-11-03T15:00:00Z');

/** An IntersectionObserver that sees an element only when a test says it came into view. */
const watchers: FakeWatcher[] = [];
class FakeWatcher {
  readonly watched = new Set<Element>();
  constructor(private readonly callback: IntersectionObserverCallback) {
    watchers.push(this);
  }
  observe(element: Element) {
    this.watched.add(element);
  }
  unobserve(element: Element) {
    this.watched.delete(element);
  }
  disconnect() {
    this.watched.clear();
  }
  takeRecords() {
    return [];
  }
  /** The element came into view. */
  sees(element: Element) {
    if (!this.watched.has(element)) return;
    const entry = { isIntersecting: true, target: element } as unknown as IntersectionObserverEntry;
    this.callback([entry], this as unknown as IntersectionObserver);
  }
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(FAKE_NOW);
  window.localStorage.clear();
  // jsdom scrolls nothing: the list's jump to its day is a no-op here.
  Element.prototype.scrollIntoView = vi.fn();
  // jsdom lays nothing out: each row is 100 px tall, so a list is as tall as its rows.
  Object.defineProperty(HTMLElement.prototype, 'scrollHeight', {
    configurable: true,
    get(this: HTMLElement) {
      return this.querySelectorAll('[data-testid="feed-row"]').length * 100;
    },
  });
  watchers.length = 0;
  vi.stubGlobal('IntersectionObserver', FakeWatcher);
  vi.stubGlobal(
    'ResizeObserver',
    class {
      constructor(private readonly callback: () => void) {}
      observe() {
        this.callback();
      }
      unobserve() {}
      disconnect() {}
    },
  );
  Object.defineProperty(HTMLElement.prototype, 'clientHeight', {
    configurable: true,
    get: () => 624,
  });
  Object.defineProperty(HTMLElement.prototype, 'clientWidth', {
    configurable: true,
    get: () => 624,
  });
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  Reflect.deleteProperty(HTMLElement.prototype, 'clientHeight');
  Reflect.deleteProperty(HTMLElement.prototype, 'clientWidth');
  Reflect.deleteProperty(HTMLElement.prototype, 'scrollHeight');
  Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
});

function detection(id: string, startMs: number): FeedRow {
  return {
    id,
    show: 'detection',
    cameraId: 'gate',
    start: new Date(startMs).toISOString(),
    end: new Date(startMs + 12_000).toISOString(),
    eventId: `event-${id}`,
    objectId: `object-${id}`,
    reviewItemId: null,
    source: 'server_analytics',
    kind: null,
    label: 'person',
    score: 0.9,
    zones: [],
  };
}

/** A busy box: 120 detections today, a few on each earlier day; newest first, as the server orders them. */
const ROWS: FeedRow[] = [
  ...Array.from({ length: 120 }, (_, index) =>
    detection(`today-${String(index)}`, FAKE_NOW - (index + 1) * 60_000),
  ),
  detection('tue-1', TUE_3_NOV),
  detection('tue-2', TUE_3_NOV - HOUR),
  detection('sun-1', SUN_1_NOV),
  detection('sun-2', SUN_1_NOV - HOUR),
];

/**
 * The list's reads (pages of 50; the marks ask for 100 and go to the feed's fake), answered as the
 * server does: newest first between `from` and `to`, after the `before` cursor, with `next`.
 */
function busyFeed() {
  const fake = fakeFeedBox();
  const listAsks: URLSearchParams[] = [];
  const rows = [...ROWS];
  const fetch: Fetch = (input, init) => {
    const url = new URL(input, 'https://box.example');
    if (!url.pathname.endsWith('/api/v1/feed') || url.searchParams.get('limit') !== '50')
      return fake.fetch(input, init);
    const query = url.searchParams;
    listAsks.push(query);
    const from = query.get('from');
    const to = query.get('to');
    const before = query.get('before');
    const limit = Number(query.get('limit') ?? 50);
    const kept = rows.filter(
      (row) =>
        (to === null || Date.parse(row.start) <= Date.parse(to)) &&
        (from === null || Date.parse(row.start) >= Date.parse(from)),
    );
    const at = before === null ? -1 : kept.findIndex((row) => row.id === before);
    const rest = kept.slice(at + 1);
    const items = rest.slice(0, limit);
    const next = rest.length > limit ? items.at(-1)?.id : undefined;
    return Promise.resolve(Response.json({ items, ...(next ? { next } : {}) }));
  };
  return {
    fetch:
      (box: Fetch): Fetch =>
      (input, init) =>
        /api\/v1\/(feed|feed-views|alert-rules)(\/|\?|$)/.test(input)
          ? fetch(input, init)
          : box(input, init),
    listAsks,
    /** A new event the server keeps: the newest row. */
    arrives: (row: FeedRow) => {
      rows.unshift(row);
    },
  };
}

function scrollerAt(heldAt: number | null) {
  const feed = busyFeed();
  const box = createMockControlPlane(FAKE_NOW);
  const api = createApiClient({ fetch: feed.fetch(box.fetch) });
  const sockets = fakeSockets();
  const at = (held: number | null) => (
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>
        <TimeScroller
          deviceId="gate"
          cameraName="Gate"
          eventMarks
          heldAt={held}
          onPlayAt={vi.fn()}
          onLive={vi.fn()}
        />
      </LiveSocketContext>
    </ApiContext>
  );
  const view = render(at(heldAt));
  return {
    ...feed,
    sockets,
    moveTo: (held: number | null) => {
      view.rerender(at(held));
    },
  };
}

const headings = () =>
  screen.getAllByTestId('feed-day').map((day) => within(day).getByRole('heading').textContent);

/** A wait for reads made one after another: longer than the default second on a busy machine. */
const SLOW = { timeout: 5000 };

const rowCount = () => screen.queryAllByTestId('feed-row').length;

/**
 * The user scrolls to the top of the list: its top comes into view. Called again until the rows come: a
 * list that starts to watch its top anew (its rows were read again meanwhile) is told by a browser that
 * the top is in view, and the fake one tells nothing by itself.
 */
function scrollToTop() {
  const top = screen.queryByTestId('feed-list-top');
  if (top === null) return;
  screen.getByTestId('feed-list').scrollTop = 0;
  act(() => {
    for (const watcher of [...watchers]) watcher.sees(top);
  });
}

/**
 * Scrolls to the top until every newer row is read. Each time, the rows that were in view stay
 * put: the scroll, at the top when they came, moves down by the height of the rows read above.
 */
async function readToNow() {
  for (let turn = 0; turn < 60 && screen.queryByTestId('feed-list-top') !== null; turn += 1) {
    const had = rowCount();
    await waitFor(() => {
      if (rowCount() <= had) scrollToTop();
      expect(rowCount() > had || screen.queryByTestId('feed-list-top') === null).toBe(true);
    }, SLOW);
    expect(screen.getByTestId('feed-list').scrollTop).toBe((rowCount() - had) * 100);
  }
  expect(screen.queryByTestId('feed-list-top')).toBeNull();
}

async function openOnSunday() {
  const scroller = scrollerAt(SUN_1_NOV);
  await userEvent.click(await screen.findByRole('tab', { name: 'Feed' }));
  await waitFor(() => {
    expect(headings()[0]).toBe('Sun 1 Nov');
  });
  return scroller;
}

test('paused on an earlier day, the feed opens on that day in one ask, never headed by Today', async () => {
  const { listAsks } = await openOnSunday();
  expect(headings()).not.toContain('Today');
  // One read up to the end of that day: no page of the newer days is read to reach it.
  expect(listAsks.at(-1)?.get('to')).toBe('2026-11-02T00:00:00.000Z');
  expect(listAsks.some((query) => query.get('before') !== null)).toBe(false);
});

test('a move to another day asks for that day at once and shows it when it comes', async () => {
  const { listAsks, moveTo } = await openOnSunday();
  moveTo(TUE_3_NOV);
  // At once: no wait on the socket, a timer or a debounce.
  await waitFor(
    () => {
      expect(listAsks.at(-1)?.get('to')).toBe('2026-11-04T00:00:00.000Z');
    },
    { timeout: 300 },
  );
  await waitFor(
    () => {
      expect(headings()[0]).toBe('Tue 3 Nov');
    },
    { timeout: 300 },
  );
  expect(listAsks.some((query) => query.get('before') !== null)).toBe(false);
});

test('back to live, the list starts at now again', async () => {
  const { listAsks, moveTo } = await openOnSunday();
  moveTo(null);
  await waitFor(() => {
    expect(headings()[0]).toBe('Today');
  });
  expect(listAsks.at(-1)?.get('to')).toBeNull();
});

test('on a past day, scrolling to the top reads the newer days, each row once, the rows in view staying put', async () => {
  await openOnSunday();
  expect(rowCount()).toBe(2);
  await readToNow();
  // Every row of the box, once, newest first.
  expect(rowCount()).toBe(ROWS.length);
  const labels = screen
    .getAllByTestId('feed-row')
    .map((row) => within(row).getByRole('button').getAttribute('aria-label'));
  const dupes = labels.filter((one, at) => labels.indexOf(one) !== at);
  expect(dupes).toEqual([]);
  expect(headings()).toEqual(['Today', 'Tue 3 Nov', 'Sun 1 Nov']);
});

test('a live arrival on a past day waits above: the rows in view do not move until the user scrolls up', async () => {
  const { sockets, arrives, listAsks } = await openOnSunday();
  await readToNow();
  const list = screen.getByTestId('feed-list');
  const place = list.scrollTop;
  const asks = listAsks.length;
  const event: BoxEventModel = {
    id: 'just-now',
    source: 'server_analytics',
    kind: 'person',
    cameraId: 'gate',
    severity: 'info',
    start: new Date(FAKE_NOW - 1000).toISOString(),
    end: null,
    message: '',
  };
  arrives(detection('just-now', FAKE_NOW - 1000));
  act(() => {
    for (const socket of sockets.opened) socket.open();
    for (const socket of sockets.opened) if (!socket.closed) socket.text({ type: 'event', event });
  });
  // Newer rows are there to read: the top says so, and nothing is read or moved meanwhile.
  await waitFor(() => {
    expect(screen.queryByTestId('feed-list-top')).not.toBeNull();
  });
  await new Promise((done) => setTimeout(done, 2200));
  expect(listAsks.length).toBe(asks);
  expect(rowCount()).toBe(ROWS.length);
  expect(list.scrollTop).toBe(place);
  // Scrolled up: it comes in above, and the rows in view stay put.
  await waitFor(() => {
    if (rowCount() <= ROWS.length) scrollToTop();
    expect(rowCount()).toBe(ROWS.length + 1);
  }, SLOW);
  expect(list.scrollTop).toBe(100);
});
