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
