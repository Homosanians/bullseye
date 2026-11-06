import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { ConnectionSlots } from '../video/liveGrid';
import { FetchBytesContext, LiveGridContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RecordedPlayer } from '../video/recordedPlayer';
import { SharedClock } from './gridClock';
import type { GridTilePlayback } from './gridTile';
import { Live } from './Live';
import { LiveTile } from './LiveTile';
import { TimeCell } from './playback';

/*
 * The grid in Playback (Task 68): `#/live?at=<ms>`, every tile on one clock. The player of
 * recordings has no files here (the fetch waits for ever), so what is proven is the screen:
 * which tile is asked to play what, the address, the controls that act on all, the opening of
 * a tile. The clock's and the drift rule's own behaviour is in gridClock.test.ts, and the
 * pictures of two real cameras within half a second of each other in e2e-full.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const AT = NOW - 3 * HOUR;
const LIVE = 'ws://localhost:3000/api/v1/devices';

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function LiveRoute() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Live path={parseRoute(hash).path} />;
}

beforeEach(() => {
  // Only the date is fixed, so the clock stands where it was picked and waits are real.
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.localStorage.clear();
  window.location.hash = '#/live';
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
  window.location.hash = '';
});

const pending = () => new Promise<ArrayBuffer>(() => undefined);

/** The box's list of cameras, cut to Gate and Yard: a render is two tiles, not ten. */
function onlyGateAndYard(path: string, body: unknown): unknown {
  if (!new URL(path, 'http://box/').pathname.endsWith('/devices')) return body;
  const list = body as { items: { id: string }[] };
  return { ...list, items: list.items.filter((d) => d.id === 'gate' || d.id === 'yard') };
}

function renderGrid(other?: (path: string, body: unknown) => unknown) {
  const change = (path: string, body: unknown) =>
    (other ?? ((_p: string, b: unknown) => b))(path, onlyGateAndYard(path, body));
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane(NOW);
  const fetch: typeof box.fetch = async (input, init) => {
    const response = await box.fetch(input, init);
    if (!response.ok) return response;
    const body: unknown = await response.json();
    return new Response(JSON.stringify(change(input, body)), {
      status: response.status,
      headers: response.headers,
    });
  };
  const view = render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext value={pending}>
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  const opened = (device: string) =>
    sockets.opened.filter((socket) => socket.url.startsWith(`${LIVE}/${device}/live/`));
  return { ...view, opened };
}

const tile = (name: string) => screen.getByRole('figure', { name });
const slider = () => screen.getByRole('slider', { name: 'Time on the scale' });
const bar = () => screen.getByRole('toolbar', { name: 'Controls of all cameras' });
const atInHash = () => Number(new URLSearchParams(window.location.hash.split('?')[1]).get('at'));

test('an address with a moment opens the grid in Playback: every tile says Playback at that time, and no live stream plays', async () => {
  window.location.hash = `#/live?at=${AT}`;
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const { opened } = renderGrid();

  for (const name of ['Gate', 'Yard']) {
    expect(
      await within(await screen.findByRole('figure', { name })).findByText('Playback · 9:00:00 AM'),
    ).toBeInTheDocument();
    expect(tile(name)).toHaveAttribute('data-mode', 'playback');
    expect(within(tile(name)).queryByText('Live')).not.toBeInTheDocument();
    // A grid tile can hold its last frame across a change of stream, like the large picture.
    expect(within(tile(name)).getByTestId('preview-hold')).not.toHaveAttribute('data-held');
  }
  expect(slider().getAttribute('aria-valuetext')).toMatch(/^Playback, /);
  expect(screen.getByRole('button', { name: 'Back to live' })).toBeInTheDocument();
  expect(bar()).toBeInTheDocument();
  // Both recordings are asked for, from the moment picked; no live socket is opened.
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(2);
  });
  expect(seek).toHaveBeenCalledWith(AT);
  expect(opened('gate')).toHaveLength(0);
  expect(opened('yard')).toHaveLength(0);
});

test('a reload restores the mode: the same address, the same view', async () => {
  window.location.hash = `#/live?at=${AT}`;
  const first = renderGrid();
  await screen
    .findByText('Controls of all cameras', { selector: '[role="toolbar"]' }, { timeout: 2_000 })
    .catch(() => undefined);
  await within(await screen.findByRole('figure', { name: 'Gate' })).findByText(/^Playback · /);
  first.unmount();

  renderGrid();
  expect(
    await within(await screen.findByRole('figure', { name: 'Yard' })).findByText(
      'Playback · 9:00:00 AM',
    ),
  ).toBeInTheDocument();
  expect(window.location.hash).toBe(`#/live?at=${AT}`);
});

test('picking the past on the grid’s scroller plays every tile from there, and Back to live and the browser’s Back return', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const { opened } = renderGrid();
  await screen.findByRole('figure', { name: 'Gate' });
  await waitFor(() => {
    expect(opened('gate').length).toBeGreaterThan(0);
  });
  expect(screen.getByRole('button', { name: 'LIVE' })).toHaveAttribute('aria-pressed', 'true');
  const liveSockets = opened('gate').length + opened('yard').length;

  act(() => {
    slider().focus();
  });
  await user.keyboard('{ArrowDown}');

  await waitFor(() => {
    expect(window.location.hash).toMatch(/^#\/live\?at=\d+$/);
  });
  // One label step back from now: five minutes at an hour on the scale.
  expect(atInHash()).toBe(NOW - 5 * MINUTE);
  for (const name of ['Gate', 'Yard']) {
    expect(await within(tile(name)).findByText('Playback · 11:55:00 AM')).toBeInTheDocument();
    expect(tile(name)).toHaveAttribute('data-mode', 'playback');
  }
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(2);
  });
  expect(seek).toHaveBeenCalledWith(NOW - 5 * MINUTE);

  // The browser's Back is live again, every tile through its own live start.
  act(() => {
    window.history.back();
  });
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });
  await waitFor(() => {
    expect(tile('Gate')).not.toHaveAttribute('data-mode');
  });
  expect(within(tile('Gate')).queryByText(/^Playback/)).not.toBeInTheDocument();
  await waitFor(() => {
    expect(opened('gate').length + opened('yard').length).toBeGreaterThan(liveSockets);
  });

  // And into the past again, then the pill.
  await user.keyboard('{ArrowDown}');
  await user.click(await screen.findByRole('button', { name: 'Back to live' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });
  await waitFor(() => {
    expect(tile('Yard')).not.toHaveAttribute('data-mode');
  });
});

test('pause, the speed and the steps act on all the tiles', async () => {
  const user = userEvent.setup();
  window.location.hash = `#/live?at=${AT}`;
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  const rate = vi.spyOn(RecordedPlayer.prototype, 'setRate');
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  renderGrid();
  await within(await screen.findByRole('figure', { name: 'Gate' })).findByText(/^Playback · /);
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(2);
  });

  await user.click(within(bar()).getByRole('button', { name: 'Pause' }));

  await waitFor(() => {
    expect(pause).toHaveBeenCalledTimes(2);
  });
  expect(within(bar()).getByRole('button', { name: 'Play' })).toBeInTheDocument();

  act(() => {
    slider().focus();
  });
  await user.keyboard('{Escape}');
  await user.hover(within(bar()).getByRole('button', { name: /^Playback speed/ }));
  await user.click(await screen.findByRole('menuitemradio', { name: '4×' }));

  await waitFor(() => {
    expect(rate.mock.calls.filter(([speed]) => speed === 4)).toHaveLength(2);
  });

  // A step is a new moment for every tile, and the grid stays paused.
  seek.mockClear();
  await user.click(
    within(bar()).getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
  );
  await waitFor(() => {
    expect(window.location.hash).toBe(`#/live?at=${AT + 10_000}`);
  });
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(2);
  });
  expect(seek).toHaveBeenCalledWith(AT + 10_000);
  expect(within(bar()).getByRole('button', { name: 'Play' })).toBeInTheDocument();
});

test('opening a tile on the grid in Playback keeps the time, in Playback; Escape returns to the grid', async () => {
  const user = userEvent.setup();
  window.location.hash = `#/live?at=${AT}`;
  renderGrid();
  await within(await screen.findByRole('figure', { name: 'Yard' })).findByText(/^Playback · /);

  await user.click(within(tile('Yard')).getByRole('button', { name: 'Show Yard large' }));

  await waitFor(() => {
    expect(window.location.hash).toBe(`#/live/yard?at=${AT}`);
  });
  await screen.findByRole('heading', { level: 2, name: 'Yard' });
  expect(tile('Yard')).toHaveAttribute('data-mode', 'playback');
  expect(within(tile('Yard')).getByText('Playback · 9:00:00 AM')).toBeInTheDocument();

  await user.keyboard('{Escape}');
  await waitFor(() => {
    expect(window.location.hash).toBe(`#/live?at=${AT}`);
  });
  await waitFor(() => {
    expect(within(tile('Gate')).getByText('Playback · 9:00:00 AM')).toBeInTheDocument();
  });
});

test('a tile with no footage at the time says No recording; a time where it has footage plays it', async () => {
  // Yard has footage only from 10:00 on.
  const from = NOW - 2 * HOUR;
  const onlyAfter = (path: string, body: unknown) => {
    if (!new URL(path, 'http://box/').pathname.endsWith('/devices/yard/coverage')) return body;
    const own = body as { streams: { role: string; ranges: { start: string; end: string }[] }[] };
    return {
      ...own,
      streams: own.streams.map((stream) => ({
        ...stream,
        ranges: [
          { start: new Date(from + 30 * MINUTE).toISOString(), end: new Date(NOW).toISOString() },
        ],
      })),
    };
  };
  window.location.hash = `#/live?at=${AT}`;
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  renderGrid(onlyAfter);

  expect(
    await within(await screen.findByRole('figure', { name: 'Yard' })).findByText('No recording'),
  ).toBeInTheDocument();
  expect(tile('Yard')).toHaveAttribute('data-state', 'noRecording');
  // Quiet: no explanation, and the name stays.
  expect(within(tile('Yard')).getByText('Yard')).toBeInTheDocument();
  expect(within(tile('Gate')).getByText(/^Playback · /)).toBeInTheDocument();
  // (Before the coverage is read the tile starts like the others; it stops when it says so.)
  const joinAt = from + 40 * MINUTE;

  // A moment where Yard has footage: it joins, without a reload.
  window.location.hash = `#/live?at=${joinAt}`;
  await waitFor(() => {
    expect(within(tile('Yard')).queryByText('No recording')).not.toBeInTheDocument();
  });
  // Both tiles are asked for the new moment: Gate again, Yard as a newcomer.
  await waitFor(() => {
    expect(seek.mock.calls.filter(([ms]) => ms === joinAt)).toHaveLength(2);
  });
});

test('the track shows the footage of all the cameras as one', async () => {
  window.location.hash = `#/live?at=${AT}`;
  renderGrid();
  await within(await screen.findByRole('figure', { name: 'Gate' })).findByText(/^Playback · /);

  await waitFor(() => {
    expect(screen.getAllByTestId('track').length).toBeGreaterThan(0);
  });
});

/** A tile of a grid whose connection places are `max`, playing a recording on a shared clock. */
function renderTiles(max: number) {
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane(NOW);
  const clock = new SharedClock();
  clock.start(AT);
  const grid = {
    slots: new ConnectionSlots(max),
    checkSession: () => Promise.resolve(true),
    announce: () => undefined,
  };
  const play = (id: string): GridTilePlayback => ({
    device: { id, streams: [{ role: 'sub', codec: null, frameRate: null } as never] },
    active: true,
    at: AT,
    clock,
    labelTime: new TimeCell(),
    footage: () => null,
    wanted: 'sub',
  });
  return render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <FetchBytesContext value={pending}>
        <LiveGridContext value={grid}>
          {['gate', 'yard', 'hall'].map((id, order) => (
            <LiveTile
              key={id}
              deviceId={id}
              name={id}
              stream="sub"
              order={order}
              gridPlayback={play(id)}
            />
          ))}
        </LiveGridContext>
      </FetchBytesContext>
    </ApiContext>,
  );
}

test('only as many tiles play recordings as the connection places allow; the others say they are paused to save bandwidth', async () => {
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  renderTiles(2);

  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(2);
  });
  const limited = await screen.findByRole('figure', { name: 'hall' });
  await waitFor(() => {
    expect(limited).toHaveAttribute('data-state', 'limit');
  });
  expect(within(limited).getByText(/Paused to save bandwidth/)).toBeInTheDocument();
  expect(screen.getByRole('figure', { name: 'gate' })).not.toHaveAttribute('data-state', 'limit');
  expect(screen.getByRole('figure', { name: 'yard' })).not.toHaveAttribute('data-state', 'limit');
});

test('a watched grid asks for the coverage at once, the same blocks for each camera, four at a time', async () => {
  const user = userEvent.setup();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const sockets = fakeSockets();
  const box = createMockControlPlane(NOW);
  let asked = 0;
  let inFlight = 0;
  let peak = 0;
  const fetch: typeof box.fetch = async (input, init) => {
    if (!/\/devices\/[^/]+\/coverage/.test(input)) return box.fetch(input, init);
    asked += 1;
    inFlight += 1;
    peak = Math.max(peak, inFlight);
    await new Promise((resolve) => setTimeout(resolve, 30));
    inFlight -= 1;
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext value={pending}>
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  await screen.findByRole('figure', { name: 'Gate' });

  // Watched, not touched: the scroller draws the footage all the same (Task 78), in blocks of
  // time: the same blocks for each camera.
  await waitFor(
    () => {
      expect(asked).toBeGreaterThanOrEqual(20);
      expect(asked % 10).toBe(0);
      expect(inFlight).toBe(0);
    },
    { timeout: 10_000 },
  );
  await screen.findAllByTestId('track');
  // Settled: nothing more asked for a while.
  let settled = -1;
  await waitFor(
    () => {
      const now = asked;
      const still = now === settled && inFlight === 0;
      settled = now;
      expect(still).toBe(true);
    },
    { timeout: 10_000, interval: 600 },
  );
  const held = asked;

  act(() => {
    slider().focus();
  });
  await user.keyboard('{ArrowDown}');
  await waitFor(() => {
    expect(window.location.hash).toMatch(/^#\/live\?at=\d+$/);
  });
  expect(peak).toBeLessThanOrEqual(4);
  expect(peak).toBeGreaterThan(1);

  // A pick inside the window held asks for nothing more: the debounce (300 ms) is run on a
  // fake clock, so that "nothing" is not a wait of real time.
  vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
  // The clock the blocks were asked by (not the test's NOW, which would be another day's blocks).
  vi.setSystemTime(Date.now());
  fireEvent.keyDown(slider(), { key: 'ArrowDown' });
  await act(async () => {
    await vi.advanceTimersByTimeAsync(1000);
  });
  expect(asked).toBe(held);
});

test('a grid opened in Playback asks for the coverage at once', async () => {
  window.location.hash = `#/live?at=${AT}`;
  const seen: string[] = [];
  renderGrid((path, body) => {
    if (path.includes('/coverage')) seen.push(path);
    return body;
  });

  await waitFor(() => {
    expect(seen).toHaveLength(2);
  });
});

test('a clock that runs into now takes the grid back to live', async () => {
  const user = userEvent.setup();
  window.location.hash = `#/live?at=${NOW - 100}`;
  renderGrid();
  await within(await screen.findByRole('figure', { name: 'Gate' })).findByText(/^Playback · /);

  // No picture comes (the box has no files): after the grace the clock runs from the moment picked.
  vi.setSystemTime(NOW + 4000);
  // Two ticks of the clock (every 250 ms) see the grace over and run it.
  await new Promise((resolve) => setTimeout(resolve, 700));
  await user.keyboard(']');
  await waitFor(() => {
    expect(within(bar()).getByRole('button', { name: /^Playback speed, 2×/ })).toBeInTheDocument();
  });

  vi.setSystemTime(NOW + 9000);

  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });
  await waitFor(() => {
    expect(tile('Gate')).not.toHaveAttribute('data-mode');
  });
});

test('a tile with no footage joins as the clock runs into its footage', async () => {
  vi.useFakeTimers();
  vi.setSystemTime(NOW);
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const box = createMockControlPlane(NOW);
  const clock = new SharedClock();
  clock.start(AT);
  clock.anchor(AT);
  const footageFrom = AT + 5000;
  const grid = {
    slots: new ConnectionSlots(4),
    checkSession: () => Promise.resolve(true),
    announce: () => undefined,
  };
  const play: GridTilePlayback = {
    device: { id: 'gate', streams: [{ role: 'sub', codec: null, frameRate: null } as never] },
    active: true,
    at: AT,
    clock,
    labelTime: new TimeCell(),
    footage: (_id, ms) => ms >= footageFrom,
    wanted: 'sub',
  };
  render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <FetchBytesContext value={pending}>
        <LiveGridContext value={grid}>
          <LiveTile deviceId="gate" name="Gate" stream="sub" gridPlayback={play} />
        </LiveGridContext>
      </FetchBytesContext>
    </ApiContext>,
  );
  const figure = screen.getByRole('figure', { name: 'Gate' });

  // On screen after its short delay: no footage yet, so nothing plays.
  await act(async () => {
    await vi.advanceTimersByTimeAsync(600);
  });
  expect(figure).toHaveAttribute('data-state', 'noRecording');
  expect(seek).not.toHaveBeenCalled();

  // The clock runs on, at 1×, and reaches the footage: the tile starts there, with no reload.
  await act(async () => {
    await vi.advanceTimersByTimeAsync(5000);
  });
  expect(seek).toHaveBeenCalledTimes(1);
  const [at] = seek.mock.calls[0] as [number];
  expect(at).toBeGreaterThanOrEqual(footageFrom);
  expect(at).toBeLessThan(footageFrom + 1000);
  expect(figure).not.toHaveAttribute('data-state', 'noRecording');
});
