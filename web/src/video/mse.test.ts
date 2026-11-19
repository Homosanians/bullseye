import { afterEach, beforeEach, expect, test, vi, type MockInstance } from 'vitest';
import { FakeVideo, deltaFrame, fakeSourceClass, initSegment, keyframe } from './fakes';
import { DeliveryLead } from './deliveryLead';
import {
  LIVE_EDGE_SECONDS,
  LIVE_KEEP_SECONDS,
  LIVE_LAG_LIMIT_SECONDS,
  LIVE_MAX_BUFFER_SECONDS,
  GENTLE_RATE,
  HOLD_RELEASE_MS,
  PATIENT_MAX_MS,
  PATIENT_RATE,
  PTZ_EDGE_SECONDS,
  PTZ_LEAVE_RATE,
  PTZ_STALL_STEP_SECONDS,
  MsePlayer,
  type MediaSourceClass,
} from './mse';

const H264 = 'video/mp4; codecs="avc1.64001F"';
const bytes = (length: number) => new ArrayBuffer(length);

// The browser's own classes must fit the interfaces the player is written against.
const REAL_CLASSES_FIT: [
  typeof MediaSource extends MediaSourceClass ? true : never,
  HTMLVideoElement extends ConstructorParameters<typeof MsePlayer>[0] ? true : never,
] = [true, true];

let revoke: MockInstance<typeof URL.revokeObjectURL>;
let create: MockInstance<typeof URL.createObjectURL>;

beforeEach(() => {
  create = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:player');
  revoke = vi.spyOn(URL, 'revokeObjectURL').mockReturnValue(undefined);
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

function player(live = true) {
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass();
  const failures: string[] = [];
  const mse = new MsePlayer(video, Source, {
    live,
    onFailed: (reason) => failures.push(reason),
  });
  const source = () => {
    const first = made[0];
    if (!first) throw new Error('the player made no media source');
    return first;
  };
  return { video, mse, source, buffer: () => source().buffer, failures };
}

/** A player whose source is open and ready for appends. */
async function opened(live = true) {
  const made = player(live);
  const started = made.mse.start(H264);
  made.source().open();
  await started;
  return made;
}

test('the browser’s own classes fit what the player asks of them', () => {
  expect(REAL_CLASSES_FIT).toEqual([true, true]);
});

test('every player has a media source of its own, attached to the video by an object address', () => {
  const { mse, video, source } = player();
  void mse.start(H264);

  expect(create).toHaveBeenCalledWith(source());
  expect(video.src).toBe('blob:player');
  source().open();
  expect(source().mimes).toEqual([H264]);
});

test('appends wait for the source to open and then go in one at a time, in order', async () => {
  const { mse, source, buffer } = player();
  const started = mse.start(H264);
  mse.append(bytes(10));
  mse.append(bytes(20));
  expect(mse.queuedBytes).toBe(30);

  source().open();
  await started;
  expect(buffer().appended).toEqual([10]);
  buffer().finish([0, 1]);
  expect(buffer().appended).toEqual([10, 20]);
  buffer().finish([0, 2]);

  expect(mse.queuedBytes).toBe(0);
  expect(mse.failed).toBeNull();
});

test('a burst of fifty messages is appended in order, never two at once', async () => {
  const { mse, buffer, failures } = await opened();

  // The backlog of the server's GOP cache: everything arrives before the first append is done.
  for (let length = 1; length <= 50; length++) mse.append(bytes(length));
  expect(buffer().appended).toEqual([1]);
  for (let done = 1; done <= 50; done++) buffer().grow(0.04);

  expect(buffer().appended).toEqual(Array.from({ length: 50 }, (_, index) => index + 1));
  expect(buffer().overlapping).toBe(0);
  expect(failures).toEqual([]);
  expect(mse.queuedBytes).toBe(0);
});

test('a live player starts to play by itself', async () => {
  const { video } = await opened();

  expect(video.plays).toBe(1);
});

// ---------- The live edge ----------

test('a live player further behind than the limit catches up by speed, once the burst is in, and never jumps', async () => {
  const { mse, video, buffer } = await opened();

  for (let index = 0; index < 40; index++) mse.append(bytes(1));
  for (let index = 0; index < 39; index++) buffer().grow(0.04);
  // 1.56 s are buffered ahead, and more is queued: no seek for every message of a burst.
  expect(video.seeks).toEqual([]);
  buffer().grow(0.04);

  expect(video.seeks).toEqual([]);
  expect(video.playbackRate).toBe(PATIENT_RATE);
  expect(mse.catchingUp).toBe(true);
});

test('a live player within the limit is left alone', async () => {
  const { mse, video, buffer } = await opened();

  mse.append(bytes(1));
  buffer().finish([0, LIVE_LAG_LIMIT_SECONDS]);

  expect(video.seeks).toEqual([]);
});

test('the limit is the edge plus half a second', () => {
  expect(LIVE_LAG_LIMIT_SECONDS).toBe(LIVE_EDGE_SECONDS + 0.5);
  // Never at the very edge: with no cushion a player stalls on every frame.
  expect(LIVE_EDGE_SECONDS).toBeGreaterThanOrEqual(0.3);
});

test('a camera that paused does not leave the player behind: the pause is a still, not lag, so there is no catching up', async () => {
  const { mse, video, buffer } = await opened();
  mse.append(bytes(1));
  buffer().finish([0, 19.96]);
  mse.append(bytes(1));
  buffer().finish([0, 20]);
  video.seeks.length = 0;
  video.playTo(20);

  // The frame before a three-second pause is three seconds long (the server sends it only when
  // the next one comes).
  mse.append(bytes(1));
  buffer().finish([0, 23]);

  expect(video.seeks).toEqual([]);
  expect(video.playbackRate).toBe(1);
  expect(mse.catchingUp).toBe(false);

  // The frames after it are the live picture: the player is there at once, by a seek over
  // nothing but the still, not by speed.
  mse.append(bytes(1));
  buffer().finish([0, 23.04]);
  expect(video.seeks).toHaveLength(1);
  expect(video.seeks[0]).toBeCloseTo(23, 2);
  expect(video.playbackRate).toBe(1);
  expect(mse.catchingUp).toBe(false);
});

test('two steps of the timeline in a row (a re-anchor after a burst, then another) are both stills: no catching up', async () => {
  const { mse, video, buffer } = await opened();
  for (let index = 1; index <= 3; index++) {
    mse.append(bytes(1));
    buffer().finish([0, 0.04 * index]);
  }
  video.seeks.length = 0;
  video.playTo(0.12);

  // 4 s, then 2.5 s: the second is less than four times the first, but far more than four ordinary frames.
  mse.append(bytes(1));
  buffer().finish([0, 4.12]);
  mse.append(bytes(1));
  buffer().finish([0, 6.62]);
  expect(video.playbackRate).toBe(1);
  expect(mse.catchingUp).toBe(false);

  mse.append(bytes(1));
  buffer().finish([0, 6.66]);
  expect(video.playbackRate).toBe(1);
  expect(mse.catchingUp).toBe(false);
  expect(video.seeks.at(-1)).toBeCloseTo(6.62, 2);
});

/** A live player that keeps a delivery lead, on fake timers, with what it said about catching up. */
async function withLead() {
  vi.useFakeTimers();
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass();
  const said: string[] = [];
  const mse = new MsePlayer(video, Source, {
    live: true,
    deliveryLead: new DeliveryLead(),
    onCatchingUp: () => said.push('catching up'),
    onCaughtUp: () => said.push('caught up'),
  });
  const started = mse.start(H264);
  made[0]?.open();
  await started;
  let edge = 0;
  const frame = (seconds = 0.04) => {
    mse.append(bytes(1));
    edge += seconds;
    made[0]?.buffer.finish([0, edge]);
  };
  // Twenty frames, delivered as they are made.
  for (let index = 0; index < 20; index++) {
    vi.advanceTimersByTime(40);
    frame();
    video.advance(0.04, edge, 0.04);
  }
  return { mse, video, said, frame, edge: () => edge };
}

test('a burst of frames the camera held back is caught up by speed without saying catching up: its end is live', async () => {
  const { mse, video, said, frame, edge } = await withLead();

  // Four seconds of nothing, then the four seconds of frames made meanwhile, in one go.
  vi.advanceTimersByTime(4000);
  video.advance(4, edge(), 0.04);
  for (let index = 0; index < 100; index++) frame();

  expect(video.playbackRate).toBe(PATIENT_RATE);
  expect(said).toEqual([]);

  // Frames then go on as they are made, for three seconds: the burst's end was the camera's own time.
  for (let index = 0; index < 75; index++) {
    vi.advanceTimersByTime(40);
    frame();
    video.advance(0.04 * PATIENT_RATE, edge(), 0.04);
  }
  expect(said).toEqual([]);
  expect(mse.catchingUp).toBe(false);
  vi.useRealTimers();
});

test('frames that stay behind real time after a gap are said to be catching up, once they have for a second', async () => {
  const { mse, video, said, frame, edge } = await withLead();

  // Six seconds of nothing, then only three seconds of frames: the newest is three seconds late.
  vi.advanceTimersByTime(6000);
  video.advance(6, edge(), 0.04);
  for (let index = 0; index < 75; index++) frame();
  expect(video.playbackRate).toBe(PATIENT_RATE);
  expect(said).toEqual([]);

  // And frames go on at the pace they are made, still three seconds late.
  for (let index = 0; index < 50; index++) {
    vi.advanceTimersByTime(40);
    frame();
    video.advance(0.04, edge(), 0.04);
  }
  expect(mse.catchingUp).toBe(true);
  expect(said).toEqual(['catching up']);
  vi.useRealTimers();
});

async function afterReAnchor(rebase: boolean) {
  const { mse, video, said, frame, edge } = await withLead();

  // Four seconds of nothing; the timeline re-anchored and the server moved time zero three seconds on (a shift),
  // so the second that follows is current, though it is three seconds late by the stream's own time.
  vi.advanceTimersByTime(4000);
  video.advance(4, edge(), 0.04);
  if (rebase) mse.rebaseDeliveryLead(3);
  for (let index = 0; index < 25; index++) frame();
  for (let index = 0; index < 50; index++) {
    vi.advanceTimersByTime(40);
    frame();
    video.advance(0.04, edge(), 0.04);
  }
  return said;
}

test('a re-anchor (a shift of time zero) followed by frames that are current is not said to be catching up', async () => {
  expect(await afterReAnchor(true)).toEqual([]);
});

test('the same frames without the shift taken into account would be said to be late', async () => {
  expect(await afterReAnchor(false)).toEqual(['catching up']);
});

test('whenAppended says where the buffer ends once the frames before it are in', async () => {
  vi.useFakeTimers();
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass();
  const mse = new MsePlayer(video, Source, { live: true });
  const started = mse.start(H264);
  made[0]?.open();
  await started;
  const edges: number[] = [];

  mse.append(bytes(1));
  mse.whenAppended((edge) => edges.push(edge));
  mse.append(bytes(1));
  expect(edges).toEqual([]);
  made[0]?.buffer.finish([0, 0.04]);
  expect(edges).toEqual([0.04]);
});

test('a real lag is still caught up by speed: a long stretch of ordinary frames is not a still', async () => {
  const { mse, video, buffer } = await opened();
  mse.append(bytes(1));
  buffer().finish([0, 19.96]);
  mse.append(bytes(1));
  buffer().finish([0, 20]);
  video.seeks.length = 0;
  video.playTo(20);

  // Three seconds of 0.2 s frames arriving at once (a stall of the connection that ended).
  for (let index = 1; index <= 15; index++) {
    mse.append(bytes(1));
    buffer().finish([0, 20 + 0.2 * index]);
  }

  expect(video.seeks).toEqual([]);
  expect(video.playbackRate).toBe(PATIENT_RATE);
  expect(mse.catchingUp).toBe(true);
});

test('five pauses of three seconds between bursts: no catching up, no speed, only seeks over the stills', async () => {
  vi.useFakeTimers();
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass();
  let catchings = 0;
  const mse = new MsePlayer(video, Source, {
    live: true,
    onCatchingUp: () => {
      catchings += 1;
    },
  });
  const started = mse.start(H264);
  made[0]?.open();
  await started;
  const buffer = () => {
    if (!made[0]) throw new Error('no source');
    return made[0].buffer;
  };
  let edge = 0;
  const frame = (seconds: number) => {
    mse.append(bytes(1));
    edge += seconds;
    buffer().finish([0, edge]);
  };

  // The first burst, played as it comes.
  for (let index = 0; index < 20; index++) {
    frame(0.04);
    video.advance(0.04, edge, 0.04);
  }
  for (let pause = 0; pause < 5; pause++) {
    // Nothing comes for three seconds; the playhead reaches the end and waits.
    video.advance(3, edge, 0.04);
    // The frame before the pause arrives with the next one: three seconds long.
    frame(3.04);
    // The burst after the pause, ten frames within a moment.
    for (let index = 0; index < 10; index++) {
      frame(0.04);
      video.advance(0.01, edge, 0.04);
    }
    // No more comes: the burst is shorter than the cushion, and plays all the same.
    expect(video.paused).toBe(true);
    vi.advanceTimersByTime(HOLD_RELEASE_MS);
    expect(video.paused).toBe(false);
    video.advance(0.4, edge, 0.04);
  }

  expect(catchings).toBe(0);
  expect(mse.catchingUp).toBe(false);
  expect(video.playbackRate).toBe(1);
  // One seek per pause, each over the still and to the newest picture, never back.
  expect(video.seeks).toHaveLength(5);
  expect(
    video.seeks.every((time, index) => index === 0 || time > (video.seeks[index - 1] ?? 0)),
  ).toBe(true);
  // And the picture is at most a second behind the newest frame.
  expect(edge - video.currentTime).toBeLessThan(LIVE_LAG_LIMIT_SECONDS);
  vi.useRealTimers();
});

test('a stall with video ahead catches up by speed, never a jump', async () => {
  const { mse, video, buffer } = await opened();
  mse.append(bytes(1));
  buffer().finish([0, 10]);
  video.seeks.length = 0;
  video.playTo(9.2);

  video.emit('waiting');

  expect(video.seeks).toEqual([]);
  expect(video.playbackRate).toBe(PATIENT_RATE);
  expect(mse.catchingUp).toBe(true);
  expect(video.paused).toBe(false);
});

test('a stall while the player is seeking is the seek itself and changes nothing', async () => {
  const { mse, video, buffer } = await opened();
  mse.append(bytes(1));
  buffer().finish([0, 10]);
  video.seeks.length = 0;
  video.playTo(9.2);
  video.seeking = true;

  video.emit('waiting');

  expect(video.seeks).toEqual([]);
  expect(video.paused).toBe(false);
});

test('a stall at the very edge never seeks back: the player holds until the cushion is there again', async () => {
  const { mse, video, buffer } = await opened();
  mse.append(bytes(1));
  buffer().finish([0, 10]);
  video.seeks.length = 0;
  video.playTo(10);

  video.emit('waiting');
  expect(video.seeks).toEqual([]);
  expect(video.paused).toBe(true);

  // One frame arrives: playing it at once would be playing with no cushion.
  mse.append(bytes(1));
  buffer().finish([0, 10.04]);
  expect(video.paused).toBe(true);

  mse.append(bytes(1));
  buffer().finish([0, 10 + LIVE_EDGE_SECONDS]);
  expect(video.paused).toBe(false);
  expect(video.seeks).toEqual([]);
});

test('waiting before anything is buffered is the start, not a stall: nothing is held', async () => {
  const { mse, video, buffer } = await opened();

  video.emit('waiting');
  expect(video.paused).toBe(false);
  mse.append(bytes(1));
  buffer().finish([]);
  video.emit('waiting');

  expect(video.paused).toBe(false);
  expect(video.plays).toBe(1);
  expect(video.seeks).toEqual([]);
});

/**
 * Frames of one length arriving one by one, a frame's length apart, with the video behaving
 * between them as Chrome does (see `FakeVideo.advance`). Counts what a viewer would notice.
 */
function playFrames(made: Awaited<ReturnType<typeof opened>>, seconds: number, count: number) {
  const { mse, video, buffer } = made;
  const seen = { waiting: 0, heldFrames: 0 };
  for (let index = 0; index < count; index++) {
    const edge = (buffer().ranges[0]?.[1] ?? 0) + seconds;
    mse.append(bytes(1));
    buffer().finish([0, edge]);
    if (video.advance(seconds, edge, seconds)) seen.waiting += 1;
    if (video.paused) seen.heldFrames += 1;
  }
  return seen;
}

const edgeOf = (made: Awaited<ReturnType<typeof opened>>) => made.buffer().ranges[0]?.[1] ?? 0;

test.each([
  ['one frame a second', 1],
  ['two frames a second', 0.5],
])(
  'a camera of %s is shown frame by frame: no stall, every frame, one frame behind',
  async (_, frame) => {
    const made = await opened();
    const { video } = made;
    playFrames(made, frame, 4);
    video.seeks.length = 0;
    const plays = video.plays;

    const seen = playFrames(made, frame, 60);

    // It does not play at all: a video cannot play smoothly towards a frame that is not there yet.
    expect(seen.waiting).toBe(0);
    expect(video.paused).toBe(true);
    expect(video.plays).toBe(plays);
    // One seek for each frame, to the middle of the newest one.
    expect(video.seeks).toHaveLength(60);
    expect(video.currentTime).toBeCloseTo(edgeOf(made) - frame / 2, 6);
    expect(
      video.seeks.every((time, index) => index === 0 || time > (video.seeks[index - 1] ?? 0)),
    ).toBe(true);
  },
);

test('a camera of five frames a second plays on, half a second behind, and never stalls', async () => {
  const made = await opened();
  const { video } = made;

  playFrames(made, 0.2, 10);
  video.seeks.length = 0;
  const plays = video.plays;
  const steady = playFrames(made, 0.2, 100);

  expect(steady).toEqual({ waiting: 0, heldFrames: 0 });
  expect(video.seeks).toEqual([]);
  expect(video.plays).toBe(plays);
  const ahead = edgeOf(made) - video.currentTime;
  expect(ahead).toBeGreaterThan(0.2);
  expect(ahead).toBeLessThanOrEqual(LIVE_LAG_LIMIT_SECONDS + 1e-9);
});

test('a camera that slows down is stepped, and one that speeds up again plays again', async () => {
  const made = await opened();
  const { video } = made;
  playFrames(made, 0.2, 10);
  expect(video.paused).toBe(false);

  // Night mode: one frame a second. The second slow frame settles it.
  playFrames(made, 1, 2);
  expect(video.paused).toBe(true);
  expect(video.currentTime).toBeCloseTo(edgeOf(made) - 0.5, 6);
  const stepped = playFrames(made, 1, 10);
  expect(stepped.waiting).toBe(0);
  expect(video.currentTime).toBeCloseTo(edgeOf(made) - 0.5, 6);

  // Day again. It plays as soon as its cushion is there, and then never stalls.
  const plays = video.plays;
  playFrames(made, 0.2, 5);
  expect(video.paused).toBe(false);
  expect(video.plays).toBe(plays + 1);
  video.seeks.length = 0;
  expect(playFrames(made, 0.2, 50)).toEqual({ waiting: 0, heldFrames: 0 });
  expect(video.seeks).toEqual([]);
});

// ---------- Low latency, while a person steers the PTZ ----------

/** A live player that counts what it says, opened. */
async function steerable() {
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass();
  const said = { catchingUp: 0, caughtUp: 0 };
  const mse = new MsePlayer(video, Source, {
    live: true,
    onCatchingUp: () => (said.catchingUp += 1),
    onCaughtUp: () => (said.caughtUp += 1),
  });
  const started = mse.start(H264);
  const source = made[0];
  if (!source) throw new Error('the player made no media source');
  source.open();
  await started;
  return { video, mse, buffer: () => source.buffer, said };
}

/** As `playFrames`, with the clock moving at the video's own rate; also notes every rate it played at. */
function playAtRate(made: Awaited<ReturnType<typeof steerable>>, seconds: number, count: number) {
  const { mse, video, buffer } = made;
  const seen = { waiting: 0, rates: new Set<number>() };
  for (let index = 0; index < count; index++) {
    const edge = (buffer().ranges[0]?.[1] ?? 0) + seconds;
    mse.append(bytes(1));
    buffer().finish([0, edge]);
    seen.rates.add(video.playbackRate);
    if (video.advance(seconds * video.playbackRate, edge, seconds)) seen.waiting += 1;
  }
  return seen;
}

const aheadOf = (made: Awaited<ReturnType<typeof steerable>>) =>
  (made.buffer().ranges[0]?.[1] ?? 0) - made.video.currentTime;

test('steering: the player reaches its nearer edge by speed, says nothing and never seeks', async () => {
  const made = await steerable();
  playAtRate(made, 0.04, 50);
  expect(aheadOf(made)).toBeGreaterThan(0.4);
  made.video.seeks.length = 0;

  made.mse.setLowLatency(true);
  const seen = playAtRate(made, 0.04, 100);

  expect(seen.rates.has(GENTLE_RATE)).toBe(true);
  expect(seen.waiting).toBe(0);
  expect(made.video.seeks).toEqual([]);
  expect(made.video.playbackRate).toBe(1);
  expect(aheadOf(made)).toBeLessThanOrEqual(PTZ_EDGE_SECONDS + 0.05 + 1e-9);
  expect(made.said).toEqual({ catchingUp: 0, caughtUp: 0 });
  expect(made.mse.catchingUp).toBe(false);
});

test('steering keeps at least two and a half frames: cameras of five and ten frames a second do not stall', async () => {
  const ten = await steerable();
  playAtRate(ten, 0.1, 20);
  ten.mse.setLowLatency(true);
  expect(playAtRate(ten, 0.1, 60).waiting).toBe(0);
  expect(ten.video.seeks).toEqual([]);

  const made = await steerable();
  playAtRate(made, 0.2, 20);
  made.video.seeks.length = 0;

  made.mse.setLowLatency(true);
  const seen = playAtRate(made, 0.2, 60);

  expect(seen.waiting).toBe(0);
  expect(made.video.seeks).toEqual([]);
  expect(made.said).toEqual({ catchingUp: 0, caughtUp: 0 });
});

test('steering over: the cushion grows back by playing slower, never by a seek back', async () => {
  const made = await steerable();
  playAtRate(made, 0.04, 50);
  made.mse.setLowLatency(true);
  playAtRate(made, 0.04, 100);
  made.video.seeks.length = 0;

  made.mse.setLowLatency(false);
  const seen = playAtRate(made, 0.04, 150);

  expect(made.video.seeks).toEqual([]);
  expect(seen.waiting).toBe(0);
  expect(seen.rates.has(PTZ_LEAVE_RATE)).toBe(true);
  expect([...seen.rates].every((rate) => rate <= 1)).toBe(true);
  expect(made.video.playbackRate).toBe(1);
  // Read after the clock moved on by a frame: the cushion is that frame more when the next one comes.
  expect(aheadOf(made) + 0.04).toBeGreaterThanOrEqual(LIVE_EDGE_SECONDS - 0.05 - 1e-9);
  expect(made.said).toEqual({ catchingUp: 0, caughtUp: 0 });
});

test('stalls while steering widen the cushion each time, up to the ordinary one: they cannot loop', async () => {
  const made = await steerable();
  const { mse, video, buffer } = made;
  playAtRate(made, 0.04, 50);
  mse.setLowLatency(true);
  playAtRate(made, 0.04, 100);
  video.seeks.length = 0;

  const cushions: number[] = [];
  for (let stall = 0; stall < 4; stall++) {
    // The network hiccups: the playhead reaches the newest frame.
    video.playTo(buffer().ranges[0]?.[1] ?? 0);
    video.emit('waiting');
    expect(video.paused).toBe(true);
    while (video.paused) {
      mse.append(bytes(1));
      buffer().finish([0, (buffer().ranges[0]?.[1] ?? 0) + 0.04]);
    }
    cushions.push(aheadOf(made));
  }

  const wanted = [
    PTZ_EDGE_SECONDS + PTZ_STALL_STEP_SECONDS,
    PTZ_EDGE_SECONDS + 2 * PTZ_STALL_STEP_SECONDS,
    LIVE_EDGE_SECONDS,
    LIVE_EDGE_SECONDS,
  ];
  cushions.forEach((cushion, index) => {
    expect(cushion).toBeGreaterThanOrEqual((wanted[index] ?? 0) - 1e-9);
    expect(cushion).toBeLessThan((wanted[index] ?? 0) + 0.04 + 1e-9);
  });
  expect(video.seeks).toEqual([]);
  expect(made.said).toEqual({ catchingUp: 0, caughtUp: 0 });
  expect(mse.lowLatency).toBe(true);
});

test('steering never adds delay: a camera of three frames a second keeps its ordinary edge', async () => {
  const frame = 1 / 3;
  const ordinary = await steerable();
  const steering = await steerable();
  playAtRate(ordinary, frame, 10);
  playAtRate(steering, frame, 10);
  steering.mse.setLowLatency(true);

  for (let index = 0; index < 30; index++) {
    playAtRate(ordinary, frame, 1);
    playAtRate(steering, frame, 1);
    expect(aheadOf(steering)).toBeLessThanOrEqual(aheadOf(ordinary) + 1e-9);
  }
  expect(steering.video.seeks).toEqual([]);
});

test('a burst while steering is no lag: nothing is said', async () => {
  const made = await steerable();
  const { mse, video, buffer } = made;
  playAtRate(made, 0.04, 50);
  mse.setLowLatency(true);
  playAtRate(made, 0.04, 100);
  const rate = video.playbackRate;

  // Frames the connection held back arrive at once: 0.6 s buffered ahead.
  while (aheadOf(made) < 0.6 - 1e-9) {
    mse.append(bytes(1));
    buffer().finish([0, (buffer().ranges[0]?.[1] ?? 0) + 0.04]);
  }

  expect(made.said).toEqual({ catchingUp: 0, caughtUp: 0 });
  expect(mse.catchingUp).toBe(false);
  expect(video.playbackRate).toBe(rate);
  expect(video.seeks).toEqual([]);
});

test('a player that is not steering keeps the ordinary edge', async () => {
  const made = await steerable();
  playAtRate(made, 0.04, 150);
  expect(made.mse.lowLatency).toBe(false);
  expect(aheadOf(made)).toBeGreaterThanOrEqual(LIVE_EDGE_SECONDS - 0.04 - 1e-9);
});

test('a pace near the border does not flap between the two ways of showing', async () => {
  const stepping = await opened();
  playFrames(stepping, 0.5, 4);
  expect(stepping.video.paused).toBe(true);
  // Slower than the border on the way in; it has to get clearly faster to leave.
  const plays = stepping.video.plays;
  for (const frame of [0.38, 0.42, 0.36, 0.41, 0.33, 0.4]) playFrames(stepping, frame, 1);
  expect(stepping.video.paused).toBe(true);
  expect(stepping.video.plays).toBe(plays);
  playFrames(stepping, 0.25, 4);
  expect(stepping.video.paused).toBe(false);

  const playing = await opened();
  playFrames(playing, 0.2, 10);
  playing.video.seeks.length = 0;
  for (const frame of [0.38, 0.42, 0.36, 0.41, 0.33, 0.39]) playFrames(playing, frame, 1);
  // Never two frames in a row at the border or beyond: it goes on playing.
  expect(playing.video.seeks).toEqual([]);
});

test('one long frame after a pause of the camera does not turn a fast camera into a stepped one', async () => {
  const made = await opened();
  const { video } = made;
  playFrames(made, 0.04, 30);

  playFrames(made, 3, 1);
  const stillEnd = edgeOf(made);
  video.seeks.length = 0;
  playFrames(made, 0.04, 30);

  // No seek at every frame: it plays. The one seek there is, is the one over the still.
  expect(video.seeks).toHaveLength(1);
  expect(video.seeks[0]).toBeCloseTo(stillEnd, 2);
  expect(video.paused).toBe(false);
});

test('a stream that does not start at zero is played from where it starts', async () => {
  const { mse, video, buffer } = await opened();

  mse.append(bytes(1));
  buffer().finish([500, 500.2]);

  expect(video.seeks).toEqual([500]);
});

// ---------- Forgetting the past ----------

/**
 * Appends frames of one second each, with the playhead where a live player has it when the
 * frame lands. The third argument says which seconds start with a keyframe.
 */
function appendSeconds(
  made: Awaited<ReturnType<typeof opened>>,
  count: number,
  isKey: (second: number) => boolean,
) {
  const { mse, video, buffer } = made;
  for (let index = 0; index < count; index++) {
    const [start, edge] = buffer().ranges[0] ?? [0, 0];
    const before = buffer().appended.length;
    mse.append(isKey(edge) ? keyframe() : deltaFrame());
    if (buffer().appended.length === before) {
      // The player asked for a removal first; a real buffer then starts where the removal ended.
      buffer().finish([buffer().removed.at(-1)?.[1] ?? start, edge]);
    }
    video.playTo(edge + 1 - LIVE_EDGE_SECONDS);
    buffer().grow(1);
  }
}

test('a live player forgets what is more than ten seconds behind, up to a keyframe it has seen', async () => {
  const made = await opened();
  const { buffer } = made;
  made.mse.append(initSegment());
  buffer().finish([]);

  // A keyframe every two seconds.
  appendSeconds(made, 15, (second) => second % 2 === 0);
  expect(buffer().removed).toEqual([]);
  appendSeconds(made, 1, (second) => second % 2 === 0);

  // Playing at 15.5 with ten seconds kept: 5.5, and the newest keyframe at or before it is at 4.
  expect(LIVE_KEEP_SECONDS).toBe(10);
  expect(buffer().removed).toHaveLength(1);
  const [start, end] = buffer().removed[0] ?? [NaN, NaN];
  expect(start).toBe(0);
  expect(end).toBeLessThan(4);
  expect(end).toBeGreaterThan(3.99);
});

test('a tile left open for a long time keeps a short buffer', async () => {
  const made = await opened();
  const { buffer, failures } = made;

  appendSeconds(made, 600, (second) => second % 2 === 0);

  const [start, end] = buffer().ranges[0] ?? [NaN, NaN];
  expect(end - start).toBeLessThan(20);
  expect(failures).toEqual([]);
});

test('nothing is removed between keyframes: a camera with long groups keeps the group being shown', async () => {
  const made = await opened();
  const { buffer, failures } = made;

  // One keyframe at the start and no other for a minute.
  appendSeconds(made, 60, (second) => second === 0);

  expect(buffer().removed).toEqual([]);
  expect(failures).toEqual([]);
});

test('a buffer that cannot be trimmed is given up at two minutes, so its owner starts a fresh one', async () => {
  const made = await opened();
  const { buffer, failures, mse } = made;

  appendSeconds(made, LIVE_MAX_BUFFER_SECONDS + 1, (second) => second === 0);

  expect(buffer().removed).toEqual([]);
  expect(failures).toHaveLength(1);
  expect(mse.failed).toMatch(/too long/);
});

test('a player of recordings neither jumps, holds nor trims by itself', async () => {
  const { mse, video, buffer } = await opened(false);

  mse.append(keyframe());
  buffer().finish([0, 40]);
  mse.append(keyframe());
  buffer().finish([0, 80]);
  video.emit('waiting');

  expect(video.seeks).toEqual([]);
  expect(video.plays).toBe(0);
  expect(video.paused).toBe(true);
  expect(buffer().removed).toEqual([]);
});

// ---------- The queue's other steps (recordings, Task 34) ----------

test('the offset and a change of type take their turn in the queue', async () => {
  const { mse, buffer } = await opened(false);

  mse.append(bytes(1));
  mse.setTimestampOffset(60);
  mse.changeType('video/mp4; codecs="hvc1.1.6.L93.90"');
  mse.append(bytes(2));
  expect(buffer().timestampOffset).toBe(0);

  buffer().finish([0, 60]);

  expect(buffer().timestampOffset).toBe(60);
  expect(buffer().types).toEqual(['video/mp4; codecs="hvc1.1.6.L93.90"']);
  expect(buffer().appended).toEqual([1, 2]);
});

test('a full buffer makes room behind the playhead and tries the same bytes again', async () => {
  const { mse, video, buffer } = await opened(false);
  mse.append(bytes(1));
  buffer().finish([0, 120]);
  video.playTo(100);

  buffer().failNext = true;
  mse.append(bytes(7));
  expect(buffer().removed).toEqual([[0, 95]]);
  expect(mse.queuedBytes).toBe(7);
  buffer().finish([95, 120]);
  expect(buffer().appended).toEqual([1, 7]);
  buffer().finish([95, 125]);

  expect(mse.queuedBytes).toBe(0);
  expect(mse.failed).toBeNull();
});

test('a player of recordings makes room only up to a keyframe, and not at all without one', async () => {
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass();
  const keyframes = [0, 40, 80, 120];
  const mse = new MsePlayer(video, Source, {
    keyframeAtOrBefore: (seconds) => keyframes.filter((time) => time <= seconds).at(-1) ?? null,
  });
  const started = mse.start(H264);
  made[0]?.open();
  await started;
  const buffer = made[0]?.buffer;
  if (!buffer) throw new Error('no buffer');
  mse.append(bytes(1));
  buffer.finish([0, 130]);
  video.playTo(100);

  // The latest keyframe at or before 95 s is the one at 80 s.
  buffer.failNext = true;
  mse.append(bytes(7));
  expect(buffer.removed).toEqual([[0, 79.999]]);
  buffer.finish([80, 130]);
  buffer.finish([80, 135]);
  expect(mse.failed).toBeNull();

  // No keyframe far enough behind: nothing is removed, and the player fails.
  keyframes.length = 0;
  buffer.failNext = true;
  mse.append(bytes(7));
  expect(buffer.removed).toHaveLength(1);
  expect(mse.failed).not.toBeNull();
});

test('a buffer that is full again right after room was made fails the player', async () => {
  const { mse, video, buffer, failures } = await opened(false);
  mse.append(bytes(1));
  buffer().finish([0, 120]);
  video.playTo(100);

  buffer().failNext = true;
  mse.append(bytes(7));
  buffer().failNext = true;
  buffer().finish([95, 120]);

  expect(failures).toHaveLength(1);
});

test('a live player whose buffer is full fails, so its owner starts a fresh one', async () => {
  const { mse, buffer, failures } = await opened();

  buffer().failNext = true;
  mse.append(bytes(7));

  expect(buffer().removed).toEqual([]);
  expect(failures).toHaveLength(1);
});

test('a live queue that outgrows its cap fails the player with a reason', async () => {
  const { mse, failures } = await opened();

  mse.append(bytes(1));
  for (let index = 0; index < 40; index++) mse.append(bytes(1024 * 1024));

  expect(mse.failed).toMatch(/behind/);
  expect(failures).toHaveLength(1);
  expect(mse.queuedBytes).toBe(0);
});

test('clearing empties the buffer and what is queued, after the append in flight', async () => {
  const { mse, buffer } = await opened(false);
  mse.append(bytes(1));
  buffer().finish([0, 60]);
  mse.append(bytes(5));
  mse.append(bytes(6));

  let done = false;
  const cleared = mse.clear().then(() => {
    done = true;
  });
  buffer().finish([0, 120]);
  expect(buffer().removed).toEqual([[0, Infinity]]);
  expect(done).toBe(false);
  buffer().finish([]);
  await cleared;

  expect(buffer().appended).toEqual([1, 5]);
  expect(mse.queuedBytes).toBe(0);
});

// ---------- Failing and stopping ----------

test('a video the browser cannot decode fails the player once, whichever way it says so', async () => {
  const first = await opened();
  first.buffer().dispatchEvent(new Event('error'));
  first.video.emit('error');
  first.mse.append(bytes(1));

  expect(first.failures).toHaveLength(1);
  expect(first.mse.failed).not.toBeNull();
  expect(first.buffer().appended).toEqual([]);

  const second = await opened(false);
  second.video.emit('error');
  expect(second.failures).toHaveLength(1);
});

test('a decode failure tells the console and the screen what the browser said, with the buffer type', async () => {
  const logged = vi.spyOn(console, 'error').mockImplementation(() => undefined);
  const { buffer, video, failures } = await opened();
  video.error = { code: 3, message: 'CHUNK_DEMUXER_ERROR_APPEND_FAILED: no track for id 2' };
  buffer().dispatchEvent(new Event('error'));

  expect(failures).toEqual([
    'The browser could not decode the video. (media error 3: CHUNK_DEMUXER_ERROR_APPEND_FAILED: no track for id 2)',
  ]);
  expect(logged).toHaveBeenCalledWith('The browser could not decode the video.', {
    mime: H264,
    code: 3,
    message: 'CHUNK_DEMUXER_ERROR_APPEND_FAILED: no track for id 2',
  });
});

test('stopping in the middle of an append releases the video, the media source and its address', async () => {
  const { mse, video, buffer, source } = await opened();
  mse.append(bytes(3));
  mse.append(bytes(4));
  expect(buffer().updating).toBe(true);

  mse.stop();

  expect(buffer().aborted).toBe(1);
  expect(video.src).toBe('');
  expect(video.loads).toBe(1);
  expect(revoke).toHaveBeenCalledExactlyOnceWith('blob:player');

  // Nothing of the player listens any more: a late event does nothing.
  source().readyState = 'closed';
  buffer().finish([0, 1]);
  video.emit('waiting');
  video.emit('error');
  mse.append(bytes(5));
  expect(buffer().appended).toEqual([3]);
  expect(video.paused).toBe(false);
  expect(mse.failed).toBeNull();

  mse.stop();
  expect(revoke).toHaveBeenCalledTimes(1);
});

test('a player stopped before its source opened never makes a source buffer', () => {
  const { mse, source, video } = player();
  void mse.start(H264);

  mse.stop();
  source().open();

  expect(source().mimes).toEqual([]);
  expect(video.src).toBe('');
  expect(revoke).toHaveBeenCalledExactlyOnceWith('blob:player');
});

test('a player of recordings removes what it is told, after what was queued before', async () => {
  const { mse, buffer } = await opened(false);
  mse.append(bytes(10));
  let removed = false;
  void mse.remove(0, 9.999).then(() => {
    removed = true;
  });

  expect(buffer().removed).toEqual([]);
  buffer().finish([0, 20]);
  expect(buffer().removed).toEqual([[0, 9.999]]);
  await Promise.resolve();
  expect(removed).toBe(false);
  buffer().finish([10, 20]);
  await Promise.resolve();
  expect(removed).toBe(true);
  expect(mse.buffered?.start(0)).toBe(10);
});

test('the player says when everything handed to it is in the buffer', async () => {
  const { mse, buffer } = await opened(false);
  let idle = 0;
  const count = () => {
    idle += 1;
  };
  void mse.whenIdle().then(count);
  await Promise.resolve();
  expect(idle).toBe(1);

  mse.setTimestampOffset(60);
  mse.append(bytes(10));
  mse.append(bytes(20));
  void mse.whenIdle().then(count);
  buffer().finish([60, 70]);
  await Promise.resolve();
  expect(idle).toBe(1);
  buffer().finish([60, 80]);
  await Promise.resolve();
  expect(idle).toBe(2);
  expect(buffer().timestampOffset).toBe(60);
});

test('waiting on a player that stopped, or removing from it, never hangs', async () => {
  const { mse } = await opened(false);
  mse.append(bytes(10));
  const idle = mse.whenIdle();
  mse.stop();

  await expect(idle).resolves.toBeUndefined();
  await expect(mse.whenIdle()).resolves.toBeUndefined();
  await expect(mse.remove(0, 1)).resolves.toBeUndefined();
});

// ---------- Steered: a player that another stream's picture is handed over to ----------

/** A live player whose playhead its owner moves, opened and ready. */
async function steered() {
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass();
  const failures: string[] = [];
  const mse = new MsePlayer(video, Source, {
    live: true,
    steered: true,
    onFailed: (reason) => failures.push(reason),
  });
  const started = mse.start(H264);
  const source = made[0];
  if (!source) throw new Error('the player made no media source');
  source.open();
  await started;
  return { video, mse, buffer: () => source.buffer, failures };
}

test('a steered live player does not play, jump, hold or step by itself', async () => {
  const { mse, video, buffer } = await steered();
  expect(video.plays).toBe(0);

  // The whole cached group arrives: a player of its own would jump to the edge.
  for (let index = 0; index < 50; index++) {
    mse.append(index === 0 ? keyframe() : deltaFrame());
    buffer().grow(0.04);
  }
  video.emit('waiting');
  // Frames of a slow camera: a player of its own would step them.
  for (let index = 0; index < 3; index++) {
    mse.append(deltaFrame());
    buffer().grow(1);
  }

  expect(video.seeks).toEqual([]);
  expect(video.plays).toBe(0);
  expect(video.paused).toBe(true);
});

test('a steered live player keeps a short buffer behind its newest frame, wherever its playhead stands', async () => {
  const { mse, video, buffer, failures } = await steered();
  mse.append(initSegment());
  buffer().finish([]);

  for (let second = 0; second < 300; second++) {
    const [start, edge] = buffer().ranges[0] ?? [0, 0];
    const before = buffer().appended.length;
    mse.append(second % 2 === 0 ? keyframe() : deltaFrame());
    if (buffer().appended.length === before) {
      buffer().finish([buffer().removed.at(-1)?.[1] ?? start, edge]);
    }
    buffer().grow(1);
  }

  // Its playhead never moved from zero, and still the buffer is a short one at the newest frame.
  expect(video.currentTime).toBe(0);
  const [start, end] = buffer().ranges[0] ?? [NaN, NaN];
  expect(end).toBe(300);
  expect(end - start).toBeLessThan(20);
  expect(failures).toEqual([]);
});

test('a steered player that is let go plays and follows the edge as any live player', async () => {
  const { mse, video, buffer } = await steered();
  for (let index = 0; index < 50; index++) {
    mse.append(deltaFrame());
    buffer().grow(0.04);
  }
  video.currentTime = 0.4;
  video.seeks.length = 0;

  mse.steer(false);

  // 2 s buffered and the playhead at 0.4: more than the limit behind, so it plays faster, no jump.
  expect(video.plays).toBeGreaterThanOrEqual(1);
  expect(video.seeks).toEqual([]);
  expect(video.playbackRate).toBe(PATIENT_RATE);
  expect(mse.catchingUp).toBe(true);
  mse.append(deltaFrame());
  buffer().grow(0.04);
  expect(video.seeks).toEqual([]);
});

test('a player let go patiently catches up by speed however far behind, and jumps only after ten seconds more than ten behind', async () => {
  vi.useFakeTimers();
  try {
    const caught: number[] = [];
    const video = new FakeVideo();
    const { Source, made } = fakeSourceClass();
    const mse = new MsePlayer(video, Source, {
      live: true,
      steered: true,
      onCaughtUp: () => caught.push(1),
    });
    const started = mse.start(H264);
    made[0]?.open();
    await started;
    const buffer = made[0]?.buffer;
    if (!buffer) throw new Error('no buffer');
    for (let index = 0; index < 150; index++) {
      mse.append(deltaFrame());
      buffer.grow(0.04);
    }
    // Held at 1.4 s while its stream went on to 6 s: 4.6 s behind, more than a gentle let-go takes.
    video.currentTime = 1.4;
    video.seeks.length = 0;

    mse.steer(false, true, true);
    expect(mse.catchingUp).toBe(true);
    expect(video.seeks).toEqual([]);
    expect(video.playbackRate).toBe(PATIENT_RATE);

    // Ten seconds on, played at 1.5 times: 15 s of video for 10 s of new frames, at its edge.
    video.playTo(1.4 + 15);
    vi.advanceTimersByTime(PATIENT_MAX_MS);
    for (let index = 0; index < 250; index++) {
      mse.append(deltaFrame());
      buffer.grow(0.04);
    }
    expect(video.seeks).toEqual([]);
    expect(video.playbackRate).toBe(1);
    expect(mse.catchingUp).toBe(false);
    expect(caught).toEqual([1]);
  } finally {
    vi.useRealTimers();
  }
});

test('a patient catch-up still more than ten seconds behind after ten seconds jumps, while still catching up', async () => {
  vi.useFakeTimers();
  try {
    const states: boolean[] = [];
    const video = new FakeVideo();
    const { Source, made } = fakeSourceClass();
    const mse = new MsePlayer(video, Source, { live: true, steered: true });
    const started = mse.start(H264);
    made[0]?.open();
    await started;
    const buffer = made[0]?.buffer;
    if (!buffer) throw new Error('no buffer');
    for (let index = 0; index < 400; index++) {
      mse.append(deltaFrame());
      buffer.grow(0.04);
    }
    video.currentTime = 0.5;
    video.seeks.length = 0;
    mse.steer(false, true, true);
    // Played at its own pace only (a browser that could not keep up): 15.5 s behind after 10 s.
    vi.advanceTimersByTime(PATIENT_MAX_MS + 1);
    states.push(mse.catchingUp);
    mse.append(deltaFrame());
    buffer.grow(0.04);
    expect(states).toEqual([true]);
    expect(video.seeks).toHaveLength(1);
    expect(video.seeks[0]).toBeGreaterThan(0.5);
    // Not live in the tick of the jump; live once it landed.
    expect(mse.catchingUp).toBe(true);
    mse.append(deltaFrame());
    buffer.grow(0.04);
    expect(mse.catchingUp).toBe(false);
  } finally {
    vi.useRealTimers();
  }
});

test('a steered player let go gently catches up with its edge by playing faster, not by a jump', async () => {
  const { mse, video, buffer } = await steered();
  for (let index = 0; index < 50; index++) {
    mse.append(deltaFrame());
    buffer().grow(0.04);
  }
  // Lined up 1.6 s behind its newest frame: more than the limit.
  video.currentTime = 0.4;
  video.seeks.length = 0;

  mse.steer(false, true);

  expect(video.seeks).toEqual([]);
  expect(video.playbackRate).toBe(GENTLE_RATE);
  // Where it should be: its own pace again, and from then on the usual rules.
  video.playTo(2 - LIVE_EDGE_SECONDS);
  mse.append(deltaFrame());
  buffer().grow(0.04);
  expect(video.playbackRate).toBe(1);
  expect(video.seeks).toEqual([]);
});

test('a live player says where the keyframe at or before a moment starts', async () => {
  const { mse, buffer } = await steered();
  mse.append(initSegment());
  buffer().finish([]);
  for (let index = 0; index < 100; index++) {
    mse.append(index % 50 === 0 ? keyframe() : deltaFrame());
    buffer().grow(0.04);
  }

  expect(mse.keyframeBefore(1.9)).toBeCloseTo(0, 6);
  expect(mse.keyframeBefore(2.5)).toBeCloseTo(2, 6);
  expect(mse.keyframeBefore(-1)).toBeNull();
});

// ---------- The first picture at the live moment (Task 37) ----------

/** A live player told where its first picture is, its source open. */
async function startingAt(
  startAt: number,
  options: { liveRange?: boolean; caught?: number[] } = {},
) {
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass();
  const mse = new MsePlayer(video, Source, {
    live: true,
    startAt,
    onCaughtUp: () => options.caught?.push(1),
  });
  const started = mse.start(H264);
  const source = made[0];
  if (!source) throw new Error('the player made no media source');
  if (options.liveRange === false) {
    // A browser without live seekable ranges.
    Object.assign(source, { setLiveSeekableRange: undefined, clearLiveSeekableRange: undefined });
  }
  source.open();
  await started;
  return { mse, video, source, buffer: source.buffer };
}

test('a live player told where its first picture is goes there before any frame is in, so the keyframe is never shown', async () => {
  const { mse, video, source, buffer } = await startingAt(1.5);
  mse.append(initSegment());
  mse.append(keyframe());
  mse.append(deltaFrame());
  buffer.finish([]);

  // The element has not taken the metadata in yet: a move now would only be remembered, and
  // the keyframe at zero shown first. No frame goes in meanwhile.
  expect(video.seeks).toEqual([]);
  expect(buffer.appended).toHaveLength(1);

  video.readyState = 1;
  video.emit('loadedmetadata');

  // Nothing is buffered, so the moment is made seekable, then the playhead goes there.
  expect(source.liveRanges).toEqual([[0, 1.5]]);
  expect(video.seeks).toEqual([1.5]);
  expect(buffer.appended).toHaveLength(2);
  buffer.grow(0.04);
  buffer.grow(0.04);
  expect(buffer.appended).toHaveLength(3);

  // At the picture, what is seekable is what is buffered again.
  video.seeked(1.5);
  expect(source.liveRanges).toEqual([[0, 1.5], null]);
});

test('a first picture whose decoding left it behind its edge catches up by playing faster, not by a jump', async () => {
  const { mse, video, buffer } = await startingAt(1.5);
  mse.append(initSegment());
  video.readyState = 1;
  buffer.finish([]);
  expect(video.seeks).toEqual([1.5]);
  video.seeking = true;

  // The burst and two seconds more arrive while the browser decodes up to 1.5 s.
  for (let index = 0; index < 100; index++) {
    mse.append(deltaFrame());
    buffer.grow(0.04);
  }
  expect(video.seeks).toEqual([1.5]);

  video.seeked(1.5);
  mse.append(deltaFrame());
  buffer.grow(0.04);

  // 2.54 s behind its newest frame, more than the limit: faster, and no seek.
  expect(video.seeks).toEqual([1.5]);
  expect(video.playbackRate).toBe(GENTLE_RATE);
});

test('a browser without live seekable ranges starts at the keyframe, as before, and is caught up at once', async () => {
  const caught: number[] = [];
  const { mse, video, buffer } = await startingAt(1.5, { liveRange: false, caught });
  mse.append(initSegment());
  mse.append(keyframe());
  video.readyState = 1;
  buffer.finish([]);

  expect(video.seeks).toEqual([]);
  expect(buffer.appended).toHaveLength(2);
  expect(caught).toEqual([1]);
  expect(mse.catchingUp).toBe(false);
});

test('a steered player, a player of recordings and a start at zero ignore where the first picture is', async () => {
  for (const options of [
    { live: true, steered: true, startAt: 1.5 },
    { live: false, startAt: 1.5 },
    { live: true, startAt: 0 },
  ]) {
    const video = new FakeVideo();
    video.readyState = 1;
    const { Source, made } = fakeSourceClass();
    const mse = new MsePlayer(video, Source, options);
    const started = mse.start(H264);
    made[0]?.open();
    await started;
    mse.append(initSegment());
    mse.append(keyframe());
    made[0]?.buffer.finish([]);

    expect(video.seeks).toEqual([]);
    expect(made[0]?.buffer.appended).toHaveLength(2);
    expect(made[0]?.liveRanges).toEqual([]);
  }
});

test('a camera of one frame a second started at the live moment is then stepped, never moved back', async () => {
  const caught: number[] = [];
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass();
  const mse = new MsePlayer(video, Source, {
    live: true,
    startAt: 4.5,
    onCaughtUp: () => caught.push(video.currentTime),
  });
  const started = mse.start(H264);
  made[0]?.open();
  await started;
  const buffer = made[0]?.buffer;
  if (!buffer) throw new Error('no buffer');
  mse.append(initSegment());
  video.readyState = 1;
  buffer.finish([]);
  expect(video.seeks).toEqual([4.5]);
  expect(mse.catchingUp).toBe(true);

  // The burst: five frames of a second each, then the browser has decoded up to 4.5 s.
  video.seeking = true;
  for (let index = 0; index < 5; index++) {
    mse.append(index === 0 ? keyframe() : deltaFrame());
    buffer.grow(1);
  }
  video.seeked(4.5);
  mse.append(deltaFrame());
  buffer.grow(1);

  // Stepped: paused in the middle of the newest frame, forward from the first picture.
  expect(video.paused).toBe(true);
  expect(video.seeks.at(-1)).toBeCloseTo(5.5, 6);
  const backward = video.seeks.filter(
    (at, index) => index > 0 && at < (video.seeks[index - 1] ?? 0),
  );
  expect(backward).toEqual([]);
  expect(video.playbackRate).toBe(1);
  expect(mse.catchingUp).toBe(false);
  expect(caught).toHaveLength(1);
});

test('the live latency is how late the newest frame is plus how far the playhead is behind it, read only', async () => {
  const { mse, video, frame, edge } = await withLead();

  // Prompt delivery: the newest frame is current, and the playhead sits a little behind it.
  const prompt = mse.liveLatencySeconds();
  expect(prompt).not.toBeNull();
  expect(prompt ?? 99).toBeLessThan(1);

  // Four seconds of nothing, then only three seconds of frames: the newest is about three seconds late.
  vi.advanceTimersByTime(6000);
  video.advance(6, edge(), 0.04);
  for (let index = 0; index < 75; index++) frame();
  expect(mse.liveLatencySeconds() ?? 0).toBeGreaterThan(2.5);

  vi.useRealTimers();
});

test('a player without a delivery lead has no live latency to give', () => {
  const mse = new MsePlayer(new FakeVideo(), fakeSourceClass().Source, { live: true });
  expect(mse.liveLatencySeconds()).toBeNull();
});
