import i18next from 'i18next';
import { expect, test } from 'vitest';
import type { CameraFollowRule } from '../../api/types';
import { followStatusText, type FollowStatusFacts } from './FollowStatus';

/*
 * The auto-follow status line's words: the camera's Follow automatically, or the follow under way.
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

const idle = (rule: CameraFollowRule | null): FollowStatusFacts => ({
  rule,
  following: false,
  label: null,
  by: null,
});

test('the setting: off, everything, a filter that starts follows, and off for a rule that starts nothing', () => {
  expect(followStatusText(idle(RULE), t())).toBe('Auto-follow: off');
  expect(followStatusText(idle({ ...RULE, everything: true }), t())).toBe(
    'Auto-follow: everything',
  );
  const dune = { ...RULE, filterId: 'f', filterName: 'Dune people', on: true };
  expect(followStatusText(idle(dune), t())).toBe('Auto-follow: Dune people');
  expect(followStatusText(idle({ ...dune, on: false }), t())).toBe('Auto-follow: off');
  expect(followStatusText(idle({ ...dune, covers: false }), t())).toBe('Auto-follow: off');
});

test('nothing is guessed where the rule is not known', () => {
  expect(followStatusText(idle(null), t())).toBeNull();
});

test('a follow under way: what is followed, and who started it where a person did', () => {
  const run = (label: string | null, by: string | null) =>
    followStatusText({ rule: null, following: true, label, by }, t());
  expect(run('person', null)).toBe('Following: person');
  expect(run('vehicle', 'Anna')).toBe('Following: vehicle, started by Anna');
  expect(run('bicycle', null)).toBe('Following: bicycle');
  expect(run('', null)).toBe('Following: a target');
  expect(run(null, null)).toBe('Following: a target');
});
