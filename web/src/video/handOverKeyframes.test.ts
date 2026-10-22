/*
 * The hand-over and keyframes (Task 49): a keyframe of the next stream ahead of the picture on
 * screen is the cheapest place to line it up, and after one slow seek the next picture waits
 * for such a keyframe instead of decoding a long group of pictures again beside the front.
 */
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { FakeVideo, deltaFrame, fakeSourceClass, keyframe, type FakeBuffer } from './fakes';
import { HandOver } from './handOver';
import { MsePlayer } from './mse';

const H264 = 'video/mp4; codecs="avc1.64001F"';
const FRAME = 0.04;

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
  fill: (seconds: number, isKey?: (at: number) => boolean) => void;
}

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
      const at = Math.round(edge / FRAME) * FRAME;
      player.append(isKey(Math.round(at * 100) / 100) ? keyframe() : deltaFrame());
      buffer.grow(FRAME);
    }
  };
  return { video, player, buffer, startMs, fill };
}

/** The sub picture on screen at 1 009 520 ms, ten seconds buffered since its keyframe at 1 000 000 ms. */
async function front(): Promise<Side> {
  const shown = await side(1_000_000, false);
  shown.fill(10);
  shown.video.present(9.48);
  shown.video.present(9.52);
  return shown;
}

test('a keyframe of the next stream ahead of the picture on screen is where it is sent: a seek of one frame', async () => {
  const sub = await front();
  // Main joined at a keyframe the camera was asked for, newer than the picture on screen.
  const main = await side(1_009_000, true);
  main.fill(1.2, (at) => at === 0 || at === 0.8);
  const ready = vi.fn();

  new HandOver({ front: sub, next: main, committed: true, frontFed: true, onReady: ready });

  // Sent to the keyframe at 0.8 s (1 009 800 ms), not to a frame decoded from 0.
  expect(main.video.seeks).toHaveLength(1);
  expect(main.video.seeks[0]).toBeCloseTo(0.801, 6);

  // Decoded there; the picture on screen plays on to it, and the two change places.
  main.video.seeked(0.8);
  for (const at of [9.56, 9.6, 9.64, 9.68, 9.72]) sub.video.present(at);
  expect(ready).toHaveBeenCalledOnce();
});

test('a front held as long as it may be plays on, and the next picture then waits for a keyframe ahead of it instead of a second long seek', async () => {
  const sub = await front();
  // Main joined at a keyframe eight seconds before the moment on screen.
  const main = await side(1_001_520, true);
  main.fill(8.6);
  const ready = vi.fn();
  const overdue = vi.fn();
  new HandOver({
    front: sub,
    next: main,
    committed: true,
    frontFed: true,
    onReady: ready,
    onOverdue: overdue,
  });
  expect(main.video.seeks).toHaveLength(1);
  expect(sub.player.isSteered).toBe(true);

  // The seek decodes eight seconds beside the picture on screen, for 2.4 s. The front plays a
  // frame every 40 ms while it is not held.
  let at = 9.52;
  const play = (ms: number) => {
    for (let t = 0; t < ms; t += 40) {
      vi.advanceTimersByTime(40);
      if (!sub.video.paused) at += 0.04;
      sub.video.present(at);
    }
  };
  play(2400);
  expect(overdue).toHaveBeenCalledOnce();
  expect(sub.player.isSteered).toBe(false);
  main.video.seeked(main.video.seeks[0] ?? NaN);
  // The front got past the parked frame meanwhile.
  play(400);

  // Not sent again into the group far behind.
  expect(main.video.seeks).toHaveLength(1);
  expect(ready).not.toHaveBeenCalled();

  // Main's next keyframe comes, ahead of the picture on screen: it is sent there.
  main.fill(9.8, (at) => at === 0 || at === 9.2);
  vi.advanceTimersByTime(40);
  expect(main.video.seeks).toHaveLength(2);
  expect(main.video.seeks[1]).toBeCloseTo(9.201, 6);
});

test('a keyframe further ahead of the front than the lead is not waited for while the seek near the front is cheap', async () => {
  const sub = await front();
  // Main joined 1.52 s before the moment on screen (a short group of pictures: a cheap seek), and
  // the keyframe the camera was asked for lies 3 s ahead of the front.
  const main = await side(1_008_000, true);
  main.fill(4.2, (at) => at === 0 || at === 4.52);
  new HandOver({ front: sub, next: main, committed: true, frontFed: true, onReady: vi.fn() });

  expect(main.video.seeks).toHaveLength(1);
  expect(main.video.seeks[0]).toBeLessThan(2.5);
});

test('a keyframe further ahead than the lead is taken when the seek near the front would be expensive', async () => {
  const sub = await front();
  // Main joined 8.5 seconds before the moment on screen (a long group of pictures), and the
  // keyframe asked for lies three seconds ahead of the front.
  const main = await side(1_001_000, true);
  main.fill(12, (at) => at === 0 || at === 11.52);
  new HandOver({ front: sub, next: main, committed: true, frontFed: true, onReady: vi.fn() });

  expect(main.video.seeks).toHaveLength(1);
  expect(main.video.seeks[0]).toBeCloseTo(11.521, 6);
});
