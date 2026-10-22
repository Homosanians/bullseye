import { expect, test } from 'vitest';
import type { Coverage } from '../api/types';
import type { LoadedCoverage } from './nextFootage';
import { neighbourSnapshot } from './useNeighbours';

const T0 = Date.parse('2026-10-13T08:00:00Z');
const MIN = 60_000;
const at = (minutes: number) => new Date(T0 + minutes * MIN).toISOString();

/** Footage in the given minutes, in the range from 60 minutes before T0 to `toMinutes` after. */
function loaded(
  toMinutes = 60,
  ranges: [number, number][] = [
    [0, 10],
    [20, 30],
  ],
): LoadedCoverage {
  const stream = { ranges: ranges.map(([from, to]) => ({ start: at(from), end: at(to) })) };
  const value: Coverage = {
    streams: [
      { role: 'main', ...stream },
      { role: 'sub', ...stream },
    ],
    drops: [],
  };
  return { deviceId: 'gate', fromMs: T0 - 60 * MIN, toMs: T0 + toMinutes * MIN, value };
}

const LONG_AFTER = T0 + 24 * 60 * MIN;

test('a moment in footage sees the footage after the gap, and asks nothing', () => {
  const made = neighbourSnapshot(loaded(), 'gate', T0 + 5 * MIN, LONG_AFTER);
  expect(made.neighbours).toMatchObject({ next: T0 + 20 * MIN, previous: null, inGap: false });
  expect(made.askNext).toBeNull();
  expect(made.askPrevious).toBeNull();
});

test('no footage later in a range that stops short of now: the box is asked from the end of this footage', () => {
  const made = neighbourSnapshot(loaded(), 'gate', T0 + 25 * MIN, LONG_AFTER);
  expect(made.neighbours?.next).toBeNull();
  expect(made.askNext).toBe(T0 + 30 * MIN);
});

test('a range that reaches now has said enough', () => {
  const reaches = T0 + 60 * MIN + 30_000;
  expect(neighbourSnapshot(loaded(), 'gate', T0 + 25 * MIN, reaches).askNext).toBeNull();
});

test('in a gap with nothing earlier in the range, the box is asked for the footage before', () => {
  const made = neighbourSnapshot(loaded(60, [[20, 30]]), 'gate', T0 + 10 * MIN, LONG_AFTER);
  expect(made.neighbours).toMatchObject({ inGap: true, previous: null, next: T0 + 20 * MIN });
  expect(made.askPrevious).toBe(T0 + 10 * MIN);
});

test('another camera’s coverage, a moment outside it or no moment tells nothing', () => {
  expect(neighbourSnapshot(loaded(), 'yard', T0 + 5 * MIN, LONG_AFTER).neighbours).toBeNull();
  expect(neighbourSnapshot(loaded(), 'gate', T0 + 90 * MIN, LONG_AFTER).neighbours).toBeNull();
  expect(neighbourSnapshot(loaded(), 'gate', null, LONG_AFTER).neighbours).toBeNull();
  expect(neighbourSnapshot(null, 'gate', T0, LONG_AFTER).neighbours).toBeNull();
});
