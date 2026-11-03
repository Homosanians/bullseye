import { describe, expect, it } from 'vitest';
import { BINS, FFT_SIZE, HOP, createFft, createSpectrum, sqrtHann } from './spectrum';

/** A test signal: two tones and a little of everything else. */
function voiceLike(length: number): Float32Array {
  const out = new Float32Array(length);
  let seed = 7;
  for (let n = 0; n < length; n += 1) {
    seed = (seed * 1103515245 + 12345) % 2 ** 31;
    out[n] =
      0.4 * Math.sin((2 * Math.PI * 220 * n) / 16000) +
      0.2 * Math.sin((2 * Math.PI * 1830 * n) / 16000) +
      0.05 * (seed / 2 ** 31 - 0.5);
  }
  return out;
}

describe('createFft', () => {
  it('gives the same spectrum as a plain DFT, and its inverse gives the signal back', () => {
    const size = 16;
    const signal = Array.from(
      { length: size },
      (_, n) => Math.sin(n * 0.7) + 0.3 * Math.cos(n * 2.1),
    );
    const re = Float64Array.from(signal);
    const im = new Float64Array(size);
    const fft = createFft(size);
    fft.forward(re, im);
    for (let k = 0; k < size; k += 1) {
      let dr = 0;
      let di = 0;
      for (let n = 0; n < size; n += 1) {
        dr += (signal[n] ?? 0) * Math.cos((2 * Math.PI * k * n) / size);
        di -= (signal[n] ?? 0) * Math.sin((2 * Math.PI * k * n) / size);
      }
      expect(re[k]).toBeCloseTo(dr, 9);
      expect(im[k]).toBeCloseTo(di, 9);
    }
    fft.inverse(re, im);
    for (let n = 0; n < size; n += 1) {
      expect(re[n]).toBeCloseTo(signal[n] ?? 0, 9);
      expect(im[n]).toBeCloseTo(0, 9);
    }
  });

  it('refuses a size that is not a power of two', () => {
    expect(() => createFft(500)).toThrow();
  });
});

describe('sqrtHann', () => {
  it('is periodic, and its squares overlapping by half add up to 1', () => {
    const window = sqrtHann(FFT_SIZE);
    expect(window[0]).toBe(0);
    expect(window[FFT_SIZE / 2]).toBeCloseTo(1, 12);
    for (let n = 0; n < HOP; n += 1) {
      expect((window[n] ?? 0) ** 2 + (window[n + HOP] ?? 0) ** 2).toBeCloseTo(1, 6);
    }
  });
});

describe('createSpectrum', () => {
  it('gives frames in the model layout: 257 bins, real then imaginary', () => {
    const spectrum = createSpectrum();
    spectrum.analyse(new Float32Array(HOP));
    // A constant: all of it in bin 0, nothing imaginary there.
    const frame = spectrum.analyse(new Float32Array(HOP).fill(0.5));
    expect(frame).toHaveLength(BINS * 2);
    expect(frame[1]).toBe(0);
    expect(Math.abs(frame[0] ?? 0)).toBeGreaterThan(Math.abs(frame[2 * 10] ?? 0));
  });

  it('gives the voice back unchanged, one hop late, when the frames are left alone', () => {
    const spectrum = createSpectrum();
    const input = voiceLike(HOP * 40);
    const out: number[] = [];
    for (let at = 0; at < input.length; at += HOP) {
      out.push(...spectrum.synthesise(spectrum.analyse(input.subarray(at, at + HOP))));
    }
    // The first hop out is the half-frame before the voice: silence.
    for (let n = 0; n < HOP; n += 1) expect(Math.abs(out[n] ?? 1)).toBeLessThan(1e-6);
    for (let n = HOP; n < out.length; n += 1) {
      expect(out[n]).toBeCloseTo(input[n - HOP] ?? 0, 5);
    }
  });

  it('refuses a hop or a frame of the wrong size', () => {
    const spectrum = createSpectrum();
    expect(() => spectrum.analyse(new Float32Array(100))).toThrow();
    expect(() => spectrum.synthesise(new Float32Array(10))).toThrow();
  });
});
