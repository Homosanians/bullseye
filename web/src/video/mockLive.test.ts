import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { LiveStream, type LiveState } from './liveStream';
import { MOCK_LIVE_MARK, createMockLiveSocket, mockLiveScript } from './mockLive';

const LIVE = 'ws://localhost:4173/api/v1/devices';

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

function listen(url: string, script?: Parameters<typeof createMockLiveSocket>[1]) {
  const socket = createMockLiveSocket(url, script);
  const events: string[] = [];
  socket.onopen = () => events.push('open');
  socket.onmessage = ({ data }) =>
    events.push(typeof data === 'string' ? data : `binary ${(data as ArrayBuffer).byteLength}`);
  socket.onclose = ({ code }) => events.push(`close ${code}`);
  return { socket, events };
}

test('the mocked box has no picture: a camera’s stream opens and closes with "no stream yet"', () => {
  const { events } = listen(`${LIVE}/yard/live/sub`);

  expect(events).toEqual([]);
  vi.runAllTimers();

  expect(events).toEqual(['open', 'close 4004']);
});

test('one camera describes its stream and then sends nothing, so a real media source is set up', () => {
  const sub = listen(`${LIVE}/gate/live/sub`);
  const main = listen(`${LIVE}/gate/live/main`);
  vi.runAllTimers();

  expect(sub.events).toEqual([
    'open',
    JSON.stringify({ type: 'init', codec: 'avc1.64001E', width: 640, height: 360 }),
  ]);
  expect(main.events[1]).toBe(
    JSON.stringify({ type: 'init', codec: 'hvc1.1.6.L150.90', width: 3840, height: 2160 }),
  );
});

test('a stream switched to, which asks for a keyframe, is the same stream', () => {
  expect(mockLiveScript(`${LIVE}/gate/live/main?keyframe=1`)).toEqual(
    mockLiveScript(`${LIVE}/gate/live/main`),
  );
  expect(mockLiveScript(`${LIVE}/gate/live/main?keyframe=1`).kind).toBe('silent');
});

test('an address that is no stream of a device, and a preview, have no stream either', () => {
  expect(mockLiveScript('ws://localhost/api/v1/adoptions/adoption-1/preview/main')).toEqual({
    kind: 'no-stream',
  });
  expect(mockLiveScript('ws://localhost/elsewhere')).toEqual({ kind: 'no-stream' });
  expect(mockLiveScript(`${LIVE}/a%20b/live/sub`)).toEqual({ kind: 'no-stream' });
});

test('a test can script a stream: the description, opaque bytes in order, then a close code', () => {
  const { events } = listen(`${LIVE}/yard/live/sub`, {
    kind: 'frames',
    init: { codec: 'avc1.64001E', width: 640, height: 360 },
    frames: 3,
    close: 4001,
  });
  vi.runAllTimers();

  expect(events).toEqual([
    'open',
    JSON.stringify({ type: 'init', codec: 'avc1.64001E', width: 640, height: 360 }),
    'binary 24',
    'binary 1',
    'binary 2',
    'binary 3',
    'close 4001',
  ]);
});

test('a socket that was closed delivers nothing more', () => {
  const { socket, events } = listen(`${LIVE}/gate/live/sub`);

  socket.close();
  vi.runAllTimers();

  expect(events).toEqual([]);
  expect(vi.getTimerCount()).toBe(0);
});

test('a live stream on the mocked socket waits for the camera, and asks again', () => {
  const states: LiveState[] = [];
  let sockets = 0;
  const live = new LiveStream({
    url: `${LIVE}/yard/live/sub`,
    createSocket: (url) => {
      sockets += 1;
      return createMockLiveSocket(url);
    },
    onInit: () => true,
    onData: () => undefined,
    onState: (state) => states.push(state),
  });

  live.start();
  vi.advanceTimersByTime(3500);
  live.stop();

  expect(states).toEqual(['connecting', 'waiting']);
  expect(sockets).toBe(3);
});

test('the mark that proves the mock is not in a production bundle is in the socket', () => {
  expect(createMockLiveSocket(`${LIVE}/gate/live/sub`)).toHaveProperty('label', MOCK_LIVE_MARK);
  expect(MOCK_LIVE_MARK).toBe('sim-live-socket-1');
});
