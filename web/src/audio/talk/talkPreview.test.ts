import { expect, test } from 'vitest';
import { PREVIEW_RATE, cameraPreview } from './talkPreview';
import { FRAME_SAMPLES, TALK_RATE } from './talkWorklet.js';

/** `count` 20 ms frames of a tone at `frequency`, 16 kHz little-endian PCM as a talk sends them. */
function frames(count: number, frequency: number, amplitude = 0.3): ArrayBuffer[] {
  return Array.from({ length: count }, (_, f) => {
    const samples = new Int16Array(FRAME_SAMPLES);
    for (let i = 0; i < FRAME_SAMPLES; i += 1) {
      const n = f * FRAME_SAMPLES + i;
      samples[i] = Math.round(
        amplitude * 32767 * Math.sin((2 * Math.PI * frequency * n) / TALK_RATE),
      );
    }
    return samples.buffer;
  });
}

const peak = (samples: Float32Array) => samples.reduce((max, s) => Math.max(max, Math.abs(s)), 0);

test('the preview is the talk at the camera rate: half the samples of 16 kHz', () => {
  const preview = cameraPreview(frames(50, 1000));

  expect(preview.length).toBe(PREVIEW_RATE);
});

test('a voice tone comes through near its level, through the camera codec', () => {
  const preview = cameraPreview(frames(50, 1000));

  // The low-pass takes about 1.4 dB off 1 kHz; µ-law keeps it within a few percent.
  expect(peak(preview)).toBeGreaterThan(0.3 * 0.8);
  expect(peak(preview)).toBeLessThan(0.3 * 1.05);
});

test('what lies above the camera band is cut, as the camera would not play it', () => {
  const preview = cameraPreview(frames(50, 7000));

  expect(peak(preview)).toBeLessThan(0.3 * 0.2);
});

test('silence stays silence', () => {
  const silent = Array.from({ length: 5 }, () => new ArrayBuffer(FRAME_SAMPLES * 2));

  expect(peak(cameraPreview(silent))).toBeLessThan(0.001);
});
