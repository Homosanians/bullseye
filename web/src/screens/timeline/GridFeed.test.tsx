import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { EVENT_LEAD_IN_MS } from '../../events/playFrom';
import { FAKE_NOW, fakeFeedBox } from '../../feed/feedFakeBox';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { TimeScroller, type TimeScrollerProps } from '../TimeScroller';

const NAMES: Record<string, string> = { gate: 'Gate', yard: 'Yard' };

/** A box's name, and the count of its marks in view where it has one. */
const counted = (name: string) => new RegExp(`^${name}( \\(\\d+\\))?$`);

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(FAKE_NOW);
  window.localStorage.clear();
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

/** The feed's routes from the feed's fake; everything else from the mock box. */
function scroller(props: Partial<TimeScrollerProps> = {}) {
  const feed = fakeFeedBox();
  const box = createMockControlPlane(FAKE_NOW);
  const fetch: Fetch = (input, init) =>
    /api\/v1\/(feed|feed-views|alert-rules)(\/|\?|$)/.test(input)
      ? feed.fetch(input, init)
      : box.fetch(input, init);
  const onOpen = vi.fn();
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={fakeSockets().create}>
        <TimeScroller
          deviceId="all-cameras"
          cameras={['gate', 'yard'].map((id) => ({ id, streams: ['main', 'sub'] as const }))}
          gridDetections={{ nameOf: (id) => NAMES[id] ?? id, onOpen }}
          onPlayAt={vi.fn()}
          onLive={vi.fn()}
          {...props}
        />
      </LiveSocketContext>
    </ApiContext>,
  );
  return { feed, onOpen };
}

test("the grid's Feed tab lists the grid's cameras' detections in one ask, each row naming its camera", async () => {
  const { feed } = scroller();
  await userEvent.click(await screen.findByRole('tab', { name: 'Feed' }));
  // Detections, the default (Alerts is no fixed list any more).
  const list = await screen.findByRole('list', { name: 'Detections' });
  const ask = feed.feedAsks().find((one) => one.query.get('limit') === '50');
  expect(ask?.query.get('show')).toBe('detections');
  expect(ask?.query.getAll('camera')).toEqual(['gate', 'yard']);
  const rows = within(list).getAllByTestId('feed-row');
  expect(rows[0]).toHaveTextContent('Gate');
});

test("a row of the grid's feed opens its camera at the row, less the lead-in", async () => {
  const { onOpen } = scroller();
  await userEvent.click(await screen.findByRole('tab', { name: 'Feed' }));
  const list = await screen.findByRole('list', { name: 'Detections' });
  const [first] = within(list).getAllByTestId('feed-row');
  await userEvent.click(within(first as HTMLElement).getByRole('button', { name: /Play$/ }));
  expect(onOpen).toHaveBeenCalledWith('gate', FAKE_NOW - 3 * 60_000 - EVENT_LEAD_IN_MS);
});

test("the grid's tabs are the wide screen's only: a phone and no list keep their heads", () => {
  for (const props of [{ phone: true }, { gridDetections: null }]) {
    scroller(props);
    expect(screen.queryByRole('tab', { name: 'Feed' })).toBeNull();
    cleanup();
  }
});

test('the timeline marks follow the picker', async () => {
  const feed = fakeFeedBox();
  const box = createMockControlPlane(FAKE_NOW);
  const fetch: Fetch = (input, init) =>
    /api\/v1\/(feed|feed-views|alert-rules)(\/|\?|$)/.test(input)
      ? feed.fetch(input, init)
      : box.fetch(input, init);
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={fakeSockets().create}>
        <TimeScroller
          deviceId="gate"
          eventMarks
          cameraName="Gate"
          onPlayAt={vi.fn()}
          onLive={vi.fn()}
        />
      </LiveSocketContext>
    </ApiContext>,
  );
  // The picker starts on Detections: the scale's marks are read from that feed over the time shown.
  await waitFor(() => {
    const marks = feed.feedAsks().filter((one) => one.query.get('from') !== null);
    expect(marks.at(-1)?.query.get('show')).toBe('detections');
  });
  // A saved filter: the marks pass it too.
  await userEvent.click(screen.getByRole('tab', { name: 'Feed' }));
  await userEvent.click(await screen.findByRole('button', { name: /^Saved filter/ }));
  await userEvent.click(await screen.findByRole('menuitemradio', { name: 'Gate' }));
  await waitFor(() => {
    const marks = feed.feedAsks().filter((one) => one.query.get('from') !== null);
    expect(marks.at(-1)?.query.get('filter')).toBe('rule-gate');
  });
  const last = feed
    .feedAsks()
    .filter((one) => one.query.get('from') !== null)
    .at(-1);
  expect(last?.query.getAll('camera')).toEqual(['gate']);
});

test("the feed's list keeps to the kinds the timeline's event filter shows", async () => {
  const feed = fakeFeedBox();
  const box = createMockControlPlane(FAKE_NOW);
  const fetch: Fetch = (input, init) =>
    /api\/v1\/(feed|feed-views|alert-rules)(\/|\?|$)/.test(input)
      ? feed.fetch(input, init)
      : box.fetch(input, init);
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={fakeSockets().create}>
        <TimeScroller
          deviceId="gate"
          eventMarks
          cameraName="Gate"
          onPlayAt={vi.fn()}
          onLive={vi.fn()}
        />
      </LiveSocketContext>
    </ApiContext>,
  );
  await userEvent.click(await screen.findByRole('tab', { name: 'Feed' }));
  await userEvent.click(await screen.findByRole('radio', { name: 'Detections' }));
  const list = await screen.findByRole('list', { name: 'Detections' });
  expect(within(list).getAllByTestId('feed-row')).toHaveLength(2);
  // The kind hidden in the event filter beside LIVE goes from the list too.
  await userEvent.click(screen.getByRole('tab', { name: 'Timeline' }));
  await userEvent.click(await screen.findByRole('button', { name: 'Event marks' }));
  const dialog = screen.getByRole('dialog', { name: 'Event marks' });
  await userEvent.click(
    within(dialog).getByRole('checkbox', { name: counted('Person, Bullseye detections') }),
  );
  await userEvent.keyboard('{Escape}');
  await userEvent.click(screen.getByRole('tab', { name: 'Feed' }));
  const again = await screen.findByRole('list', { name: 'Detections' });
  await waitFor(() => {
    expect(within(again).getAllByTestId('feed-row')).toHaveLength(1);
  });
});

test("the wheel over the grid's Feed tab scrolls the list; over the scroller's head it stays the scroller's", async () => {
  scroller();
  await userEvent.click(await screen.findByRole('tab', { name: 'Feed' }));
  const list = await screen.findByRole('list', { name: 'Detections' });
  const [row] = within(list).getAllByTestId('feed-row');
  const overRow = new WheelEvent('wheel', { deltaY: 120, bubbles: true, cancelable: true });
  (row as HTMLElement).dispatchEvent(overRow);
  expect(overRow.defaultPrevented).toBe(false);
  const overHead = new WheelEvent('wheel', { deltaY: 120, bubbles: true, cancelable: true });
  screen.getByRole('tab', { name: 'Feed' }).dispatchEvent(overHead);
  expect(overHead.defaultPrevented).toBe(true);
});

test("the grid's phone scale has the same head row: All and the filter, the calendar, Live and the zoom", async () => {
  scroller({
    phone: true,
    gridDetections: null,
    gridMarks: { cameraIds: ['gate', 'yard'], nameOf: (id) => NAMES[id] ?? id, onOpen: vi.fn() },
  });
  const row = screen.getByRole('toolbar', { name: 'Timeline' });
  expect(within(row).getByRole('button', { name: 'All' })).toHaveAttribute('aria-pressed', 'true');
  expect(within(row).getByRole('button', { name: 'Event marks' })).toBeInTheDocument();
  expect(within(row).getByRole('button', { name: /Choose a day$/ })).toBeInTheDocument();
  expect(within(row).getByRole('button', { name: 'Live' })).toHaveAttribute('aria-pressed', 'true');
  expect(within(row).getByRole('button', { name: 'Zoom in' })).toBeInTheDocument();
  expect(screen.queryByText('LIVE')).toBeNull();
  expect(screen.queryByRole('button', { name: 'Zoom' })).toBeNull();
  await waitFor(() => {
    expect(screen.getAllByRole('button', { name: /^Event marks/ })).toHaveLength(1);
  });
  // The grid's marks bring their kinds' chips, as one camera's do.
  await waitFor(() => {
    expect(
      within(row)
        .getAllByRole('button')
        .filter((one) => one.hasAttribute('aria-pressed') && one.hasAttribute('aria-label')),
    ).not.toHaveLength(0);
  });
});
