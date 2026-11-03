import { describe, expect, it } from 'vitest';
import { limitReduction } from './reductionLimit';
import { BINS } from './spectrum';

const frame = (re: number, im: number) => {
  const out = new Float32Array(BINS * 2);
  for (let k = 0; k < BINS; k += 1) {
    out[k * 2] = re;
    out[k * 2 + 1] = im;
  }
  return out;
};
const size = (f: Float32Array, k = 0) => Math.hypot(f[k * 2] ?? 0, f[k * 2 + 1] ?? 0);
const db = (ratio: number) => 20 * Math.log10(ratio);

describe('limitReduction', () => {
  it('with no limit is the model’s own result', () => {
    const cleaned = frame(0.001, 0);
    expect(limitReduction(frame(1, 0), cleaned, null)).toBe(cleaned);
  });

  it('keeps a bin the model turned down less than the limit', () => {
    const out = limitReduction(frame(1, 0), frame(0.5, 0.1), 15);
    expect(out[0]).toBeCloseTo(0.5);
    expect(out[1]).toBeCloseTo(0.1);
  });

  it('raises a bin turned down further to the limit, keeping the cleaned phase', () => {
    const noisy = frame(0.6, 0.8);
    const cleaned = frame(0, 0.001);
    const out = limitReduction(noisy, cleaned, 6);
    expect(db(size(out) / size(noisy))).toBeCloseTo(-6, 4);
    expect(out[0]).toBeCloseTo(0);
    expect(out[1] ?? 0).toBeGreaterThan(0);
  });

  it('brings back a bin taken out entirely as the noisy one at the floor', () => {
    const noisy = frame(0.3, -0.4);
    const out = limitReduction(noisy, frame(0, 0), 20);
    expect(out[0]).toBeCloseTo(0.03);
    expect(out[1]).toBeCloseTo(-0.04);
  });

  it('a stronger limit lets more be taken out', () => {
    const noisy = frame(1, 0);
    const cleaned = frame(0.01, 0);
    const light = size(limitReduction(noisy, cleaned, 6));
    const medium = size(limitReduction(noisy, cleaned, 15));
    expect(light).toBeGreaterThan(medium);
    expect(medium).toBeGreaterThan(size(cleaned));
  });
});
