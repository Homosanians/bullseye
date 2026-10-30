import { afterEach, beforeEach, expect, test, vi, type MockInstance } from 'vitest';
import {
  FakeVideo,
  deltaFrame,
  fakeSockets,
  fakeSourceClass,
  initSegment,
  keyframe,
} from './fakes';
import {
  LivePlayer,
  askingKeyframe,
  CLOCK_AGREEMENT_MS,
  LEAD_IN_LIMIT_MS,
  PREPARE_IDLE_MS,
  RETIRE_MS,
  SWITCH_LIMIT_MS,
  SWITCH_START_MS,
  type LivePlayerOptions,
} from './livePlayer';
import { HOLD_LIMIT_MS } from './handOver';
import { PATIENT_RATE } from './mse';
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
    sayEveryCatchUp: true,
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
  // The test's playhead stays at 0 while 2 s are buffered: the picture catches up by speed, said so, no jump.
  expect(names()).toEqual(['connecting', 'playing', 'catchingUp']);
  expect(videos[0].seeks).toEqual([]);
  expect(fronts).toEqual([0]);
  expect(videos[0].src).toBe('blob:1');
  expect(videos[0].plays).toBeGreaterThanOrEqual(1);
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
  // The old picture is let go a moment later, once the other element is in front.
  expect(videos[0].src).toBe('blob:1');
  vi.advanceTimersByTime(RETIRE_MS);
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
  vi.advanceTimersByTime(RETIRE_MS);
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

// ---------- Another stream of the camera: the hand-over ----------

const SUB = 'ws://box/api/v1/devices/gate/live/sub';
const MAIN = 'ws://box/api/v1/devices/gate/live/main';

/** A tile on the sub stream, ten seconds of it buffered, showing 9.48 s and then 9.52 s. */
function onSub(overrides: Partial<LivePlayerOptions> = {}, cameraOffsetMs?: number) {
  const showing: string[] = [];
  const failures: [string, string, string | undefined][] = [];
  const made = tile({
    url: SUB,
    onShowing: (url) => showing.push(url),
    onSwitchFailed: (url, reason, detail) => failures.push([url, reason, detail]),
    ...overrides,
  });
  made.player.start();
  const sub = describesAt(made, 0, 1_000_000, cameraOffsetMs);
  feed(sub, 250, 50);
  made.videos[0].present(9.48);
  made.videos[0].present(9.52);
  return { ...made, sub, showing, failures };
}

/** The server's side of connection `index`, saying its time zero is at `startMs` on its clock. */
function describesAt(
  made: Pick<ReturnType<typeof tile>, 'at' | 'sources'>,
  index: number,
  startMs: number,
  cameraOffsetMs?: number,
) {
  const socket = made.at(index);
  socket.open();
  socket.text({ ...INIT, startMs, cameraOffsetMs });
  socket.binary(initSegment());
  const source = made.sources.at(-1);
  if (!source) throw new Error('no media source was made');
  source.open();
  source.buffer.finish([]);
  return { socket, source, buffer: source.buffer };
}

/** `count` frames of 40 ms, a keyframe every `keyEvery`, each appended as a real buffer would. */
function feed(
  connection: ReturnType<typeof describesAt>,
  count: number,
  keyEvery: number,
  first = 0,
) {
  for (let index = first; index < first + count; index++) {
    connection.socket.binary(index % keyEvery === 0 ? keyframe() : deltaFrame());
    connection.buffer.grow(0.04);
  }
}

test('a switch to main keeps the sub picture on screen, playing, until main is lined up with it', () => {
  const made = onSub();
  const { player, videos, fronts, at, opened, sub, showing, states } = made;

  player.switchTo(MAIN);
  expect(opened).toHaveLength(2);
  expect(at(1).url).toBe(askingKeyframe(MAIN));
  // Main joined at its keyframe 1.52 s before the moment on screen; its cached group arrives.
  const main = describesAt(made, 1, 1_008_000);
  feed(main, 50, 50);
  expect(videos[1].src).toBe('blob:2');
  // Out of sight, paused, sent a little ahead of the sub picture: never shown yet.
  expect(videos[1].plays).toBe(0);
  expect(videos[1].seeks).toHaveLength(1);
  expect(1_008_000 + (videos[1].seeks[0] ?? NaN) * 1000).toBeGreaterThan(1_009_520);
  expect(fronts).toEqual([0]);

  // The sub stream plays on meanwhile; main is decoded three frames after the sub picture.
  feed(sub, 5, 50, 250);
  videos[1].seeked(1.64);
  expect(fronts).toEqual([0]);
  expect(sub.socket.closed).toBe(false);

  // The sub picture reaches the frame before main's: the two change places, main plays on.
  videos[0].present(9.56);
  expect(fronts).toEqual([0, 1]);
  expect(videos[1].plays).toBe(1);
  expect(showing).toEqual([SUB, MAIN]);
  // The sub stream is let go: its socket at once, its media source once main is in front.
  expect(sub.socket.closed).toBe(true);
  expect(videos[0].src).toBe('blob:1');
  vi.advanceTimersByTime(RETIRE_MS);
  expect(videos[0].src).toBe('');
  expect(revoke).toHaveBeenCalledExactlyOnceWith('blob:1');
  // The sub picture fell behind its edge while the test fed it: it said so, rather than jump.
  expect(states.map(([state]) => state)).toEqual([
    'connecting',
    'playing',
    'catchingUp',
    'playing',
  ]);
});

test('main that this device cannot play leaves the sub picture as it is, and says why', () => {
  const failures: [string, string, string | undefined][] = [];
  const only264 = (type: string) => type.includes('avc1');
  const made = tile(
    { url: SUB, onSwitchFailed: (url, reason, detail) => failures.push([url, reason, detail]) },
    only264,
  );
  made.player.start();
  feed(describesAt(made, 0, 1_000_000), 50, 50);

  // Known from the device list: no socket is opened at all.
  made.player.switchTo(MAIN, 'hvc1.1.6.L150.90');
  expect(made.opened).toHaveLength(1);
  // Learnt from the stream: the socket is closed at the description.
  made.player.switchTo(MAIN);
  made.at(1).open();
  made.at(1).text({ ...INIT, codec: 'hvc1.1.6.L150.90', startMs: 1_000_000 });

  expect(made.at(1).closed).toBe(true);
  expect(failures).toEqual([
    [MAIN, 'unsupported', 'hvc1.1.6.L150.90'],
    [MAIN, 'unsupported', 'hvc1.1.6.L150.90'],
  ]);
  expect(made.fronts).toEqual([0]);
  expect(made.videos[0].src).toBe('blob:1');
  expect(made.at(0).closed).toBe(false);
});

test('main that the server does not have, or that is not there in time, leaves the sub picture as it is', () => {
  const { player, at, opened, failures, fronts, videos } = onSub();
  const timersOnSub = vi.getTimerCount();

  player.switchTo(MAIN);
  at(1).open();
  at(1).serverCloses(4004);
  expect(failures).toEqual([[MAIN, 'unavailable', undefined]]);
  vi.advanceTimersByTime(10_000);
  expect(opened).toHaveLength(2);

  // A main that connects and never brings a picture: slow, and kept, then given up.
  player.switchTo(MAIN);
  at(2).open();
  vi.advanceTimersByTime(SWITCH_START_MS);
  expect(failures.at(-1)).toEqual([MAIN, 'slow', undefined]);
  expect(at(2).closed).toBe(false);
  vi.advanceTimersByTime(SWITCH_LIMIT_MS - SWITCH_START_MS);
  expect(failures.at(-1)).toEqual([MAIN, 'timeout', undefined]);
  expect(at(2).closed).toBe(true);

  // Tried again: one socket and one set of timers, whatever was there before.
  const before = failures.length;
  const sockets = opened.length;
  player.switchTo(MAIN);
  expect(opened).toHaveLength(sockets + 1);
  vi.advanceTimersByTime(SWITCH_LIMIT_MS);
  expect(opened).toHaveLength(sockets + 1);
  expect(failures.slice(before)).toEqual([
    [MAIN, 'slow', undefined],
    [MAIN, 'timeout', undefined],
  ]);
  expect(vi.getTimerCount()).toBeLessThanOrEqual(timersOnSub);
  expect(fronts).toEqual([0]);
  expect(videos[0].src).toBe('blob:1');
  // The sub stream is still the one shown (over a minute of this test it has reconnected for
  // silence, as the stand-in sends it no frames).
  expect(player.showing).toBe(SUB);
});

test('a prepared main that is not asked for is let go, without a word', () => {
  const { player, at, opened, failures, fronts, sources, videos } = onSub();

  player.prepare(MAIN);
  feed(describesAt({ at, sources }, 1, 1_008_000), 50, 50);
  // Prepared only: nothing is lined up.
  expect(videos[1].seeks).toEqual([]);
  player.cancelPrepared();

  expect(at(1).closed).toBe(true);
  expect(revoke).toHaveBeenCalledExactlyOnceWith('blob:2');
  expect(failures).toEqual([]);
  expect(fronts).toEqual([0]);
  expect(opened).toHaveLength(2);
  // One left too long is let go by itself.
  player.prepare(MAIN);
  vi.advanceTimersByTime(PREPARE_IDLE_MS);
  expect(at(2).closed).toBe(true);
  expect(failures).toEqual([]);
});

test('a prepared main is lined up at once when asked for, on the same socket', () => {
  const { player, at, opened, fronts, sources, videos } = onSub();
  player.prepare(MAIN);
  feed(describesAt({ at, sources }, 1, 1_008_000), 50, 50);

  player.switchTo(MAIN);
  expect(opened).toHaveLength(2);
  expect(videos[1].seeks).toHaveLength(1);
  videos[1].seeked(1.6);
  videos[0].present(9.56);
  expect(fronts).toEqual([0, 1]);
});

test('back to sub is the same hand-over the other way', () => {
  const { player, at, fronts, sources, videos, showing } = onSub();
  player.switchTo(MAIN);
  feed(describesAt({ at, sources }, 1, 1_008_000), 50, 50);
  videos[1].seeked(1.6);
  videos[0].present(9.56);
  expect(fronts).toEqual([0, 1]);
  videos[1].present(1.64);

  player.switchTo(SUB);
  expect(at(2).url).toBe(askingKeyframe(SUB));
  // Sub's newest keyframe was at 1 008 000 too; its group arrives into the element behind.
  feed(describesAt({ at, sources }, 2, 1_008_000), 50, 50);
  const sentTo = videos[0].seeks.at(-1) ?? NaN;
  expect(sentTo).toBeGreaterThan(1.64);
  // Decoded where it was sent, two frames after the main picture: they change places at once.
  videos[0].seeked(sentTo - 0.001);
  expect(fronts).toEqual([0, 1, 0]);
  expect(showing).toEqual([SUB, MAIN, SUB]);
});

test('a switch asked for during a reconnect of the sub stream takes the element behind, and the sub picture stays', () => {
  const { player, at, opened, fronts, sources, videos, failures } = onSub();
  // The sub stream restarts; its new connection describes itself into the element behind.
  at(0).serverCloses(4001);
  vi.advanceTimersByTime(0);
  describesAt({ at, sources }, 1, 1_011_000);
  expect(videos[1].src).toBe('blob:2');

  player.switchTo(MAIN);
  // The sub reconnect is let go; the old sub picture stays in front.
  expect(at(1).closed).toBe(true);
  expect(revoke).toHaveBeenCalledWith('blob:2');
  expect(videos[0].src).toBe('blob:1');
  expect(at(2).url).toBe(askingKeyframe(MAIN));
  feed(describesAt({ at, sources }, 2, 1_009_000), 50, 50);
  videos[1].seeked(1.6);
  // The front is fed no longer and its buffer ends at 1 010 000: main is shown once decoded.
  vi.advanceTimersByTime(40);
  expect(fronts).toEqual([0, 1]);
  expect(failures).toEqual([]);
  expect(opened).toHaveLength(3);
});

test('a switch that fails after the sub stream was stopped for it brings the sub stream back', () => {
  const { player, at, opened, sources, videos, failures } = onSub();
  at(0).serverCloses(4001);
  vi.advanceTimersByTime(0);
  describesAt({ at, sources }, 1, 1_011_000);
  player.switchTo(MAIN);
  at(2).open();
  at(2).serverCloses(4004);

  expect(failures).toEqual([[MAIN, 'unavailable', undefined]]);
  expect(opened).toHaveLength(4);
  expect(at(3).url).toBe(SUB);
  expect(videos[0].src).toBe('blob:1');
});

test('a tile unmounted in the middle of a hand-over leaves nothing behind', () => {
  const { player, at, sources, videos } = onSub();
  player.switchTo(MAIN);
  feed(describesAt({ at, sources }, 1, 1_008_000), 50, 50);

  player.stop();

  expect(at(0).closed).toBe(true);
  expect(at(1).closed).toBe(true);
  expect(revoke.mock.calls.map(([url]) => url).sort()).toEqual(['blob:1', 'blob:2']);
  expect(videos.map((video) => video.src)).toEqual(['', '']);
  expect(vi.getTimerCount()).toBe(0);
  expect(videos[0].frameCallbacksWaiting).toBe(0);
  expect(videos[1].frameCallbacksWaiting).toBe(0);
});

test('a reconnect of the stream on screen is lined up too, when both connections say their time', () => {
  const { at, sources, videos, fronts } = onSub();
  // Too slow: the new connection starts at the newest keyframe, older than the picture on screen.
  at(0).serverCloses(4002);
  vi.advanceTimersByTime(500);
  feed(describesAt({ at, sources }, 1, 1_008_000), 75, 50);

  // Never the older frames: it is sent ahead of 9.52 s and shown when the old picture is there.
  expect(1_008_000 + (videos[1].seeks[0] ?? NaN) * 1000).toBeGreaterThan(1_009_520);
  videos[1].seeked(1.64);
  expect(fronts).toEqual([0]);
  videos[0].present(9.56);
  expect(fronts).toEqual([0, 1]);
});

test('two streams whose timelines were anchored apart are lined up on the camera’s clock', () => {
  // Main's timeline was anchored 60 ms late: its frame at the camera's 1 009 600 is at 1 009 660.
  const { player, at, sources, videos, fronts } = onSub({}, 0);
  player.switchTo(MAIN);
  feed(describesAt({ at, sources }, 1, 1_008_060, -60), 50, 50);
  // On the camera's clock main's frames lie on sub's grid: sent to 1.6 s, not 1.56 s.
  expect(videos[1].seeks.at(-1)).toBeCloseTo(1.6, 2);
  videos[1].seeked(1.6);

  // The frame after the sub picture at 9.56 s is main's at 1.6 s.
  videos[0].present(9.56);

  expect(fronts).toEqual([0, 1]);
});

test('a switch whose picture is slow to decode lets the sub picture play on after two seconds, says so once, and keeps trying main', () => {
  const made = onSub();
  const { player, videos, fronts, failures, names } = made;
  player.switchTo(MAIN);
  const main = describesAt(made, 1, 1_008_000);
  feed(main, 75, 50);
  // The sub picture is about to pass the moment main is sent to: held.
  videos[0].present(9.56);
  expect(videos[0].paused).toBe(true);
  // Its stream goes on meanwhile: held, it falls 3.4 s behind its newest frame.
  feed(made.sub, 75, 50, 250);
  const seeksOfSub = videos[0].seeks.length;

  vi.advanceTimersByTime(HOLD_LIMIT_MS + 80);
  // Not frozen: it plays on, the tile is told why main is not there yet, and the picture is
  // said to be catching up, by speed: no jump.
  expect(videos[0].paused).toBe(false);
  expect(failures).toEqual([[MAIN, 'slow', undefined]]);
  expect(fronts).toEqual([0]);
  expect(names().at(-1)).toBe('catchingUp');
  expect(videos[0].seeks).toHaveLength(seeksOfSub);
  expect(videos[0].playbackRate).toBeGreaterThan(1);

  // Main decoded ahead of the sub picture: it takes over when the sub picture gets there,
  // seamlessly. (1.3 s behind its own newest frame, and caught up by speed from there.)
  videos[1].seeked(1.7);
  expect(fronts).toEqual([0]);
  videos[0].present(9.64);
  expect(fronts).toEqual([0, 1]);
  expect(names().at(-1)).toBe('catchingUp');
});

test('main taken over after an overdue hold, seconds behind its edge, catches up by speed and never jumps while live', () => {
  const made = onSub();
  const { player, videos, fronts, names } = made;
  player.switchTo(MAIN);
  // Main's stream reaches 5 s while its picture is decoded at 1.7 s: 3.3 s behind.
  const main = describesAt(made, 1, 1_008_000);
  feed(main, 125, 50);
  videos[0].present(9.56);
  vi.advanceTimersByTime(HOLD_LIMIT_MS + 80);
  videos[1].seeked(1.7);
  const seeksOfMain = videos[1].seeks.length;
  videos[0].present(9.64);
  expect(fronts).toEqual([0, 1]);

  // Said to be catching up, faster than its pace, and no jump to its edge.
  expect(names().at(-1)).toBe('catchingUp');
  expect(videos[1].playbackRate).toBe(PATIENT_RATE);
  feed(main, 25, 50, 125);
  expect(videos[1].seeks).toHaveLength(seeksOfMain);
  expect(names().at(-1)).toBe('catchingUp');

  // At its edge: live, at its own pace, still without a jump.
  videos[1].playTo(6 - 0.5);
  feed(main, 1, 50, 150);
  expect(videos[1].seeks).toHaveLength(seeksOfMain);
  expect(videos[1].playbackRate).toBe(1);
  expect(names().at(-1)).toBe('playing');
});

test('a later word of the camera’s clock between fragments is the one used', () => {
  const { player, at, sources, videos, fronts, sub } = onSub({}, 500);
  // The sub connection learns that the camera's clock is 0 ms from its timeline after all.
  sub.socket.text({ type: 'clock', cameraOffsetMs: 0 });
  player.switchTo(MAIN);
  feed(describesAt({ at, sources }, 1, 1_008_060, -60), 50, 50);
  videos[1].seeked(1.6);

  videos[0].present(9.56);

  expect(fronts).toEqual([0, 1]);
});

test('streams whose camera clocks disagree by more than a second are lined up on the server’s clock', () => {
  const { player, at, sources, videos, fronts } = onSub({}, 0);
  player.switchTo(MAIN);
  // A camera whose sender reports say nothing sensible: 5 s apart for one camera.
  feed(describesAt({ at, sources }, 1, 1_008_060, CLOCK_AGREEMENT_MS + 4000), 50, 50);

  // On the server's clock main's frames lie at 1 008 060 + 40 k: it is sent to 1 009 620 (1.56 s),
  // where on the camera's clock it would have been sent to 1.6 s.
  expect(videos[1].seeks.at(-1)).toBeCloseTo(1.56, 2);
  videos[1].seeked(1.56);
  videos[0].present(9.56);
  expect(fronts).toEqual([0, 1]);
});

// ---------- The first picture: the live moment, not the burst's keyframe (Task 37) ----------

/** Connection `index` described with a burst that reaches `backlogMs`, its metadata in. */
function describesBurst(made: ReturnType<typeof tile>, index: number, backlogMs?: number) {
  const socket = made.at(index);
  socket.open();
  socket.text({ ...INIT, startMs: 1_000_000, backlogMs });
  socket.binary(initSegment());
  const source = made.sources.at(-1);
  if (!source) throw new Error('no media source was made');
  source.open();
  made.videos[made.fronts.at(-1) === 1 ? 1 : 0].readyState = 1;
  source.buffer.finish([]);
  return { socket, source, buffer: source.buffer };
}

test('a tile’s first picture is the live moment: the end of the burst less the live edge, never its keyframe', () => {
  const made = tile();
  made.player.start();
  describesBurst(made, 0, 9_000);

  // Sent there before any frame is in: the browser decodes the group up to it out of sight.
  expect(made.videos[0].seeks).toEqual([8.5]);
  expect(made.fronts).toEqual([0]);
});

test('a first picture on its way to the live moment says catching up, and live once it is there', () => {
  const made = tile();
  made.player.start();
  const burst = describesBurst(made, 0, 9_000);
  made.videos[0].seeking = true;
  feed(burst, 3, 50);
  expect(made.names()).toEqual(['connecting', 'catchingUp']);

  // Decoded there, and at its edge: live.
  made.videos[0].readyState = 2;
  made.videos[0].seeked(8.5);
  feed(burst, 1, 50, 3);
  expect(made.names()).toEqual(['connecting', 'catchingUp', 'playing']);
});

test('the element is hidden until its first picture is decoded at the live moment', () => {
  const hidden: [number, boolean][] = [];
  const made = tile({ onHidden: (index, on) => hidden.push([index, on]) });
  made.player.start();
  describesBurst(made, 0, 9_000);
  expect(hidden).toEqual([[0, true]]);

  // A frame the browser drew on the way does not show it: only the decoded moment does.
  made.videos[0].seeking = true;
  made.videos[0].readyState = 2;
  made.videos[0].emit('loadeddata');
  expect(hidden).toEqual([[0, true]]);
  made.videos[0].seeked(8.5);
  expect(hidden).toEqual([
    [0, true],
    [0, false],
  ]);

  // A short burst starts at its keyframe, which is live: nothing to hide. A stop shows it again.
  const short: [number, boolean][] = [];
  const other = tile({ onHidden: (index, on) => short.push([index, on]) });
  other.player.start();
  describesBurst(other, 0, 300);
  expect(short).toEqual([]);
  const stopped: [number, boolean][] = [];
  const third = tile({ onHidden: (index, on) => stopped.push([index, on]) });
  third.player.start();
  describesBurst(third, 0, 9_000);
  third.player.stop();
  expect(stopped).toEqual([
    [0, true],
    [0, false],
  ]);
});

test('a browser without live seekable ranges starts at the keyframe, and its tile gets to live', () => {
  const made = tile();
  made.player.start();
  const socket = made.at(0);
  socket.open();
  socket.text({ ...INIT, startMs: 1_000_000, backlogMs: 9_000 });
  socket.binary(initSegment());
  const source = made.sources.at(-1);
  if (!source) throw new Error('no media source was made');
  Object.assign(source, { setLiveSeekableRange: undefined, clearLiveSeekableRange: undefined });
  source.open();
  made.videos[0].readyState = 1;
  source.buffer.finish([]);
  feed({ socket, source, buffer: source.buffer }, 3, 50);
  made.videos[0].readyState = 2;
  made.videos[0].emit('loadeddata');

  expect(made.videos[0].seeks).toEqual([]);
  expect(made.names().at(-1)).toBe('playing');
});

test('a burst within the live edge, and a server that does not say how far it reaches, start at the keyframe', () => {
  for (const backlogMs of [520, undefined]) {
    const made = tile();
    made.player.start();
    describesBurst(made, 0, backlogMs);

    expect(made.videos[0].seeks).toEqual([]);
  }
});

test('a reconnect with a picture on screen is lined up by the hand-over, not sent to the end of its burst', () => {
  const { at, sources, videos } = onSub();
  at(0).serverCloses(4001);
  vi.advanceTimersByTime(0);
  const socket = at(1);
  socket.open();
  socket.text({ ...INIT, startMs: 1_010_000, backlogMs: 9_000 });
  socket.binary(initSegment());
  const source = sources.at(-1);
  if (!source) throw new Error('no media source was made');
  source.open();
  videos[1].readyState = 1;
  source.buffer.finish([]);

  expect(videos[1].seeks).toEqual([]);
});

test('a camera opened on main shows its sub stream first, and main takes over from that picture', () => {
  const showing: string[] = [];
  const made = tile({
    url: MAIN,
    leadIn: { url: SUB, codec: null },
    onShowing: (url) => showing.push(url),
  });
  made.player.start();
  expect(made.opened.map((socket) => socket.url)).toEqual([SUB]);
  expect(showing).toEqual([SUB]);
  // The tile asks for main again (its stream did not change): that is where the lead-in goes.
  made.player.switchTo(MAIN);
  expect(made.opened).toHaveLength(1);

  const sub = describesBurst(made, 0, 1_000);
  feed(sub, 30, 50);
  expect(made.opened).toHaveLength(1);
  made.videos[0].readyState = 2;
  made.videos[0].seeked(0.5);

  // The sub picture is there: main is opened behind it, for the hand-over.
  expect(made.opened.map((socket) => socket.url)).toEqual([SUB, askingKeyframe(MAIN)]);
  expect(sub.socket.closed).toBe(false);
  expect(made.fronts).toEqual([0]);
});

test('sound set during a lead-in begins no hand-over of its own, and says so', () => {
  // The tile tells a failed switch to main from a failed sound hand-over by this answer.
  const made = tile({ url: MAIN, leadIn: { url: SUB, codec: null } });
  made.player.start();
  const sub = describesBurst(made, 0, 1_000);
  feed(sub, 30, 50);

  // The sub picture is not there yet: main, opened after it, is made with the sound as set now.
  const began = made.player.setAudio({
    url: 'ws://box/api/v1/devices/gate/live/main/audio?codec=aac',
    expectedCodec: 'mp4a.40.2',
    support: () => true,
    onFailed: () => undefined,
  });

  expect(began).toBe(false);
  expect(made.opened.map((socket) => socket.url)).toEqual([SUB]);
});

test('a lead-in without a picture is given up, and the stream asked for starts by itself', () => {
  const made = tile({ url: MAIN, leadIn: { url: SUB, codec: null } });
  made.player.start();

  made.at(0).serverCloses(4004);

  expect(made.opened.map((socket) => socket.url)).toEqual([SUB, MAIN]);
  expect(made.at(0).closed).toBe(true);
  expect(made.names()).not.toContain('waiting');
});

test('a lead-in that has not described its stream within a second is given up, this once', () => {
  const made = tile({ url: MAIN, leadIn: { url: SUB, codec: null } });
  made.player.start();
  made.at(0).open();

  vi.advanceTimersByTime(LEAD_IN_LIMIT_MS - 1);
  expect(made.opened).toHaveLength(1);
  vi.advanceTimersByTime(1);
  expect(made.opened.map((socket) => socket.url)).toEqual([SUB, MAIN]);
  expect(made.at(0).closed).toBe(true);

  // Given up for that start only: the player started again leads in again.
  made.player.start();
  expect(made.opened.map((socket) => socket.url)).toEqual([SUB, MAIN, SUB]);
});

test('a lead-in whose media flows is kept past the second until its picture, however long it decodes', () => {
  const made = tile({ url: MAIN, leadIn: { url: SUB, codec: null } });
  made.player.start();
  const sub = describesBurst(made, 0, 15_000);
  feed(sub, 30, 375);

  vi.advanceTimersByTime(5 * LEAD_IN_LIMIT_MS);
  expect(made.opened.map((socket) => socket.url)).toEqual([SUB]);

  made.videos[0].readyState = 2;
  made.videos[0].seeked(14.5);
  expect(made.opened.map((socket) => socket.url)).toEqual([SUB, askingKeyframe(MAIN)]);
});

test('a lead-in this device cannot play is skipped, and so is one for another stream asked for meanwhile', () => {
  const only264 = (type: string) => type.includes('avc1');
  const skipped = tile({ url: MAIN, leadIn: { url: SUB, codec: 'hvc1.1.6.L93.90' } }, only264);
  skipped.player.start();
  expect(skipped.opened.map((socket) => socket.url)).toEqual([MAIN]);

  const elsewhere = tile({ url: MAIN, leadIn: { url: SUB, codec: null } });
  elsewhere.player.start();
  // The tile goes back to sub before the lead-in had its picture: nothing more to lead to.
  elsewhere.player.switchTo(SUB);
  const sub = describesBurst(elsewhere, elsewhere.opened.length - 1, 1_000);
  feed(sub, 30, 50);
  elsewhere.videos[0].readyState = 2;
  elsewhere.videos[0].seeked(0.5);
  expect(elsewhere.opened.every((socket) => socket.url === SUB)).toBe(true);
});

// ---------- Long groups of pictures (Task 49) ----------

test('a start with nothing on screen does not ask for a keyframe; a stream switched to does', () => {
  const plain = tile();
  plain.player.start();

  expect(plain.opened.map((socket) => socket.url)).toEqual([SUB]);
  expect(askingKeyframe('ws://box/live/sub?ticket=1')).toBe(
    'ws://box/live/sub?ticket=1&keyframe=1',
  );
});

test('while a slow switch goes on, the sub picture that falls behind catches up by speed and says so, never by a jump', () => {
  const made = onSub();
  const { player, videos, names, sub } = made;
  player.switchTo(MAIN);
  // Main joined at its keyframe eight seconds before the moment on screen, and takes long to decode.
  const main = describesAt(made, 1, 1_001_520);
  feed(main, 200, 400);
  // The sub picture plays up to the moment main was sent to, is held there as long as it may
  // be, and plays on by itself.
  for (const at of [9.56, 9.6, 9.64, 9.68, 9.72, 9.76]) {
    videos[0].present(at);
    vi.advanceTimersByTime(40);
  }
  vi.advanceTimersByTime(HOLD_LIMIT_MS + 80);
  expect(made.failures.at(-1)?.[1]).toBe('slow');
  expect(names().at(-1)).toBe('playing');
  const seeksOfSub = videos[0].seeks.length;

  // The sub picture stalls (the decoder is busy with main) while two seconds of it come in.
  feed(sub, 50, 400, 250);
  videos[0].emit('waiting');

  expect(videos[0].seeks).toHaveLength(seeksOfSub);
  expect(videos[0].playbackRate).toBe(PATIENT_RATE);
  expect(names().at(-1)).toBe('catchingUp');

  // Played faster to its edge: live again, without a jump.
  videos[0].playTo(12 - 0.5);
  feed(sub, 1, 400, 300);
  expect(videos[0].seeks).toHaveLength(seeksOfSub);
  expect(names().at(-1)).toBe('playing');
});

test('main that took over is patient: a stall, and a lag later too, catch up by speed and say so, never by a jump', () => {
  const made = onSub();
  const { player, videos, fronts, names } = made;
  player.switchTo(MAIN);
  const main = describesAt(made, 1, 1_008_000);
  feed(main, 50, 50);
  videos[1].seeked(1.64);
  videos[0].present(9.56);
  expect(fronts).toEqual([0, 1]);
  videos[1].playTo(1.64);

  // Main stalls right after it took over while two seconds come in: by speed, said as catching up.
  feed(main, 50, 50, 50);
  videos[1].emit('waiting');
  expect(videos[1].seeks).toHaveLength(1);
  expect(names().at(-1)).toBe('catchingUp');
  videos[1].playTo(4 - 0.5);
  feed(main, 1, 50, 100);
  expect(names().at(-1)).toBe('playing');

  // Later, a picture seconds behind catches up by speed again: no live picture jumps while it says live.
  vi.advanceTimersByTime(60_000);
  feed(main, 25, 50, 101);
  expect(videos[1].seeks).toHaveLength(1);
  expect(names().at(-1)).not.toBe('playing');
});

/** Twenty frames as they are made, four seconds of nothing but the server's word, then the four seconds' frames at once. */
function burstAfterGap(sayEveryCatchUp: boolean) {
  const made = tile({ sayEveryCatchUp });
  const { player, videos, names, describes } = made;
  player.start();
  const { socket, buffer } = describes(0);
  let edge = 0;
  const frame = () => {
    socket.binary(edge === 0 ? keyframe() : deltaFrame());
    edge += 0.04;
    buffer.grow(0.04);
  };
  for (let index = 0; index < 20; index++) {
    vi.advanceTimersByTime(40);
    frame();
    videos[0].advance(0.04, edge, 0.04);
  }
  for (let second = 0; second < 4; second++) {
    vi.advanceTimersByTime(1000);
    socket.text({ type: 'alive' });
  }
  videos[0].advance(4, edge, 0.04);
  for (let index = 0; index < 100; index++) frame();
  // And on, as the camera makes them, for two seconds.
  for (let index = 0; index < 50; index++) {
    vi.advanceTimersByTime(40);
    frame();
    videos[0].advance(0.04 * PATIENT_RATE, edge, 0.04);
  }
  return { names, videos };
}

test('a camera that delivers in bursts is not said to be catching up when the picture is current, as the real delivery lead judges it', () => {
  const { names, videos } = burstAfterGap(false);

  expect(videos[0].playbackRate).toBe(PATIENT_RATE);
  expect(names()).not.toContain('catchingUp');
});

test('the same burst is said to be catching up when every catch-up is said', () => {
  const { names } = burstAfterGap(true);

  expect(names()).toContain('catchingUp');
});
