import { WithTopBar } from '../test/withTopBar';
import { render, screen, waitFor, within } from '@testing-library/react';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { withoutFollow } from './withoutFollow';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RecordingsUnavailable, type FetchBytes } from '../video/recordedPlayer';
import { Live } from './Live';

/*
 * A deleted camera whose footage is kept (the mock's "Bakery") in Playback: its own group under
 * the grid, and its one-camera view for playback and export only, never live.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const HOUR = 3_600_000;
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
  window.location.hash = '#/live';
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
});

function renderRoute(fetchBytes: FetchBytes) {
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane(NOW);
  render(
    <ApiContext value={createApiClient({ fetch: withoutFollow(box.fetch) })}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext value={fetchBytes}>
          <WithTopBar>
            <LiveRoute />
          </WithTopBar>
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  const opened = (device: string) =>
    sockets.opened.filter((socket) => socket.url.startsWith(`${LIVE}/${device}/live/`));
  return { opened };
}

const unavailable = () =>
  Promise.reject(new RecordingsUnavailable('The demo has no recordings to play.'));

test('in Playback the deleted cameras with footage are a group of their own, and live has none', async () => {
  window.location.hash = `#/live?at=${String(NOW - 3 * HOUR)}`;
  renderRoute(unavailable);

  const group = await screen.findByRole('region', { name: 'Deleted cameras' });
  const link = within(group).getByRole('link', { name: 'Bakery' });
  expect(link.getAttribute('href')).toMatch(/^#\/live\/bakery\?at=\d+/);

  window.location.hash = '#/live';
  await waitFor(() => {
    expect(screen.queryByRole('region', { name: 'Deleted cameras' })).toBeNull();
  });
});

test("a deleted camera's view plays its recording, with no way to live and no live stream", async () => {
  const asked: string[] = [];
  window.location.hash = `#/live/bakery?at=${String(NOW - 3 * HOUR)}`;
  const { opened } = renderRoute((url) => {
    asked.push(url);
    return unavailable();
  });

  await screen.findByRole('heading', { level: 2, name: 'Bakery' });
  await waitFor(() => {
    expect(
      asked.some((url) => /devices\/bakery\/recordings\/(main|sub)\/\d+\.mp4$/.test(url)),
    ).toBe(true);
  });
  expect(screen.queryByRole('button', { name: 'Back to live' })).toBeNull();
  expect(screen.queryByRole('button', { name: /settings/i })).toBeNull();
  expect(opened('bakery')).toHaveLength(0);
});

test('a deleted camera opened without a moment opens in Playback, never live', async () => {
  window.location.hash = '#/live/bakery';
  const { opened } = renderRoute(unavailable);

  await waitFor(() => {
    expect(window.location.hash).toMatch(/^#\/live\/bakery\?at=\d+/);
  });
  expect(opened('bakery')).toHaveLength(0);
});
