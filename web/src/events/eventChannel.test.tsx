import { act, renderHook } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { sessionLost } from '../api/sessionLost';
import type { BoxEventModel } from '../api/types';
import { LiveSocketContext } from '../video/context';
import { fakeSockets } from '../video/fakes';
import { useEventStream } from './eventChannel';

const URL = 'ws://server.example/api/v1/events/stream';

const event: BoxEventModel = {
  id: 'dune-car',
  source: 'server_analytics',
  kind: 'car',
  cameraId: 'dune',
  severity: 'info',
  start: '2026-11-25T12:00:00Z',
  end: null,
  message: '',
};

function listen() {
  const sockets = fakeSockets();
  const onEvent = vi.fn();
  const onResync = vi.fn();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <LiveSocketContext value={sockets.create}>{children}</LiveSocketContext>
  );
  const view = renderHook(
    () => {
      useEventStream(true, URL, onEvent, onResync);
    },
    { wrapper },
  );
  return { sockets, onEvent, onResync, view, live: () => sockets.opened.filter((s) => !s.closed) };
}

const pass = async (ms: number) => {
  for (let left = ms; left > 0; left -= 1000) {
    await act(async () => {
      await vi.advanceTimersByTimeAsync(Math.min(1000, left));
    });
  }
};

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

// A session that ended (4401) leaves the socket closed: connecting again would be refused. Once
// the session is good again (the session check, or a sign-in), the views still mounted hear the
// server again, and read again what came meanwhile.
test('after a session that ended comes back, the channel opens again and the views read again', async () => {
  const box = listen();
  act(() => {
    box.sockets.at(0).open();
    box.sockets.at(0).serverCloses(4401);
  });
  await pass(10_000);
  expect(box.sockets.opened).toHaveLength(1);

  act(() => {
    sessionLost.restored();
  });
  await pass(1000);
  expect(box.sockets.opened).toHaveLength(2);
  act(() => {
    box.sockets.at(1).open();
    box.sockets.at(1).text({ type: 'event', event });
  });

  expect(box.onResync).toHaveBeenCalledTimes(1);
  expect(box.onEvent).toHaveBeenCalledWith(event);
});

// The server says it is alive every 20 s; a socket silent for 45 s is half-open (the network went
// without a close), and is dropped, opened again and read again.
test('a socket silent for 45 s is taken for dead: it is opened again and the views read again', async () => {
  const box = listen();
  act(() => {
    box.sockets.at(0).open();
  });
  // Heartbeats keep it: never handed to the views as an event.
  for (let n = 0; n < 4; n++) {
    await pass(20_000);
    act(() => {
      box.sockets.at(0).text({ type: 'heartbeat' });
    });
  }
  expect(box.sockets.opened).toHaveLength(1);
  expect(box.onEvent).not.toHaveBeenCalled();

  // Then nothing at all.
  await pass(46_000);
  expect(box.sockets.at(0).closed).toBe(true);
  expect(box.sockets.opened).toHaveLength(2);
  act(() => {
    box.sockets.at(1).open();
  });
  expect(box.onResync).toHaveBeenCalledTimes(1);
  expect(box.live()).toHaveLength(1);
});
