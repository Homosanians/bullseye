import { act, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import type { FeedRow } from '../api/types';
import { LiveSocketContext } from '../video/context';
import { fakeSockets } from '../video/fakes';
import { FAKE_DETECTIONS } from './feedFakeBox';
import { FEED_REFRESH_MS, useFeed } from './useFeed';

const row = (id: string): FeedRow => ({ ...(FAKE_DETECTIONS[0] as FeedRow), id });

test('a new event reads the first page again and keeps the pages read below it', async () => {
  // Page one is a1, a2 (then a3, a4); after the event a0 heads it.
  let first = [row('a1'), row('a2')];
  const fetch: Fetch = (input) => {
    const query = new URL(input, 'https://box.example').searchParams;
    const body =
      query.get('before') === 'a2'
        ? { items: [row('a3'), row('a4')] }
        : { items: first, next: 'a2' };
    return Promise.resolve(Response.json(body));
  };
  const sockets = fakeSockets();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>{children}</LiveSocketContext>
    </ApiContext>
  );
  const cameras = ['gate'];
  const filter = {};
  const { result } = renderHook(() => useFeed('detections', filter, cameras, true), { wrapper });
  await waitFor(() => {
    expect(result.current.rows.map((one) => one.id)).toEqual(['a1', 'a2']);
  });
  act(() => {
    result.current.more();
  });
  await waitFor(() => {
    expect(result.current.rows.map((one) => one.id)).toEqual(['a1', 'a2', 'a3', 'a4']);
  });

  first = [row('a0'), row('a1')];
  vi.useFakeTimers();
  act(() => {
    for (const socket of sockets.opened) {
      socket.open();
      socket.text({
        type: 'event',
        event: { ...row('x'), cameraId: 'gate', kind: 'person', severity: 'info', message: '' },
      });
    }
  });
  await act(async () => {
    await vi.advanceTimersByTimeAsync(FEED_REFRESH_MS + 10);
  });
  vi.useRealTimers();
  await waitFor(() => {
    expect(result.current.rows.map((one) => one.id)).toEqual(['a0', 'a1', 'a2', 'a3', 'a4']);
  });
  expect(result.current.done).toBe(true);
});

test('a first page that lands after a refresh does not take out the event the refresh brought in', async () => {
  // The server's rows: each ask answers what it held when it was asked.
  let stored = [row('a1')];
  let land: (() => void) | null = null;
  const fetch: Fetch = () => {
    const body = { items: stored };
    // The first page is asked before the event comes and lands after the refresh it makes.
    if (land === null) {
      return new Promise((resolve) => {
        land = () => {
          resolve(Response.json(body));
        };
      });
    }
    return Promise.resolve(Response.json(body));
  };
  const sockets = fakeSockets();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>{children}</LiveSocketContext>
    </ApiContext>
  );
  const filter = {};
  vi.useFakeTimers();
  const { result } = renderHook(() => useFeed('detections', filter, null, true), { wrapper });
  expect(land).not.toBeNull();
  stored = [row('x'), row('a1')];
  act(() => {
    for (const socket of sockets.opened) {
      socket.open();
      socket.text({
        type: 'event',
        event: { ...row('x'), cameraId: 'gate', kind: 'person', severity: 'info', message: '' },
      });
    }
  });
  await act(async () => {
    await vi.advanceTimersByTimeAsync(FEED_REFRESH_MS + 10);
  });
  await act(async () => {
    land?.();
    await vi.advanceTimersByTimeAsync(10);
  });
  vi.useRealTimers();
  await waitFor(() => {
    expect(result.current.rows.map((one) => one.id)).toEqual(['x', 'a1']);
  });
});

test('a custom time made again with the same instants does not ask again', async () => {
  let asks = 0;
  const fetch: Fetch = () => {
    asks += 1;
    return Promise.resolve(Response.json({ items: [row('a1')] }));
  };
  const api = createApiClient({ fetch });
  const sockets = fakeSockets();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>{children}</LiveSocketContext>
    </ApiContext>
  );
  const filter = {};
  const clock = { day: () => ({ fromMs: 0, toMs: 1 }) };
  // A new object each render, the same two instants.
  const { result, rerender } = renderHook(
    () => useFeed('detections', filter, null, true, { from: 1000, to: 2000 }, clock),
    { wrapper },
  );
  await waitFor(() => {
    expect(result.current.rows.map((one) => one.id)).toEqual(['a1']);
  });
  rerender();
  rerender();
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(asks).toBe(1);
});

// A failed first page is asked for again by the list's LoadFailure when the server answers again;
// the socket coming back with it must not read it a second time (review of PR 454).
test('a failed first page is not read again by the socket coming back: LoadFailure asks once', async () => {
  let reads = 0;
  const fetch: Fetch = () => {
    reads += 1;
    return Promise.resolve(new Response('down', { status: 503 }));
  };
  const sockets = fakeSockets();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>{children}</LiveSocketContext>
    </ApiContext>
  );
  const filter = {};
  const { result } = renderHook(() => useFeed('detections', filter, null, true), { wrapper });
  await waitFor(() => {
    expect(result.current.failed).toBe(true);
  });
  expect(reads).toBe(1);

  vi.useFakeTimers();
  act(() => {
    sockets.at(0).open();
    sockets.at(0).serverCloses(1006);
  });
  await act(async () => {
    await vi.advanceTimersByTimeAsync(1000);
  });
  act(() => {
    sockets.at(-1).open();
  });
  await act(async () => {
    await vi.advanceTimersByTimeAsync(FEED_REFRESH_MS + 10);
  });
  vi.useRealTimers();

  expect(reads).toBe(1);
  expect(result.current.failed).toBe(true);
});
