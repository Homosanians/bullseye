import { ZoneClock } from '../zoneClock';
import { wallInstant } from './searchZone';

/**
 * A range as the time menu picks it: a first and a last day (`2026-11-05`) in the box's zone, each
 * with an optional time (`HH:MM`; empty: the whole day, from the first day's start to the end of
 * the last).
 */
export interface DaysPick {
  fromDay: string;
  toDay: string;
  fromTime: string;
  toTime: string;
}

const two = (value: number) => String(value).padStart(2, '0');

function timeOf(clock: ZoneClock, ms: number): string {
  const p = clock.parts(ms);
  return `${two(p.hour)}:${two(p.minute)}`;
}

/**
 * The instants of a pick, or null when there is none: a day missing, a time the clocks skip that
 * day, or an end not after the start. Whole days are read through the zone, so a day the clocks
 * change is as long as it is.
 */
export function rangeOfDays(pick: DaysPick, zone: string): { from: number; to: number } | null {
  const clock = new ZoneClock(zone);
  const first = clock.dayOfDateValue(pick.fromDay);
  const last = clock.dayOfDateValue(pick.toDay);
  if (first === null || last === null) return null;
  const from = pick.fromTime === '' ? first.fromMs : wallInstant(zone, pick.fromDay, pick.fromTime);
  const to = pick.toTime === '' ? last.toMs : wallInstant(zone, pick.toDay, pick.toTime);
  if (from === null || to === null || to <= from) return null;
  return { from, to };
}

/** A range read back as days: an end at a day's start is the whole day before it, with no time. */
export function daysOfRange(range: { from: number; to: number }, zone: string): DaysPick {
  const clock = new ZoneClock(zone);
  const fromWhole = clock.startOfDay(range.from) === range.from;
  const toWhole = clock.startOfDay(range.to) === range.to && range.to > range.from;
  return {
    fromDay: clock.dateValue(range.from),
    fromTime: fromWhole ? '' : timeOf(clock, range.from),
    toDay: clock.dateValue(toWhole ? range.to - 1 : range.to),
    toTime: toWhole ? '' : timeOf(clock, range.to),
  };
}
