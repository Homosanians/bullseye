import { expect, test } from 'vitest';
import { ZoneClock } from './zoneClock';

const make = (clockFormat: '24h' | '12h', dateFormat: 'dmy' | 'mdy' | 'ymd') =>
  new ZoneClock('UTC', { clockFormat, dateFormat });

const AT = Date.parse('2026-10-13T15:05:09Z');
const MIDNIGHT = Date.parse('2026-10-13T00:00:00Z');

test('a day first order puts the day before the month in labels', () => {
  expect(make('24h', 'dmy').date(AT)).toBe('Tue, 13 Oct');
  expect(make('24h', 'dmy').tickLabel(MIDNIGHT, 60)).toBe('13 Oct');
  expect(make('24h', 'dmy').full(AT)).toMatch(/^Tue, 13 Oct 2026, 15:05:09 /);
});

test('a month first order puts the month before the day', () => {
  expect(make('24h', 'mdy').date(AT)).toBe('Tue, Oct 13');
  expect(make('24h', 'mdy').full(AT)).toMatch(/^Tue, Oct 13, 2026, 15:05:09 /);
});

test('a year first order leads with the year where there is one and keeps month before day where there is none', () => {
  const ymd = make('24h', 'ymd');
  expect(ymd.date(AT)).toBe('Tue, Oct 13');
  expect(ymd.tickLabel(MIDNIGHT, 60)).toBe('Oct 13');
  expect(ymd.full(AT)).toMatch(/^Tue, 2026 Oct 13, 15:05:09 /);
  expect(make('12h', 'ymd').full(AT)).toMatch(/^Tue, 2026 Oct 13, 3:05:09 PM /);
});

test('the 24 hour clock writes hours with minutes, and the 12 hour clock a marker', () => {
  expect(make('24h', 'ymd').tickLabel(AT - 5 * 60_000 + 0, 60)).toBe('15:00');
  expect(make('12h', 'ymd').clock(AT)).toBe('3:05:09 PM');
  expect(make('24h', 'ymd').clock(AT)).toBe('15:05:09');
});
