import { getI18n } from 'react-i18next';
import { boxFormat, formatDateWords } from '../../time/boxTime';
import { CELL_KEYS, cellName, type CellKey } from './retentionGrid';
import {
  formatKeptLength,
  limitOf,
  roundedDays,
  type CellNumbers,
  type KeptNumbers,
} from './retentionNumbers';

/*
 * The retention timeline back by dates: a calendar whose right end is
 * today and whose left end is the farthest day any footage reaches, in whole days. Linear while that is 60 days or
 * less; past 60 days the older days are pressed together smoothly (`warp`), so a year still fits and its last day
 * still shows. The ticks are calendar steps in the server's zone (days, weeks on Mondays, the 1st of the month,
 * years), thinned by their labels' anchored extents. A lane per quality is one run of colours: regular footage from
 * today back, then the events kept apart further back. Its words are dates, counted in whole calendar days as the
 * rows round them ("12 of 29 d" reads "from 17 Nov").
 */

const DAY_MS = 86_400_000;
/** Days drawn to scale; past them the scale presses the older days together. */
export const LINEAR_DAYS = 60;

/** A run of one colour in a lane: from `near` days back to `far` days back. */
export interface Run {
  kind: 'regular' | 'events';
  shade: 'now' | 'fits';
  near: number;
  far: number;
}

/** A lane's reach across cameras (the global page): the shortest camera's and the longest's, in days. */
export interface Range {
  min: number;
  max: number;
}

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
export function calendarSpan(
  numbers: CellNumbers,
  _ranges?: { high: Range | null; low: Range | null },
): number {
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

/* ---------- Calendar days in the server's zone ---------- */

interface Day {
  y: number;
  m: number;
  d: number;
}

/** The zone the dates are written in: the server's, as the formatter uses it; the browser's before it is known. */
const zoneNow = (): string | undefined => boxFormat()?.zone;

const partsCache = new Map<string, Intl.DateTimeFormat>();
function partsFormat(zone: string | undefined): Intl.DateTimeFormat {
  const key = zone ?? '';
  let format = partsCache.get(key);
  if (format === undefined) {
    format = new Intl.DateTimeFormat('en-US', {
      ...(zone === undefined ? {} : { timeZone: zone }),
      year: 'numeric',
      month: 'numeric',
      day: 'numeric',
      hour: 'numeric',
      minute: 'numeric',
      second: 'numeric',
      hourCycle: 'h23',
    });
    partsCache.set(key, format);
  }
  return format;
}

/** The wall clock at a moment in the zone, as numbers. */
function wall(ms: number, zone: string | undefined) {
  const parts = partsFormat(zone).formatToParts(ms);
  const part = (type: string) => Number(parts.find((each) => each.type === type)?.value ?? 0);
  return {
    y: part('year'),
    m: part('month'),
    d: part('day'),
    h: part('hour') % 24,
    mi: part('minute'),
    s: part('second'),
  };
}

/** The calendar day a moment falls on in the zone. */
const dayOf = (ms: number, zone: string | undefined): Day => {
  const { y, m, d } = wall(ms, zone);
  return { y, m, d };
};

/** The day `n` calendar days after (before, for a negative `n`) a day: pure calendar arithmetic, no hours. */
function addDays(day: Day, n: number): Day {
  const at = new Date(Date.UTC(day.y, day.m - 1, day.d + n));
  return { y: at.getUTCFullYear(), m: at.getUTCMonth() + 1, d: at.getUTCDate() };
}

/** How far a zone's wall clock is ahead of UTC at a moment, in milliseconds. */
function offsetAt(ms: number, zone: string | undefined): number {
  const { y, m, d, h, mi, s } = wall(ms, zone);
  return Date.UTC(y, m - 1, d, h, mi, s) - Math.floor(ms / 1000) * 1000;
}

/** The moment a day begins in the zone (its midnight), a clock change included. */
function midnight(day: Day, zone: string | undefined): number {
  const guess = Date.UTC(day.y, day.m - 1, day.d);
  const first = guess - offsetAt(guess, zone);
  return guess - offsetAt(first, zone);
}

/** A day as the timeline writes it, in the server's date order: "Nov 22"; with its year when that is not today's. */
function labelOf(day: Day, today: Day, zone: string | undefined): string {
  const noon = midnight(day, zone) + 12 * 3_600_000;
  return formatDateWords(noon, {
    ...(zone === undefined ? {} : { timeZone: zone }),
    ...(day.y === today.y ? { year: false } : {}),
  });
}

/**
 * The date of a reach, as the rows round it: the calendar day whole days back from today, those days rounded as
 * "12 of 29 d" rounds them (`roundedDays`), so a row and its lane never disagree by a day.
 */
export function dateBack(
  days: number,
  today: number,
  zone: string | undefined = zoneNow(),
): string {
  const now = dayOf(today, zone);
  return labelOf(addDays(now, -roundedDays(days)), now, zone);
}

/* ---------- Ticks ---------- */

/** A tick on the calendar axis: how far back it stands, its date, and how its label is anchored. */
export interface Tick {
  daysAgo: number;
  label: string;
  anchor: 'start' | 'middle' | 'end';
}

/** About how wide a date label is drawn, in pixels (the small text, a little room each side). */
export function labelWidth(label: string): number {
  return label.length * 6.6 + 4;
}

/** The least gap between two labels, in pixels. */
const LABEL_GAP_PX = 8;

/**
 * The axis's ticks, today first (right-anchored at the right end) and the far end last (left-anchored at the left).
 * Between them calendar steps in the zone: each day for a short span, each Monday for a few weeks, the 1st of each
 * month past about 60 days, the 1st of January beyond two years. With `width` known, a tick stays only where its
 * label, centred on it, clears the labels already kept by `LABEL_GAP_PX`: a tick too close to today or to the far end
 * is dropped rather than squeezed in.
 */
/** Red stub (round 3): the axis as steps, today's label, the far end's label and the gridlines. */
export interface Axis {
  steps: Tick[];
  today: Tick | null;
  far: Tick | null;
  gridlines: number[];
}
export function calendarTicks(
  span: number,
  width: number | null,
  today: number,
  zone: string | undefined = zoneNow(),
): Axis {
  const ticks = oldTicks(span, width, today, zone);
  return {
    steps: ticks.filter((tick) => tick.anchor === 'middle'),
    today: ticks[0] ?? null,
    far: ticks.at(-1) ?? null,
    gridlines: ticks.map((tick) => tick.daysAgo),
  };
}
/** Red stub (round 3): the range part of a global lane's note. */
export function rangePart(_range: Range | null): string | null {
  return null;
}
function oldTicks(
  span: number,
  width: number | null,
  today: number,
  zone: string | undefined,
): Tick[] {
  const now = dayOf(today, zone);
  const back = (day: Day) => (today - midnight(day, zone)) / DAY_MS;
  const ends: Tick[] = [
    { daysAgo: 0, label: labelOf(now, now, zone), anchor: 'end' },
    { daysAgo: span, label: dateBack(span, today, zone), anchor: 'start' },
  ];
  const step = span <= 14 ? 'day' : span <= LINEAR_DAYS ? 'week' : span <= 730 ? 'month' : 'year';
  const middle: Tick[] = [];
  const add = (day: Day, label: string) => {
    const daysAgo = back(day);
    if (daysAgo > 0 && daysAgo < span) middle.push({ daysAgo, label, anchor: 'middle' });
  };
  if (step === 'year') {
    for (let y = now.y; ; y--) {
      const day = { y, m: 1, d: 1 };
      if (back(day) >= span) break;
      add(day, String(y));
    }
  } else if (step === 'month') {
    for (let i = 0; ; i++) {
      const at = new Date(Date.UTC(now.y, now.m - 1 - i, 1));
      const day = { y: at.getUTCFullYear(), m: at.getUTCMonth() + 1, d: 1 };
      if (back(day) >= span) break;
      if (day.y === now.y && day.m === now.m && now.d === 1) continue;
      add(day, labelOf(day, now, zone));
    }
  } else {
    for (let n = 1; ; n++) {
      const day = addDays(now, -n);
      if (back(day) >= span) break;
      const monday = new Date(Date.UTC(day.y, day.m - 1, day.d)).getUTCDay() === 1;
      if (step === 'day' || monday) add(day, labelOf(day, now, zone));
    }
  }
  // A middle tick that says an end's date again says nothing.
  const fresh = middle.filter((tick) => ends.every((end) => end.label !== tick.label));
  if (width === null || width <= 0) return [ends[0] as Tick, ...fresh, ends[1] as Tick];

  const extent = (tick: Tick): [number, number] => {
    const x = (calendarX(tick.daysAgo, span) / 100) * width;
    const w = labelWidth(tick.label);
    if (tick.anchor === 'end') return [x - w, x];
    if (tick.anchor === 'start') return [x, x + w];
    return [x - w / 2, x + w / 2];
  };
  const kept: [number, number][] = ends.map(extent);
  const clear = ([a, b]: [number, number]) =>
    kept.every(([c, d]) => a >= d + LABEL_GAP_PX || b <= c - LABEL_GAP_PX);
  const shown = fresh.filter((tick) => {
    const span_ = extent(tick);
    if (!clear(span_)) return false;
    kept.push(span_);
    return true;
  });
  return [ends[0] as Tick, ...shown, ends[1] as Tick];
}

/* ---------- Lanes ---------- */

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
    if (limit !== null && limit > start) {
      runs.push({ kind, shade: 'fits', near: start, far: limit });
    }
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

/**
 * One kind's reach in dates: "from 17 Nov, fits back to 16 Nov"; "back to 16 Nov" once it has reached that; "up to
 * 12 h" where a cap binds; "fits back to 16 Nov" with no age known; Fixed days adds "space runs out first".
 */
export function datedReach(numbers: KeptNumbers, today: number): string {
  const t = getI18n().t;
  if (numbers.state === 'notKept') return t('retentionTimeline.dated.notKept');
  if (numbers.state === 'sameAsRegular') return t('retentionTimeline.dated.sameAsRegular');
  const limit = limitOf(numbers);
  const date = (days: number) => dateBack(days, today);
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
  } else if (roundedDays(numbers.now) >= roundedDays(limit)) {
    says = t('retentionTimeline.dated.back', { limit: date(limit) });
  } else {
    says = t('retentionTimeline.dated.span', { now: date(numbers.now), limit: date(limit) });
  }
  return numbers.spaceShort === true ? t('retentionTimeline.spaceShort', { text: says }) : says;
}

/**
 * A lane's muted second line: its reach in dates. A capped regular lane says "last 12 h", with how far its events
 * kept apart reach beyond it ("last 12 h, events back to 20 Nov"); otherwise the farther of its two kinds.
 */
export function laneNote(regular: KeptNumbers, events: KeptNumbers, today: number): string {
  const t = getI18n().t;
  const regularLimit = regular.state === 'notKept' ? null : limitOf(regular);
  const eventLimit = shownEvents(events) ? limitOf(events) : null;
  const further = eventLimit !== null && (regularLimit === null || eventLimit > regularLimit);
  if (regular.state !== 'notKept' && regular.cap !== null) {
    const last = t('retentionTimeline.dated.last', { cap: formatKeptLength(regular.cap) });
    return eventLimit !== null && further
      ? t('retentionTimeline.dated.lastWithEvents', {
          last,
          limit: events.cap !== null ? formatKeptLength(events.cap) : dateBack(eventLimit, today),
        })
      : last;
  }
  if (further) {
    const nows = [regular.state === 'notKept' ? null : regular.now, events.now].filter(
      (days): days is number => days !== null,
    );
    return datedReach(
      { now: nows.length === 0 ? null : Math.max(...nows), fits: events.fits, cap: events.cap },
      today,
    );
  }
  return datedReach(regular, today);
}

/** How far a lane's continuous footage reaches on one camera: its regular footage, or its events under Events only. */
function laneReach(numbers: CellNumbers, quality: 'high' | 'low'): number | null {
  const regular = quality === 'high' ? numbers.regularHigh : numbers.regularLow;
  const events = quality === 'high' ? numbers.eventHigh : numbers.eventLow;
  if (regular.state !== 'notKept') return limitOf(regular);
  return shownEvents(events) ? limitOf(events) : null;
}

/**
 * The global page's lane: the reach across cameras, the shortest camera's (what every
 * camera keeps at least) and the longest's. Null with no camera estimated.
 */
export function laneRange(cameras: readonly CellNumbers[], quality: 'high' | 'low'): Range | null {
  const reaches = cameras
    .map((numbers) => laneReach(numbers, quality))
    .filter((days): days is number => days !== null);
  if (reaches.length === 0) return null;
  return { min: Math.min(...reaches), max: Math.max(...reaches) };
}

/** A range in words: "12 h to 4 d by camera", or "4 d on every camera" when the two are shown alike. */
export function rangeNote(range: Range | null): string {
  const t = getI18n().t;
  if (range === null) return t('retentionTimeline.dated.notEstimated');
  const min = formatKeptLength(range.min);
  const max = formatKeptLength(range.max);
  return min === max
    ? t('retentionTimeline.range.same', { value: max })
    : t('retentionTimeline.range.span', { min, max });
}

/** The timeline's text alternative: every cell's reach in dates; on the global page each lane's range too. */
export function calendarText(
  numbers: CellNumbers,
  today: number,
  ranges?: { high: Range | null; low: Range | null },
): string {
  const t = getI18n().t;
  const cells: string[] = CELL_KEYS.map((key): string =>
    t('retentionTimeline.cell', { cell: cellName(key), says: datedReach(numbers[key], today) }),
  );
  if (ranges !== undefined) {
    cells.push(
      t('retentionTimeline.rangeCell', {
        lane: t('retentionTimeline.lane.high'),
        says: rangeNote(ranges.high),
      }),
      t('retentionTimeline.rangeCell', {
        lane: t('retentionTimeline.lane.low'),
        says: rangeNote(ranges.low),
      }),
    );
  }
  return t('retentionTimeline.label', { cells: cells.join(' ') });
}
