import { act, renderHook } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { LiveSocketContext } from '../video/context';
import type { WebSocketLike } from '../video/liveStream';
import { useEventStream } from '../events/eventChannel';
import { scan } from './logsData';

afterEach(() => {
  vi.useRealTimers();
});

const row = (id: string) => ({ id });

test('a next that did not move ends the scan instead of looping', async () => {
  const asked: (string | undefined)[] = [];
  const fetchPage = (before: string | undefined) => {
    asked.push(before);
    // A server that keeps answering the cursor it was given.
    return Promise.resolve({ items: [], next: 'same' });
  };

  const page = await scan(fetchPage, () => true, 'same');

  expect(page.cursor).toBeNull();
  expect(asked).toEqual(['same']);
});

test('a next that moves is followed, and the rows kept are the ones that pass', async () => {
  const answers: Record<string, { items: { id: string }[]; next?: string }> = {
    start: { items: [], next: 'h1' },
    h1: { items: [row('a'), row('b')], next: 'h2' },
    h2: { items: [] },
  };
  const asked: string[] = [];
  const page = await scan(
    (before) => {
      asked.push(before ?? 'start');
      return Promise.resolve(answers[before ?? 'start'] ?? { items: [] });
    },
    (item) => item.id !== 'b',
    undefined,
  );

  expect(asked).toEqual(['start', 'h1', 'h2']);
  expect(page.rows).toEqual([row('a')]);
  expect(page.cursor).toBeNull();
});

class Socket implements WebSocketLike {
  binaryType = '';
  onopen: (() => void) | null = null;
  onmessage: ((event: { data: unknown }) => void) | null = null;
  onclose: ((event: { code: number }) => void) | null = null;
  onerror: (() => void) | null = null;
  close() {
    this.onclose = null;
  }
}

function stream() {
  const sockets: Socket[] = [];
  const onResync = vi.fn();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <LiveSocketContext
      value={() => {
        const socket = new Socket();
        sockets.push(socket);
        return socket;
      }}
    >
      {children}
    </LiveSocketContext>
  );
  const view = renderHook(
    () => {
      useEventStream(true, 'ws://box/events/stream', vi.fn(), onResync);
    },
    { wrapper },
  );
  return { sockets, onResync, ...view };
}

const hangUp = (socket: Socket | undefined, code: number) => {
  act(() => socket?.onclose?.({ code }));
};
const wait = (ms: number) => {
  act(() => {
    vi.advanceTimersByTime(ms);
  });
};

test('the stream waits longer after each drop, up to 5 seconds, and starts over after a good connection', () => {
  vi.useFakeTimers();
  const { sockets } = stream();
  expect(sockets).toHaveLength(1);

  // 500, 1000, 2000, 4000, then 5000 ms and no more.
  let count = 1;
  for (const delay of [500, 1000, 2000, 4000, 5000, 5000]) {
    hangUp(sockets[count - 1], 4002);
    wait(delay - 1);
    expect(sockets, `before ${delay} ms`).toHaveLength(count);
    wait(1);
    count += 1;
    expect(sockets, `after ${delay} ms`).toHaveLength(count);
  }

  // A connection that opened resets the wait.
  act(() => sockets[count - 1]?.onopen?.());
  hangUp(sockets[count - 1], 4002);
  wait(500);
  expect(sockets).toHaveLength(count + 1);
});

test('a reconnect asks for a resync, and the first connection does not', () => {
  vi.useFakeTimers();
  const { sockets, onResync } = stream();

  act(() => sockets[0]?.onopen?.());
  expect(onResync).not.toHaveBeenCalled();

  hangUp(sockets[0], 1006);
  wait(500);
  act(() => sockets[1]?.onopen?.());
  expect(onResync).toHaveBeenCalledTimes(1);
});
