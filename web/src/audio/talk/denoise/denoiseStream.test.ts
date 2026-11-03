import { describe, expect, it } from 'vitest';
import { PASS_THROUGH, createDenoiseStream, type FrameModel } from './denoiseStream';
import { HOP } from './spectrum';

const ramp = (length: number, from = 0) =>
  Float32Array.from({ length }, (_, n) => Math.sin((from + n) * 0.05) * 0.5);

/** Lets every queued frame of an async model run. */
const settle = async () => {
  for (let i = 0; i < 50; i += 1) await Promise.resolve();
};

function collect() {
  const out: number[] = [];
  return { out, onSamples: (samples: Float32Array) => out.push(...samples) };
}

describe('createDenoiseStream', () => {
  it('takes the voice in any chunks and gives it back 256 at a time, one hop late', () => {
    const { out, onSamples } = collect();
    const stream = createDenoiseStream({ onSamples });
    const input = ramp(HOP * 10);
    // Chunks of the worklet's odd sizes.
    for (let at = 0; at < input.length; at += 43) stream.push(input.subarray(at, at + 43));
    expect(out).toHaveLength(HOP * 10);
    for (let n = HOP; n < out.length; n += 1) expect(out[n]).toBeCloseTo(input[n - HOP] ?? 0, 5);
  });

  it('runs an async model one frame at a time, in order', async () => {
    const { out, onSamples } = collect();
    let inFlight = 0;
    let most = 0;
    const seen: number[] = [];
    const model: FrameModel = {
      run: async (frame) => {
        inFlight += 1;
        most = Math.max(most, inFlight);
        seen.push(frame[0] ?? 0);
        await Promise.resolve();
        inFlight -= 1;
        return frame;
      },
    };
    const stream = createDenoiseStream({ onSamples, maxBacklog: 100 });
    stream.setModel(model);
    const input = ramp(HOP * 6);
    stream.push(input);
    await settle();
    expect(most).toBe(1);
    expect(seen).toHaveLength(6);
    expect(out).toHaveLength(HOP * 6);
    for (let n = HOP; n < out.length; n += 1) expect(out[n]).toBeCloseTo(input[n - HOP] ?? 0, 5);
  });

  it('keeps the same delay when the model comes in mid-talk, so nothing is shifted or cut', async () => {
    const { out, onSamples } = collect();
    const stream = createDenoiseStream({ onSamples });
    const input = ramp(HOP * 8);
    stream.push(input.subarray(0, HOP * 4));
    stream.setModel({ run: (frame) => Promise.resolve(frame) });
    stream.push(input.subarray(HOP * 4));
    await settle();
    expect(out).toHaveLength(HOP * 8);
    for (let n = HOP; n < out.length; n += 1) expect(out[n]).toBeCloseTo(input[n - HOP] ?? 0, 5);
  });

  it('sends frames on uncleaned rather than fall behind a slow model', async () => {
    const { out, onSamples } = collect();
    let runs = 0;
    let release: () => void = () => undefined;
    const slow: FrameModel = {
      run: (frame) =>
        new Promise((resolve) => {
          runs += 1;
          release = () => {
            resolve(frame);
          };
        }),
    };
    const stream = createDenoiseStream({ onSamples, maxBacklog: 2 });
    stream.setModel(slow);
    stream.push(ramp(HOP * 6));
    // The first frame is with the model while five wait: those over the backlog go on uncleaned.
    for (let i = 0; i < 6; i += 1) {
      release();
      await settle();
    }
    expect(out).toHaveLength(HOP * 6);
    expect(stream.stats().skipped).toBeGreaterThan(0);
    expect(runs + stream.stats().skipped).toBe(6);
  });

  it('goes on uncleaned after the model fails, and says so', async () => {
    const { out, onSamples } = collect();
    const errors: unknown[] = [];
    let runs = 0;
    const stream = createDenoiseStream({
      onSamples,
      onError: (error) => errors.push(error),
    });
    stream.setModel({
      run: () => {
        runs += 1;
        return Promise.reject(new Error('wasm gone'));
      },
    });
    stream.push(ramp(HOP * 3));
    await settle();
    expect(errors).toHaveLength(1);
    expect(runs).toBe(1);
    expect(out).toHaveLength(HOP * 3);
  });

  it('times the model per hop', async () => {
    let clock = 0;
    const stream = createDenoiseStream({ onSamples: () => undefined, now: () => clock });
    stream.setModel({
      run: (frame) => {
        clock += 2;
        return Promise.resolve(frame);
      },
    });
    stream.push(ramp(HOP * 3));
    await settle();
    expect(stream.stats()).toMatchObject({ hops: 3, meanMs: 2, maxMs: 2, skipped: 0 });
  });

  it('does not time pass-through, and sends nothing after stop', async () => {
    const { out, onSamples } = collect();
    const stream = createDenoiseStream({ onSamples });
    stream.setModel(PASS_THROUGH);
    stream.push(ramp(HOP));
    expect(stream.stats().hops).toBe(0);
    stream.stop();
    stream.push(ramp(HOP));
    await settle();
    expect(out).toHaveLength(HOP);
  });
});

describe('the strength limit', () => {
  it('keeps what the model takes out within the limit, from the next frame on', async () => {
    const { out, onSamples } = collect();
    const stream = createDenoiseStream({ onSamples });
    // A model that takes everything out.
    stream.setModel({ run: (frame) => Promise.resolve(new Float32Array(frame.length)) });
    const input = ramp(HOP * 6);
    stream.push(input.subarray(0, HOP * 3));
    await settle();
    stream.setLimit(6);
    stream.push(input.subarray(HOP * 3));
    await settle();
    const rms = (from: number, to: number) =>
      Math.sqrt(out.slice(from, to).reduce((a, v) => a + v * v, 0) / (to - from));
    const inRms = (from: number, to: number) =>
      Math.sqrt([...input.subarray(from, to)].reduce((a, v) => a + v * v, 0) / (to - from));
    expect(rms(HOP, HOP * 3)).toBe(0);
    // Two hops after the limit came (one hop of delay, one of overlap): the input at -6 dB.
    const ratio = rms(HOP * 5, HOP * 6) / inRms(HOP * 4, HOP * 5);
    expect(20 * Math.log10(ratio)).toBeCloseTo(-6, 0);
  });
});
