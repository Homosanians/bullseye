import { act, screen, waitFor, within } from '@testing-library/react';
import { render } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { BoxEventModel } from '../../api/types';
import { STILL_AT_HEADER, StillLoader, StillLoaderContext } from '../../search/stills';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { fitGrowth } from '../../search/growFit';
import { TimeScroller } from '../TimeScroller';
import { DETECTION_PAGE } from './useDetections';

vi.mock('../../search/growFit', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../search/growFit')>()),
  fitGrowth: vi.fn(),
}));

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;

/** An IntersectionObserver the test drives: `tell` says whether the watched element is in view. */
class FakeObserver {
  static all = new Set<FakeObserver>();
  element: Element | null = null;
  constructor(private readonly callback: (entries: { isIntersecting: boolean }[]) => void) {}
  observe(element: Element) {
    this.element = element;
    FakeObserver.all.add(this);
  }
  disconnect() {
    FakeObserver.all.delete(this);
  }
  unobserve() {
    // Not used.
  }
  tell(isIntersecting: boolean) {
    this.callback([{ isIntersecting }]);
  }
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.localStorage.clear();
  FakeObserver.all.clear();
  vi.stubGlobal('IntersectionObserver', FakeObserver);
  vi.stubGlobal(
    'URL',
    Object.assign(URL, { createObjectURL: () => 'blob:still', revokeObjectURL: () => undefined }),
  );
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
});

/** `count` events of the gate, one a minute back from now: ids sort as their starts do. */
function day(count: number, kindOf: (index: number) => string = () => 'person'): BoxEventModel[] {
  return Array.from({ length: count }, (_, index) => {
    const start = NOW - (index + 1) * MINUTE;
    return {
      id: `e${String(count - index).padStart(5, '0')}`,
      source: 'onvif_profile_m',
      kind: kindOf(index),
      cameraId: 'gate',
      severity: 'info',
      start: new Date(start).toISOString(),
      end: new Date(start + 30_000).toISOString(),
      message: 'Gate: event',
    };
  });
}

const json = (body: unknown) =>
  new Response(JSON.stringify(body), { headers: { 'content-type': 'application/json' } });

/** `GET events` as the server answers it: by camera and start, newest id first, below `before`. */
function page(events: readonly BoxEventModel[], query: URLSearchParams) {
  const from = query.get('from');
  const to = query.get('to');
  const before = query.get('before');
  const limit = Number(query.get('limit') ?? '100');
  const rows = events
    .filter((event) => {
      const start = Date.parse(event.start);
      return (
        (query.get('camera') === null || event.cameraId === query.get('camera')) &&
        (from === null || start >= Date.parse(from)) &&
        (to === null || start < Date.parse(to)) &&
        (before === null || event.id < before)
      );
    })
    .sort((a, b) => (a.id < b.id ? 1 : -1));
  return { items: rows.slice(0, limit) };
}

function scroller(
  events: BoxEventModel[],
  options: { holdFirstNext?: boolean; failFirst?: boolean } = {},
) {
  let failing = options.failFirst === true;
  let holding = options.holdFirstNext === true;
  const asked: URLSearchParams[] = [];
  const box = createMockControlPlane(NOW);
  const fetch: Fetch = async (input, init) => {
    if (/\/events\?/.test(input)) {
      const query = new URL(input, 'http://x/').searchParams;
      // The list's own asks; the marks of the scale ask for their own pages too.
      if (query.get('limit') === String(DETECTION_PAGE)) asked.push(query);
      if (failing && query.get('limit') === String(DETECTION_PAGE)) {
        failing = false;
        return new Response('{}', { status: 500 });
      }
      if (holding && query.get('before') !== null) {
        // The second page never answers: the tab is closed while it is on its way.
        holding = false;
        return new Promise<Response>(() => undefined);
      }
      return json(page(events, query));
    }
    return box.fetch(input, init);
  };
  const loader = new StillLoader({
    fetch: (url) =>
      Promise.resolve({
        status: 200,
        headers: {
          get: (name: string) =>
            name === STILL_AT_HEADER ? new URL(url, 'http://x/').searchParams.get('at') : null,
        },
        blob: () => Promise.resolve(new Blob(['jpeg'])),
      }),
  });
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={fakeSockets().create}>
        <StillLoaderContext value={loader}>
          <TimeScroller
            deviceId="gate"
            eventMarks
            cameraName="Gate"
            onPlayAt={vi.fn()}
            onLive={vi.fn()}
          />
        </StillLoaderContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  return { asked };
}

async function openDetections() {
  await userEvent.click(await screen.findByRole('tab', { name: 'Detections' }));
}

/** The end of the list comes into view: the latest watcher of it is told so. */
function scrollToEnd() {
  const end = screen.getByTestId('detection-list-end');
  const watcher = [...FakeObserver.all].filter((one) => one.element === end).at(-1);
  if (!watcher) throw new Error('the end of the list is not watched');
  act(() => {
    watcher.tell(true);
  });
}

const rows = () =>
  within(screen.getByRole('list', { name: 'Detections' })).getAllByTestId('detection-row');

test('the Detections tab shows the first page, newest first, of every day: paged by count, never cut per day', async () => {
  const { asked } = scroller(day(120));
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(DETECTION_PAGE);
  });
  const first = asked[0];
  expect(first?.get('camera')).toBe('gate');
  expect(first?.get('before')).toBeNull();
  // No day is asked for: the list runs on across days, a page of events at a time.
  expect(first?.get('from')).toBeNull();
  expect(first?.get('to')).toBeNull();
  expect(first?.get('limit')).toBe(String(DETECTION_PAGE));
  // Newest first: the one a minute ago heads the list.
  expect(rows()[0]).toHaveAccessibleName(/^Person at /);
  expect(screen.queryByText(/No earlier detections/)).toBeNull();
});

test("each row's kind line leads with the kind's glyph, the person a walking figure", async () => {
  scroller(day(2, (index) => (index === 0 ? 'person' : 'vehicle')));
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(2);
  });
  const [person, vehicle] = rows();
  const glyph = person?.querySelector('[data-kind-icon="person"]');
  expect(glyph).not.toBeNull();
  expect(glyph?.querySelector('svg.lucide-kind-person-walking')).not.toBeNull();
  // Before the kind's name, on its line.
  expect(glyph?.nextElementSibling).toHaveTextContent('Person');
  expect(vehicle?.querySelector('[data-kind-icon="vehicle"]')).not.toBeNull();
});

test('scrolling to the end of the list loads the next page below the last one read', async () => {
  const { asked } = scroller(day(120));
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(DETECTION_PAGE);
  });
  scrollToEnd();
  await waitFor(() => {
    expect(rows()).toHaveLength(2 * DETECTION_PAGE);
  });
  // A keyset cursor: the next page continues below the last id of the one before.
  expect(asked[1]?.get('before')).toBe('e00071');
});

test('at the end of the detections the list says so, and asks for nothing more', async () => {
  const { asked } = scroller(day(120));
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(DETECTION_PAGE);
  });
  scrollToEnd();
  await waitFor(() => {
    expect(rows()).toHaveLength(2 * DETECTION_PAGE);
  });
  scrollToEnd();
  await screen.findByText('No earlier detections');
  expect(rows()).toHaveLength(120);
  // Nothing watches the end any more.
  const end = screen.getByTestId('detection-list-end');
  expect([...FakeObserver.all].some((one) => one.element === end)).toBe(false);
  expect(asked).toHaveLength(3);
  expect(screen.queryByText('No detections yet.')).toBeNull();
});

test('a camera without detections says so once it is read', async () => {
  scroller([]);
  await openDetections();
  expect(await screen.findByText('No detections yet.')).toBeInTheDocument();
  expect(screen.queryByTestId('skeleton-group')).toBeNull();
  expect(screen.queryByRole('list', { name: 'Detections' })).toBeNull();
  expect(screen.queryByText(/No earlier detections/)).toBeNull();
});

test('a busy day lists its detections, never with a "too many" note or the empty line', async () => {
  scroller(day(2500));
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(DETECTION_PAGE);
  });
  expect(screen.queryByText(/Too many/)).toBeNull();
  expect(screen.queryByText('No detections yet.')).toBeNull();
});

test('the event filter holds across pages, and a page it hides entirely is followed by the next', async () => {
  // The newest page is all people; vehicles come after.
  scroller(day(70, (index) => (index < DETECTION_PAGE ? 'person' : 'vehicle')));
  await screen.findAllByTestId('event-mark');
  await userEvent.click(screen.getByRole('button', { name: 'Event marks' }));
  const dialog = screen.getByRole('dialog', { name: 'Event marks' });
  const menu = within(dialog).getByRole('group', { name: 'Camera' });
  await userEvent.click(within(menu).getByRole('checkbox', { name: 'Person' }));
  await userEvent.keyboard('{Escape}');
  await openDetections();
  // The first page shows nothing, so its end is in view: the next page comes.
  await waitFor(() => {
    expect(screen.getByTestId('detection-list-end')).toBeInTheDocument();
    expect(
      [...FakeObserver.all].some((one) => one.element === screen.getByTestId('detection-list-end')),
    ).toBe(true);
  });
  scrollToEnd();
  await waitFor(() => {
    expect(rows()).toHaveLength(20);
  });
  for (const row of rows()) expect(row).toHaveAccessibleName(/^Vehicle at /);
  await screen.findByText('No earlier detections');
});

test('closing the tab while a page is on its way and opening it again reads the list afresh', async () => {
  scroller(day(120), { holdFirstNext: true });
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(DETECTION_PAGE);
  });
  scrollToEnd();
  await screen.findByText('Loading more detections…');
  await userEvent.click(screen.getByRole('tab', { name: 'Timeline' }));
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(DETECTION_PAGE);
  });
  expect(screen.queryByText('Loading more detections…')).toBeNull();
  scrollToEnd();
  await waitFor(() => {
    expect(rows()).toHaveLength(2 * DETECTION_PAGE);
  });
  scrollToEnd();
  await screen.findByText('No earlier detections');
});

test('a Load more button loads the next page without scrolling, for a keyboard or a screen reader', async () => {
  const { asked } = scroller(day(120));
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(DETECTION_PAGE);
  });
  await userEvent.click(screen.getByRole('button', { name: 'Load more' }));
  await waitFor(() => {
    expect(rows()).toHaveLength(2 * DETECTION_PAGE);
  });
  expect(asked[1]?.get('before')).toBe('e00071');
  await userEvent.click(screen.getByRole('button', { name: 'Load more' }));
  await screen.findByText('No earlier detections');
  // At the end there is nothing more to load.
  expect(screen.queryByRole('button', { name: 'Load more' })).toBeNull();
});

test('a page that failed says so, and Try again loads it', async () => {
  scroller(day(30), { failFirst: true });
  await openDetections();
  expect(await screen.findByText('Detections could not be loaded.')).toBeInTheDocument();
  expect(screen.queryByText('No detections yet.')).toBeNull();
  await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
  await waitFor(() => {
    expect(rows()).toHaveLength(30);
  });
  expect(screen.queryByText('Detections could not be loaded.')).toBeNull();
  await screen.findByText('No earlier detections');
});

/** Events of the gate at these moments, ids sorting as their starts do. */
function at(...starts: number[]): BoxEventModel[] {
  return [...starts]
    .sort((a, b) => a - b)
    .map((start, index) => ({
      id: `e${String(index + 1).padStart(5, '0')}`,
      source: 'onvif_profile_m',
      kind: 'person',
      cameraId: 'gate',
      severity: 'info',
      start: new Date(start).toISOString(),
      end: new Date(start + 30_000).toISOString(),
      message: 'Gate: event',
    }));
}

const DAY = 24 * 60 * MINUTE;

/** The list's day labels, top to bottom. */
const labels = () => screen.getAllByTestId('detection-day').map((label) => label.textContent);

test("just after midnight yesterday's detections are listed under their day's label", async () => {
  // 00:10, with nothing yet today and three detections last evening.
  const midnight = Date.parse('2026-10-13T00:00:00Z');
  vi.setSystemTime(midnight + 10 * MINUTE);
  scroller(at(midnight - 10 * MINUTE, midnight - 30 * MINUTE, midnight - 90 * MINUTE));
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(3);
  });
  expect(labels()).toEqual(['Yesterday']);
  expect(screen.queryByText(/No detections/)).toBeNull();
});

test('a day label heads each day, newest first, and the list runs on across days', async () => {
  scroller(at(NOW - 5 * MINUTE, NOW - 10 * MINUTE, NOW - DAY, NOW - 2 * DAY - MINUTE));
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(4);
  });
  expect(labels()).toEqual(['Today', 'Yesterday', 'Sun 11 Oct']);
  await screen.findByText('No earlier detections');
});

test('scrolling to the end loads earlier days, a page of events at a time, and ends with the end row', async () => {
  // A hundred and twenty events, an hour apart: five days.
  const { asked } = scroller(
    at(...Array.from({ length: 120 }, (_, index) => NOW - (index + 1) * 60 * MINUTE)),
  );
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(DETECTION_PAGE);
  });
  scrollToEnd();
  await waitFor(() => {
    expect(rows()).toHaveLength(2 * DETECTION_PAGE);
  });
  scrollToEnd();
  await screen.findByText('No earlier detections');
  expect(rows()).toHaveLength(120);
  expect(labels()).toHaveLength(6);
  for (const query of asked) expect(query.get('from')).toBeNull();
});

/** Where the list was scrolled to: the elements `scrollIntoView` was called on. */
function watchScrolls(): Element[] {
  const scrolled: Element[] = [];
  Element.prototype.scrollIntoView = function (this: Element) {
    scrolled.push(this);
  };
  return scrolled;
}

async function pickDay(value: string) {
  await userEvent.click(screen.getByRole('button', { name: /Choose a day/ }));
  const day = document.querySelector<HTMLElement>(`[data-date="${value}"]`);
  if (!day) throw new Error(`no day ${value} in the calendar`);
  await userEvent.click(day);
}

test("the date picker scrolls the list to that day's label, loading the pages before it", async () => {
  const scrolled = watchScrolls();
  // Thirty a day for four days: the 11th is on the second page.
  const starts = [0, 1, 2, 3].flatMap((back) =>
    Array.from({ length: 30 }, (_, index) => NOW - back * DAY - (index + 1) * MINUTE),
  );
  const { asked } = scroller(at(...starts));
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(DETECTION_PAGE);
  });
  await pickDay('2026-10-11');
  await waitFor(() => {
    expect(scrolled.at(-1)).toHaveTextContent('Sun 11 Oct');
  });
  expect(scrolled.at(-1)).toHaveAttribute('data-testid', 'detection-day');
  // The list is not cut to the day: the days around it stay.
  expect(labels()).toEqual(expect.arrayContaining(['Today', 'Yesterday', 'Sun 11 Oct']));
  expect(asked.length).toBeGreaterThanOrEqual(2);
});

test('a picked day without detections says so in its place in the list', async () => {
  const scrolled = watchScrolls();
  scroller(at(NOW - 5 * MINUTE, NOW - 2 * DAY));
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(2);
  });
  await pickDay('2026-10-12');
  const empty = await screen.findByText('No detections yesterday');
  await waitFor(() => {
    expect(scrolled.at(-1)).toBe(empty);
  });
  // Between today and the 11th.
  const items = [
    ...screen
      .getByTestId('detection-list')
      .querySelectorAll('[data-testid="detection-day"], [data-testid="detection-day-empty"]'),
  ].map((one) => one.textContent);
  expect(items).toEqual(['Today', 'No detections yesterday', 'Sun 11 Oct']);
});

test("a row's picture grows by the shared rule: fitted to the list as the pointer comes in", async () => {
  scroller(day(2));
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(2);
  });
  const row = rows()[0] as HTMLElement;
  expect(row).toHaveClass('hoverGrowHost');
  expect(row.closest('li')).toHaveClass('hoverGrowLayer');
  vi.mocked(fitGrowth).mockClear();
  await userEvent.hover(row);
  const picture = vi.mocked(fitGrowth).mock.calls.at(-1)?.[0];
  expect(picture).toHaveClass('hoverGrowPicture');
  expect(row).toContainElement(picture ?? null);
});
