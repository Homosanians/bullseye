import { expect, test } from 'vitest';
import { wallInstant } from './searchZone';

const Z = 'Europe/Berlin';

test('a wall time on a day of 25 hours is read through the zone, and the repeated hour is the first', () => {
  // The clocks went back at 03:00 summer time (01:00 UTC) on 25 October 2026.
  expect(wallInstant(Z, '2026-10-25', '01:30')).toBe(Date.parse('2026-10-24T23:30:00Z'));
  expect(wallInstant(Z, '2026-10-25', '02:30')).toBe(Date.parse('2026-10-25T00:30:00Z'));
  expect(wallInstant(Z, '2026-10-25', '04:00')).toBe(Date.parse('2026-10-25T03:00:00Z'));
  const start = wallInstant(Z, '2026-10-25', '00:00');
  const next = wallInstant(Z, '2026-10-26', '00:00');
  expect((next ?? 0) - (start ?? 0)).toBe(25 * 3_600_000);
});

test('an hour the clocks skip does not exist and is refused', () => {
  // The clocks went forward at 02:00 (01:00 UTC) on 29 March 2026.
  expect(wallInstant(Z, '2026-03-29', '02:30')).toBeNull();
  expect(wallInstant(Z, '2026-03-29', '03:30')).toBe(Date.parse('2026-03-29T01:30:00Z'));
  expect(wallInstant(Z, '2026-03-29', '12:00')).toBe(Date.parse('2026-03-29T10:00:00Z'));
});

test('values that are no day or time are refused', () => {
  expect(wallInstant(Z, '2026-13-01', '10:00')).toBeNull();
  expect(wallInstant(Z, '2026-02-30', '10:00')).toBeNull();
  expect(wallInstant(Z, '2026-10-25', '')).toBeNull();
  expect(wallInstant(Z, '', '10:00')).toBeNull();
});
