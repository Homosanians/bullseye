import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { BoxEventModel, CameraCounted } from '../../api/types';
import { EVENT_LEAD_IN_MS, playFromMs } from '../../events/playFrom';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { TimeScroller, type TimeScrollerProps } from '../TimeScroller';
import { gridSearchesOf, gridSearchOf } from './useGridEventMarks';

/*
 * The grid's timeline (the multi-tile scroller) marks the Alerts of its cameras: the event types
 * in each camera's `events.counted`, never plain detections, from one search for all of them.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  Reflect.deleteProperty(HTMLElement.prototype, 'clientHeight');
  Reflect.deleteProperty(HTMLElement.prototype, 'clientWidth');
});

function sized(size: number) {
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
  for (const side of ['clientHeight', 'clientWidth']) {
    Object.defineProperty(HTMLElement.prototype, side, { configurable: true, get: () => size });
  }
}

const json = (body: unknown) =>
  new Response(JSON.stringify(body), {
    status: 200,
    headers: { 'content-type': 'application/json' },
  });

/** Says a message on every events socket the scroller opened (its marks' and its offline bands'). */
function sayAll(sockets: ReturnType<typeof fakeSockets>, message: object) {
  for (const socket of sockets.opened) socket.text(message);
}

function event(id: string, overrides: Partial<BoxEventModel> = {}): BoxEventModel {
  return {
    id,
    source: 'onvif_profile_m',
    kind: 'person',
    cameraId: 'gate',
    severity: 'info',
    start: new Date(NOW - 5 * MINUTE).toISOString(),
    end: null,
    message: 'A person.',
    ...overrides,
  };
}

const hit = (one: BoxEventModel) => ({
  event: one,
  details: { rule: null, objectClass: null, confidence: null, timeSource: null },
  footage: 'available',
});

/** Gate alerts on a person, Yard on every kind of motion source, Drive on nothing. */
const COUNTED: CameraCounted[] = [
  { camera: 'gate', counted: [{ source: 'onvif_profile_m', kind: 'person' }] },
  { camera: 'yard', counted: [{ source: 'onvif_profile_t' }] },
  { camera: 'drive', counted: [] },
];

const NAMES: Record<string, string> = { gate: 'Gate', yard: 'Yard', drive: 'Drive' };

interface Setup {
  found?: BoxEventModel[];
  cameraIds?: string[];
  props?: Partial<TimeScrollerProps>;
  /** The search answers once this settles (a page still on its way). */
  hold?: Promise<void>;
  /** The search's pages in turn, instead of `found` once; `next` links them. */
  pages?: { items: BoxEventModel[]; next?: string }[];
}

function grid({
  found = [],
  cameraIds = ['gate', 'yard', 'drive'],
  props = {},
  hold,
  pages,
}: Setup = {}) {
  sized(624);
  const sockets = fakeSockets();
  const searched: URL[] = [];
  const box = createMockControlPlane(NOW);
  const fetch: Fetch = (input, init) => {
    const url = new URL(input, 'http://box/');
    if (url.pathname.endsWith('/events/counted')) return Promise.resolve(json({ items: COUNTED }));
    if (url.pathname.endsWith('/search/events')) {
      searched.push(url);
      const page = pages?.[searched.length - 1];
      const body = page
        ? { items: page.items.map(hit), ...(page.next ? { next: page.next } : {}) }
        : { items: found.map(hit) };
      return (hold ?? Promise.resolve()).then(() => json(body));
    }
    return box.fetch(input, init);
  };
  const onOpen = vi.fn();
  const view = render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>
        <TimeScroller
          deviceId="all-cameras"
          cameras={cameraIds.map((id) => ({ id, streams: ['main', 'sub'] as const }))}
          gridMarks={{ cameraIds, nameOf: (id) => NAMES[id] ?? id, onOpen }}
          onPlayAt={vi.fn()}
          onLive={vi.fn()}
          {...props}
        />
      </LiveSocketContext>
    </ApiContext>,
  );
  return { ...view, sockets, searched, onOpen };
}

test('The_grid_marks_the_alerts_of_its_cameras_and_not_their_plain_detections', async () => {
  const { searched } = grid({
    found: [
      event('gate-person'),
      // Gate does not alert on a vehicle, nor Drive on anything: a search may still bring them.
      event('gate-vehicle', { kind: 'vehicle', start: new Date(NOW - 20 * MINUTE).toISOString() }),
      event('yard-motion', {
        cameraId: 'yard',
        source: 'onvif_profile_t',
        kind: 'motion',
        start: new Date(NOW - 40 * MINUTE).toISOString(),
      }),
      event('drive-person', {
        cameraId: 'drive',
        start: new Date(NOW - 30 * MINUTE).toISOString(),
      }),
    ],
  });

  const marks = await screen.findAllByTestId('event-mark');
  expect(marks.map((mark) => mark.getAttribute('aria-label'))).toEqual(
    expect.arrayContaining([expect.stringMatching(/Gate/), expect.stringMatching(/Yard/)]),
  );
  expect(marks).toHaveLength(2);
  // One search for each set of cameras that count the same types (Drive counts none): Yard's
  // whole source is never asked of Gate, so Gate's plain detections never fill the cap.
  expect(searched).toHaveLength(2);
  const asks = searched.map((ask) => ({
    cameras: ask.searchParams.getAll('camera'),
    sources: ask.searchParams.getAll('source'),
    types: ask.searchParams.getAll('type'),
  }));
  expect(asks).toEqual([
    { cameras: ['gate'], sources: [], types: ['onvif_profile_m.person'] },
    { cameras: ['yard'], sources: ['onvif_profile_t'], types: [] },
  ]);
});

test('plain detections a wide search brings never use up the cap before the Alerts', async () => {
  const MINUTE_MS = MINUTE;
  // Ten full pages of Gate's vehicles (not an Alert on Gate), then its person.
  const plain = Array.from({ length: 10 }, (_, page) => ({
    items: Array.from({ length: 200 }, (_, row) =>
      event(`vehicle-${String(page)}-${String(row)}`, {
        kind: 'vehicle',
        start: new Date(NOW - 10 * MINUTE_MS).toISOString(),
      }),
    ),
    next: `cursor-${String(page)}`,
  }));
  const { searched } = grid({
    cameraIds: ['gate'],
    pages: [...plain, { items: [event('gate-person')] }],
  });

  const [mark] = await screen.findAllByTestId('event-mark', {}, { timeout: 3000 });
  expect(mark?.getAttribute('aria-label')).toMatch(/^Person/);
  expect(searched).toHaveLength(11);
  expect(screen.queryByTestId('marks-note')).toBeNull();
});

test('Alerts_of_several_cameras_at_one_moment_fold_into_one_count_pill', async () => {
  grid({
    found: [
      event('gate-person'),
      event('yard-motion', { cameraId: 'yard', source: 'onvif_profile_t', kind: 'motion' }),
    ],
  });

  const [mark, ...rest] = await screen.findAllByTestId('event-mark');
  expect(rest).toHaveLength(0);
  expect(mark).toHaveAttribute('data-count', '2');
});

test('A_mark_names_its_camera_and_its_play_opens_that_camera_at_the_event', async () => {
  const user = userEvent.setup();
  const { onOpen } = grid({
    found: [event('yard-motion', { cameraId: 'yard', source: 'onvif_profile_t', kind: 'motion' })],
  });

  // The mark, not its picture beside it (the grid's standing scale always shows its pictures).
  await user.click(await screen.findByTestId('event-mark'));
  const dialog = await screen.findByRole('dialog');
  expect(within(dialog).getByText('Yard', { selector: 'dd' })).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Play from here' }));

  expect(onOpen).toHaveBeenCalledWith('yard', playFromMs(NOW - 5 * MINUTE, EVENT_LEAD_IN_MS));
});

test('An_alert_that_comes_over_the_socket_is_marked_and_a_plain_detection_is_not', async () => {
  const { sockets } = grid();
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(2);
  });
  act(() => {
    sayAll(sockets, { type: 'event', event: event('gate-vehicle', { kind: 'vehicle' }) });
    sayAll(sockets, {
      type: 'event',
      event: event('yard-tamper', { cameraId: 'yard', source: 'onvif_profile_t', kind: 'tamper' }),
    });
  });

  await waitFor(() => {
    expect(screen.getAllByTestId('event-mark')).toHaveLength(1);
  });
  expect(screen.getByTestId('event-mark').getAttribute('aria-label')).toMatch(/Yard/);
});

test('A_camera_left_out_of_the_marks_is_not_searched_nor_marked', async () => {
  const { searched } = grid({ cameraIds: ['gate'], found: [event('gate-person')] });

  await screen.findAllByTestId('event-mark');
  expect(searched[0]?.searchParams.getAll('camera')).toEqual(['gate']);
  expect(searched[0]?.searchParams.getAll('source')).toEqual([]);
});

test('The_grid_with_its_marks_off_asks_for_no_events', async () => {
  const { searched } = grid({ props: { gridMarks: null }, found: [event('gate-person')] });

  await new Promise((resolve) => setTimeout(resolve, 500));
  expect(searched).toHaveLength(0);
  expect(screen.queryAllByTestId('event-mark')).toHaveLength(0);
});

test('The_search_of_the_grid_names_each_type_once_and_none_whose_source_is_asked_for', () => {
  const counted = new Map([
    ['gate', [{ source: 'onvif_profile_m', kind: 'person' }, { source: 'onvif_profile_t' }]],
    [
      'yard',
      [
        { source: 'onvif_profile_m', kind: 'person' },
        { source: 'onvif_profile_t', kind: 'motion' },
      ],
    ],
  ]);

  expect(gridSearchOf(['gate', 'yard'], counted)).toEqual({
    cameras: ['gate', 'yard'],
    sources: ['onvif_profile_t'],
    types: ['onvif_profile_m.person'],
  });
  expect(gridSearchOf(['drive'], counted)).toBeNull();
});

test('a search page on its way does not reopen an Alert the socket has ended', async () => {
  let land: () => void = () => undefined;
  const hold = new Promise<void>((resolve) => {
    land = resolve;
  });
  const open = event('gate-person');
  const { sockets } = grid({ found: [open], hold });
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(2);
  });
  const ended = { ...open, end: new Date(NOW - 4 * MINUTE).toISOString() };
  // The socket's end comes first (once the Alert types are known, it is marked).
  await waitFor(() => {
    act(() => {
      sayAll(sockets, { type: 'event', event: ended });
    });
    expect(screen.getByTestId('event-mark')).toBeInTheDocument();
  });
  expect(screen.getByTestId('event-mark').getAttribute('aria-label')).not.toMatch(/happening now/);
  // Then the page asked before the end lands, with the event still open.
  await act(async () => {
    land();
    await new Promise((resolve) => setTimeout(resolve, 600));
  });
  expect(screen.getByTestId('event-mark').getAttribute('aria-label')).not.toMatch(/happening now/);
});

test('cameras that count the same types share one search', () => {
  const global = [{ source: 'onvif_profile_m' }, { source: 'onvif_profile_t', kind: 'tamper' }];
  const counted = new Map([
    ['gate', global],
    ['yard', [...global].reverse()],
    ['drive', [{ source: 'onvif_profile_t' }]],
  ]);
  expect(gridSearchesOf(['gate', 'yard', 'drive'], counted)).toEqual([
    {
      cameras: ['gate', 'yard'],
      sources: ['onvif_profile_m'],
      types: ['onvif_profile_t.tamper'],
    },
    { cameras: ['drive'], sources: ['onvif_profile_t'], types: [] },
  ]);
});
