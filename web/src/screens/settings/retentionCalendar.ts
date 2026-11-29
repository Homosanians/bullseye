import { getI18n } from 'react-i18next';
import { formatDateWords } from '../../time/boxTime';
import { CELL_KEYS, cellName, type CellKey } from './retentionGrid';
import { formatKeptLength, type CellNumbers, type KeptNumbers } from './retentionNumbers';

/*
 * The retention timeline back by dates: a calendar whose right end is
 * today and whose left end is the farthest day any footage reaches, in whole days. Linear while that is 60 days or
 * less; past 60 days the older days are pressed together smoothly (`warp`), so a year still fits and its last day
 * still shows. A lane per quality is one run of colours: regular footage from today back, then the events kept apart
 * further back; solid as far as footage is kept now, light as far as more fits; a mark where a cap binds; under Fixed
 * days a dashed mark at the days the space does not reach. Its words are dates: "from 17 Nov, fits back to 16 Nov".
 */

const DAY_MS = 86_400_000;
/** Days drawn to scale; past them the scale presses the older days together. */
const LINEAR_DAYS = 60;

/** A run of one colour in a lane: from `near` days back to `far` days back. */
export interface Run {
  kind: 'regular' | 'events';
  shade: 'now' | 'fits';
  near: number;
  far: number;
}

const limitOf = (numbers: KeptNumbers) => numbers.cap ?? numbers.fits;
const shownEvents = (events: KeptNumbers) =>
  events.state !== 'sameAsRegular' && events.state !== 'notKept';

/** Days back on the drawn scale: as they are to 60, then pressed smoothly (the slope is 1 at 60 and falls). */
export function warp(days: number): number {
  if (days <= LINEAR_DAYS) return days;
  return LINEAR_DAYS + LINEAR_DAYS * Math.log1p((days - LINEAR_DAYS) / LINEAR_DAYS);
}

/** Where a day `daysAgo` back sits, in percent from the left: today at 100, the span's far end at 0. */
export function calendarX(daysAgo: number, span: number): number {
  const whole = warp(span);
  if (whole <= 0) return 100;
  const clamped = Math.min(Math.max(0, daysAgo), span);
  return 100 - (warp(clamped) / whole) * 100;
}

/** The span in whole days: the farthest any lane reaches (what fits, a cap, a Fixed-days target), a day at least. */
export function calendarSpan(numbers: CellNumbers): number {
  const reach = (each: KeptNumbers) => {
    const limit = limitOf(each);
    return [limit ?? each.now, each.target ?? null].filter((days): days is number => days !== null);
  };
  const days = CELL_KEYS.flatMap((key: CellKey) => {
    const each = numbers[key];
    if (each.state === 'notKept' || each.state === 'sameAsRegular') return [];
    return reach(each);
  });
  return Math.max(1, Math.ceil(Math.max(0, ...days) - 1e-9));
}

/** The days a tick may stand at, back from today. */
const TICK_DAYS = [
  0, 1, 2, 3, 5, 7, 10, 14, 21, 30, 45, 60, 90, 120, 180, 270, 365, 545, 730, 1095, 1460, 1825,
  2555, 3650,
];
/** The least room between two date labels' centres, in pixels ("22 Nov" beside "15 Nov"). */
const TICK_ROOM_PX = 56;

/**
 * The ticks an axis `width` pixels wide has room for: today and the far end always; between them each tick at least
 * `TICK_ROOM_PX` from the one kept before it and from the end. With no width known (a test's DOM), every tick.
 */
export function calendarTicks(span: number, width: number | null): number[] {
  const ticks = [...TICK_DAYS.filter((day) => day < span), span];
  if (width === null || width <= 0) return ticks;
  const at = (day: number) => (calendarX(day, span) / 100) * width;
  const kept: number[] = [];
  for (const tick of ticks) {
    const last = kept.at(-1);
    if (tick === span) {
      while (kept.length > 1 && at(kept.at(-1) ?? 0) - at(span) < TICK_ROOM_PX) kept.pop();
      kept.push(tick);
    } else if (last === undefined || at(last) - at(tick) >= TICK_ROOM_PX) {
      kept.push(tick);
    }
  }
  return kept;
}

/** A day back from today as a date, in the box's order: "22 Nov"; with its year when that is not this year's. */
export function tickDate(daysAgo: number, today: number): string {
  const at = today - daysAgo * DAY_MS;
  const sameYear = new Date(at).getUTCFullYear() === new Date(today).getUTCFullYear();
  return sameYear ? formatDateWords(at, { year: false }) : formatDateWords(at);
}

/** A lane's runs, near to far: regular footage from today, then the events kept apart beyond it. */
export function laneSegments(regular: KeptNumbers, events: KeptNumbers): Run[] {
  const runs: Run[] = [];
  let reach = 0;
  const add = (kind: Run['kind'], numbers: KeptNumbers, from: number) => {
    const limit = limitOf(numbers);
    const now =
      numbers.now === null ? null : limit === null ? numbers.now : Math.min(numbers.now, limit);
    if (now !== null && now > from) runs.push({ kind, shade: 'now', near: from, far: now });
    const start = Math.max(from, now ?? 0);
    if (limit !== null && limit > start)
      runs.push({ kind, shade: 'fits', near: start, far: limit });
    return Math.max(from, limit ?? 0, now ?? 0);
  };
  if (regular.state !== 'notKept') reach = add('regular', regular, 0);
  if (shownEvents(events)) add('events', events, reach);
  return runs;
}

/** The caps that bind in a lane and its unmet Fixed-days target, each in days back. */
export function laneMarks(
  regular: KeptNumbers,
  events: KeptNumbers,
): { caps: { kind: Run['kind']; at: number }[]; target: number | null } {
  const caps: { kind: Run['kind']; at: number }[] = [];
  const reach = regular.state === 'notKept' ? 0 : (limitOf(regular) ?? 0);
  if (regular.state !== 'notKept' && regular.cap !== null) {
    caps.push({ kind: 'regular', at: regular.cap });
  }
  if (shownEvents(events) && events.cap !== null && events.cap > reach) {
    caps.push({ kind: 'events', at: events.cap });
  }
  return { caps, target: regular.state === 'notKept' ? null : (regular.target ?? null) };
}

/** The numbers a whole lane says: its regular footage, or the events beyond it when they reach further. */
function laneNumbers(regular: KeptNumbers, events: KeptNumbers): KeptNumbers {
  const reach = regular.state === 'notKept' ? null : limitOf(regular);
  if (shownEvents(events)) {
    const far = limitOf(events);
    if (reach === null || (far !== null && far > reach)) {
      const nows = [regular.state === 'notKept' ? null : regular.now, events.now].filter(
        (days): days is number => days !== null,
      );
      return {
        now: nows.length === 0 ? null : Math.max(...nows),
        fits: events.fits,
        cap: events.cap,
      };
    }
  }
  return regular;
}

/**
 * One kind's reach in dates: "from 17 Nov, fits back to 16 Nov"; "back to 16 Nov, full" at the limit; "up to 12 h"
 * where a cap binds; "fits back to 16 Nov" with no age known; Fixed days adds "space runs out first".
 */
export function datedReach(numbers: KeptNumbers, today: number): string {
  const t = getI18n().t;
  if (numbers.state === 'notKept') return t('retentionTimeline.dated.notKept');
  if (numbers.state === 'sameAsRegular') return t('retentionTimeline.dated.sameAsRegular');
  const limit = limitOf(numbers);
  const date = (days: number) => tickDate(days, today);
  let says: string;
  if (limit === null) {
    says =
      numbers.now === null
        ? t('retentionTimeline.dated.notEstimated')
        : t('retentionTimeline.dated.from', { now: date(numbers.now) });
  } else if (numbers.cap !== null) {
    says = t('retentionTimeline.dated.upTo', { cap: formatKeptLength(numbers.cap) });
  } else if (numbers.now === null) {
    says = t('retentionTimeline.dated.fitsBack', { limit: date(limit) });
  } else if (numbers.now >= limit || date(numbers.now) === date(limit)) {
    says = t('retentionTimeline.dated.full', { limit: date(limit) });
  } else {
    says = t('retentionTimeline.dated.span', { now: date(numbers.now), limit: date(limit) });
  }
  return numbers.spaceShort === true ? t('retentionTimeline.spaceShort', { text: says }) : says;
}

/** A lane's muted second line: its reach in dates. */
export function laneNote(regular: KeptNumbers, events: KeptNumbers, today: number): string {
  return datedReach(laneNumbers(regular, events), today);
}

/** The timeline's text alternative: every cell's reach in dates. */
export function calendarText(numbers: CellNumbers, today: number): string {
  const t = getI18n().t;
  const cells = CELL_KEYS.map((key) =>
    t('retentionTimeline.cell', { cell: cellName(key), says: datedReach(numbers[key], today) }),
  ).join(' ');
  return t('retentionTimeline.label', { cells });
}
