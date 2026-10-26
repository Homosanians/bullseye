import { afterEach, expect, test, vi } from 'vitest';
import { stats } from '../test/streamStats';
import type { VideoReading } from '../video/statsProbe';
import {
  amberFigures,
  copyText,
  getStatsOpen,
  setStatsOpen,
  usualFps,
  type BrowserFigures,
} from './statsLogic';

afterEach(() => {
  vi.restoreAllMocks();
  window.localStorage.clear();
});

const reading = (change: Partial<VideoReading> = {}): VideoReading => ({
  decodedFps: 20,
  droppedFrames: 0,
  totalFrames: 1000,
  bufferAheadSeconds: 0.5,
  width: 2560,
  height: 1440,
  stalls: 0,
  stallMs: 0,
  lastStall: null,
  ...change,
});

test('what a stream usually gives is its best rate, once three are known', () => {
  expect(usualFps([20, 20])).toBeNull();
  expect(usualFps([19, 20, 18])).toBe(19);
  // One spike does not make the baseline.
  expect(usualFps([20, 20, 20, 20, 20, 20, 20, 20, 20, 60])).toBe(20);
});

test('nothing is amber for a healthy stream', () => {
  expect([...amberFigures(stats(), stats(), 20, reading())]).toEqual([]);
});

test('received fps under 80% of the usual is amber, and 80% itself is not', () => {
  expect(amberFigures(stats({ framesPerSecond: 15.9 }), null, 20, null).has('fps')).toBe(true);
  expect(amberFigures(stats({ framesPerSecond: 16 }), null, 20, null).has('fps')).toBe(false);
  // Without a usual rate there is nothing to compare with.
  expect(amberFigures(stats({ framesPerSecond: 1 }), null, null, null).has('fps')).toBe(false);
});

test('more than 1% of the frames dropped is amber', () => {
  expect(
    amberFigures(stats({ framesReceived: 1000, framesDropped: 11 }), null, null, null).has(
      'dropped',
    ),
  ).toBe(true);
  expect(
    amberFigures(stats({ framesReceived: 1000, framesDropped: 10 }), null, null, null).has(
      'dropped',
    ),
  ).toBe(false);
});

test('a last frame older than 2 s is amber', () => {
  expect(amberFigures(stats({ lastFrameAgeMs: 2001 }), null, null, null).has('age')).toBe(true);
  expect(amberFigures(stats({ lastFrameAgeMs: 2000 }), null, null, null).has('age')).toBe(false);
});

test('CPU over 85% of the recorder, the web side or the machine is amber', () => {
  for (const key of ['mediaCpuPercent', 'controlCpuPercent', 'systemCpuPercent'] as const) {
    const busy = stats();
    busy.box[key] = 85.1;
    expect(amberFigures(busy, null, null, null).has('cpu')).toBe(true);
    busy.box[key] = 85;
    expect(amberFigures(busy, null, null, null).has('cpu')).toBe(false);
  }
});

test('a send queue that grows, a send that sticks, or a viewer cut off is amber; a steady one is not', () => {
  const before = stats();
  const grown = stats();
  grown.relay.waitingBytes = 4096;
  expect(amberFigures(grown, before, null, null).has('queue')).toBe(true);
  // The same queue as the poll before: it is not growing.
  expect(amberFigures(grown, grown, null, null).has('queue')).toBe(false);

  const stuck = stats();
  stuck.relay.items = stuck.relay.items.map((item) => ({ ...item, sendingForMs: 1000 }));
  expect(amberFigures(stuck, before, null, null).has('queue')).toBe(true);

  const slower = stats();
  slower.relay.items = slower.relay.items.map((item) => ({ ...item, slowSends: 1 }));
  slower.relay.waitingBytes = 1;
  expect(amberFigures(slower, before, null, null).has('queue')).toBe(true);

  const cut = stats();
  cut.relay.viewersTooSlow = 1;
  expect(amberFigures(cut, before, null, null).has('queue')).toBe(true);
});

test('the browser dropping more than 1% of its frames is amber', () => {
  expect(amberFigures(null, null, null, reading({ droppedFrames: 11 })).has('browserDropped')).toBe(
    true,
  );
  expect(amberFigures(null, null, null, reading({ droppedFrames: 10 })).has('browserDropped')).toBe(
    false,
  );
  expect(
    amberFigures(null, null, null, reading({ droppedFrames: null, totalFrames: null })).size,
  ).toBe(0);
});

const figures = (): BrowserFigures => ({
  video: reading({
    decodedFps: 19.5,
    stalls: 2,
    stallMs: 1800,
    lastStall: { atMs: 0, durationMs: 900 },
  }),
  latencySeconds: 1.25,
  socketBytesPerSecond: 768_000,
  socketReconnects: 1,
  segment: null,
});

test('Copy gives every value as text, and no address, login or URL', () => {
  const text = copyText({
    role: 'main',
    recording: false,
    stats: stats({ lastStall: { start: '2026-10-24T07:59:00.000Z', durationMs: 1500 } }),
    browser: figures(),
    at: new Date('2026-10-24T08:00:00Z'),
  });
  expect(text).toContain('stream: HQ (main), live');
  expect(text).toContain('decoded fps: 19.5');
  expect(text).toContain('buffer ahead: 0.5 s');
  expect(text).toContain('behind live: 1.3 s');
  expect(text).toContain('stalls: 2, 1800 ms in all');
  expect(text).toContain('socket in: 750 KB/s, reconnects 1');
  expect(text).toContain('received fps: 20.00');
  expect(text).toContain('bitrate in: 6000 kbit/s');
  expect(text).toContain('frames received / written / dropped: 1000 / 1000 / 0');
  expect(text).toContain('last stall: 2026-10-24T07:59:00.000Z, 1500 ms');
  expect(text).toContain('send queue (slowest viewer): 0 KB');
  expect(text).toContain('cpu recorder / web: 10.0% / 3.0%');
  expect(text).not.toMatch(/https?:|wss?:|rtsp|\/api\/|\d+\.\d+\.\d+\.\d+/);
});

test('Copy in playback names the segment and leaves out the socket', () => {
  const text = copyText({
    role: 'sub',
    recording: true,
    stats: null,
    browser: {
      ...figures(),
      segment: { startMs: Date.parse('2026-10-24T07:00:00Z'), fetchMs: 42 },
    },
    at: new Date('2026-10-24T08:00:00Z'),
  });
  expect(text).toContain('stream: LQ (sub), playback');
  expect(text).toContain('segment: 2026-10-24T07:00:00.000Z, fetched in 42 ms');
  expect(text).not.toContain('socket in');
  expect(text).toContain('not available');
});

test('the switch is remembered for this browser and survives a storage that refuses', () => {
  expect(getStatsOpen()).toBe(false);
  setStatsOpen(true);
  expect(window.localStorage.getItem('bullseye.statsOverlay')).toBe('1');
  expect(getStatsOpen()).toBe(true);

  vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  setStatsOpen(false);
  expect(getStatsOpen()).toBe(false);
  setStatsOpen(true);
  expect(getStatsOpen()).toBe(true);
});
