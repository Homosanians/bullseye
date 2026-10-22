import { expect, test } from 'vitest';
import type { StreamProfile } from '../api/types';
import { formatProfile, formatResolution } from './format';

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
