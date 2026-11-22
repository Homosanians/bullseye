import { describe, expect, test } from 'vitest';
import { CLOCK_RESETS_HINT, clockAmount, clockIsNotSet, clockNotSet } from './clockWords';

// The same cases as ClockWordsTests.cs: the server's alerts and this panel say an offset alike.
describe('a camera clock offset in words', () => {
  test.each([
    [1, '1 second'],
    [12, '12 seconds'],
    [-6, '6 seconds'],
    [119, '119 seconds'],
    [120, '2 minutes'],
    [7199, '119 minutes'],
    [7200, '2 hours'],
    [47 * 3600, '47 hours'],
    [48 * 3600, '2 days'],
    [365 * 86400, '365 days'],
  ])('%i s is %s', (seconds, expected) => {
    expect(clockAmount(seconds * 1000)).toBe(expected);
  });

  test('over a year out means the clock is not set', () => {
    expect(clockIsNotSet(365 * 86400 * 1000)).toBe(false);
    expect(clockIsNotSet(366 * 86400 * 1000)).toBe(true);
    expect(clockIsNotSet(-366 * 86400 * 1000)).toBe(true);
  });

  test('a clock that lost its time says the date it reads', () => {
    // The owner's DS-I103 after a restart, with no clock battery: 1795305541 s behind.
    const offsetMs = -1795305541 * 1000;
    const measuredAt = new Date((1795305541 + 42) * 1000).toISOString();
    expect(clockNotSet(offsetMs, measuredAt)).toBe('not set (it reads 1 January 1970)');
    expect(clockNotSet(offsetMs, null)).toBe('not set');
  });

  test('the hint has no middle dot', () => {
    expect(CLOCK_RESETS_HINT).not.toContain('·');
  });
});
