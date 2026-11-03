import type { FrameModel } from './denoiseStream';
import { BINS } from './spectrum';

/**
 * The shapes of the streaming GTCRN export (`stream/onnx_models/gtcrn_simple.onnx`, see
 * `deploy/licenses/models/gtcrn/MODEL.md`): one frame in and out, and three caches that carry the
 * model's memory from each frame to the next, all zero at the start.
 */
export const GTCRN_SHAPES = {
  mix: [1, BINS, 1, 2],
  conv_cache: [2, 1, 16, 16, 33],
  tra_cache: [2, 3, 1, 1, 16],
  inter_cache: [2, 1, 33, 16],
} as const;

type CacheName = 'conv_cache' | 'tra_cache' | 'inter_cache';
const CACHES: readonly CacheName[] = ['conv_cache', 'tra_cache', 'inter_cache'];

const sizeOf = (shape: readonly number[]) => shape.reduce((a, b) => a * b, 1);

/** The little of ONNX Runtime's tensor this needs. */
export interface TensorLike {
  readonly data: unknown;
}
/** The little of ONNX Runtime's `InferenceSession` this needs. */
export interface SessionLike<T extends TensorLike = TensorLike> {
  run: (feeds: Record<string, T>) => Promise<Partial<Record<string, TensorLike>>>;
}
export type MakeTensor<T extends TensorLike = TensorLike> = (
  data: Float32Array,
  shape: readonly number[],
) => T;

/** GTCRN as a frame model over an ONNX Runtime session: each frame's caches go to the next. */
export function createGtcrnModel<T extends TensorLike>(
  session: SessionLike<T>,
  tensor: MakeTensor<T>,
): FrameModel {
  const caches = Object.fromEntries(
    CACHES.map((name) => [name, new Float32Array(sizeOf(GTCRN_SHAPES[name]))]),
  ) as Record<CacheName, Float32Array>;
  return {
    run: async (frame) => {
      const feeds: Record<string, T> = { mix: tensor(frame, GTCRN_SHAPES.mix) };
      for (const name of CACHES) feeds[name] = tensor(caches[name], GTCRN_SHAPES[name]);
      const out = await session.run(feeds);
      const read = (name: string): Float32Array => {
        const value = out[name];
        if (!value) throw new Error(`GTCRN gave no ${name}`);
        return value.data as Float32Array;
      };
      for (const name of CACHES) caches[name] = read(`${name}_out`);
      return read('enh');
    },
  };
}
