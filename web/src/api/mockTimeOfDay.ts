/*
 * The mock's reading of `timeOfDayFrom` and `timeOfDayTo` ("every day from 20:00 to 02:30"), for
 * the search and the feed. The box reads it in .NET; the mock walks the event's minutes on the
 * zone's wall clock, which a demo's short events make cheap, and which keeps daylight saving days
 * as the wall clock has them.
 */

const HH_MM = /^([01]\d|2[0-3]):[0-5]\d$/;
const MINUTE_MS = 60_000;
/** No day is longer than 25 hours: an event this long always meets the window. */
const LONGER_THAN_ANY_DAY_MS = 26 * 3_600_000;

export interface MockTimeOfDay {
  from: number;
  to: number;
}

const minutesOf = (time: string) => Number(time.slice(0, 2)) * 60 + Number(time.slice(3));

/** The window a query asks, null for none, or 'invalid' (one without the other, no time, the same twice). */
export function mockTimeOfDayOf(query: URLSearchParams): MockTimeOfDay | null | 'invalid' {
  const from = query.get('timeOfDayFrom');
  const to = query.get('timeOfDayTo');
  if (from === null && to === null) return null;
  if (from === null || to === null || !HH_MM.test(from) || !HH_MM.test(to) || from === to) {
    return 'invalid';
  }
  return { from: minutesOf(from), to: minutesOf(to) };
}

/** Whether an event overlaps the window on some day, in `zone`. */
export function mockOverlapsTimeOfDay(
  startMs: number,
  endMs: number,
  window: MockTimeOfDay,
  zone: string,
): boolean {
  const end = Math.max(startMs, endMs);
  if (end - startMs >= LONGER_THAN_ANY_DAY_MS) return true;
  const format = new Intl.DateTimeFormat('en-GB', {
    timeZone: zone,
    hour: '2-digit',
    minute: '2-digit',
    hourCycle: 'h23',
  });
  const inside = (minute: number) =>
    window.from < window.to
      ? minute >= window.from && minute < window.to
      : minute >= window.from || minute < window.to;
  for (let at = startMs; ; at = Math.min(at + MINUTE_MS, end)) {
    const parts = format.formatToParts(at);
    const hour = Number(parts.find((part) => part.type === 'hour')?.value ?? 0);
    const minute = Number(parts.find((part) => part.type === 'minute')?.value ?? 0);
    if (inside(hour * 60 + minute)) return true;
    if (at >= end) return false;
  }
}
