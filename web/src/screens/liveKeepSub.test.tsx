import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { StreamRole } from '../api/types';
import { LiveGridContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { KeepRanking } from '../video/keepRanking';
import { ConnectionSlots, HIDE_DELAY_MS, SHOW_DELAY_MS } from '../video/liveGrid';
import { setKeepSubOpen } from './keepSubOpen';
import { Live } from './Live';
import { LiveTile } from './LiveTile';

/*
 * "Keep sub streams of all cameras open" (View options, per browser). A tile that scrolls out of
 * view closes its stream after HIDE_DELAY_MS, as ever; with the option on it stays connected on
 * its sub stream and goes back to the stream it wanted when it is in view again.
 */

const LIVE = 'ws://localhost:3000/api/v1/devices';

/** A browser's observer that the test drives: which element is in view is the test's say. */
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

function scroll(name: string, inView: boolean) {
  const figure = screen.getByRole('figure', { name });
  act(() => {
    for (const observer of FakeObserver.all) if (observer.element === figure) observer.tell(inView);
  });
}

async function later(ms: number) {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(ms);
  });
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  vi.stubGlobal('IntersectionObserver', FakeObserver);
  window.localStorage.clear();
  setKeepSubOpen(false);
});

afterEach(() => {
  FakeObserver.all.clear();
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
  setKeepSubOpen(false);
});

function renderTiles(
  names: string[],
  options: { slots?: ConnectionSlots; stream?: StreamRole } = {},
) {
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass(() => true).Source);
  const box = createApiClient({ fetch: createMockControlPlane().fetch });
  const shared = {
    slots: options.slots ?? new ConnectionSlots(),
    checkSession: () => Promise.resolve(true),
    announce: () => undefined,
    ranking: new KeepRanking(),
  };
  render(
    <ApiContext value={box}>
      <LiveSocketContext value={sockets.create}>
        <LiveGridContext value={shared}>
          {names.map((name, order) => (
            <LiveTile
              key={name}
              deviceId={name.toLowerCase()}
              name={name}
              stream={options.stream ?? 'sub'}
              streams={['main', 'sub']}
              order={order}
            />
          ))}
        </LiveGridContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  const bare = (url: string) => url.split('?')[0] ?? url;
  /** The sockets to one camera's stream that are open now. */
  const open = (device: string, stream: StreamRole) =>
    sockets.opened.filter(
      (socket) => bare(socket.url) === `${LIVE}/${device}/live/${stream}` && !socket.closed,
    );
  /** The cameras that have a stream open now. */
  const playing = () => [
    ...new Set(
      sockets.opened
        .filter((socket) => !socket.closed)
        .map((socket) => /devices\/([^/]+)\//.exec(socket.url)?.[1] ?? ''),
    ),
  ];
  return { sockets, open, playing };
}

test('by default a tile that scrolls out of view closes its stream after the delay, and opens it again when it is back', async () => {
  const { sockets, open } = renderTiles(['Gate']);
  scroll('Gate', true);
  await later(SHOW_DELAY_MS + 10);
  expect(open('gate', 'sub')).toHaveLength(1);

  scroll('Gate', false);
  await later(HIDE_DELAY_MS - 100);
  expect(open('gate', 'sub')).toHaveLength(1);
  await later(200);
  expect(open('gate', 'sub')).toHaveLength(0);
  expect(screen.getByRole('figure', { name: 'Gate' })).toHaveAttribute('data-state', 'paused');

  scroll('Gate', true);
  await later(SHOW_DELAY_MS + 10);
  expect(open('gate', 'sub')).toHaveLength(1);
  expect(sockets.opened).toHaveLength(2);
});

test('with the option on, a tile that scrolls out of view keeps its sub stream and shows it at once when it is back', async () => {
  setKeepSubOpen(true);
  const { sockets, open } = renderTiles(['Gate']);
  scroll('Gate', true);
  await later(SHOW_DELAY_MS + 10);
  const first = open('gate', 'sub')[0];
  expect(first).toBeDefined();

  scroll('Gate', false);
  await later(HIDE_DELAY_MS + 1000);
  // The same socket, still open; the tile did not pause.
  expect(first?.closed).toBe(false);
  expect(screen.getByRole('figure', { name: 'Gate' })).not.toHaveAttribute('data-state', 'paused');

  scroll('Gate', true);
  await later(SHOW_DELAY_MS + 10);
  expect(sockets.opened).toHaveLength(1);
  expect(first?.closed).toBe(false);
});

test('with the option on, a tile that was never in view opens its sub stream all the same', async () => {
  setKeepSubOpen(true);
  const { open } = renderTiles(['Gate', 'Yard']);
  scroll('Gate', true);
  scroll('Yard', false);
  await later(SHOW_DELAY_MS + 10);

  expect(open('gate', 'sub')).toHaveLength(1);
  expect(open('yard', 'sub')).toHaveLength(1);
});

test('with the option on, a tile that wants main goes to sub out of view and back to main in view; main is never kept out of view', async () => {
  setKeepSubOpen(true);
  const { open } = renderTiles(['Gate'], { stream: 'main' });
  scroll('Gate', true);
  await later(SHOW_DELAY_MS + 10);
  expect(open('gate', 'main')).toHaveLength(1);

  scroll('Gate', false);
  await later(HIDE_DELAY_MS + 1000);
  expect(open('gate', 'main')).toHaveLength(0);
  expect(open('gate', 'sub').length).toBeGreaterThan(0);

  scroll('Gate', true);
  await later(SHOW_DELAY_MS + 10);
  expect(open('gate', 'main')).toHaveLength(1);
});

test('with the option off, a tile that wants main lets everything go out of view and opens nothing', async () => {
  const { sockets, playing } = renderTiles(['Gate'], { stream: 'main' });
  scroll('Gate', true);
  await later(SHOW_DELAY_MS + 10);
  // Main starts behind its sub lead-in, as ever.
  expect(playing()).toEqual(['gate']);
  scroll('Gate', false);
  await later(HIDE_DELAY_MS + 1000);
  expect(playing()).toEqual([]);
  const opened = sockets.opened.length;
  await later(5000);
  expect(sockets.opened).toHaveLength(opened);
});

test('when there are fewer places than cameras, the tiles in view play first and then the ones nearest the view', async () => {
  setKeepSubOpen(true);
  const { playing } = renderTiles(['A', 'B', 'C', 'D', 'E'], { slots: new ConnectionSlots(3) });
  // C is in view; A, B, D, E are out of it.
  scroll('A', false);
  scroll('B', false);
  scroll('C', true);
  scroll('D', false);
  scroll('E', false);
  await later(SHOW_DELAY_MS + 10);
  // C, then B and D (one place from C), and not A or E (two).
  expect(playing().sort()).toEqual(['b', 'c', 'd']);

  // The view moves to E: E takes a place, D (nearest to E) keeps one, C and B lose theirs in turn.
  scroll('C', false);
  scroll('E', true);
  await later(SHOW_DELAY_MS + HIDE_DELAY_MS + 10);
  expect(playing().sort()).toEqual(['c', 'd', 'e']);
});

test('the View options have the switch, off at first, and it is kept for this browser', async () => {
  vi.useRealTimers();
  const user = userEvent.setup();
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane().fetch })}>
      <LiveSocketContext value={fakeSockets().create}>
        <Live />
      </LiveSocketContext>
    </ApiContext>,
  );
  await user.click(await screen.findByRole('button', { name: 'View options' }));

  const keep = within(await screen.findByRole('dialog', { name: 'View options' })).getByRole(
    'switch',
    { name: 'Keep sub streams of all cameras open' },
  );
  expect(keep).toHaveAttribute('aria-checked', 'false');
  expect(keep).toHaveAccessibleDescription(
    /Shows every camera at once when you scroll back\. Costs one low-quality stream per camera on this device and on the box.*mobile data/,
  );

  await user.click(keep);
  expect(keep).toHaveAttribute('aria-checked', 'true');
  expect(window.localStorage.getItem('bullseye.keepSubOpen')).toBe('1');
});

test('a tile in view is never left without a place by tiles out of view that came first', async () => {
  setKeepSubOpen(true);
  const { playing } = renderTiles(['A', 'B', 'C'], { slots: new ConnectionSlots(2) });
  scroll('A', false);
  scroll('B', false);
  scroll('C', false);
  await later(SHOW_DELAY_MS + 10);
  expect(playing()).toHaveLength(2);

  scroll('C', true);
  await later(SHOW_DELAY_MS + 10);
  expect(playing()).toContain('c');
});
