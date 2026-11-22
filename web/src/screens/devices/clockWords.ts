/**
 * A camera clock's offset in plain words, said the same way as the server's alerts
 * (`ClockWords.cs`): seconds under 2 minutes, then whole minutes under 2 hours, hours under 2
 * days, and days. More than a year out is no drift: the clock was never set (a camera with no
 * clock battery restarts at 1970), and the date the camera reads is said instead, in UTC.
 */

/** Beyond this, the camera's clock is taken as not set rather than off. */
export const NOT_SET_BEYOND_MS = 365 * 86_400_000;

/** What to do about a camera whose clock resets; the server says the same (`ClockProblems.ClockResetsHint`). */
export const CLOCK_RESETS_HINT =
  "If this camera loses its time when it restarts, set an NTP server in the camera's own web page, or use Keep cameras on time in the server's Time settings.";

const MONTHS = [
  'January',
  'February',
  'March',
  'April',
  'May',
  'June',
  'July',
  'August',
  'September',
  'October',
  'November',
  'December',
];

export function clockIsNotSet(offsetMs: number): boolean {
  return Math.abs(offsetMs) > NOT_SET_BEYOND_MS;
}

/** The size of the offset, without its sign: "12 seconds", "3 minutes", "5 hours", "2 days". */
export function clockAmount(offsetMs: number): string {
  const seconds = Math.round(Math.abs(offsetMs) / 1000);
  const [count, unit] =
    seconds < 120
      ? [seconds, 'second']
      : seconds < 2 * 3600
        ? [Math.floor(seconds / 60), 'minute']
        : seconds < 48 * 3600
          ? [Math.floor(seconds / 3600), 'hour']
          : [Math.floor(seconds / 86400), 'day'];
  return `${count} ${unit}${count === 1 ? '' : 's'}`;
}

/** "not set (it reads 1 January 1970)", from the camera's time when measured; "not set" when unknown. */
export function clockNotSet(offsetMs: number, measuredAt: string | null): string {
  if (measuredAt === null) return 'not set';
  const reads = new Date(Date.parse(measuredAt) + offsetMs);
  if (Number.isNaN(reads.getTime())) return 'not set';
  return `not set (it reads ${reads.getUTCDate()} ${MONTHS[reads.getUTCMonth()]} ${reads.getUTCFullYear()})`;
}
