import { expect, test } from 'vitest';
import type { StreamProfile } from '../api/types';
import { formatPercent, formatProfile, formatResolution } from './format';

const KNOWN: StreamProfile = {
  token: 'p1',
  name: 'Main stream',
  codec: 'H.265',
  width: 3840,
  height: 2160,
  frameRate: 20,
};

test('a profile with every fact is printed in full', () => {
  expect(formatProfile(KNOWN)).toBe('H.265, 3840×2160, 20 fps');
});

test('a fact the camera did not say is left out', () => {
  expect(formatProfile({ ...KNOWN, codec: null, frameRate: null })).toBe(
    'codec not reported, 3840×2160',
  );
  expect(formatProfile({ ...KNOWN, width: null })).toBe('H.265, 20 fps');
});

test('a profile of which nothing is known says so', () => {
  const nothing = { ...KNOWN, codec: null, width: null, height: null, frameRate: null };

  expect(formatProfile(nothing)).toBe('Not reported by the camera');
  expect(formatResolution(nothing)).toBe('unknown size');
});

test('a score is a whole percent with no space, rounded down, as the server says it', () => {
  // The one formatter of scores, confidences and sensitivities; the server's
  // WholePercent says the same in push text.
  expect(formatPercent(0.8213)).toBe('82%');
  expect(formatPercent(0.996)).toBe('99%');
  expect(formatPercent(1)).toBe('100%');
  expect(formatPercent(0.29)).toBe('29%');
  expect(formatPercent(0)).toBe('0%');
});
