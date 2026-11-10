import { ZoneClock } from '../zoneClock';
import { wallInstant } from './searchZone';

/**
 * "Every day from 20:00 to 02:30": a window of the box's wall clock, repeated each day (`HH:MM`,
 * the API's `timeOfDayFrom` and `timeOfDayTo`). A `to` before the `from` crosses midnight.
 */
export interface TimeOfDay {
  from: string;
  to: string;
}

const HH_MM = /^([01]\d|2[0-3]):[0-5]\d$/;
const DAY_MS = 86_400_000;
const MINUTE_MS = 60_000;
/** No day is longer than 25 hours: an event this long always overlaps some day's window. */
const LONGER_THAN_ANY_DAY_MS = 26 * 3_600_000;
/** The longest gap the clocks skip, in minutes. */
const LONGEST_GAP_MINUTES = 120;

/** A window from two `HH:MM` times, or null: one missing, one that is no time, or the same twice. */
export function timeOfDayOf(from: string | null, to: string | null): TimeOfDay | null {
  if (from === null || to === null || !HH_MM.test(from) || !HH_MM.test(to) || from === to) {
    return null;
  }
  return { from, to };
}

/**
 * The instant the wall clock shows `time` on `day`; a time the clocks skip is where they land, and a
 * time they show twice is its first pass, or its second where a window closes (`pass`), as the box
 * reads it (`TimeOfDayWindow`): on the day the clocks go back, the window holds both passes.
 */
function wallOrLanding(
  zone: string,
  day: string,
  time: string,
  pass: 'first' | 'second' = 'first',
): number | null {
  const exact = wallInstant(zone, day, time, pass);
  if (exact !== null) return exact;
  const [hour = 0, minute = 0] = time.split(':').map(Number);
  for (let step = 1; step <= LONGEST_GAP_MINUTES; step++) {
    const total = hour * 60 + minute + step;
    if (total >= 24 * 60) return null;
    const later = `${String(Math.floor(total / 60)).padStart(2, '0')}:${String(total % 60).padStart(2, '0')}`;
    const landed = wallInstant(zone, day, later);
    if (landed !== null) return landed;
  }
  return null;
}

/**
 * Whether an event from `startMs` to `endMs` overlaps the window on some day in `zone`: it started
 * before a window closed and ended at or after it opened, as the server reads it.
 */
export function overlapsTimeOfDay(
  startMs: number,
  endMs: number,
  window: TimeOfDay,
  zone: string,
): boolean {
  const end = Math.max(startMs, endMs);
  if (end - startMs >= LONGER_THAN_ANY_DAY_MS) return true;
  const clock = new ZoneClock(zone);
  const crosses = window.to < window.from;
  // The window of the day before the start may still be open; the last day is the end's.
  for (let day = clock.day(clock.startOfDay(startMs) - DAY_MS / 2); day.fromMs <= end;) {
    const date = clock.dateValue(day.fromMs);
    const next = clock.dateValue(day.toMs);
    const opens = wallOrLanding(zone, date, window.from);
    const closes = wallOrLanding(zone, crosses ? next : date, window.to, 'second');
    if (opens !== null && closes !== null && startMs < closes && end >= opens) return true;
    day = clock.day(day.toMs + MINUTE_MS);
  }
  return false;
}

/**
 * The range a search asks the box for days with hours: "5 to 10
 * Nov, every day 20:00 to 02:30" is the evenings of the 5th to the 10th into the next mornings, from
 * the 5th at 20:00 to the 11th at 02:30. A range of whole days is anchored to the window; a range
 * with a time of its own, and a quick range, are asked as they are.
 */
export function anchoredRange(
  range: { from: number; to: number },
  window: TimeOfDay,
  zone: string,
): { from: number; to: number } {
  const clock = new ZoneClock(zone);
  const wholeDays =
    clock.startOfDay(range.from) === range.from && clock.startOfDay(range.to) === range.to;
  if (!wholeDays || range.to <= range.from) return range;
  const firstDay = clock.dateValue(range.from);
  const lastDay = clock.dateValue(range.to - 1);
  const closingDay = window.to < window.from ? clock.dateValue(range.to) : lastDay;
  const from = wallOrLanding(zone, firstDay, window.from);
  const to = wallOrLanding(zone, closingDay, window.to, 'second');
  return from === null || to === null || to <= from ? range : { from, to };
}
