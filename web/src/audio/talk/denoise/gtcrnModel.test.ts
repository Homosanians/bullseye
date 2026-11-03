import { describe, expect, it } from 'vitest';
import { GTCRN_SHAPES, createGtcrnModel, type TensorLike } from './gtcrnModel';
import { BINS } from './spectrum';

interface FakeTensor extends TensorLike {
  data: Float32Array;
  shape: readonly number[];
}

const tensor = (data: Float32Array, shape: readonly number[]): FakeTensor => ({ data, shape });
const size = (shape: readonly number[]) => shape.reduce((a, b) => a * b, 1);

describe('createGtcrnModel', () => {
  it("feeds the frame and the caches in the export's shapes, and each frame's caches to the next", async () => {
    const calls: Record<string, FakeTensor>[] = [];
    let step = 0;
    const session = {
      run: (feeds: Record<string, FakeTensor>) => {
        calls.push(feeds);
        step += 1;
        const filled = (shape: readonly number[]) => new Float32Array(size(shape)).fill(step);
        return Promise.resolve({
          enh: { data: filled(GTCRN_SHAPES.mix).map((v, i) => v + (feeds.mix?.data[i] ?? 0)) },
          conv_cache_out: { data: filled(GTCRN_SHAPES.conv_cache) },
          tra_cache_out: { data: filled(GTCRN_SHAPES.tra_cache) },
          inter_cache_out: { data: filled(GTCRN_SHAPES.inter_cache) },
        });
      },
    };
    const model = createGtcrnModel(session, tensor);
    const frame = new Float32Array(BINS * 2).fill(0.25);

    const first = await model.run(frame);
    expect(first[0]).toBeCloseTo(1.25);
    const firstFeeds = calls[0] ?? {};
    expect(firstFeeds.mix?.shape).toEqual([1, 257, 1, 2]);
    expect(firstFeeds.conv_cache?.shape).toEqual([2, 1, 16, 16, 33]);
    expect(firstFeeds.tra_cache?.shape).toEqual([2, 3, 1, 1, 16]);
    expect(firstFeeds.inter_cache?.shape).toEqual([2, 1, 33, 16]);
    // The memory starts empty...
    expect(firstFeeds.conv_cache?.data.every((v) => v === 0)).toBe(true);

    await model.run(frame);
    // ...and then is what the last frame left.
    const secondFeeds = calls[1] ?? {};
    expect(secondFeeds.conv_cache?.data.every((v) => v === 1)).toBe(true);
    expect(secondFeeds.tra_cache?.data.every((v) => v === 1)).toBe(true);
    expect(secondFeeds.inter_cache?.data.every((v) => v === 1)).toBe(true);
  });

  it('fails plainly when the session leaves an output out', async () => {
    const model = createGtcrnModel({ run: () => Promise.resolve({}) }, tensor);
    await expect(model.run(new Float32Array(BINS * 2))).rejects.toThrow(/conv_cache_out/);
  });
});
