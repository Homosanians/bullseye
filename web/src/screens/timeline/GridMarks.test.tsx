import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { BoxEventModel, FeedRow, FeedShow } from '../../api/types';
import { EVENT_LEAD_IN_MS, playFromMs } from '../../events/playFrom';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { TimeScroller, type TimeScrollerProps } from '../TimeScroller';

/*
 * The grid's timeline (the multi-tile scroller) marks the Alerts of its cameras (the
 * matches of the alert rules, from the Alerts feed), or their Detections or All events as View
 * options choose; never by the cameras' counted types.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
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
    Object.defineProperty(HTMLElement.prototype, side, { configurable: true, get: () => 624 });
  }
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  Reflect.deleteProperty(HTMLElement.prototype, 'clientHeight');
  Reflect.deleteProperty(HTMLElement.prototype, 'clientWidth');
});

function row(
  id: string,
  cameraId: string,
  minutesAgo: number,
  extra: Partial<FeedRow> = {},
): FeedRow {
  return {
    id,
    show: 'alert',
    cameraId,
    start: new Date(NOW - minutesAgo * MINUTE).toISOString(),
    end: null,
    eventId: `event-${id}`,
    objectId: `object-${id}`,
    reviewItemId: null,
    source: 'server_analytics',
    kind: null,
    label: 'person',
    score: 0.9,
    zones: [],
    ruleId: 'rule-1',
    ruleName: 'Front door people',
    priority: 'normal',
    ...extra,
  };
}

const NAMES: Record<string, string> = { gate: 'Gate', yard: 'Yard', drive: 'Drive' };

function grid(
  rows: Partial<Record<FeedShow, FeedRow[]>>,
  {
    cameraIds = ['gate', 'yard', 'drive'],
    props = {},
    show,
  }: { cameraIds?: string[]; props?: Partial<TimeScrollerProps>; show?: FeedShow } = {},
) {
  const asked: URLSearchParams[] = [];
  let counted = 0;
  const box = createMockControlPlane(NOW);
  const fetch: Fetch = (input, init) => {
    const url = new URL(input, 'http://box/');
    if (url.pathname.endsWith('/events/counted')) counted += 1;
    if (url.pathname.endsWith('/feed')) {
      asked.push(url.searchParams);
      const kind = (url.searchParams.get('show') ?? 'alerts') as FeedShow;
      const cameras = url.searchParams.getAll('camera');
      // As the box answers: the rows that start in [from, to).
      const from = Date.parse(url.searchParams.get('from') ?? '');
      const to = Date.parse(url.searchParams.get('to') ?? '');
      const items = (rows[kind] ?? []).filter(
        (one) =>
          cameras.includes(one.cameraId ?? '') &&
          !(Date.parse(one.start) < from) &&
          !(Date.parse(one.start) >= to),
      );
      return Promise.resolve(Response.json({ items }));
    }
    return box.fetch(input, init);
  };
  const onOpen = vi.fn();
  const sockets = fakeSockets();
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>
        <TimeScroller
          deviceId="all-cameras"
          cameras={cameraIds.map((id) => ({ id, streams: ['main', 'sub'] as const }))}
          gridMarks={{
            cameraIds,
            nameOf: (id) => NAMES[id] ?? id,
            onOpen,
            ...(show ? { show } : {}),
          }}
          onPlayAt={vi.fn()}
          onLive={vi.fn()}
          {...props}
        />
      </LiveSocketContext>
    </ApiContext>,
  );
  return { asked, onOpen, sockets, counted: () => counted };
}

test('the grid marks from the feed, not from counted types; detections by default', async () => {
  const { asked, counted } = grid({
    alerts: [row('a1', 'drive', 20)],
    detections: [
      row('d1', 'gate', 5, { show: 'detection' }),
      row('d2', 'yard', 40, { show: 'detection' }),
    ],
  });
  const marks = await screen.findAllByTestId('event-mark');
  expect(marks).toHaveLength(2);
  expect(marks.map((mark) => mark.getAttribute('aria-label'))).toEqual(
    expect.arrayContaining([expect.stringMatching(/Gate/), expect.stringMatching(/Yard/)]),
  );
  // One reading of the feed for every camera of the grid, over the time shown.
  const marksAsk = asked.find((one) => one.get('from') !== null);
  expect(marksAsk?.get('show')).toBe('detections');
  expect(marksAsk?.getAll('camera')).toEqual(['gate', 'yard', 'drive']);
  expect(counted()).toBe(0);
});

test('the grid marks detections when view options choose them', async () => {
  grid(
    {
      alerts: [row('a1', 'gate', 5)],
      detections: [
        row('d1', 'drive', 20, { show: 'detection' }),
        row('d2', 'gate', 30, { show: 'detection' }),
      ],
    },
    { show: 'detections' },
  );
  await waitFor(() => {
    expect(screen.getAllByTestId('event-mark')).toHaveLength(2);
  });
});

test('several rules over one event are one mark', async () => {
  grid(
    {
      alerts: [
        row('a1', 'gate', 5),
        row('a2', 'gate', 5, { eventId: 'event-a1', ruleId: 'rule-2' }),
      ],
    },
    { show: 'alerts' },
  );
  await screen.findAllByTestId('event-mark');
  expect(screen.getAllByTestId('event-mark')).toHaveLength(1);
});

test('a mark names its camera and its play opens that camera at the event', async () => {
  const user = userEvent.setup();
  const { onOpen } = grid({ alerts: [row('a1', 'yard', 5)] }, { show: 'alerts' });
  await user.click(await screen.findByTestId('event-mark'));
  const dialog = await screen.findByRole('dialog');
  expect(within(dialog).getByText('Yard', { selector: 'dd' })).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Play from here' }));
  expect(onOpen).toHaveBeenCalledWith('yard', playFromMs(NOW - 5 * MINUTE, EVENT_LEAD_IN_MS));
});

test('the grid with its marks off asks for no feed', async () => {
  const { asked } = grid({ alerts: [row('a1', 'gate', 5)] }, { props: { gridMarks: null } });
  await new Promise((resolve) => setTimeout(resolve, 500));
  expect(asked.filter((one) => one.get('from') !== null)).toHaveLength(0);
  expect(screen.queryAllByTestId('event-mark')).toHaveLength(0);
});

test('an alert said on the socket is marked when it began in the block before the block of now', async () => {
  // The feed is read in whole blocks of time and 12:00 is a block's edge: an alert that began
  // just before it and is said just after it is in the block before the block of now, which is
  // read again too, not only when it has aged.
  const alerts = [row('a1', 'gate', 30)];
  const { sockets } = grid({ alerts }, { show: 'alerts' });
  await waitFor(() => {
    expect(screen.getAllByTestId('event-mark')).toHaveLength(1);
  });
  vi.setSystemTime(NOW + 6_000);
  const late = row('a2', 'yard', 14 / 60);
  alerts.push(late);
  const event: BoxEventModel = {
    id: late.eventId ?? 'event-a2',
    source: 'server_analytics',
    kind: 'person',
    cameraId: 'yard',
    severity: 'info',
    start: late.start,
    end: null,
    message: 'Yard: person',
  };
  act(() => {
    for (const socket of sockets.opened) socket.text({ type: 'event', event });
  });
  await waitFor(
    () => {
      expect(screen.getAllByTestId('event-mark')).toHaveLength(2);
    },
    { timeout: 5_000 },
  );
});
