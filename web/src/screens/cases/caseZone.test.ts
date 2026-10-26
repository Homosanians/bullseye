import { expect, test } from 'vitest';
import { ZoneClock } from '../zoneClock';
import { formatLength, formatSpan, fromZoneInput, toZoneInput } from './caseText';

const tokyo = new ZoneClock('Asia/Tokyo');
const newYork = new ZoneClock('America/New_York');

test('a moment is written on the wall clock of the server’s zone, to the second', () => {
  const at = Date.parse('2026-10-13T12:00:05Z');
  expect(toZoneInput(at, tokyo)).toBe('2026-10-13T21:00:05');
  expect(toZoneInput(at, newYork)).toBe('2026-10-13T08:00:05');
});

test('a field on the server’s clock reads back the same moment, with or without seconds', () => {
  const at = Date.parse('2026-10-13T12:00:05Z');
  expect(fromZoneInput(toZoneInput(at, tokyo), tokyo)).toBe(at);
  expect(fromZoneInput(toZoneInput(at, newYork), newYork)).toBe(at);
  expect(fromZoneInput('2026-10-13T21:00', tokyo)).toBe(Date.parse('2026-10-13T12:00:00Z'));
  expect(fromZoneInput('', tokyo)).toBeNaN();
  expect(fromZoneInput('not a time', tokyo)).toBeNaN();
});

test('across a change of the clocks a wall time is the first it names, or just past a skipped one', () => {
  // 1:30 AM on Nov 1, 2026 is there twice in New York: the first is EDT (UTC−4).
  expect(fromZoneInput('2026-11-01T01:30:00', newYork)).toBe(Date.parse('2026-11-01T05:30:00Z'));
  // 2:30 AM on Mar 8, 2026 is not there at all: it lands after the skip, at 3:30 AM EDT.
  expect(fromZoneInput('2026-03-08T02:30:00', newYork)).toBe(Date.parse('2026-03-08T07:30:00Z'));
  expect(toZoneInput(Date.parse('2026-03-08T07:30:00Z'), newYork)).toBe('2026-03-08T03:30:00');
});

test('a length is said the same for a clip of a case and a range on the scale', () => {
  expect(formatLength(45_000)).toBe('45 s');
  expect(formatLength(3_900_000)).toBe('1 h 5 min');
  expect(formatSpan('2026-10-13T12:00:00Z', '2026-10-13T12:01:05Z')).toBe(formatLength(65_000));
});
