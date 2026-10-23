import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { FakeVideo, deltaFrame, fakeSourceClass, keyframe, type FakeBuffer } from './fakes';
import { HOLD_LIMIT_MS, HandOver, type FramedVideo } from './handOver';
import { MsePlayer } from './mse';

const H264 = 'video/mp4; codecs="avc1.64001F"';
const FRAME = 0.04;

// The browser's element must fit what the hand-over asks of it.
const REAL_VIDEO_FITS: HTMLVideoElement extends FramedVideo ? true : never = true;

beforeEach(() => {
  vi.useFakeTimers();
  vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:x');
  vi.spyOn(URL, 'revokeObjectURL').mockReturnValue(undefined);
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

interface Side {
  video: FakeVideo;
  player: MsePlayer;
  buffer: FakeBuffer;
  startMs: number;
  /** Appends frames until the buffer reaches `seconds`; a keyframe wherever `isKey` says. */
  fill: (seconds: number, isKey?: (at: number) => boolean) => void;
}

/** A live player on a stand-in video, its source open; `steered` for the one being handed over to. */
async function side(startMs: number, steered: boolean): Promise<Side> {
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass();
  const player = new MsePlayer(video, Source, { live: true, steered });
  const started = player.start(H264);
  const source = made[0];
  if (!source) throw new Error('no media source');
  source.open();
  await started;
  const buffer = source.buffer;
  const fill = (seconds: number, isKey: (at: number) => boolean = (at) => at === 0) => {
    for (;;) {
      const edge = buffer.ranges[0]?.[1] ?? 0;
      if (edge >= seconds - 1e-9) return;
      player.append(isKey(Math.round(edge / FRAME) * FRAME) ? keyframe() : deltaFrame());
      buffer.grow(FRAME);
    }
  };
  return { video, player, buffer, startMs, fill };
}

/**
 * The sub picture on screen since its keyframe at 1 000 000 ms, ten seconds buffered, showing
 * 9.48 s and 9.52 s; main joined at its keyframe at 1 008 000 ms with two seconds buffered.
 */
async function switching(options: { committed?: boolean; frontFed?: boolean } = {}) {
  const front = await side(1_000_000, false);
  front.fill(10);
  front.video.present(9.48);
  front.video.present(9.52);
  const next = await side(1_008_000, true);
  next.fill(2);
  const ready = vi.fn();
  const handOver = new HandOver({
    front,
    next,
    committed: options.committed ?? true,
    frontFed: options.frontFed ?? true,
    onReady: ready,
  });
  return { front, next, ready, handOver };
}

const unified = (side: Side, seconds: number) => side.startMs + seconds * 1000;

test('the browser’s element fits what the hand-over asks of it', () => {
  expect(REAL_VIDEO_FITS).toBe(true);
});

test('a switch just after the front stream shifted its time zero lands where the old frames are, with no jump (Task 73)', async () => {
  const front = await side(1_000_000, false);
  front.fill(10);
  front.video.present(9.48);
  front.video.present(9.52);
  const next = await side(1_008_000, true);
  next.fill(2);
  const ready = vi.fn();
  // The server shifted the front's zero four seconds on at 9.8 s of its timeline, which the playhead has not reached:
  // the frames on screen are still at the zero they were made with.
  const shifted = {
    ...front,
    startMs: 1_004_000,
    segments: [
      { from: 0, startMs: 1_000_000 },
      { from: 9.8, startMs: 1_004_000 },
    ],
  };
  new HandOver({ front: shifted, next, committed: true, frontFed: true, onReady: ready });

  // As without a shift: sent a little ahead of 1 009 520 ms, never to a place four seconds off.
  expect(next.video.seeks).toHaveLength(1);
  const sentTo = unified(next, next.video.seeks[0] ?? NaN);
  expect(sentTo).toBeGreaterThan(1_009_520 + 2 * 40 - 1);
  expect(sentTo).toBeLessThan(1_009_520 + 400);
  next.video.seeked(1.6);
  expect(ready).toHaveBeenCalledOnce();
});

test('the hidden picture is decoded ahead of the one on screen and shown as soon as it is within two frames of the front’s next', async () => {
  const { front, next, ready } = await switching();

  // Sent a little ahead of 1 009 520 ms, where the sub picture is: never behind it.
  expect(next.video.seeks).toHaveLength(1);
  const sentTo = unified(next, next.video.seeks[0] ?? NaN);
  expect(sentTo).toBeGreaterThan(unified(front, 9.52) + 2 * 40 - 1);
  expect(sentTo).toBeLessThan(unified(front, 9.52) + 400);
  expect(next.video.plays).toBe(0);

  // Chrome decodes from the keyframe to the frame sent to, 1.6 s: two frames after 9.52.
  next.video.seeked(1.6);
  expect(ready).toHaveBeenCalledOnce();
  // At the change, the next picture is not older than the one on screen.
  expect(unified(next, next.video.presented.at(-1) ?? NaN)).toBeGreaterThanOrEqual(
    unified(front, front.video.presented.at(-1) ?? NaN),
  );
});

test('nothing is shown while the front has not reached the parked frame, however many ticks pass', async () => {
  const { front, next, ready } = await switching();
  // Decoded further on than sent: four frames after 9.52.
  next.video.seeked(1.68);

  for (const at of [9.52, 9.52, 9.52]) {
    front.video.present(at);
    vi.advanceTimersByTime(40);
  }
  front.video.present(9.56);
  expect(ready).not.toHaveBeenCalled();

  front.video.present(9.6);
  expect(ready).toHaveBeenCalledOnce();
});

test('a front that would pass the moment before the next picture is decoded is held on its frame, never moved back', async () => {
  const { front, next, ready } = await switching();
  const seeksOfFront = front.video.seeks.length;

  // The decode takes a while; the front plays on to the last frame the target can follow.
  front.video.present(9.56);
  expect(front.video.paused).toBe(true);
  expect(front.player.isSteered).toBe(true);
  expect(front.video.seeks).toHaveLength(seeksOfFront);
  expect(ready).not.toHaveBeenCalled();

  // Decoded: the frame right after the held one. They change places at once.
  next.video.seeked(1.6);
  expect(ready).toHaveBeenCalledOnce();
});

test('a front held for two seconds plays on, is not held again, and the next picture takes over seamlessly once the front gets there', async () => {
  const front = await side(1_000_000, false);
  front.fill(10);
  front.video.present(9.48);
  front.video.present(9.52);
  const next = await side(1_008_000, true);
  next.fill(4);
  const ready = vi.fn();
  const overdue = vi.fn();
  const handOver = new HandOver({
    front,
    next,
    committed: true,
    frontFed: true,
    onReady: ready,
    onOverdue: overdue,
  });
  front.video.present(9.56);
  expect(front.video.paused).toBe(true);

  // The decode takes long (a long group of pictures beside others): two seconds held at most.
  vi.advanceTimersByTime(HOLD_LIMIT_MS - 40);
  expect(overdue).not.toHaveBeenCalled();
  vi.advanceTimersByTime(80);
  expect(overdue).toHaveBeenCalledOnce();
  expect(handOver.isOverdue).toBe(true);
  expect(front.video.paused).toBe(false);
  front.video.present(9.6);
  vi.advanceTimersByTime(40);
  expect(front.video.paused).toBe(false);

  // Decoded ahead of the front: it waits for the front to get there, as any hand-over does.
  next.video.seeked(1.9);
  expect(ready).not.toHaveBeenCalled();
  front.video.present(9.84);
  expect(ready).toHaveBeenCalledOnce();
  expect(overdue).toHaveBeenCalledOnce();
});

test('a front whose frame callbacks stop is judged by its playhead: it is held in time', async () => {
  const { front, ready } = await switching();

  // No callback, and the playhead a frame and a half on: 9.56 is on screen.
  front.video.playTo(9.575);
  vi.advanceTimersByTime(40);

  expect(front.video.paused).toBe(true);
  expect(ready).not.toHaveBeenCalled();
});

test('a held front that the parked frame is further on from plays again, and they change places when it gets there', async () => {
  const { front, next, ready, handOver } = await switching();
  next.fill(3);
  handOver.poke();
  front.video.present(9.56);
  expect(front.video.paused).toBe(true);

  // Decoded three frames past the front's next one: changing places now would skip them.
  next.video.seeked(1.72);

  expect(ready).not.toHaveBeenCalled();
  // It plays again, still steered: its own player would jump to its live edge, a skip on screen.
  expect(front.video.paused).toBe(false);
  expect(front.player.isSteered).toBe(true);
  const seeksOfFront = front.video.seeks.length;
  front.video.present(9.6);
  expect(front.video.seeks).toHaveLength(seeksOfFront);
  expect(ready).not.toHaveBeenCalled();
  front.video.present(9.64);
  expect(ready).toHaveBeenCalledOnce();
});

test('a parked frame inside the front’s next frame period is never shown after it: it waits for the frame after', async () => {
  // Main's frames lie 20 ms off sub's (a skew of half a frame).
  const front = await side(1_000_000, false);
  front.fill(10);
  front.video.present(9.48);
  front.video.present(9.52);
  const next = await side(1_008_020, true);
  next.fill(2);
  const ready = vi.fn();
  new HandOver({ front, next, committed: true, frontFed: true, onReady: ready });

  // Sent to a frame start of main's grid, a lead ahead: 1 009 620.
  expect(unified(next, next.video.seeks[0] ?? NaN)).toBeCloseTo(1_009_621, 0);
  next.video.seeked(1.6);
  // 9.56 is 1 009 560: its next frame is at 1 009 600, the parked one 20 ms after: on screen next.
  front.video.present(9.56);
  expect(ready).toHaveBeenCalledOnce();
});

test('a front that got past the parked frame while it was decoded is lined up again, further ahead', async () => {
  const { front, next, ready, handOver } = await switching();
  next.fill(3);
  handOver.poke();
  const first = next.video.seeks[0] ?? NaN;

  // The front's own player jumped forward towards its edge in the meantime.
  front.video.present(9.9);
  next.video.seeked(1.6);

  expect(ready).not.toHaveBeenCalled();
  expect(next.video.seeks).toHaveLength(2);
  const again = next.video.seeks[1] ?? NaN;
  expect(unified(next, again)).toBeGreaterThan(unified(front, 9.9));
  expect(again - 1.9).toBeGreaterThan(first - 1.52);
});

test('frame callbacks that skip frames do not widen the window: the frame length is the buffer’s', async () => {
  const { front, next, ready, handOver } = await switching();
  next.fill(3);
  handOver.poke();
  next.video.seeked(2.08);

  // The front's callbacks come three frames apart, twice: 120 ms, not its 40 ms frames.
  for (const at of [9.64, 9.76, 9.88]) front.video.present(at);
  expect(ready).not.toHaveBeenCalled();
  front.video.present(10);
  expect(ready).toHaveBeenCalledOnce();
});

test('a next stream that starts after the moment on screen is parked at its start and shown when the front gets there', async () => {
  const front = await side(1_000_000, false);
  front.fill(10);
  front.video.present(9.48);
  front.video.present(9.52);
  // Main's keyframe came after the moment the sub picture shows.
  const next = await side(1_009_800, true);
  next.fill(0.2);
  const ready = vi.fn();
  new HandOver({ front, next, committed: true, frontFed: true, onReady: ready });

  expect(next.video.seeks).toHaveLength(1);
  expect(next.video.seeks[0]).toBeCloseTo(0, 2);
  next.video.seeked(0);
  // 280 ms to go: the front plays faster to get there.
  expect(front.video.playbackRate).toBe(2);
  for (const at of [9.56, 9.6, 9.64, 9.68]) front.video.present(at);
  expect(ready).not.toHaveBeenCalled();
  front.video.present(9.72);
  expect(ready).toHaveBeenCalledOnce();
  expect(front.video.playbackRate).toBe(1);
});

test('a front right at its newest frame is held a moment, so that the next stream gets past it', async () => {
  const front = await side(1_000_000, false);
  front.fill(10);
  front.video.present(9.92);
  front.video.present(9.96);
  // Main's newest frame is where the front is: at the pace frames come it never gets ahead.
  const next = await side(1_008_000, true);
  next.fill(2);
  const ready = vi.fn();
  const handOver = new HandOver({ front, next, committed: true, frontFed: true, onReady: ready });

  vi.advanceTimersByTime(80);
  expect(front.video.paused).toBe(true);
  expect(next.video.seeks).toEqual([]);

  // The next frames come; the held front waits for them, and then for the decode.
  next.fill(2.12);
  vi.advanceTimersByTime(80);
  handOver.poke();
  expect(next.video.seeks).toHaveLength(1);
  next.video.seeked(next.video.seeks[0] ?? NaN);
  // Parked three frames on: the front plays again to the frame before.
  expect(front.video.paused).toBe(false);
  front.video.present(10);
  expect(ready).toHaveBeenCalledOnce();
});

test('the front plays at twice the speed for half a second at most, then at 1.25 times if that gets it there within a second, else at its own pace', async () => {
  const front = await side(1_000_000, false);
  front.fill(13);
  front.video.present(9.48);
  front.video.present(9.52);
  // Main's keyframe two seconds after the moment on screen, as a long group of pictures gives.
  const next = await side(1_011_520, true);
  next.fill(0.2);
  new HandOver({ front, next, committed: true, frontFed: true, onReady: vi.fn() });
  next.video.seeked(0);
  expect(front.video.playbackRate).toBe(2);

  vi.advanceTimersByTime(480);
  expect(front.video.playbackRate).toBe(2);
  vi.advanceTimersByTime(80);
  // Two seconds still to go: 1.25 times would take 1.6 s. Its own pace, and the switch waits.
  expect(front.video.playbackRate).toBe(1);

  // A second to go: 0.8 s at 1.25 times.
  front.video.present(10.52);
  expect(front.video.playbackRate).toBe(1.25);
});

test('a front close to its own newest frame is not sped up further: the picture that takes over plays as far behind', async () => {
  const front = await side(1_000_000, false);
  // Less than CATCH_UP_CUSHION_MS buffered past the picture on screen.
  front.fill(9.8);
  front.video.present(9.48);
  front.video.present(9.52);
  const next = await side(1_009_800, true);
  next.fill(0.2);
  new HandOver({ front, next, committed: true, frontFed: true, onReady: vi.fn() });

  next.video.seeked(0);

  expect(front.video.playbackRate).toBe(1);
});

test('the next picture waits while it has nothing later than the one on screen, and goes ahead when it has', async () => {
  const front = await side(1_000_000, false);
  front.fill(10);
  front.video.present(9.48);
  front.video.present(9.52);
  const next = await side(1_008_000, true);
  next.fill(1.4);
  const ready = vi.fn();
  const handOver = new HandOver({ front, next, committed: true, frontFed: true, onReady: ready });

  expect(next.video.seeks).toEqual([]);
  next.fill(2);
  handOver.poke();
  expect(next.video.seeks).toHaveLength(1);
});

test('after a reconnect, a new connection that begins past the old buffer is shown as soon as it is decoded', async () => {
  const front = await side(1_000_000, false);
  front.fill(10);
  front.video.present(9.48);
  front.video.present(9.52);
  // The camera restarted: the new session's frames begin two seconds after the old buffer ends.
  const next = await side(1_012_000, true);
  next.fill(0.12);
  const ready = vi.fn();
  new HandOver({ front, next, committed: true, frontFed: false, onReady: ready });
  expect(ready).not.toHaveBeenCalled();

  // Its first frame is decoded where the playhead stands: no seek, shown at once.
  next.video.readyState = 2;
  next.video.emit('loadeddata');

  expect(ready).toHaveBeenCalledOnce();
  expect(next.video.seeks).toEqual([]);
});

test('a front that shows nothing new does not hold the hand-over up', async () => {
  const { front, next, ready } = await switching();
  next.video.seeked(1.72);
  expect(ready).not.toHaveBeenCalled();

  vi.advanceTimersByTime(900);
  expect(ready).not.toHaveBeenCalled();
  vi.advanceTimersByTime(200);

  expect(ready).toHaveBeenCalledOnce();
  expect(front.video.presented.at(-1)).toBe(9.52);
});

test('a hand-over that is only prepared fills the next picture and lines it up only once committed', async () => {
  const { next, ready, handOver } = await switching({ committed: false });
  vi.advanceTimersByTime(2000);
  expect(next.video.seeks).toEqual([]);

  handOver.commit();
  expect(next.video.seeks).toHaveLength(1);
  next.video.seeked(1.6);
  vi.advanceTimersByTime(1100);
  expect(ready).toHaveBeenCalledOnce();
});

test('a cancelled hand-over lets a held front play on and leaves no timer or frame callback', async () => {
  const { front, next, ready, handOver } = await switching();
  front.video.present(9.56);
  front.video.present(9.6);
  expect(front.video.paused).toBe(true);

  handOver.cancel();

  expect(front.player.isSteered).toBe(false);
  expect(front.video.paused).toBe(false);
  expect(vi.getTimerCount()).toBe(0);
  expect(front.video.frameCallbacksWaiting).toBe(0);
  expect(next.video.frameCallbacksWaiting).toBe(0);
  next.video.seeked(1.6);
  front.video.present(9.64);
  expect(ready).not.toHaveBeenCalled();
});

test('a buffer that stopped growing short of the lead is taken as far as it goes, after the pace window', async () => {
  const front = await side(1_000_000, false);
  front.fill(10);
  front.video.present(9.48);
  front.video.present(9.52);
  const next = await side(1_008_000, true);
  // One frame past the front, and no more for now.
  next.fill(1.6);
  const ready = vi.fn();
  new HandOver({ front, next, committed: true, frontFed: true, onReady: ready });

  expect(next.video.seeks).toEqual([]);
  vi.advanceTimersByTime(80);
  expect(next.video.seeks).toHaveLength(1);
  expect(next.video.seeks[0]).toBeCloseTo(1.56, 2);
});

test('a next stream that grows no faster than the clock has no burst left to wait for', async () => {
  const front = await side(1_000_000, false);
  front.fill(10);
  front.video.present(9.48);
  front.video.present(9.52);
  const next = await side(1_008_000, true);
  next.fill(1.6);
  const ready = vi.fn();
  new HandOver({ front, next, committed: true, frontFed: true, onReady: ready });

  // One frame in 80 ms: the pace of the camera, not of a burst.
  vi.advanceTimersByTime(40);
  next.fill(1.64);
  expect(next.video.seeks).toEqual([]);
  vi.advanceTimersByTime(40);

  expect(next.video.seeks).toHaveLength(1);
  expect(next.video.seeks[0]).toBeCloseTo(1.6, 2);
});

test('in a browser without frame callbacks the playheads stand in for them', async () => {
  const front = await side(1_000_000, false);
  front.fill(10);
  const next = await side(1_008_000, true);
  next.fill(2);
  const noCallbacks = (video: FakeVideo) =>
    Object.assign(video, { requestVideoFrameCallback: undefined }) as unknown as FakeVideo;
  noCallbacks(front.video);
  noCallbacks(next.video);
  front.video.playTo(9.52);
  const ready = vi.fn();
  new HandOver({ front, next, committed: true, frontFed: true, onReady: ready });

  const sentTo = next.video.seeks[0] ?? NaN;
  expect(unified(next, sentTo)).toBeGreaterThan(unified(front, 9.52));
  next.video.seeking = false;
  next.video.emit('seeked');
  // The front's playhead reaches the frame just before it (the front's zero is 8 s earlier).
  front.video.playTo(sentTo + 8 - FRAME);
  vi.advanceTimersByTime(40);
  expect(ready).toHaveBeenCalledOnce();
});
