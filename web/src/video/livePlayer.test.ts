import { afterEach, beforeEach, expect, test, vi, type MockInstance } from 'vitest';
import {
  FakeVideo,
  deltaFrame,
  fakeSockets,
  fakeSourceClass,
  initSegment,
  keyframe,
} from './fakes';
import { LivePlayer, type LivePlayerOptions } from './livePlayer';
import { STABLE_PLAY_MS, type LiveState } from './liveStream';

const INIT = { type: 'init', codec: 'avc1.64001F', width: 640, height: 360 };
const H264 = 'video/mp4; codecs="avc1.64001F"';

let revoke: MockInstance<typeof URL.revokeObjectURL>;

beforeEach(() => {
  vi.useFakeTimers();
  let made = 0;
  vi.spyOn(URL, 'createObjectURL').mockImplementation(() => `blob:${++made}`);
  revoke = vi.spyOn(URL, 'revokeObjectURL').mockReturnValue(undefined);
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

function tile(
  overrides: Partial<LivePlayerOptions> = {},
  supported: (type: string) => boolean = () => true,
) {
  const videos = [new FakeVideo(), new FakeVideo()] as const;
  const sockets = fakeSockets();
  const sources = fakeSourceClass(supported);
  const states: [LiveState, string | undefined][] = [];
  const fronts: number[] = [];
  const player = new LivePlayer({
    url: 'ws://box/api/v1/devices/gate/live/sub',
    videos,
    mediaSource: sources.Source,
    createSocket: sockets.create,
    onState: (state, detail) => states.push([state, detail]),
    onFront: (index) => fronts.push(index),
    ...overrides,
  });
  /** The server's side of connection `index`: the description and the init segment, source open. */
  const describes = (index: number) => {
    const socket = sockets.at(index);
    socket.open();
    socket.text(INIT);
    socket.binary(initSegment());
    const source = sources.made.at(-1);
    if (!source) throw new Error('no media source was made');
    source.open();
    source.buffer.finish([]);
    return { socket, source, buffer: source.buffer };
  };
  return {
    player,
    videos,
    sockets,
    opened: sockets.opened,
    at: sockets.at,
    sources: sources.made,
    states,
    fronts,
    describes,
    names: () => states.map(([state]) => state),
  };
}

test('a codec this device cannot play never opens a socket, and the tile says which codec', () => {
  const only264 = (type: string) => type.includes('avc1');
  const { player, opened, sources, states } = tile({ codec: 'hvc1.1.6.L150.90' }, only264);

  player.start();
  vi.advanceTimersByTime(60_000);

  expect(opened).toHaveLength(0);
  expect(sources).toHaveLength(0);
  expect(states).toEqual([['unsupported', 'hvc1.1.6.L150.90']]);
});

test('a browser without a media source opens no socket either', () => {
  const { player, opened, states } = tile({ mediaSource: null, codec: 'avc1.64001F' });

  player.start();

  expect(opened).toHaveLength(0);
  expect(states).toEqual([['unsupported', undefined]]);
});

test('a codec learnt only from the stream is checked before anything is played', () => {
  const only264 = (type: string) => type.includes('avc1');
  const { player, opened, at, sources, states } = tile({ codec: null }, only264);
  player.start();
  const socket = at(0);

  socket.open();
  socket.text({ ...INIT, codec: 'hvc1.1.6.L93.90' });
  vi.advanceTimersByTime(60_000);

  expect(socket.closed).toBe(true);
  expect(opened).toHaveLength(1);
  expect(sources).toHaveLength(0);
  expect(states.at(-1)).toEqual(['unsupported', 'hvc1.1.6.L93.90']);
});

test('the server’s burst goes through the queue into a media source of the stream’s codec', () => {
  const { player, at, sources, fronts, names, videos } = tile();
  player.start();
  const socket = at(0);
  socket.open();
  socket.text(INIT);
  expect(sources).toHaveLength(1);
  const source = sources[0];
  if (!source) throw new Error('no media source was made');

  // The whole backlog arrives before the media source has even opened.
  socket.binary(initSegment());
  const frames = [keyframe(), ...Array.from({ length: 49 }, deltaFrame)];
  for (const frame of frames) socket.binary(frame);
  expect(source.buffer.appended).toEqual([]);
  source.open();
  expect(source.mimes).toEqual([H264]);
  source.buffer.finish([]);
  for (let done = 0; done < 50; done++) source.buffer.grow(0.04);

  expect(source.buffer.appended).toEqual([
    initSegment().byteLength,
    ...frames.map((frame) => frame.byteLength),
  ]);
  expect(source.buffer.overlapping).toBe(0);
  expect(names()).toEqual(['connecting', 'playing']);
  expect(fronts).toEqual([0]);
  expect(videos[0].src).toBe('blob:1');
  expect(videos[0].plays).toBe(1);
  expect(videos[1].src).toBe('');
});

test('a restarted stream reconnects at once, and the last picture stays until the next one is there', () => {
  const { player, opened, sources, fronts, names, videos, describes } = tile();
  player.start();
  const first = describes(0);
  first.socket.binary(keyframe());
  first.buffer.grow(0.04);

  first.socket.serverCloses(4001);
  vi.advanceTimersByTime(0);
  expect(opened).toHaveLength(2);

  // The new connection has a media source of its own, behind the picture that is showing.
  const second = describes(1);
  expect(sources).toHaveLength(2);
  expect(videos[1].src).toBe('blob:2');
  expect(videos[0].src).toBe('blob:1');
  expect(revoke).not.toHaveBeenCalled();
  expect(fronts).toEqual([0]);

  second.socket.binary(keyframe());
  second.buffer.grow(0.04);
  videos[1].emit('loadeddata');

  expect(fronts).toEqual([0, 1]);
  expect(videos[0].src).toBe('');
  expect(revoke).toHaveBeenCalledExactlyOnceWith('blob:1');
  expect(names()).toEqual(['connecting', 'playing']);
});

test('a connection that ends before its first picture gives its place to the next one', () => {
  const { player, sources, fronts, videos, describes } = tile();
  player.start();
  const first = describes(0);
  first.socket.binary(keyframe());
  first.buffer.grow(0.04);
  first.socket.serverCloses(4001);
  vi.advanceTimersByTime(0);

  describes(1).socket.serverCloses(1006);
  vi.advanceTimersByTime(5000);
  const third = describes(2);

  // The second connection's media source is released; the third takes the same hidden video.
  expect(sources).toHaveLength(3);
  expect(revoke).toHaveBeenCalledExactlyOnceWith('blob:2');
  expect(videos[1].src).toBe('blob:3');
  expect(videos[0].src).toBe('blob:1');

  third.socket.binary(keyframe());
  third.buffer.grow(0.04);
  videos[1].emit('loadeddata');
  expect(fronts).toEqual([0, 1]);
  expect(videos[0].src).toBe('');
});

test('a tile unmounted in the middle of an append leaves nothing behind', () => {
  const { player, opened, videos, describes } = tile();
  player.start();
  const { socket, buffer } = describes(0);
  socket.binary(keyframe());
  socket.binary(deltaFrame());
  expect(buffer.updating).toBe(true);

  player.stop();

  expect(socket.closed).toBe(true);
  expect(socket.onmessage).toBeNull();
  expect(socket.onclose).toBeNull();
  expect(buffer.aborted).toBe(1);
  expect(videos[0].src).toBe('');
  expect(revoke).toHaveBeenCalledExactlyOnceWith('blob:1');

  // Whatever still arrives finds nobody.
  const appended = [...buffer.appended];
  buffer.finish([0, 0.04]);
  videos[0].emit('loadeddata');
  videos[0].emit('waiting');
  vi.advanceTimersByTime(60_000);
  expect(buffer.appended).toEqual(appended);
  expect(opened).toHaveLength(1);
  expect(vi.getTimerCount()).toBe(0);
});

test('a tile unmounted while two connections overlap releases both media sources', () => {
  const { player, videos, describes } = tile();
  player.start();
  const first = describes(0);
  first.socket.binary(keyframe());
  first.buffer.grow(0.04);
  first.socket.serverCloses(4001);
  vi.advanceTimersByTime(0);
  const second = describes(1);

  player.stop();

  expect(second.socket.closed).toBe(true);
  expect(revoke.mock.calls.map(([url]) => url).sort()).toEqual(['blob:1', 'blob:2']);
  expect(videos.map((video) => video.src)).toEqual(['', '']);
});

test('video the browser cannot decode is said so and fetched again after a wait, into a new media source', () => {
  const { player, opened, sources, states, describes } = tile();
  player.start();
  const first = describes(0);
  first.socket.binary(keyframe());

  first.buffer.dispatchEvent(new Event('error'));

  expect(first.socket.closed).toBe(true);
  expect(states.at(-1)).toEqual(['failed', 'The browser could not decode the video.']);
  vi.advanceTimersByTime(499);
  expect(opened).toHaveLength(1);
  vi.advanceTimersByTime(1);
  expect(opened).toHaveLength(2);

  const second = describes(1);
  expect(sources).toHaveLength(2);
  second.socket.binary(keyframe());
  expect(states.at(-1)?.[0]).toBe('playing');
});

test('the waits start over only when the picture really moved for five seconds', () => {
  const { player, opened, videos, describes } = tile();
  player.start();

  // Bytes arrive for six seconds, and the playhead stands still.
  const first = describes(0);
  first.socket.binary(keyframe());
  first.buffer.grow(0.04);
  vi.advanceTimersByTime(STABLE_PLAY_MS + 1000);
  first.socket.serverCloses(4002);
  vi.advanceTimersByTime(500);
  expect(opened).toHaveLength(2);

  const second = describes(1);
  second.socket.binary(keyframe());
  second.buffer.grow(0.04);
  second.socket.serverCloses(4002);
  // The second failure in a row: a second, not half of one.
  vi.advanceTimersByTime(999);
  expect(opened).toHaveLength(2);
  vi.advanceTimersByTime(1);

  // This time the picture moves.
  const third = describes(2);
  third.socket.binary(keyframe());
  third.buffer.grow(0.04);
  videos[1].emit('loadeddata');
  videos[1].playTo(4);
  vi.advanceTimersByTime(STABLE_PLAY_MS);
  third.socket.serverCloses(4002);
  vi.advanceTimersByTime(500);
  expect(opened).toHaveLength(4);
});

test('a session that ended takes the picture away', async () => {
  const { player, opened, at, videos, states, describes } = tile({
    checkSession: () => Promise.resolve(false),
  });
  player.start();
  const first = describes(0);
  first.socket.binary(keyframe());
  first.buffer.grow(0.04);
  first.socket.serverCloses(1006);
  await vi.advanceTimersByTimeAsync(500);

  // The upgrade is refused: the cookie is no longer good.
  at(1).serverCloses(1006);
  await vi.advanceTimersByTimeAsync(0);

  expect(states.at(-1)).toEqual(['signedOut', undefined]);
  expect(videos[0].src).toBe('');
  expect(revoke).toHaveBeenCalledExactlyOnceWith('blob:1');
  await vi.advanceTimersByTimeAsync(60_000);
  expect(opened).toHaveLength(2);
});

test('an offline camera is asked for every thirty seconds when its owner says so', () => {
  const { player, opened, at, states } = tile({ waitForStreamMs: 30_000 });
  player.start();

  at(0).open();
  at(0).serverCloses(4004);
  vi.advanceTimersByTime(29_999);
  expect(opened).toHaveLength(1);
  vi.advanceTimersByTime(1);

  expect(opened).toHaveLength(2);
  expect(states.at(-1)?.[0]).toBe('waiting');
});

test('a player that was stopped can be started again', () => {
  const { player, opened, names, describes, fronts } = tile();
  player.start();
  describes(0).socket.binary(keyframe());
  player.stop();

  player.start();
  describes(1).socket.binary(keyframe());

  expect(opened).toHaveLength(2);
  expect(names()).toEqual(['connecting', 'playing', 'connecting', 'playing']);
  expect(fronts).toEqual([0, 0]);
});
