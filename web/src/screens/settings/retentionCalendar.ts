import { getI18n } from 'react-i18next';
import { boxFormat, formatDateWords } from '../../time/boxTime';
import { CELL_KEYS, cellName, type CellKey } from './retentionGrid';
import {
  formatKept,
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

/** Event footage kept apart, of a stream the camera records. */
const shownEvents = (events: KeptNumbers) =>
  events.state !== 'sameAsRegular' && events.state !== 'notKept' && events.state !== 'noStream';
/** Regular footage kept, of a stream the camera records. */
const shownRegular = (regular: KeptNumbers) =>
  regular.state !== 'notKept' && regular.state !== 'noStream';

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

/**
 * The span in days: exactly the farthest anything reaches (what fits, a cap, a Fixed-days target, the longest camera of
 * a range), so the farthest bar starts at the axis's left edge. A day when nothing is known yet.
 */
export function calendarSpan(
  numbers: CellNumbers,
  ranges?: { high: Range | null; low: Range | null },
): number {
  const reach = (each: KeptNumbers) => {
    const limit = limitOf(each);
    return [limit ?? each.now, each.target ?? null].filter((days): days is number => days !== null);
  };
  const days = CELL_KEYS.flatMap((key: CellKey) => {
    const each = numbers[key];
    if (each.state !== undefined) return [];
    return reach(each);
  });
  if (ranges !== undefined) {
    for (const range of [ranges.high, ranges.low]) if (range !== null) days.push(range.max);
  }
  const longest = Math.max(0, ...days);
  return longest > 0 ? longest : 1;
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
  /** A step whose label gives way to today's: its gridline stays, its label is not drawn. */
  quiet?: boolean;
}

/**
 * The axis: its calendar steps (every one of the size chosen, each with its gridline and label), today's label at the
 * right end and the far end's at the left, each dropped where it would touch a step (the step wins), and the gridlines
 * (today's edge, every step, the far end's, which always stays).
 */
export interface Axis {
  steps: Tick[];
  today: Tick | null;
  far: Tick | null;
  gridlines: number[];
}

/** About how wide a date label is drawn, in pixels (the small text, a little room each side). */
export function labelWidth(label: string): number {
  return label.length * 6.6 + 4;
}

/** The least gap between two labels, in pixels. */
const LABEL_GAP_PX = 8;

type Step = 'day' | 'week' | 'month' | 'quarter' | 'half' | 'year';
const LINEAR_STEPS: readonly Step[] = ['day', 'week', 'month', 'quarter', 'half', 'year'];
/** Where the days are pressed together, never a step finer than a month. */
const COMPRESSED_STEPS: readonly Step[] = ['month', 'quarter', 'half', 'year'];

const isStep = (step: Step, day: Day): boolean => {
  if (step === 'day') return true;
  if (step === 'week') return new Date(Date.UTC(day.y, day.m - 1, day.d)).getUTCDay() === 1;
  if (day.d !== 1) return false;
  if (step === 'month') return true;
  if (step === 'quarter') return day.m % 3 === 1;
  if (step === 'half') return day.m === 1 || day.m === 7;
  return day.m === 1;
};

/**
 * The axis for a span `width` pixels wide (null: a test's DOM, where the step sizes are chosen by the span alone). In
 * the linear part (to 60 days) the finest step of day, week (Mondays), month, quarter, half-year or year whose labels
 * do not touch; in the pressed part beyond, the finest of month or coarser that does not touch them or crowd closer
 * than the linear part's. The year is written once, where it changes; a year step is its year. Today's and the far
 * end's labels give way to a step they would touch.
 */
export function calendarTicks(
  span: number,
  width: number | null,
  today: number,
  zone: string | undefined = zoneNow(),
): Axis {
  const now = dayOf(today, zone);
  const back = (day: Day) => (today - midnight(day, zone)) / DAY_MS;
  // Every calendar day back to the span, near to far, with how far back it begins.
  const days: { day: Day; daysAgo: number }[] = [];
  for (let n = 1; n <= Math.ceil(span) + 1; n++) {
    const day = addDays(now, -n);
    const daysAgo = back(day);
    if (daysAgo >= span) break;
    if (daysAgo > 0) days.push({ day, daysAgo });
  }
  const pick = (step: Step, from: number, to: number) =>
    days.filter((each) => each.daysAgo > from && each.daysAgo <= to && isStep(step, each.day));
  // Labels: the year once where it changes (near to far), a year step its year alone.
  const label = (ticks: { day: Day; daysAgo: number }[], step: (daysAgo: number) => Step) => {
    let year = now.y;
    return ticks.map(({ day, daysAgo }): Tick => {
      const words =
        step(daysAgo) === 'year'
          ? String(day.y)
          : day.y === year
            ? labelOf(day, { ...day }, zone)
            : labelOf(day, now, zone);
      year = day.y;
      return { daysAgo, label: words, anchor: 'middle' };
    });
  };
  const extentOf = (tick: Tick, px: number): [number, number] => {
    const x = (calendarX(tick.daysAgo, span) / 100) * px;
    const w = labelWidth(tick.label);
    if (tick.anchor === 'end') return [x - w, x];
    if (tick.anchor === 'start') return [x, x + w];
    return [x - w / 2, x + w / 2];
  };
  const touches = (a: [number, number], b: [number, number]) =>
    a[0] < b[1] + LABEL_GAP_PX && b[0] < a[1] + LABEL_GAP_PX;
  const placeOf = (tick: Tick, px: number) => (calendarX(tick.daysAgo, span) / 100) * px;
  const minGap = (ticks: Tick[], px: number) =>
    ticks.length < 2
      ? Number.POSITIVE_INFINITY
      : Math.min(
          ...ticks.slice(1).map((tick, i) => placeOf(ticks[i] as Tick, px) - placeOf(tick, px)),
        );

  const linearTo = Math.min(span, LINEAR_DAYS);
  let linearStep: Step;
  let olderStep: Step | null = span > LINEAR_DAYS ? 'month' : null;
  if (width === null || width <= 0) {
    linearStep = span <= 14 ? 'day' : span <= LINEAR_DAYS ? 'week' : 'month';
    if (span > 730) olderStep = 'year';
  } else {
    const fits = (ticks: Tick[], kept: [number, number][]) => {
      const spans = ticks.map((tick) => extentOf(tick, width));
      return spans.every(
        (each, i) =>
          kept.every((other) => !touches(each, other)) &&
          spans.slice(0, i).every((other) => !touches(each, other)),
      );
    };
    linearStep =
      LINEAR_STEPS.find((step) =>
        fits(
          label(pick(step, 0, linearTo), () => step),
          [],
        ),
      ) ?? 'year';
    if (olderStep !== null) {
      const linear = label(pick(linearStep, 0, linearTo), () => linearStep);
      const kept = linear.map((tick) => extentOf(tick, width));
      const gap = minGap(linear, width);
      olderStep =
        COMPRESSED_STEPS.find((step) => {
          const older = label(
            [...pick(linearStep, 0, linearTo), ...pick(step, LINEAR_DAYS, span)],
            (daysAgo) => (daysAgo > LINEAR_DAYS ? step : linearStep),
          ).filter((tick) => tick.daysAgo > LINEAR_DAYS);
          return fits(older, kept) && minGap(older, width) >= gap - 1;
        }) ?? 'year';
    }
  }
  const chosen = [
    ...pick(linearStep, 0, linearTo),
    ...(olderStep === null ? [] : pick(olderStep, LINEAR_DAYS, span)),
  ];
  const steps = label(chosen, (daysAgo) =>
    daysAgo > LINEAR_DAYS && olderStep !== null ? olderStep : linearStep,
  );

  const lastYear = chosen.at(-1)?.day.y ?? now.y;
  const farDay = addDays(now, -roundedDays(span));
  let todayTick: Tick | null = { daysAgo: 0, label: labelOf(now, now, zone), anchor: 'end' };
  let farTick: Tick | null = {
    daysAgo: span,
    label: labelOf(farDay, { ...now, y: lastYear }, zone),
    anchor: 'start',
  };
  if (steps.some((tick) => tick.label === farTick?.label)) farTick = null;
  if (width !== null && width > 0) {
    const stepSpans = steps.map((tick) => extentOf(tick, width));
    if (stepSpans.some((each) => todayTick !== null && touches(each, extentOf(todayTick, width)))) {
      todayTick = null;
    }
    const others = todayTick === null ? stepSpans : [...stepSpans, extentOf(todayTick, width)];
    if (
      farTick !== null &&
      others.some((each) => farTick !== null && touches(each, extentOf(farTick, width)))
    ) {
      farTick = null;
    }
  }
  return {
    steps,
    today: todayTick,
    far: farTick,
    gridlines: [0, ...steps.map((tick) => tick.daysAgo), span],
  };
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
  if (shownRegular(regular)) reach = add('regular', regular, 0);
  if (shownEvents(events)) add('events', events, reach);
  return runs;
}

/** The caps that bind in a lane and its unmet Fixed-days target, each in days back. */
export function laneMarks(
  regular: KeptNumbers,
  events: KeptNumbers,
): { caps: { kind: Run['kind']; at: number }[]; target: number | null } {
  const caps: { kind: Run['kind']; at: number }[] = [];
  const reach = shownRegular(regular) ? (limitOf(regular) ?? 0) : 0;
  if (shownRegular(regular) && regular.cap !== null) {
    caps.push({ kind: 'regular', at: regular.cap });
  }
  if (shownEvents(events) && events.cap !== null && events.cap > reach) {
    caps.push({ kind: 'events', at: events.cap });
  }
  return { caps, target: shownRegular(regular) ? (regular.target ?? null) : null };
}

/**
 * One kind's reach in dates: "from 17 Nov, fits back to 16 Nov"; "back to 16 Nov" once it has reached that; "up to
 * 12 h" where a cap binds; "fits back to 16 Nov" with no age known; Fixed days adds "space runs out first".
 */
export function datedReach(numbers: KeptNumbers, today: number): string {
  const t = getI18n().t;
  if (numbers.state === 'notKept') return t('retentionTimeline.dated.notKept');
  if (numbers.state === 'sameAsRegular') return t('retentionTimeline.dated.sameAsRegular');
  if (numbers.state === 'noStream') return t('retentionTimeline.dated.noStream');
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
 * A lane's muted second line, one sentence pattern for every lane: a part for each kind that names it, in the rows'
 * own numbers ("Regular 12 of 13 d, events 12 of 29 d"), then how far back the farther reaches as a date when that is
 * days and not a cap ("back to Oct 31"). A lane without its stream says so.
 */
export function laneNote(
  regular: KeptNumbers,
  events: KeptNumbers,
  today: number,
  quality: 'high' | 'low' = 'high',
): string {
  const t = getI18n().t;
  if (regular.state === 'noStream') {
    return quality === 'high'
      ? t('retentionTimeline.lane.noHigh')
      : t('retentionTimeline.lane.noLow');
  }
  const parts: string[] = [
    shownRegular(regular)
      ? t('retentionTimeline.lane.regular', { kept: formatKept(regular) })
      : t('retentionTimeline.lane.regularNotKept'),
  ];
  if (shownEvents(events))
    parts.push(t('retentionTimeline.lane.events', { kept: formatKept(events) }));
  // The farther kind: a date for it, unless a cap holds it there (the part says "up to") or it is under 2 days.
  const kinds = [
    ...(shownRegular(regular) ? [regular] : []),
    ...(shownEvents(events) ? [events] : []),
  ].filter((each) => limitOf(each) !== null);
  const farthest = kinds.toSorted((a, b) => (limitOf(b) ?? 0) - (limitOf(a) ?? 0))[0];
  const far = farthest === undefined ? null : limitOf(farthest);
  if (farthest !== undefined && far !== null && farthest.cap === null && far * 24 >= 47.5) {
    parts.push(t('retentionTimeline.lane.backTo', { date: dateBack(far, today) }));
  }
  return parts.join(', ');
}

/** The range part of a global lane: "by camera 12 h to 4 d"; null where the cameras are shown alike. */
export function rangePart(range: Range | null): string | null {
  if (range === null) return null;
  const min = formatKeptLength(range.min);
  const max = formatKeptLength(range.max);
  return min === max ? null : getI18n().t('retentionTimeline.range.part', { min, max });
}

/** How far a lane's continuous footage reaches on one camera: its regular footage, or its events under Events only. */
function laneReach(numbers: CellNumbers, quality: 'high' | 'low'): number | null {
  const regular = quality === 'high' ? numbers.regularHigh : numbers.regularLow;
  const events = quality === 'high' ? numbers.eventHigh : numbers.eventLow;
  if (shownRegular(regular)) return limitOf(regular);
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
