import type { VoiceSettings } from '../talkWorklet.js';
import type { DenoiseStats } from './denoiseStream';

/** Where AI noise removal stands in a talk: loading the model, cleaning the voice, or not able to. */
export type DenoiseState = 'loading' | 'on' | 'failed';

/**
 * What the denoising worker tells the page (micCapture.ts), each about one talk: the worker is
 * kept between talks, and what a talk that has ended still had on its way is left aside.
 */
export type DenoiseMessage = { talk: number } & (
  | { frame: ArrayBuffer; level: number; input: number; gateOpen: boolean }
  | { denoise: DenoiseState; reason?: string }
  | { denoiseStats: DenoiseStats }
);

/** What the page tells the denoising worker. */
export type DenoiseCommand =
  | { start: { talk: number; port: MessagePort; voice: VoiceSettings; limitDb: number | null } }
  | { limitDb: number | null }
  | { voice: VoiceSettings }
  | { end: number };
