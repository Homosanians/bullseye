import { limitReduction } from './reductionLimit';
import { HOP, createSpectrum } from './spectrum';

/**
 * What cleans one frame of the spectrum ([1,257,1,2], `spectrum.ts`): GTCRN (`gtcrnModel.ts`), or
 * nothing at all while it loads. A model that keeps state between frames keeps it itself.
 */
export interface FrameModel {
  run: (frame: Float32Array) => Float32Array | Promise<Float32Array>;
}

/** The frame as it came: the voice goes out as it went in, one hop later. */
export const PASS_THROUGH: FrameModel = { run: (frame) => frame };

/** How the model keeps up: milliseconds per 16 ms hop, and hops sent on uncleaned to keep up. */
export interface DenoiseStats {
  hops: number;
  meanMs: number;
  maxMs: number;
  skipped: number;
}

export interface DenoiseStreamOptions {
  /** Each 256 samples of voice out, in order. */
  onSamples: (samples: Float32Array) => void;
  /** The model failed on a frame: the stream goes on uncleaned from then on. */
  onError?: (error: unknown) => void;
  /** More hops than this waiting and the oldest go on uncleaned, so the voice never falls behind. */
  maxBacklog?: number;
  now?: () => number;
}

/**
 * The voice of a talk through a frame model, at 16 kHz: any number of samples in, 256 at a time
 * out, always delayed by exactly one hop (`spectrum.ts`) whatever the model, so changing the model
 * (pass-through until GTCRN has loaded) neither shifts nor cuts the voice. Frames run one at a
 * time and in order: GTCRN's state goes from each frame to the next.
 */
export function createDenoiseStream({
  onSamples,
  onError,
  maxBacklog = 4,
  now = () => performance.now(),
}: DenoiseStreamOptions) {
  const spectrum = createSpectrum();
  let model: FrameModel = PASS_THROUGH;
  let limitDb: number | null = null;
  let pending = new Float32Array(HOP);
  let filled = 0;
  const queue: Float32Array[] = [];
  let running = false;
  const state = { stopped: false };
  const stopped = () => state.stopped;
  const stats: DenoiseStats = { hops: 0, meanMs: 0, maxMs: 0, skipped: 0 };
  let totalMs = 0;

  const record = (ms: number) => {
    stats.hops += 1;
    totalMs += ms;
    stats.meanMs = totalMs / stats.hops;
    stats.maxMs = Math.max(stats.maxMs, ms);
  };

  const pump = async () => {
    if (running) return;
    running = true;
    try {
      while (queue.length > 0 && !stopped()) {
        const hop = queue.shift() as Float32Array;
        const frame = spectrum.analyse(hop);
        let cleaned = frame;
        if (model !== PASS_THROUGH) {
          if (queue.length >= maxBacklog) {
            stats.skipped += 1;
          } else {
            const started = now();
            try {
              const result = model.run(frame);
              cleaned = limitReduction(
                frame,
                result instanceof Promise ? await result : result,
                limitDb,
              );
              record(now() - started);
            } catch (error) {
              model = PASS_THROUGH;
              cleaned = frame;
              onError?.(error);
            }
          }
        }
        // Read through a function: `stop` may have run while the model worked.
        if (stopped()) return;
        onSamples(spectrum.synthesise(cleaned));
      }
    } finally {
      running = false;
    }
  };

  return {
    /** Samples of voice at 16 kHz, any number at a time. */
    push(samples: Float32Array) {
      let at = 0;
      while (at < samples.length) {
        const take = Math.min(HOP - filled, samples.length - at);
        pending.set(samples.subarray(at, at + take), filled);
        filled += take;
        at += take;
        if (filled === HOP) {
          queue.push(pending);
          pending = new Float32Array(HOP);
          filled = 0;
        }
      }
      void pump();
    },
    /** The model from the next frame on. */
    setModel(next: FrameModel) {
      model = next;
    },
    /** How far the model may turn any part of the sound down, in dB, from the next frame; null: as far as it likes. */
    setLimit(next: number | null) {
      limitDb = next;
    },
    stats: (): DenoiseStats => ({ ...stats }),
    stop() {
      state.stopped = true;
      queue.length = 0;
    },
  };
}
