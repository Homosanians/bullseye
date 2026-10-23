import { render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { AREAS } from './areas';
import { rememberCamera } from './lastCamera';
import { atIn, liveHref, openedIn } from './liveAddress';
import { Recordings } from './Recordings';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const HOUR = 3_600_000;
const area = (() => {
  const found = AREAS.find((candidate) => candidate.id === 'timeline');
  if (!found) throw new Error('There is no Recordings area');
  return found;
})();

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.location.hash = '#/timeline';
  window.localStorage.clear();
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  window.location.hash = '';
});

function open(path: string, change?: (path: string, body: unknown) => unknown) {
  const box = createMockControlPlane(NOW);
  const fetch: typeof box.fetch = async (input, init) => {
    const response = await box.fetch(input, init);
    if (!change || !response.ok) return response;
    return new Response(JSON.stringify(change(input, await response.json())), {
      status: response.status,
      headers: response.headers,
    });
  };
  return render(
    <ApiContext value={createApiClient({ fetch })}>
      <Recordings area={area} path={path} />
    </ApiContext>,
  );
}

test('the rail item is named Recordings and the old address stays its route', () => {
  expect(area.label).toBe('Recordings');
  expect(area.id).toBe('timeline');
});

test('the item opens the camera last watched in Playback, an hour ago', async () => {
  rememberCamera('yard');
  open('');

  await waitFor(() => {
    expect(window.location.hash).toBe(`#/live/yard?at=${NOW - HOUR}`);
  });
});

test('with no camera watched yet it opens the grid in Playback, an hour ago', async () => {
  open('');

  await waitFor(() => {
    expect(window.location.hash).toBe(`#/live?at=${NOW - HOUR}`);
  });
});

test('a camera that was removed since is not opened; the grid in Playback is', async () => {
  rememberCamera('removed');
  open('');

  await waitFor(() => {
    expect(window.location.hash).toBe(`#/live?at=${NOW - HOUR}`);
  });
});

test('a camera with nothing in that hour opens at its newest recording', async () => {
  // Nothing is recorded in the last hour; the newest footage ends 70 minutes ago.
  const quiet = (path: string, body: unknown) => {
    if (path.includes('/footage/extent')) {
      return {
        streams: [
          {
            role: 'main',
            start: new Date(NOW - 5 * HOUR).toISOString(),
            end: new Date(NOW - 70 * 60_000).toISOString(),
          },
        ],
      };
    }
    if (path.includes('/coverage')) return { streams: [{ role: 'main', ranges: [] }], drops: [] };
    return body;
  };
  rememberCamera('gate');
  open('', quiet);

  await waitFor(() => {
    // A minute before the end of the newest footage.
    expect(window.location.hash).toBe(`#/live/gate?at=${NOW - 71 * 60_000}`);
  });
});

test('the grid with nothing in that hour in any camera opens at the newest recording', async () => {
  const quiet = (path: string, body: unknown) => {
    if (path.includes('/footage/extent')) {
      return {
        streams: [
          {
            role: 'main',
            start: new Date(NOW - 5 * HOUR).toISOString(),
            end: new Date(NOW - 70 * 60_000).toISOString(),
          },
        ],
      };
    }
    if (path.includes('/coverage')) return { streams: [{ role: 'main', ranges: [] }], drops: [] };
    return body;
  };
  open('', quiet);

  await waitFor(() => {
    expect(window.location.hash).toBe(`#/live?at=${NOW - 71 * 60_000}`);
  });
});

test('the old address keeps the camera and the time', async () => {
  open(`yard?at=${NOW - 3 * HOUR}`);

  await waitFor(() => {
    expect(window.location.hash).toBe(`#/live/yard?at=${NOW - 3 * HOUR}`);
  });
});

test('a camera in the old address without a time is opened an hour ago', async () => {
  open('hall');

  await waitFor(() => {
    expect(window.location.hash).toBe(`#/live/hall?at=${NOW - HOUR}`);
  });
});

test('with no camera at all it opens the grid', async () => {
  const none = (path: string, body: unknown) =>
    new URL(path, 'http://box/').pathname.endsWith('/devices') ? { items: [] } : body;
  open('', none);

  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
});

test('the address is replaced, not added to: Back does not come to the redirect again', async () => {
  const before = window.history.length;
  open('yard');
  await waitFor(() => {
    expect(window.location.hash).toMatch(/^#\/live\/yard\?at=/);
  });

  expect(window.history.length).toBe(before);
});

test('the addresses of the live area: camera, moment and a query that is no moment', () => {
  expect(liveHref()).toBe('#/live');
  expect(liveHref(undefined, 1234.4)).toBe('#/live?at=1234');
  expect(openedIn('?at=1234')).toBeNull();
  expect(atIn('?at=1234')).toBe(1234);
  expect(liveHref('gate')).toBe('#/live/gate');
  expect(liveHref('a b', 1234.4)).toBe('#/live/a%20b?at=1234');
  expect(openedIn('gate?at=5')).toBe('gate');
  expect(openedIn('')).toBeNull();
  expect(openedIn('?at=5')).toBeNull();
  expect(atIn('gate?at=1760000000000')).toBe(1_760_000_000_000);
  expect(atIn('gate')).toBeNull();
  expect(atIn('gate?at=soon')).toBeNull();
  expect(atIn('gate?at=-5')).toBeNull();
  expect(atIn('gate?at=1e15')).toBeNull();
});
