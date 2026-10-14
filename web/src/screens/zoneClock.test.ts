import { expect, test } from 'vitest';
import { browserZone, tickStep, ZoneClock } from './zoneClock';

const HOUR = 3_600_000;
const york = new ZoneClock('America/New_York');

test('the tests run in UTC, whatever zone the machine is in', () => {
  expect(browserZone()).toBe('UTC');
  expect(new Date(0).getTimezoneOffset()).toBe(0);
});

test('an ordinary day is 24 hours from local midnight', () => {
  const day = york.day(Date.parse('2026-10-13T15:00:00Z'));

  expect(new Date(day.fromMs).toISOString()).toBe('2026-10-13T04:00:00.000Z');
  expect(day.toMs - day.fromMs).toBe(24 * HOUR);
});

test('the day the clocks go forward is 23 hours, and its hours skip 2 AM', () => {
  const day = york.day(Date.parse('2026-03-08T12:00:00Z'));

  expect(new Date(day.fromMs).toISOString()).toBe('2026-03-08T05:00:00.000Z');
  expect(day.toMs - day.fromMs).toBe(23 * HOUR);
  const labels = york.ticks(day.fromMs, day.toMs - 1, 60).map((tick) => york.tickLabel(tick, 60));
  expect(labels).toHaveLength(23);
  expect(labels.slice(0, 4)).toEqual(['12 AM', '1 AM', '3 AM', '4 AM']);
});

test('the day the clocks go back is 25 hours, with 1 AM twice, told apart by the zone', () => {
  const day = york.day(Date.parse('2026-11-01T12:00:00Z'));

  expect(new Date(day.fromMs).toISOString()).toBe('2026-11-01T04:00:00.000Z');
  expect(day.toMs - day.fromMs).toBe(25 * HOUR);
  const ticks = york.ticks(day.fromMs, day.toMs - 1, 60);
  expect(ticks.map((tick) => york.tickLabel(tick, 60)).slice(0, 4)).toEqual([
    '12 AM',
    '1 AM',
    '1 AM',
    '2 AM',
  ]);
  // Half past each of the two one o'clocks.
  const first = Date.parse('2026-11-01T05:30:00Z');
  const second = Date.parse('2026-11-01T06:30:00Z');
  expect(york.clock(first)).toBe(york.clock(second));
  expect(york.full(first)).toBe('Sun, Nov 1, 2026, 1:30:00 AM EDT');
  expect(york.full(second)).toBe('Sun, Nov 1, 2026, 1:30:00 AM EST');
});

test('in a zone half an hour off UTC the hours fall on the local hour', () => {
  const kolkata = new ZoneClock('Asia/Kolkata');
  const day = kolkata.day(Date.parse('2026-10-13T12:00:00Z'));

  expect(new Date(day.fromMs).toISOString()).toBe('2026-10-12T18:30:00.000Z');
  const ticks = kolkata.ticks(day.fromMs, day.fromMs + 3 * HOUR, 60);
  expect(ticks.map((tick) => new Date(tick).toISOString())).toEqual([
    '2026-10-12T18:30:00.000Z',
    '2026-10-12T19:30:00.000Z',
    '2026-10-12T20:30:00.000Z',
    '2026-10-12T21:30:00.000Z',
  ]);
  expect(kolkata.zoneName(day.fromMs)).toBe('GMT+5:30');
});

test('finer ticks fall on their minutes, and coarse ones on the day', () => {
  const from = Date.parse('2026-10-13T13:58:00Z');
  expect(york.ticks(from, from + 25 * 60_000, 10).map((tick) => york.tickLabel(tick, 10))).toEqual([
    '10 AM',
    '10:10 AM',
    '10:20 AM',
  ]);
  const week = york.ticks(
    Date.parse('2026-10-12T00:00:00Z'),
    Date.parse('2026-10-15T00:00:00Z'),
    1440,
  );
  expect(week.map((tick) => york.tickLabel(tick, 1440))).toEqual([
    'Mon, Oct 12',
    'Tue, Oct 13',
    'Wed, Oct 14',
  ]);
});

test('a date from a date field is that local day, and the field shows the day of a moment', () => {
  const day = york.dayOfDateValue('2026-11-01');

  expect(day && new Date(day.fromMs).toISOString()).toBe('2026-11-01T04:00:00.000Z');
  expect(day && day.toMs - day.fromMs).toBe(25 * HOUR);
  expect(york.dayOfDateValue('soon')).toBeNull();
  // 03:00 UTC is still the evening before in New York.
  expect(york.dateValue(Date.parse('2026-10-13T03:00:00Z'))).toBe('2026-10-12');
});

test('a zone whose clocks change at midnight starts its day at the first hour there is', () => {
  // Santiago moved its clocks forward at midnight on 6 September 2026: that day starts at 1 AM.
  const santiago = new ZoneClock('America/Santiago');
  const day = santiago.day(Date.parse('2026-09-06T15:00:00Z'));

  expect(santiago.parts(day.fromMs)).toMatchObject({ day: 6, hour: 1, minute: 0 });
  expect(day.toMs - day.fromMs).toBe(23 * HOUR);
});

test('the tick step leaves room for a label between two ticks', () => {
  expect(tickStep(24 * HOUR, 960)).toBe(120);
  expect(tickStep(24 * HOUR, 320)).toBe(360);
  expect(tickStep(HOUR, 960)).toBe(5);
  expect(tickStep(7 * 24 * HOUR, 960)).toBe(720);
  expect(tickStep(7 * 24 * HOUR, 320)).toBe(1440);
});
