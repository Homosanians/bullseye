import { TALK_RATE } from './talkWorklet.js';

/** The rate the preview plays at: what a camera's G.711 speaker takes. */
export const PREVIEW_RATE = 8000;

/** ITU-T G.711 µ-law of a 16-bit sample, then back: the loss of an 8-bit camera codec. */
function muLawRoundTrip(sample: number): number {
  const BIAS = 0x84;
  let value = sample >> 2;
  const negative = value < 0;
  value = Math.min(Math.abs(value), 8159) + (BIAS >> 2);
  const segment = Math.min(7, Math.max(0, 31 - Math.clz32(value) - 5));
  const mantissa = (value >> (segment + 1)) & 0x0f;
  const magnitude = (((mantissa << 3) + BIAS) << segment) - BIAS;
  return negative ? -magnitude : magnitude;
}

/**
 * What a camera's speaker would get of a recorded talk: the 16 kHz frames as sent, smoothed and
 * halved to 8 kHz as the box does (a [1 2 1]/4 low-pass), through µ-law and back, as -1..1 samples
 * to play at `PREVIEW_RATE`. The camera's own speaker and its volume are not in it.
 */
export function cameraPreview(frames: readonly ArrayBuffer[]): Float32Array<ArrayBuffer> {
  const total = frames.reduce((sum, frame) => sum + frame.byteLength / 2, 0);
  const pcm = new Int16Array(total);
  let at = 0;
  for (const frame of frames) {
    pcm.set(new Int16Array(frame), at);
    at += frame.byteLength / 2;
  }
  const step = TALK_RATE / PREVIEW_RATE;
  const out = new Float32Array(Math.floor(total / step));
  for (let i = 0; i < out.length; i += 1) {
    const centre = i * step;
    const before = pcm[Math.max(0, centre - 1)] ?? 0;
    const after = pcm[Math.min(total - 1, centre + 1)] ?? 0;
    const smoothed = Math.round((before + 2 * (pcm[centre] ?? 0) + after) / 4);
    out[i] = muLawRoundTrip(smoothed) / 32768;
  }
  return out;
}
