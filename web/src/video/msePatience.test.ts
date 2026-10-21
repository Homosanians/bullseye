/*
 * MsePlayer kept patient during a slow switch, and its keyframes after a moment (Task 49).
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

test('a player kept patient that falls behind its edge catches up by speed and says so, never by a jump', async () => {
  const { mse, video, buffer, said } = await live();
  mse.keepPatient(true);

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

test('the same player not kept patient jumps to its edge', async () => {
  const { mse, video, buffer, said } = await live();

  for (let index = 0; index < 50; index++) {
    mse.append(index === 0 ? keyframe() : deltaFrame());
    buffer.grow(0.04);
  }

  expect(video.seeks.length).toBeGreaterThan(0);
  expect(said).toEqual([]);
});

test('a stall with video ahead jumps to the edge, unless the player is kept patient', async () => {
  for (const patient of [false, true]) {
    const { mse, video, buffer, said } = await live();
    for (let index = 0; index < 23; index++) {
      mse.append(index === 0 ? keyframe() : deltaFrame());
      buffer.grow(0.04);
    }
    // 0.92 s buffered and the playhead at 0: less than the limit behind, so nothing yet.
    expect(video.seeks).toEqual([]);
    mse.keepPatient(patient);

    video.emit('waiting');

    if (patient) {
      expect(video.seeks).toEqual([]);
      expect(video.playbackRate).toBe(PATIENT_RATE);
      expect(said).toEqual(['catching up']);
    } else {
      expect(video.seeks).toHaveLength(1);
      expect(video.seeks[0]).toBeCloseTo(0.92 - LIVE_EDGE_SECONDS, 6);
      expect(said).toEqual([]);
    }
  }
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
