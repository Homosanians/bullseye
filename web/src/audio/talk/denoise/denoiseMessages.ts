import type { DenoiseStats } from './denoiseStream';

/** Where AI noise removal stands in a talk: loading the model, cleaning the voice, or not able to. */
export type DenoiseState = 'loading' | 'on' | 'failed';

/** What the denoising worker tells the page (micCapture.ts). */
export type DenoiseMessage =
  | { frame: ArrayBuffer; level: number; input: number; gateOpen: boolean }
  | { denoise: DenoiseState; reason?: string }
  | { denoiseStats: DenoiseStats };
