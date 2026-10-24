/*
 * Wall-clock time in one time zone: what the timeline shows and where its days begin. Every
 * function takes the zone by name (Intl's `timeZone`), so nothing depends on the zone the code
 * runs in, and a day with a change of daylight saving time is as long as it really is: 23 or
 * 25 hours, with its hours drawn where they fall.
 */

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
/** Every zone's offset from UTC is a whole number of quarter hours. */
const QUARTER = 15 * MINUTE;

/** The zone this browser shows times in. */
export function browserZone(): string {
  return new Intl.DateTimeFormat().resolvedOptions().timeZone;
}

interface Parts {
  year: number;
  month: number;
  day: number;
  hour: number;
  minute: number;
  second: number;
}

/** The tick spacings the bar uses, in minutes, finest first. */
export const TICK_STEPS = [1, 2, 5, 10, 15, 30, 60, 120, 180, 360, 720, 1440] as const;

function gcd(a: number, b: number): number {
  return b === 0 ? a : gcd(b, a % b);
}

/** How a zone clock writes the clock and the date: the box's settings; absent, a 12-hour clock with the month first. */
export interface ClockLook {
  clockFormat: '24h' | '12h';
  dateFormat: 'dmy' | 'mdy' | 'ymd';
}

export class ZoneClock {
  private readonly partsFormat: Intl.DateTimeFormat;
  private readonly clockFormat: Intl.DateTimeFormat;
  private readonly fullFormat: Intl.DateTimeFormat;
  private readonly fullTimeFormat: Intl.DateTimeFormat;
  private readonly hourFormat: Intl.DateTimeFormat;
  private readonly minuteFormat: Intl.DateTimeFormat;
  private readonly dayFormat: Intl.DateTimeFormat;
  private readonly zoneFormat: Intl.DateTimeFormat;
  private readonly twentyFour: boolean;
  private readonly order: ClockLook['dateFormat'];

  constructor(
    readonly timeZone: string = browserZone(),
    look?: ClockLook | null,
  ) {
    const zone = { timeZone };
    this.twentyFour = look?.clockFormat === '24h';
    this.order = look?.dateFormat ?? 'mdy';
    const cycle = this.twentyFour
      ? { hourCycle: 'h23' as const, hour: '2-digit' as const }
      : { hour: 'numeric' as const };
    this.partsFormat = new Intl.DateTimeFormat('en-US', {
      ...zone,
      hourCycle: 'h23',
      year: 'numeric',
      month: 'numeric',
      day: 'numeric',
      hour: 'numeric',
      minute: 'numeric',
      second: 'numeric',
    });
    this.clockFormat = new Intl.DateTimeFormat('en-US', {
      ...zone,
      ...cycle,
      minute: '2-digit',
      second: '2-digit',
    });
    this.fullFormat = new Intl.DateTimeFormat('en-US', {
      ...zone,
      weekday: 'short',
      month: 'short',
      day: 'numeric',
      year: 'numeric',
      ...cycle,
      minute: '2-digit',
      second: '2-digit',
      timeZoneName: 'short',
    });
    this.fullTimeFormat = new Intl.DateTimeFormat('en-US', {
      ...zone,
      ...cycle,
      minute: '2-digit',
      second: '2-digit',
      timeZoneName: 'short',
    });
    this.hourFormat = new Intl.DateTimeFormat('en-US', { ...zone, ...cycle });
    this.minuteFormat = new Intl.DateTimeFormat('en-US', {
      ...zone,
      ...cycle,
      minute: '2-digit',
    });
    this.dayFormat = new Intl.DateTimeFormat('en-US', {
      ...zone,
      weekday: 'short',
      month: 'short',
      day: 'numeric',
    });
    this.zoneFormat = new Intl.DateTimeFormat('en-US', { ...zone, timeZoneName: 'short' });
    this.tickDayFormat = new Intl.DateTimeFormat('en-US', {
      ...zone,
      month: 'short',
      day: 'numeric',
    });
  }

  /** `Oct 13`: short enough for a tick. */
  private readonly tickDayFormat: Intl.DateTimeFormat;

  /** The value of one field of a formatted moment. */
  private field(format: Intl.DateTimeFormat, ms: number, type: Intl.DateTimeFormatPartTypes) {
    return format.formatToParts(ms).find((part) => part.type === type)?.value ?? '';
  }

  /** A day and a month in the box's order: `13 Oct` or `Oct 13`. */
  private dayMonth(format: Intl.DateTimeFormat, ms: number): string {
    const day = this.field(format, ms, 'day');
    const month = this.field(format, ms, 'month');
    const weekday = this.field(format, ms, 'weekday');
    const lead = weekday ? `${weekday}, ` : '';
    // Year first (ymd) puts the month before the day, as month first does; only day first differs.
    return this.order === 'dmy' ? `${lead}${day} ${month}` : `${lead}${month} ${day}`;
  }

  parts(ms: number): Parts {
    const values: Record<string, number> = {};
    for (const part of this.partsFormat.formatToParts(ms)) {
      if (part.type !== 'literal') values[part.type] = Number(part.value);
    }
    return {
      year: values.year ?? 0,
      month: values.month ?? 1,
      day: values.day ?? 1,
      hour: (values.hour ?? 0) % 24,
      minute: values.minute ?? 0,
      second: values.second ?? 0,
    };
  }

  /** How far the wall clock is ahead of UTC at that instant, in milliseconds. */
  offsetAt(ms: number): number {
    const p = this.parts(ms);
    const wall = Date.UTC(p.year, p.month - 1, p.day, p.hour, p.minute, p.second);
    return wall - Math.floor(ms / 1000) * 1000;
  }

  private sameDate(a: Parts, b: Parts): boolean {
    return a.year === b.year && a.month === b.month && a.day === b.day;
  }

  /** The first instant of the local day that holds `ms`. */
  startOfDay(ms: number): number {
    const day = this.parts(ms);
    const midnight = Date.UTC(day.year, day.month - 1, day.day);
    let at = midnight - this.offsetAt(midnight);
    at = midnight - this.offsetAt(at);
    // Where midnight does not exist (a change of time at midnight) or the guess fell beside it,
    // walk in quarter hours to the first instant of that date.
    for (let step = 0; step < 16 && !this.sameDate(this.parts(at), day); step++) at += QUARTER;
    for (let step = 0; step < 16 && this.sameDate(this.parts(at - QUARTER), day); step++) {
      at -= QUARTER;
    }
    return at;
  }

  /** The local day that holds `ms`, from its first instant up to the next day's. */
  day(ms: number): { fromMs: number; toMs: number } {
    const fromMs = this.startOfDay(ms);
    // No day is longer than 25 hours: half an hour past that is always in the next day.
    return { fromMs, toMs: this.startOfDay(fromMs + 25.5 * HOUR) };
  }

  /** `2026-10-13` for an `<input type="date">`. */
  dateValue(ms: number): string {
    const p = this.parts(ms);
    return `${String(p.year).padStart(4, '0')}-${String(p.month).padStart(2, '0')}-${String(p.day).padStart(2, '0')}`;
  }

  /** The local day an `<input type="date">` names, or null for a value that is no date. */
  dayOfDateValue(value: string): { fromMs: number; toMs: number } | null {
    const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
    if (!match) return null;
    // Noon of that date in UTC is within fourteen hours of noon in every zone: the same date.
    const noon = Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3]), 12);
    if (Number.isNaN(noon)) return null;
    const near = noon - this.offsetAt(noon);
    return this.day(near);
  }

  /**
   * Instants between `fromMs` and `toMs` where the wall clock shows a whole multiple of
   * `stepMinutes` (of the day). Taken from the wall clock, not from UTC: in a zone half an hour
   * off UTC the hours still fall on the hour, and on the day the clocks go back one hour is
   * there twice.
   */
  ticks(fromMs: number, toMs: number, stepMinutes: number): number[] {
    const grid = gcd(stepMinutes, 15) * MINUTE;
    const out: number[] = [];
    let at = Math.ceil(fromMs / grid) * grid;
    for (let count = 0; at <= toMs && count < 10_000; count++, at += grid) {
      const p = this.parts(at);
      if (p.second === 0 && (p.hour * 60 + p.minute) % stepMinutes === 0) out.push(at);
    }
    return out;
  }

  /** `9:00:05 AM`. */
  clock(ms: number): string {
    return this.clockFormat.format(ms);
  }

  /** `9:00 AM`: a moment to the minute, for a button's label. */
  minute(ms: number): string {
    return this.minuteFormat.format(ms);
  }

  /** `Tue, Oct 13, 2026, 9:00:05 AM EDT`: what a moment is, told apart from the same clock time an hour later on the day the clocks go back. */
  full(ms: number): string {
    if (this.order === 'mdy') return this.fullFormat.format(ms);
    const weekday = this.field(this.fullFormat, ms, 'weekday');
    const month = this.field(this.fullFormat, ms, 'month');
    const day = this.field(this.fullFormat, ms, 'day');
    const year = this.field(this.fullFormat, ms, 'year');
    const date = this.order === 'dmy' ? `${day} ${month} ${year}` : `${year} ${month} ${day}`;
    return `${weekday}, ${date}, ${this.fullTimeFormat.format(ms)}`;
  }

  /** `EDT`, or `GMT+3` where the zone has no short name in English. */
  zoneName(ms: number): string {
    return (
      this.zoneFormat.formatToParts(ms).find((part) => part.type === 'timeZoneName')?.value ?? ''
    );
  }

  /** A tick's label: the date at midnight (`Oct 13`), `9 AM` on the hour, `9:30 AM` between. */
  tickLabel(ms: number, stepMinutes: number): string {
    const p = this.parts(ms);
    if (stepMinutes >= 1440 || (p.hour === 0 && p.minute === 0 && stepMinutes >= 60)) {
      return this.dayMonth(this.tickDayFormat, ms);
    }
    // On the 24-hour clock an hour reads 09:00, not a bare 09.
    return p.minute === 0 && !this.twentyFour
      ? this.hourFormat.format(ms)
      : this.minuteFormat.format(ms);
  }

  /** `Tue, Oct 13`. */
  date(ms: number): string {
    return this.dayMonth(this.dayFormat, ms);
  }
}

/** The finest tick step that leaves at least `minPixels` between two ticks on a bar of `width` pixels. */
export function tickStep(spanMs: number, width: number, minPixels = 64): number {
  const perMinute = width / Math.max(1, spanMs / MINUTE);
  return TICK_STEPS.find((step) => step * perMinute >= minPixels) ?? 1440;
}
