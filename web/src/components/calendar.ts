/*
 * Calendar dates for the date picker. A date is the text `2026-10-13`: a day on the calendar,
 * with no time and no zone, so the arithmetic here is done in UTC and never meets daylight
 * saving time. Which instant a date is in a camera's zone is the owner's business.
 */

export interface CalendarDate {
  year: number;
  /** 1 to 12. */
  month: number;
  day: number;
}

export function parseDate(value: string): CalendarDate {
  const [year = 1970, month = 1, day = 1] = value.split('-').map(Number);
  return { year, month, day };
}

export function formatDate({ year, month, day }: CalendarDate): string {
  return `${String(year).padStart(4, '0')}-${String(month).padStart(2, '0')}-${String(day).padStart(2, '0')}`;
}

function fromUtc(ms: number): string {
  const d = new Date(ms);
  return formatDate({ year: d.getUTCFullYear(), month: d.getUTCMonth() + 1, day: d.getUTCDate() });
}

function toUtc(value: string): number {
  const { year, month, day } = parseDate(value);
  return Date.UTC(year, month - 1, day);
}

export function addDays(value: string, days: number): string {
  return fromUtc(toUtc(value) + days * 86_400_000);
}

export function daysInMonth(year: number, month: number): number {
  return new Date(Date.UTC(year, month, 0)).getUTCDate();
}

/** The date `months` months on: the day is kept, or cut to the last day of a shorter month. */
export function addMonths(value: string, months: number): string {
  const { year, month, day } = parseDate(value);
  const index = year * 12 + (month - 1) + months;
  const nextYear = Math.floor(index / 12);
  const nextMonth = (index % 12) + 1;
  return formatDate({
    year: nextYear,
    month: nextMonth,
    day: Math.min(day, daysInMonth(nextYear, nextMonth)),
  });
}

/** 0 for Sunday to 6 for Saturday. */
export function weekdayOf(value: string): number {
  return new Date(toUtc(value)).getUTCDay();
}

/** Dates sort as text. */
export function compareDates(a: string, b: string): number {
  return a < b ? -1 : a > b ? 1 : 0;
}

interface WeekInfoLocale extends Intl.Locale {
  getWeekInfo?: () => { firstDay: number };
  weekInfo?: { firstDay: number };
}

/** Where a week starts on Sunday, for an engine that does not tell. */
const SUNDAY_FIRST = new Set(['US', 'CA', 'MX', 'JP', 'BR', 'IL', 'IN', 'KR', 'PH', 'ZA', 'AU']);

/** The weekday a week starts on in a locale, 0 for Sunday to 6 for Saturday. */
export function firstDayOfWeek(locale: string): number {
  try {
    const tag = new Intl.Locale(locale) as WeekInfoLocale;
    const info = tag.getWeekInfo?.() ?? tag.weekInfo;
    // Intl counts 1 for Monday to 7 for Sunday.
    if (info) return info.firstDay % 7;
    const region = tag.maximize().region;
    return region !== undefined && SUNDAY_FIRST.has(region) ? 0 : 1;
  } catch {
    return 0;
  }
}

export interface GridDay {
  value: string;
  /** Whether the day is in the month the grid is for. */
  inMonth: boolean;
}

/** Six weeks of days that hold a month, from the first day of the week the month starts in. */
export function monthGrid(year: number, month: number, firstDay: number): GridDay[] {
  const first = formatDate({ year, month, day: 1 });
  const lead = (weekdayOf(first) - firstDay + 7) % 7;
  const out: GridDay[] = [];
  for (let index = 0; index < 42; index++) {
    const value = addDays(first, index - lead);
    const parsed = parseDate(value);
    out.push({ value, inMonth: parsed.year === year && parsed.month === month });
  }
  return out;
}
