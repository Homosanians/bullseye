import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass, fakeTileSockets } from '../video/fakes';
import { Live } from './Live';

/*
 * The live view settings (Task 52): the quality decides which stream the grid, the large view
 * and the thumbnails play, with a camera's own value over the global one; seamless tiles close
 * the gaps. The choice itself is in liveQuality.test.ts; this is the screen around it.
 */

const LIVE = 'ws://localhost:3000/api/v1/devices';
const bare = (url: string) => url.split('?')[0] ?? url;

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
  window.location.hash = '#/live';
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
});

async function renderWith(settings: (client: ReturnType<typeof createApiClient>) => Promise<void>) {
  const client = createApiClient({ fetch: createMockControlPlane().fetch });
  await settings(client);
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  render(
    <ApiContext value={client}>
      <LiveSocketContext value={sockets.create}>
        <LiveRoute />
      </LiveSocketContext>
    </ApiContext>,
  );
  const streamsOf = (device: string) =>
    new Set(
      sockets.opened
        .map((socket) => bare(socket.url))
        .filter((url) => url.startsWith(`${LIVE}/${device}/live/`))
        .map((url) => url.split('/').at(-1)),
    );
  return { sockets, streamsOf };
}

test('high plays the main stream in the grid too, and a camera’s own low beats it', async () => {
  const { streamsOf } = await renderWith(async (client) => {
    await client.updateSettings({ values: { 'liveview.quality': 'high' } });
    await client.updateCameraSettings('yard', { values: { 'liveview.quality': 'low' } });
  });

  await waitFor(() => {
    expect(streamsOf('gate').has('main')).toBe(true);
  });
  // Yard follows its own low: the sub stream, and never main.
  await waitFor(() => {
    expect(streamsOf('yard').has('sub')).toBe(true);
  });
  expect(streamsOf('yard').has('main')).toBe(false);
});

test('the default plays the sub stream in the grid', async () => {
  const { streamsOf } = await renderWith(() => Promise.resolve());
  await waitFor(() => {
    expect(streamsOf('gate').has('sub')).toBe(true);
  });
  expect(streamsOf('gate').has('main')).toBe(false);
});

test('low plays sub in the large view, and the LQ/HQ buttons still switch it', async () => {
  const user = userEvent.setup();
  const { streamsOf } = await renderWith(async (client) => {
    await client.updateSettings({ values: { 'liveview.quality': 'low' } });
  });
  await waitFor(() => {
    expect(streamsOf('gate').has('sub')).toBe(true);
  });
  window.location.hash = '#/live/gate';

  const stage = await screen.findByRole('heading', { name: 'Gate' });
  const figure = stage.closest('figure');
  if (!figure) throw new Error('no tile');
  expect(streamsOf('gate').has('main')).toBe(false);
  const hq = await within(figure).findByRole('radio', { name: /High quality/ });
  expect(hq).not.toBeChecked();

  await user.click(hq);

  await waitFor(() => {
    expect(streamsOf('gate').has('main')).toBe(true);
  });
});

test('seamless tiles close the grid up, and only the grid', async () => {
  await renderWith(async (client) => {
    await client.updateSettings({ values: { 'liveview.seamless_tiles': true } });
  });
  const grid = await screen.findByRole('list', { name: 'Cameras' });
  await waitFor(() => {
    expect(grid).toHaveAttribute('data-seamless');
  });

  window.location.hash = '#/live/gate';
  await screen.findByRole('heading', { name: 'Gate' });
  await waitFor(() => {
    expect(screen.getByRole('list', { name: 'Cameras' })).not.toHaveAttribute('data-seamless');
  });
});

test('the first open waits for the settings, but not longer than 300 ms', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  try {
    const plane = createMockControlPlane().fetch;
    // The settings never come.
    const hung: typeof plane = (input, init) =>
      /\/settings$/.test(input) ? new Promise(() => undefined) : plane(input, init);
    const sockets = fakeTileSockets();
    vi.stubGlobal('MediaSource', fakeSourceClass().Source);
    render(
      <ApiContext value={createApiClient({ fetch: hung })}>
        <LiveSocketContext value={sockets.create}>
          <LiveRoute />
        </LiveSocketContext>
      </ApiContext>,
    );

    await act(async () => {
      await vi.advanceTimersByTimeAsync(200);
    });
    expect(screen.getByRole('list', { name: 'Cameras' })).toBeInTheDocument();
    expect(sockets.opened).toHaveLength(0);

    await act(async () => {
      await vi.advanceTimersByTimeAsync(150);
    });
    await waitFor(() => {
      expect(sockets.opened.length).toBeGreaterThan(0);
    });
  } finally {
    vi.useRealTimers();
  }
});
