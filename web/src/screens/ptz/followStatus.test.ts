import i18next from 'i18next';
import { expect, test } from 'vitest';
import type { CameraFollowRule } from '../../api/types';
import { autoFollowText, followDetailText, zonesPausedText } from './FollowStatus';

/*
 * The auto-follow status's words: the camera's Follow automatically while nothing is followed, and
 * beside the Following badge only the target and who started it.
 */

const t = () => i18next.getFixedT(null, 'core');

const RULE: CameraFollowRule = {
  filterId: null,
  filterName: null,
  ruleId: null,
  on: false,
  filters: [],
  covers: true,
  waitingForReturn: false,
  everything: false,
};

test('the setting: off, everything, a filter that starts follows, and off for a rule that starts nothing', () => {
  expect(autoFollowText(RULE, t())).toBe('Auto-follow: off');
  expect(autoFollowText({ ...RULE, everything: true }, t())).toBe('Auto-follow: everything');
  const dune = { ...RULE, filterId: 'f', filterName: 'Dune people', on: true };
  expect(autoFollowText(dune, t())).toBe('Auto-follow: Dune people');
  expect(autoFollowText({ ...dune, on: false }, t())).toBe('Auto-follow: off');
  expect(autoFollowText({ ...dune, covers: false }, t())).toBe('Auto-follow: off');
});

test('a camera stuck away: the time until its zones resume, in m:ss, or Zones paused when nothing counts down', () => {
  expect(zonesPausedText(83_000, t())).toBe('Zones resume in 1:23');
  // Rounded up: it never reads 0:00 while there is still a wait.
  expect(zonesPausedText(4_200, t())).toBe('Zones resume in 0:05');
  expect(zonesPausedText(3_600_000, t())).toBe('Zones resume in 60:00');
  // Run out: Bullseye is about to resume them, never a countdown stuck at 0:00.
  expect(zonesPausedText(0, t())).toBe('Resuming zones');
  expect(zonesPausedText(-500, t())).toBe('Resuming zones');
  expect(zonesPausedText(null, t())).toBe('Zones paused');
});

test('nothing is guessed where the rule is not known', () => {
  expect(autoFollowText(null, t())).toBeNull();
});

test('beside the badge: the target and who started it, never Following again, nothing when nothing is known', () => {
  expect(followDetailText('person', null, t())).toBe('Person');
  expect(followDetailText('vehicle', 'Usera', t())).toBe('Vehicle, started by Usera');
  expect(followDetailText('bicycle', null, t())).toBe('bicycle');
  expect(followDetailText(null, 'Usera', t())).toBe('Started by Usera');
  expect(followDetailText('', null, t())).toBeNull();
  expect(followDetailText(null, null, t())).toBeNull();
  for (const text of [
    followDetailText('person', 'Usera', t()),
    followDetailText('vehicle', null, t()),
  ]) {
    expect(text).not.toMatch(/Following/);
  }
});
