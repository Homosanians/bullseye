/*
 * MsePlayer patience (every live player: by speed, never by a jump while live), and
 * its keyframes after a moment (Task 49).
 */
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { FakeVideo, deltaFrame, fakeSourceClass, keyframe } from './fakes';
import { LIVE_EDGE_SECONDS, MsePlayer, PATIENT_RATE, type MsePlayerOptions } from './mse';

const H264 = 'video/mp4; codecs="avc1.64001F"';

beforeEach(() => {
  vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:player');
  vi.spyOn(URL, 'revokeObjectURL').mockReturnValue(undefined);
});

afterEach(() => {
  vi.restoreAllMocks();
});

/** A live player of its own, its source open, with what it said about catching up. */
async function live(options: MsePlayerOptions = {}) {
  const said: string[] = [];
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass();
  const mse = new MsePlayer(video, Source, {
    live: true,
    onCatchingUp: () => said.push('catching up'),
    onCaughtUp: () => said.push('caught up'),
    ...options,
  });
  const started = mse.start(H264);
  const source = made[0];
  if (!source) throw new Error('the player made no media source');
  source.open();
  await started;
  return { mse, video, source, buffer: source.buffer, said };
}

test('a live player that falls behind its edge catches up by speed and says so, never by a jump', async () => {
  const { mse, video, buffer, said } = await live();

  // The picture stood still (the decoder shared with another stream) while 2 s came in.
  for (let index = 0; index < 50; index++) {
    mse.append(index === 0 ? keyframe() : deltaFrame());
    buffer.grow(0.04);
  }
  video.emit('waiting');

  expect(video.seeks).toEqual([]);
  expect(video.playbackRate).toBe(PATIENT_RATE);
  expect(mse.catchingUp).toBe(true);
  expect(said).toEqual(['catching up']);

  // Played faster up to its edge: its own pace again, and caught up.
  video.playTo(2 - LIVE_EDGE_SECONDS);
  mse.append(deltaFrame());
  buffer.grow(0.04);
  expect(video.seeks).toEqual([]);
  expect(video.playbackRate).toBe(1);
  expect(said).toEqual(['catching up', 'caught up']);
});

test('a live player that stays far behind jumps to its edge only after saying that it catches up, and ten seconds', async () => {
  vi.useFakeTimers({ toFake: ['Date'] });
  try {
    const { mse, video, buffer, said } = await live();
    // 12 s came in while the picture stood still.
    for (let index = 0; index < 300; index++) {
      mse.append(index % 25 === 0 ? keyframe() : deltaFrame());
      buffer.grow(0.04);
    }
    video.emit('waiting');
    expect(said).toEqual(['catching up']);
    expect(video.seeks).toEqual([]);

    // Not caught up within the time it is given: the way out, still said to be catching up.
    vi.advanceTimersByTime(10_500);
    mse.append(deltaFrame());
    buffer.grow(0.04);

    expect(video.seeks).toHaveLength(1);
    expect(said).toEqual(['catching up']);

    // Caught up only after the jump landed, not in the tick of the seek.
    mse.append(deltaFrame());
    buffer.grow(0.04);
    expect(said).toEqual(['catching up', 'caught up']);
  } finally {
    vi.useRealTimers();
  }
});

test('a live player in front of a hole in its buffer says it catches up, then jumps over the hole after a short while', async () => {
  vi.useFakeTimers({ toFake: ['Date'] });
  try {
    const { mse, video, buffer, said } = await live();
    for (let index = 0; index < 100; index++) {
      mse.append(index % 25 === 0 ? keyframe() : deltaFrame());
      buffer.grow(0.04);
    }
    // The buffer has a hole from 1 s to 2 s; the playhead stands at its start.
    buffer.ranges = [
      [0, 1],
      [2, 4],
    ];
    video.currentTime = 1;
    video.seeks.length = 0;
    video.emit('waiting');
    expect(said).toEqual(['catching up']);
    expect(video.seeks).toEqual([]);

    vi.advanceTimersByTime(1000);
    mse.append(deltaFrame());
    buffer.finish();
    expect(video.seeks).toEqual([]);

    vi.advanceTimersByTime(700);
    mse.append(deltaFrame());
    buffer.finish();
    expect(video.seeks).toEqual([2]);
    expect(said).toEqual(['catching up']);
  } finally {
    vi.useRealTimers();
  }
});

test('a stall with video ahead catches up by speed and says so, never a jump', async () => {
  const { mse, video, buffer, said } = await live();
  for (let index = 0; index < 23; index++) {
    mse.append(index === 0 ? keyframe() : deltaFrame());
    buffer.grow(0.04);
  }
  // 0.92 s buffered and the playhead at 0: less than the limit behind, so nothing yet.
  expect(video.seeks).toEqual([]);

  video.emit('waiting');

  expect(video.seeks).toEqual([]);
  expect(video.playbackRate).toBe(PATIENT_RATE);
  expect(said).toEqual(['catching up']);
});
test('a player let go gently more than three seconds behind catches up patiently, never by a jump', async () => {
  const said: string[] = [];
  const video = new FakeVideo();
  const { Source, made } = fakeSourceClass();
  const mse = new MsePlayer(video, Source, {
    live: true,
    steered: true,
    onCatchingUp: () => said.push('catching up'),
    onCaughtUp: () => said.push('caught up'),
  });
  const started = mse.start(H264);
  made[0]?.open();
  await started;
  const buffer = made[0]?.buffer;
  if (!buffer) throw new Error('no buffer');
  for (let index = 0; index < 150; index++) {
    mse.append(index === 0 ? keyframe() : deltaFrame());
    buffer.grow(0.04);
  }
  // Lined up with a picture that was itself seconds behind: 4.6 s behind its own edge.
  video.currentTime = 1.4;
  video.seeks.length = 0;

  mse.steer(false, true);

  expect(video.seeks).toEqual([]);
  expect(video.playbackRate).toBe(PATIENT_RATE);
  expect(mse.catchingUp).toBe(true);
  expect(said).toEqual(['catching up']);
});

test('a live player finds the keyframe after a moment as well as before it', async () => {
  const { mse, buffer } = await live();
  for (let index = 0; index < 75; index++) {
    mse.append(index % 25 === 0 ? keyframe() : deltaFrame());
    buffer.grow(0.04);
  }

  expect(mse.keyframeAfter(0.5)).toBeCloseTo(1, 6);
  expect(mse.keyframeAfter(1)).toBeCloseTo(1, 6);
  expect(mse.keyframeAfter(2.1)).toBeNull();
  expect(mse.keyframeBefore(1.5)).toBeCloseTo(1, 6);
});
