import { expect, test } from 'vitest';
import { anchoredRange, overlapsTimeOfDay } from './timeOfDay';

const ZONE = 'Europe/Berlin';
const NIGHT = { from: '20:00', to: '02:30' };
const at = (text: string) => Date.parse(text);

test('a window across midnight takes what overlaps it, and what started before it and runs into it', () => {
  const overlaps = (start: string, end: string) =>
    overlapsTimeOfDay(at(start), at(end), NIGHT, ZONE);
  expect(overlaps('2026-11-05T21:00:00+01:00', '2026-11-05T21:00:10+01:00')).toBe(true);
  expect(overlaps('2026-11-06T02:10:00+01:00', '2026-11-06T02:11:00+01:00')).toBe(true);
  expect(overlaps('2026-11-06T14:00:00+01:00', '2026-11-06T14:05:00+01:00')).toBe(false);
  expect(overlaps('2026-11-06T02:30:00+01:00', '2026-11-06T02:40:00+01:00')).toBe(false);
  expect(overlaps('2026-11-06T19:50:00+01:00', '2026-11-06T20:05:00+01:00')).toBe(true);
});

test('on the day the clocks go forward the window is read on the wall clock', () => {
  const night = { from: '01:00', to: '04:00' };
  const overlaps = (start: string, end: string, window = night) =>
    overlapsTimeOfDay(at(start), at(end), window, ZONE);
  expect(overlaps('2026-03-29T03:30:00+02:00', '2026-03-29T03:31:00+02:00')).toBe(true);
  expect(overlaps('2026-03-29T04:10:00+02:00', '2026-03-29T04:11:00+02:00')).toBe(false);
  // A window from the skipped hour starts where the clocks land.
  const skipped = { from: '02:30', to: '05:00' };
  expect(overlaps('2026-03-29T03:00:00+02:00', '2026-03-29T03:00:00+02:00', skipped)).toBe(true);
  expect(overlaps('2026-03-29T01:59:00+01:00', '2026-03-29T01:59:30+01:00', skipped)).toBe(false);
});

test("the owner's example: 5 to 10 Nov, every day 20:00 to 02:30, is the 5th at 20:00 to the 11th at 02:30", () => {
  const days = { from: at('2026-11-05T00:00:00+01:00'), to: at('2026-11-11T00:00:00+01:00') };
  expect(anchoredRange(days, NIGHT, ZONE)).toEqual({
    from: at('2026-11-05T20:00:00+01:00'),
    to: at('2026-11-11T02:30:00+01:00'),
  });
  // A window within a day ends on the last day; a range with its own times stays as it is.
  expect(anchoredRange(days, { from: '12:00', to: '13:00' }, ZONE)).toEqual({
    from: at('2026-11-05T12:00:00+01:00'),
    to: at('2026-11-10T13:00:00+01:00'),
  });
  const literal = { from: at('2026-11-05T18:00:00+01:00'), to: at('2026-11-10T23:00:00+01:00') };
  expect(anchoredRange(literal, NIGHT, ZONE)).toBe(literal);
});

test('on the day the clocks go back the window closes at the second pass, as the box has it', () => {
  // 25 October 2026: 03:00 becomes 02:00 again. 02:00 to 02:30 holds both passes of that half hour.
  const repeated = { from: '02:00', to: '02:30' };
  const overlaps = (start: string) => overlapsTimeOfDay(at(start), at(start), repeated, ZONE);
  expect(overlaps('2026-10-25T02:10:00+02:00')).toBe(true);
  expect(overlaps('2026-10-25T02:10:00+01:00')).toBe(true);
  expect(overlaps('2026-10-25T02:40:00+01:00')).toBe(false);
});
