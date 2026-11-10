import { boxFormat } from '../../time/boxTime';
import { ZoneClock, browserZone } from '../zoneClock';

/**
 * The zone the Events page tells its days in: the box's (`time.zone`), so a day is the box's day
 * whatever the browser's zone; the browser's only until the box has said its own. A component
 * reads it through `useBoxFormat()?.zone` so that it follows a change.
 */
export function searchZone(): string {
  return boxFormat()?.zone ?? browserZone();
}

const DAY_MS = 86_400_000;

/**
 * The instant at which the wall clock of `zone` shows `day` (`YYYY-MM-DD`) and `time` (`HH:MM`),
 * or null when the clock never shows it (the hour a change to summer time skips) or the values
 * are no day and time. Where it shows it twice (the hour a change back repeats) it is the first,
 * or the second with `pass` 'second' (where a window of the hours closes, as the box reads it).
 * Read through the zone's own offsets, so a day of 23 or 25 hours is as long as it is.
 */
export function wallInstant(
  zone: string,
  day: string,
  time: string,
  pass: 'first' | 'second' = 'first',
): number | null {
  const date = /^(\d{4})-(\d{2})-(\d{2})$/.exec(day);
  const clock = /^(\d{2}):(\d{2})$/.exec(time);
  if (!date || !clock) return null;
  const [year, month, dayOfMonth] = [Number(date[1]), Number(date[2]), Number(date[3])];
  const [hour, minute] = [Number(clock[1]), Number(clock[2])];
  const wall = Date.UTC(year, month - 1, dayOfMonth, hour, minute);
  if (Number.isNaN(wall)) return null;
  const zoneClock = new ZoneClock(zone);
  // The offset a day before and a day after bracket a change of time within the day.
  const guesses = new Set([
    wall - zoneClock.offsetAt(wall - DAY_MS),
    wall - zoneClock.offsetAt(wall + DAY_MS),
  ]);
  const shows = (ms: number) => {
    const p = zoneClock.parts(ms);
    return (
      p.year === year &&
      p.month === month &&
      p.day === dayOfMonth &&
      p.hour === hour &&
      p.minute === minute
    );
  };
  const valid = [...guesses].filter(shows).sort((a, b) => a - b);
  return (pass === 'first' ? valid[0] : valid.at(-1)) ?? null;
}
