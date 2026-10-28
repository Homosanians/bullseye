import { WithTopBar } from '../test/withTopBar';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RecordedPlayer } from '../video/recordedPlayer';
import { SharedClock } from './gridClock';
import { Live } from './Live';

/*
 * The thumbnails beside the large view follow the playback time (Task 84): in Playback each of
 * them plays its own camera's recording at the large picture's moment, on the grid's shared
 * clock. The player has no files here (the fetch waits for ever), so what is proven is which
 * player is asked what, and what the tiles say. The clock's rules are in gridClock.test.ts.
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
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.localStorage.clear();
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
  window.location.hash = '';
});

const pending = () => new Promise<ArrayBuffer>(() => undefined);

function cut(path: string, body: unknown): unknown {
  if (!new URL(path, 'http://box/').pathname.endsWith('/devices')) return body;
  const list = body as { items: { id: string }[] };
  return { ...list, items: list.items.filter((d) => d.id === 'gate' || d.id === 'yard') };
}

function renderView(
  options: { follow?: boolean; other?: (p: string, b: unknown) => unknown } = {},
) {
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane(NOW);
  const fetch: typeof box.fetch = async (input, init) => {
    const response = await box.fetch(input, init);
    if (!response.ok) return response;
    const body: unknown = await response.json();
    let changed = cut(input, body);
    if (options.other) changed = options.other(input, changed);
    if (options.follow === false && new URL(input, 'http://box/').pathname.endsWith('/settings')) {
      const settings = changed as { values: { path: string; value: unknown }[] };
      for (const entry of settings.values) {
        if (entry.path === 'liveview.thumbnails_follow_playback') entry.value = false;
      }
    }
    return new Response(JSON.stringify(changed), {
      status: response.status,
      headers: response.headers,
    });
  };
  const view = render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext value={pending}>
          <WithTopBar>
            <LiveRoute />
          </WithTopBar>
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  const opened = (device: string) =>
    sockets.opened.filter((socket) => socket.url.startsWith(`${LIVE}/${device}/live/`));
  return { ...view, opened };
}

const tile = (name: string) => screen.getByRole('figure', { name });
const atInHash = () => Number(new URLSearchParams(window.location.hash.split('?')[1]).get('at'));
const callsAt = (spy: { mock: { calls: unknown[][] } }, ms: number) =>
  spy.mock.calls.filter(([at]) => at === ms).length;

test('with the setting on, the thumbnails play their recordings at the large view’s moment, not live', async () => {
  window.location.hash = `#/live/gate?at=${AT}`;
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const { opened } = renderView();

  expect(
    await within(await screen.findByRole('figure', { name: 'Yard' })).findByText(
      'Playback · 9:00:00 AM',
    ),
  ).toBeInTheDocument();
  expect(tile('Yard')).toHaveAttribute('data-mode', 'playback');
  expect(within(tile('Yard')).queryByText('Live')).not.toBeInTheDocument();
  await waitFor(() => {
    expect(callsAt(seek, AT)).toBe(2);
  });
  expect(opened('yard')).toHaveLength(0);
});

test('a seek of the large view seeks every thumbnail, once each', async () => {
  const user = userEvent.setup();
  window.location.hash = `#/live/gate?at=${AT}`;
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  renderView();
  await within(await screen.findByRole('figure', { name: 'Yard' })).findByText(/^Playback · /);
  await waitFor(() => {
    expect(callsAt(seek, AT)).toBe(2);
  });

  await user.click(
    screen.getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
  );

  await waitFor(() => {
    expect(atInHash()).toBe(AT + 10_000);
  });
  // The large picture and one thumbnail: one fetch each, not more.
  await waitFor(() => {
    expect(callsAt(seek, AT + 10_000)).toBe(2);
  });
  expect(within(tile('Yard')).getByText('Playback · 9:00:10 AM')).toBeInTheDocument();
});

test('pause and play of the large view pause and play the thumbnails', async () => {
  const user = userEvent.setup();
  window.location.hash = `#/live/gate?at=${AT}`;
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  renderView();
  await within(await screen.findByRole('figure', { name: 'Yard' })).findByText(/^Playback · /);
  await waitFor(() => {
    expect(callsAt(seek, AT)).toBe(2);
  });

  await user.click(screen.getByRole('button', { name: 'Pause' }));

  // The large picture's player, and the thumbnail's.
  await waitFor(() => {
    expect(pause.mock.calls.length).toBeGreaterThanOrEqual(2);
  });
});

test('the speed of the large view is the thumbnails’ speed', async () => {
  const user = userEvent.setup();
  window.location.hash = `#/live/gate?at=${AT}`;
  const rate = vi.spyOn(RecordedPlayer.prototype, 'setRate');
  renderView();
  await within(await screen.findByRole('figure', { name: 'Yard' })).findByText(/^Playback · /);

  await user.hover(screen.getByRole('button', { name: /^Playback speed/ }));
  await user.click(await screen.findByRole('menuitemradio', { name: '4×' }));

  await waitFor(() => {
    expect(rate.mock.calls.filter(([speed]) => speed === 4).length).toBeGreaterThanOrEqual(2);
  });
});

test('a thumbnail whose camera has no footage at that moment says No recording, quietly', async () => {
  // Yard has footage only from 10:30 on.
  const from = NOW - 90 * MINUTE;
  const onlyAfter = (path: string, body: unknown) => {
    if (!new URL(path, 'http://box/').pathname.endsWith('/devices/yard/coverage')) return body;
    const own = body as { streams: { role: string; ranges: { start: string; end: string }[] }[] };
    return {
      ...own,
      streams: own.streams.map((stream) => ({
        ...stream,
        ranges: [{ start: new Date(from).toISOString(), end: new Date(NOW).toISOString() }],
      })),
    };
  };
  window.location.hash = `#/live/gate?at=${AT}`;
  renderView({ other: onlyAfter });

  expect(
    await within(await screen.findByRole('figure', { name: 'Yard' })).findByText('No recording'),
  ).toBeInTheDocument();
  expect(tile('Yard')).toHaveAttribute('data-state', 'noRecording');
  expect(within(tile('Yard')).getByText('Yard')).toBeInTheDocument();
});

test('Back to live returns every thumbnail to live', async () => {
  const user = userEvent.setup();
  window.location.hash = `#/live/gate?at=${AT}`;
  const { opened } = renderView();
  await within(await screen.findByRole('figure', { name: 'Yard' })).findByText(/^Playback · /);
  expect(opened('yard')).toHaveLength(0);

  await user.click(screen.getByRole('button', { name: 'Back to live' }));

  await waitFor(() => {
    expect(tile('Yard')).not.toHaveAttribute('data-mode');
  });
  expect(within(tile('Yard')).queryByText(/^Playback/)).not.toBeInTheDocument();
  await waitFor(() => {
    expect(opened('yard').length).toBeGreaterThan(0);
  });
});

test('with the setting off, the thumbnails stay live in Playback', async () => {
  window.location.hash = `#/live/gate?at=${AT}`;
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const { opened } = renderView({ follow: false });

  await within(await screen.findByRole('figure', { name: 'Gate' })).findByText(/^Playback · /);
  await waitFor(() => {
    expect(opened('yard').length).toBeGreaterThan(0);
  });
  expect(within(tile('Yard')).queryByText(/^Playback/)).not.toBeInTheDocument();
  expect(tile('Yard')).not.toHaveAttribute('data-mode', 'playback');
  expect(callsAt(seek, AT)).toBe(1);
});

test('turning the setting off in View options puts the thumbnails back to live', async () => {
  const user = userEvent.setup();
  window.location.hash = `#/live/gate?at=${AT}`;
  const { opened } = renderView();
  await within(await screen.findByRole('figure', { name: 'Yard' })).findByText(/^Playback · /);

  await user.click(screen.getByRole('button', { name: /View options/ }));
  await user.click(
    await screen.findByRole('switch', { name: 'Thumbnails follow the playback time' }),
  );

  await waitFor(() => {
    expect(opened('yard').length).toBeGreaterThan(0);
  });
  expect(within(tile('Yard')).queryByText(/^Playback/)).not.toBeInTheDocument();
});

test('picking a thumbnail while they follow shows it large at the same moment, and the camera left follows', async () => {
  window.location.hash = `#/live/gate?at=${AT}`;
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const { opened } = renderView();
  const yard = await screen.findByRole('figure', { name: 'Yard' });
  await within(yard).findByText(/^Playback · /);

  fireEvent.click(within(yard).getByRole('button', { name: /Yard/ }));

  await waitFor(() => {
    expect(window.location.hash).toMatch(/^#\/live\/yard\?at=\d+$/);
  });
  // The moment is the one the large picture was at, to within a moment of the clock.
  expect(Math.abs(atInHash() - AT)).toBeLessThan(500);
  const moment = atInHash();
  await waitFor(() => {
    expect(seek.mock.calls.filter(([at]) => at === moment).length).toBeGreaterThanOrEqual(2);
  });
  expect(
    await within(await screen.findByRole('figure', { name: 'Gate' })).findByText(/^Playback · /),
  ).toBeInTheDocument();
  expect(opened('gate')).toHaveLength(0);
  expect(opened('yard')).toHaveLength(0);
  act(() => undefined);
});

test('right after a seek, a picture still showing the old time does not pull the thumbnails back to it', async () => {
  const user = userEvent.setup();
  window.location.hash = `#/live/gate?at=${AT}`;
  // Every player says it plays, at the old time, whatever it was asked to seek to.
  vi.spyOn(RecordedPlayer.prototype, 'seek').mockImplementation(function (this: RecordedPlayer) {
    const options = (
      this as unknown as {
        options: { onTime: (ms: number) => void; onState: (state: string) => void };
      }
    ).options;
    options.onState('playing');
    options.onTime(AT);
    return Promise.resolve();
  });
  const retime = vi.spyOn(SharedClock.prototype, 'retime');
  renderView();
  await within(await screen.findByRole('figure', { name: 'Yard' })).findByText(/^Playback · /);

  await user.click(
    screen.getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
  );
  await waitFor(() => {
    expect(atInHash()).toBe(AT + 10_000);
  });
  await new Promise((resolve) => setTimeout(resolve, 800));

  expect(retime.mock.calls.filter(([ms]) => ms === AT)).toHaveLength(0);
  expect(within(tile('Yard')).getByText('Playback · 9:00:10 AM')).toBeInTheDocument();
});
