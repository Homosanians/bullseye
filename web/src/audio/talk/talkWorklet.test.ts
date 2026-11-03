import { expect, test } from 'vitest';
import { FRAME_BYTES, FRAME_SAMPLES, TALK_RATE, createTalkFramer } from './talkWorklet.js';

/*
 * The talk worklet's resampler and framer (Task 19, D15): whatever the audio context's rate, the
 * box gets 640-byte frames of 16 kHz mono signed 16-bit little-endian PCM.
 */

/** A tone at `frequency` and `rate`, cut into the worklet's 128-sample blocks. */
function blocks(rate: number, frequency: number, seconds: number, amplitude = 0.5): Float32Array[] {
  const total = Math.round(rate * seconds);
  const out: Float32Array[] = [];
  for (let start = 0; start < total; start += 128) {
    const block = new Float32Array(Math.min(128, total - start));
    for (let i = 0; i < block.length; i += 1) {
      block[i] = amplitude * Math.sin((2 * Math.PI * frequency * (start + i)) / rate);
    }
    out.push(block);
  }
  return out;
}

function run(rate: number, input: Float32Array[]) {
  const frames: { bytes: ArrayBuffer; level: number }[] = [];
  const push = createTalkFramer(rate, (bytes, level) => frames.push({ bytes, level }));
  for (const block of input) push(block);
  return frames;
}

/** The frames' samples, read as little-endian signed 16-bit. */
function samples(frames: { bytes: ArrayBuffer }[]): number[] {
  return frames.flatMap(({ bytes }) => {
    const view = new DataView(bytes);
    return Array.from({ length: bytes.byteLength / 2 }, (_, i) => view.getInt16(i * 2, true));
  });
}

/** The Goertzel power at `frequency`, as CameraSim's speaker measures it. */
function powerAt(pcm: number[], rate: number, frequency: number): number {
  const coefficient = 2 * Math.cos((2 * Math.PI * frequency) / rate);
  let previous = 0;
  let before = 0;
  for (const sample of pcm) {
    const next = sample / 32768 + coefficient * previous - before;
    before = previous;
    previous = next;
  }
  const power = previous * previous + before * before - coefficient * previous * before;
  return (2 * power) / (pcm.length * pcm.length);
}

test.each([48000, 44100, 16000])('one second at %i Hz is fifty 640-byte frames', (rate) => {
  const frames = run(rate, blocks(rate, 1000, 1));

  expect(frames).toHaveLength(TALK_RATE / FRAME_SAMPLES);
  for (const frame of frames) expect(frame.bytes.byteLength).toBe(FRAME_BYTES);
});

test.each([48000, 44100])('a 1 kHz tone at %i Hz keeps its power at 16 kHz', (rate) => {
  const pcm = samples(run(rate, blocks(rate, 1000, 1)));
  // A sine of amplitude 0.5 has power 0.125; the box filter loses a few percent at 1 kHz.
  expect(powerAt(pcm, TALK_RATE, 1000)).toBeGreaterThan(0.11);
  expect(powerAt(pcm, TALK_RATE, 1000)).toBeLessThan(0.13);
  // And none of it lands somewhere else.
  expect(powerAt(pcm, TALK_RATE, 3000)).toBeLessThan(0.001);
});

test('the fraction of a sample at a block edge is carried, not dropped', () => {
  // 44.1 kHz in odd blocks: 2.75625 input samples an output sample never lines up with a block.
  const odd = blocks(44100, 1000, 2).flatMap((block) => [
    block.subarray(0, 37),
    block.subarray(37),
  ]);
  const whole = run(44100, blocks(44100, 1000, 2));
  const split = run(44100, odd);

  expect(samples(split)).toEqual(samples(whole));
  expect(split).toHaveLength(100);
});

test('the level is the frame’s loudness, and loud input is clipped, not wrapped', () => {
  const quiet = run(16000, blocks(16000, 1000, 0.02, 0.1));
  const loud = run(16000, blocks(16000, 1000, 0.02, 4));

  expect(quiet[0]?.level).toBeCloseTo(0.1 / Math.SQRT2, 2);
  const pcm = samples(loud);
  expect(Math.max(...pcm)).toBe(32767);
  expect(Math.min(...pcm)).toBe(-32768);
});

test('for AI noise removal the voice is resampled to 16 kHz and handed on unshaped, 256 samples at a time', async () => {
  const { DENOISE_BATCH, createSampleBatcher } = await import('./talkWorklet.js');
  const batches: Float32Array[] = [];
  const push = createSampleBatcher(48000, DENOISE_BATCH, (batch) => batches.push(batch));
  // 0.1 s at 48 kHz: 1600 samples at 16 kHz, six whole batches and some over.
  for (const block of blocks(48000, 440, 0.1, 0.3)) push(block);

  expect(DENOISE_BATCH).toBe(256);
  expect(batches).toHaveLength(6);
  for (const batch of batches) expect(batch).toHaveLength(256);
  const peak = Math.max(...batches.flatMap((batch) => [...batch].map(Math.abs)));
  // Not boosted, gated or compressed: the tone's own size, a little under it from the averaging.
  expect(peak).toBeGreaterThan(0.28);
  expect(peak).toBeLessThanOrEqual(0.3);
});
