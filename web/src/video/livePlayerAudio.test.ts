import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { FakeAudioSource } from '../audio/fakeAudioSource';
import type { AudioFailure } from '../audio/liveAudio';
import {
  FakeVideo,
  deltaFrame,
  fakeSockets,
  fakeSourceClass,
  initSegment,
  keyframe,
  type FakeBuffer,
  type FakeSocket,
} from './fakes';
import { LivePlayer, type LiveAudio, type LivePlayerOptions } from './livePlayer';
import type { LiveState } from './liveStream';
import type { MediaSourceClass } from './mse';

const INIT = { type: 'init', codec: 'avc1.64001F', width: 640, height: 360 };
const SUB = 'ws://box/api/v1/devices/gate/live/sub';
const MAIN = 'ws://box/api/v1/devices/gate/live/main';
const H264 = 'video/mp4; codecs="avc1.64001F"';

beforeEach(() => {
  vi.useFakeTimers();
  let made = 0;
  vi.spyOn(URL, 'createObjectURL').mockImplementation(() => `blob:${++made}`);
  vi.spyOn(URL, 'revokeObjectURL').mockReturnValue(undefined);
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

/** A tile on `SUB`: started, described at `startMs`, 60 frames in, a shift, then a switch to main. */
function muted(overrides: Partial<LivePlayerOptions> = {}) {
  const videos = [new FakeVideo(), new FakeVideo()] as const;
  const sockets = fakeSockets();
  const sources = fakeSourceClass();
  const player = new LivePlayer({
    url: SUB,
    videos,
    mediaSource: sources.Source,
    createSocket: sockets.create,
    onState: () => undefined,
    onFront: () => undefined,
    sayEveryCatchUp: true,
    ...overrides,
  });
  player.start();
  const describe = (index: number, startMs: number) => {
    const socket = sockets.at(index);
    socket.open();
    socket.text({ ...INIT, startMs });
    socket.binary(initSegment());
    const source = sources.made.at(-1);
    if (!source) throw new Error('no media source was made');
    source.open();
    source.buffer.finish([]);
    return { socket, buffer: source.buffer };
  };
  const feed = (connection: ReturnType<typeof describe>, count: number) => {
    for (let index = 0; index < count; index++) {
      connection.socket.binary(index % 50 === 0 ? keyframe() : deltaFrame());
      connection.buffer.grow(0.04);
    }
  };
  const sub = describe(0, 1_000_000);
  feed(sub, 60);
  sub.socket.text({ type: 'shift', startMs: 1_000_500 });
  feed(sub, 10);
  videos[0].present(2.2);
  player.switchTo(MAIN);
  const main = describe(1, 1_001_800);
  feed(main, 30);
  return {
    player,
    summary: () => ({
      sockets: sockets.opened.map((socket) => socket.url),
      sources: sources.made.map((source) => ({
        mimes: source.mimes,
        appended: source.buffer.appended,
        offset: source.buffer.timestampOffset,
      })),
      seeks: videos.map((video) => video.seeks),
    }),
  };
}

test('a live player without audio appends exactly what it appended before', () => {
  const tile = muted();
  // Recorded from main before the players took audio.
  expect(tile.summary()).toEqual({
    sockets: [SUB, `${MAIN}?keyframe=1`],
    sources: [
      { mimes: [H264], appended: [24, ...Array<number>(70).fill(113)], offset: 0 },
      { mimes: [H264], appended: [24, ...Array<number>(30).fill(113)], offset: 0 },
    ],
    seeks: [[], [0.481]],
  });
});

// ---------- With sound ----------

const AUDIO = `${SUB}/audio?codec=aac`;
const AAC = 'audio/mp4; codecs="mp4a.40.2"';

/** Media sources that, as a browser's do, give each SourceBuffer its own buffer. */
function audioSourceClass() {
  const made: FakeAudioSource[] = [];
  class Source extends FakeAudioSource {
    static isTypeSupported = () => true;
    constructor() {
      super();
      made.push(this);
    }
  }
  return { Source: Source satisfies MediaSourceClass, made };
}

const bufferOf = (source: FakeAudioSource, kind: 'video' | 'audio') => {
  const buffer = source.buffers[source.mimes.findIndex((mime) => mime.startsWith(kind))];
  if (!buffer) throw new Error(`no ${kind} buffer`);
  return buffer;
};

function withSound(overrides: Partial<LivePlayerOptions> = {}) {
  const videos = [new FakeVideo(), new FakeVideo()] as const;
  const sockets = fakeSockets();
  const sources = audioSourceClass();
  const failures: AudioFailure[] = [];
  const states: LiveState[] = [];
  const fronts: number[] = [];
  const audio: LiveAudio = {
    url: AUDIO,
    expectedCodec: 'mp4a.40.2',
    support: () => true,
    onFailed: (failure) => failures.push(failure),
  };
  const player = new LivePlayer({
    url: SUB,
    videos,
    mediaSource: sources.Source,
    createSocket: sockets.create,
    onState: (state) => states.push(state),
    onFront: (index) => fronts.push(index),
    sayEveryCatchUp: true,
    audio,
    ...overrides,
  });
  const videoSockets = () => sockets.opened.filter((socket) => !socket.url.includes('/audio'));
  const audioSockets = () => sockets.opened.filter((socket) => socket.url.includes('/audio'));
  /** The server's side of video connection `index`: described at `startMs`, its source open. */
  const describe = (index: number, startMs: number | undefined) => {
    const socket = videoSockets()[index];
    if (!socket) throw new Error(`video socket ${String(index)} was never opened`);
    socket.open();
    socket.text({ ...INIT, startMs });
    socket.binary(initSegment());
    const source = sources.made.at(-1);
    if (!source) throw new Error('no media source was made');
    source.open();
    const video = bufferOf(source, 'video');
    video.finish([]);
    return { socket, source, video };
  };
  const feed = (connection: ReturnType<typeof describe>, count: number, first = 0) => {
    for (let index = first; index < first + count; index++) {
      connection.socket.binary(index % 50 === 0 ? keyframe() : deltaFrame());
      connection.video.grow(0.04);
    }
  };
  /** The audio socket answers: its init and `seconds` of sound into `buffer`. */
  const sound = (socket: FakeSocket, buffer: FakeBuffer, seconds: number) => {
    socket.text({ type: 'audio-init', codec: 'mp4a.40.2' });
    socket.binary([1]);
    buffer.finish([]);
    socket.binary([2]);
    buffer.finish([0, seconds]);
  };
  return {
    player,
    videos,
    sources: sources.made,
    audio,
    failures,
    states,
    fronts,
    videoSockets,
    audioSockets,
    describe,
    feed,
    sound,
  };
}

test('a live player with audio adds the audio buffer before the first video append', () => {
  const tile = withSound();
  tile.player.start();
  // Described at its time zero, the start of the backlog it asked for: the audio starts there too.
  const connection = tile.describe(0, 1_000_000);

  expect(tile.audioSockets().map((socket) => socket.url)).toEqual([`${AUDIO}&from=1000000`]);
  // Added with the codec expected, before the video's own buffer and so before its first append.
  expect(connection.source.mimes).toEqual([AAC, H264]);
  expect(bufferOf(connection.source, 'audio').appended).toEqual([]);
  expect(connection.video.appended).toEqual([24]);
});

test('audio that falls a second behind the picture is given up and the picture keeps playing', () => {
  const tile = withSound();
  tile.player.start();
  const connection = tile.describe(0, 1_000_000);
  const audioSocket = tile.audioSockets()[0];
  const audio = bufferOf(connection.source, 'audio');
  if (!audioSocket) throw new Error('no audio socket');
  tile.sound(audioSocket, audio, 0.5);

  // The picture goes on to a second past the sound, which stops coming: a second's grace.
  tile.feed(connection, 38);
  expect(tile.failures).toEqual([]);
  vi.advanceTimersByTime(1000);
  // Only the video's appends say how far the picture is: nothing more comes on the audio socket.
  tile.feed(connection, 1, 38);

  expect(tile.failures).toEqual(['behind']);
  expect(audioSocket.closed).toBe(true);
  // Its buffer is out of the media source; the video's stays and takes more.
  expect(connection.source.removedBuffers).toEqual([audio]);
  const appended = connection.video.appended.length;
  tile.feed(connection, 10, 39);
  expect(connection.video.appended).toHaveLength(appended + 10);
  expect(connection.socket.closed).toBe(false);
  expect(tile.states).not.toContain('failed');
  expect(tile.states).not.toContain('reconnecting');
});

test('a video burst that goes in before the audio socket answers does not give the sound up', () => {
  const tile = withSound();
  tile.player.start();
  const connection = tile.describe(0, 1_000_000);
  // Two seconds of backlog in the video's buffer at once; the audio socket has not answered yet.
  tile.feed(connection, 50);
  vi.advanceTimersByTime(200);
  const audioSocket = tile.audioSockets()[0];
  if (!audioSocket) throw new Error('no audio socket');
  tile.sound(audioSocket, bufferOf(connection.source, 'audio'), 2.1);
  vi.advanceTimersByTime(1000);
  tile.feed(connection, 1, 50);

  expect(tile.failures).toEqual([]);
  expect(audioSocket.closed).toBe(false);
});

test('audio that never comes is given up by the video appends alone', () => {
  const tile = withSound();
  tile.player.start();
  const connection = tile.describe(0, 1_000_000);
  tile.feed(connection, 30);
  vi.advanceTimersByTime(1000);
  tile.feed(connection, 1, 30);

  expect(tile.failures).toEqual(['behind']);
  expect(tile.audioSockets()[0]?.closed).toBe(true);
});

test('after the video’s timeline is anchored again the audio socket starts over from the shift', () => {
  const tile = withSound();
  tile.player.start();
  const connection = tile.describe(0, 1_000_000);
  const first = tile.audioSockets()[0];
  const audio = bufferOf(connection.source, 'audio');
  if (!first) throw new Error('no audio socket');
  tile.sound(first, audio, 2);
  tile.feed(connection, 50);

  connection.socket.text({ type: 'shift', startMs: 1_000_500 });
  tile.feed(connection, 1, 50);

  // The video's buffer ended at 2 s when the shift came: that moment on the new time zero.
  expect(first.closed).toBe(true);
  const second = tile.audioSockets()[1];
  expect(second?.url).toBe(`${AUDIO}&from=1002500`);
  // The same buffer, its new timeline placed where the video's was.
  if (!second) throw new Error('no second audio socket');
  second.text({ type: 'audio-init', codec: 'mp4a.40.2' });
  second.binary([1]);
  expect(audio.timestampOffset).toBeCloseTo(2, 9);
  expect(audio.appended).toHaveLength(3);
  expect(connection.source.mimes).toEqual([AAC, H264]);
  expect(tile.failures).toEqual([]);
});

test('a shift with the audio short of the picture starts the new socket where the audio ends, leaving no hole', () => {
  const tile = withSound();
  tile.player.start();
  const connection = tile.describe(0, 1_000_000);
  const first = tile.audioSockets()[0];
  const audio = bufferOf(connection.source, 'audio');
  if (!first) throw new Error('no audio socket');
  tile.sound(first, audio, 1.5);
  tile.feed(connection, 50);

  connection.socket.text({ type: 'shift', startMs: 1_000_500 });
  tile.feed(connection, 1, 50);

  // The audio ended at 1.5 s, the video at 2 s: from 1.5 s, on the new time zero.
  const second = tile.audioSockets()[1];
  expect(second?.url).toBe(`${AUDIO}&from=1002000`);
  if (!second) throw new Error('no second audio socket');
  second.text({ type: 'audio-init', codec: 'mp4a.40.2' });
  second.binary([1]);
  expect(audio.timestampOffset).toBe(1.5);
});

test('a shift with nothing in the audio buffer yet starts the new socket at the video’s edge', () => {
  const tile = withSound();
  tile.player.start();
  const connection = tile.describe(0, 1_000_000);
  tile.feed(connection, 50);

  connection.socket.text({ type: 'shift', startMs: 1_000_500 });
  tile.feed(connection, 1, 50);

  expect(tile.audioSockets()[0]?.closed).toBe(true);
  expect(tile.audioSockets()[1]?.url).toBe(`${AUDIO}&from=1002500`);
});

test('a hole in the audio that the playhead has still to cross gives the sound up', () => {
  const tile = withSound();
  tile.player.start();
  const connection = tile.describe(0, 1_000_000);
  const audioSocket = tile.audioSockets()[0];
  const audio = bufferOf(connection.source, 'audio');
  if (!audioSocket) throw new Error('no audio socket');
  tile.sound(audioSocket, audio, 3);
  tile.feed(connection, 10);

  // A hole behind the playhead is crossed already: nothing to fear.
  audio.ranges = [
    [0, 0.2],
    [0.3, 3],
  ];
  tile.videos[0].playTo(0.35);
  tile.feed(connection, 1, 10);
  expect(tile.failures).toEqual([]);

  // One ahead of it would stall the picture: the sound is given up, its buffer taken out.
  audio.ranges = [
    [0, 1],
    [1.5, 3],
  ];
  tile.feed(connection, 1, 11);
  expect(tile.failures).toEqual(['behind']);
  expect(connection.source.removedBuffers).toEqual([audio]);
});

test('a picture whose stream is stopped for a switch stops its sound too', () => {
  const tile = withSound();
  tile.player.start();
  const sub = tile.describe(0, 1_000_000);
  tile.sound(tile.audioSockets()[0] as FakeSocket, bufferOf(sub.source, 'audio'), 1);
  tile.feed(sub, 25);
  tile.player.switchTo(MAIN);

  // The sub stream reconnects while main is coming: it is stopped, its last picture stays.
  sub.socket.serverCloses(4002);
  vi.advanceTimersByTime(500);
  const again = tile.videoSockets()[2];
  if (!again) throw new Error('no reconnect');
  again.open();
  again.text({ ...INIT, startMs: 1_001_000 });

  expect(tile.audioSockets()[0]?.closed).toBe(true);
});

test('sound set while a stream is prepared lets the prepared one go', () => {
  const tile = withSound({ audio: undefined });
  tile.player.start();
  const sub = tile.describe(0, 1_000_000);
  tile.feed(sub, 25);
  tile.videos[0].present(0.5);
  tile.player.prepare(MAIN);
  const prepared = tile.videoSockets()[1];
  expect(prepared?.url).toBe(`${MAIN}?keyframe=1`);

  tile.player.setAudio(tile.audio);

  expect(prepared?.closed).toBe(true);
  expect(tile.videoSockets()[2]?.url).toBe(`${SUB}?keyframe=1`);
});

test('a server that does not say its time zero gets no audio socket, and the sound fails', () => {
  const tile = withSound();
  tile.player.start();
  const connection = tile.describe(0, undefined);

  expect(tile.audioSockets()).toEqual([]);
  expect(connection.source.mimes).toEqual([H264]);
  expect(tile.failures).toEqual(['unsupported']);
});

test('sound on and off are each a new pair handed over to, and a muted tile opens no audio socket', () => {
  const tile = withSound({ audio: undefined });
  tile.player.start();
  const sub = tile.describe(0, 1_000_000);
  tile.feed(sub, 250);
  tile.videos[0].present(9.48);
  tile.videos[0].present(9.52);
  expect(tile.audioSockets()).toEqual([]);

  // On: the same stream again, with its sound, lined up with the picture on screen.
  expect(tile.player.setAudio(tile.audio)).toBe(true);
  expect(tile.videoSockets().map((socket) => socket.url)).toEqual([SUB, `${SUB}?keyframe=1`]);
  const paired = tile.describe(1, 1_008_000);
  expect(tile.audioSockets().map((socket) => socket.url)).toEqual([`${AUDIO}&from=1008000`]);
  const pairedSocket = tile.audioSockets()[0];
  if (!pairedSocket) throw new Error('no audio socket');
  tile.sound(pairedSocket, bufferOf(paired.source, 'audio'), 3);
  // Both inits are in: the element has its metadata, and takes the hand-over's seek.
  tile.videos[1].readyState = 1;
  tile.videos[1].emit('loadedmetadata');
  tile.feed(paired, 50);
  tile.feed(sub, 5, 250);
  tile.videos[1].seeked(1.64);
  tile.videos[0].present(9.56);
  expect(tile.fronts).toEqual([0, 1]);
  expect(sub.socket.closed).toBe(true);
  expect(pairedSocket.closed).toBe(false);

  // Off: back to a pair without sound, exactly today's tile.
  tile.player.setAudio(null);
  const plain = tile.describe(2, 1_008_000);
  expect(plain.source.mimes).toEqual([H264]);
  expect(tile.audioSockets()).toHaveLength(1);
  tile.feed(plain, 50);
  tile.feed(paired, 5, 50);
  tile.videos[0].seeked(1.68);
  tile.videos[1].present(1.6);
  expect(tile.fronts).toEqual([0, 1, 0]);
  expect(pairedSocket.closed).toBe(true);
});

test('a pair with sound is sent to the picture’s moment only once it has its metadata', () => {
  // Chrome drops a seek of an element with no metadata yet and says no `seeked`: with sound the
  // element has it only once the sound's init is in too, after the video has buffered (Task 13's
  // e2e: the hand-over waited for ever, and the sound never came on screen).
  const tile = withSound({ audio: undefined });
  tile.player.start();
  const sub = tile.describe(0, 1_000_000);
  tile.feed(sub, 250);
  tile.videos[0].present(9.48);
  tile.videos[0].present(9.52);

  tile.player.setAudio(tile.audio);
  const paired = tile.describe(1, 1_008_000);
  tile.feed(paired, 50);
  tile.feed(sub, 5, 250);
  tile.videos[0].present(9.56);
  expect(tile.videos[1].seeks).toEqual([]);

  // The sound's init is in: the element has its metadata, and the hand-over goes on.
  const socket = tile.audioSockets()[0];
  if (!socket) throw new Error('no audio socket');
  const sound = bufferOf(paired.source, 'audio');
  socket.text({ type: 'audio-init', codec: 'mp4a.40.2' });
  socket.binary([1]);
  sound.finish([]);
  tile.videos[1].readyState = 1;
  tile.videos[1].emit('loadedmetadata');
  tile.feed(sub, 5, 255);
  tile.videos[0].present(9.6);
  vi.advanceTimersByTime(200);
  // Only once the sound has media at the picture's moment: before, Chrome drops the seek (the
  // e2e again: `loadedmetadata` came between the sound's init and its first fragment).
  expect(tile.videos[1].seeks).toEqual([]);

  socket.binary([2]);
  sound.finish([0, 1]);
  tile.feed(sub, 2, 260);
  tile.videos[0].present(9.64);
  vi.advanceTimersByTime(200);
  expect(tile.videos[1].seeks).toEqual([]);

  socket.binary([3]);
  sound.finish([0, 3]);
  tile.feed(sub, 2, 262);
  tile.videos[0].present(9.68);
  vi.advanceTimersByTime(200);
  expect(tile.videos[1].seeks.length).toBeGreaterThan(0);
  // Never past where both are buffered: Chrome would clamp it, and the frame lined up would not be the one shown.
  expect(Math.max(...tile.videos[1].seeks)).toBeLessThanOrEqual(2);
});

test('a pair whose sound fails before it is lined up is handed over to as a picture alone', () => {
  const tile = withSound({ audio: undefined });
  tile.player.start();
  const sub = tile.describe(0, 1_000_000);
  tile.feed(sub, 250);
  tile.videos[0].present(9.48);
  tile.videos[0].present(9.52);

  tile.player.setAudio(tile.audio);
  const paired = tile.describe(1, 1_008_000);
  tile.feed(paired, 50);
  const socket = tile.audioSockets()[0];
  if (!socket) throw new Error('no audio socket');
  const sound = bufferOf(paired.source, 'audio');
  socket.text({ type: 'audio-init', codec: 'mp4a.40.2' });
  socket.binary([1]);
  sound.finish([]);
  tile.videos[1].readyState = 1;
  tile.videos[1].emit('loadedmetadata');
  vi.advanceTimersByTime(200);
  expect(tile.videos[1].seeks).toEqual([]);

  // The sound gives up while nothing of it is buffered: its buffer is taken out of the source,
  // and reading it would throw in Chrome. The video alone is what the element plays now.
  Object.defineProperty(sound, 'buffered', {
    get: () => {
      throw new Error('InvalidStateError: removed from its source');
    },
  });
  socket.serverCloses(1011);
  expect(tile.failures).toEqual(['socket']);
  tile.feed(sub, 5, 250);
  tile.videos[0].present(9.56);
  expect(() => vi.advanceTimersByTime(200)).not.toThrow();
  expect(tile.videos[1].seeks.length).toBeGreaterThan(0);
});

test('the same sound set again, as a new object, opens no new pair', () => {
  const tile = withSound();
  tile.player.start();
  const connection = tile.describe(0, 1_000_000);
  tile.feed(connection, 10);
  tile.videos[0].present(0.2);

  expect(tile.player.setAudio({ ...tile.audio })).toBe(false);

  expect(tile.videoSockets()).toHaveLength(1);
  expect(tile.audioSockets()).toHaveLength(1);
});

test('a stopped tile leaves no audio socket open', () => {
  const tile = withSound();
  tile.player.start();
  tile.describe(0, 1_000_000);
  tile.player.switchTo(MAIN);
  tile.describe(1, 1_000_200);
  expect(tile.audioSockets()).toHaveLength(2);

  tile.player.stop();

  expect(tile.audioSockets().every((socket) => socket.closed)).toBe(true);
});
