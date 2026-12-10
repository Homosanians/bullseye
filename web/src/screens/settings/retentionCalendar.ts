import { getI18n } from 'react-i18next';
import { boxFormat, formatDateWords } from '../../time/boxTime';
import { CELL_KEYS, cellName, type CellKey } from './retentionGrid';
import {
  formatKeptLength,
  limitOf,
  noGainNote,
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
  // One style: the day never zero-padded, the year added in the server's date order.
  const words = formatDateWords(noon, {
    ...(zone === undefined ? {} : { timeZone: zone }),
    year: false,
  });
  if (day.y === today.y) return words;
  const order = boxFormat()?.dateFormat;
  if (order === 'dmy') return `${words} ${String(day.y)}`;
  if (order === 'ymd') return `${String(day.y)} ${words}`;
  return `${words}, ${String(day.y)}`;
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

/**
 * The day footage `days` old began, in the zone: the calendar day of that moment, for what is kept now ("since Dec 8").
 * Never its age rounded and stepped back from today (`dateBack`), which names the next day for footage from late
 * evening read in the morning: 1.42 d rounds to 1.
 */
export function dateAt(days: number, today: number, zone: string | undefined = zoneNow()): string {
  return labelOf(dayOf(today - days * 86_400_000, zone), dayOf(today, zone), zone);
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
 * The axis for a span `width` pixels wide (null: a test's DOM, where the step size is chosen by the span alone). To
 * 60 days the finest of day, week (Mondays), month, quarter, half-year or year whose labels do not touch; past 60 days
 * one size across the whole axis, month or coarser, so the pressed part is never stepped finer. A step whose label
 * would run past the axis's edge keeps its gridline and draws no label. The year is written once, on the first tick
 * of the new year (today's label when that step's label gives way). Today is always labelled: a step it would touch
 * keeps its gridline, its label gives way. The far end's label gives way to any label it would touch; its gridline
 * always stays.
 */
export function calendarTicks(
  span: number,
  width: number | null,
  today: number,
  zone: string | undefined = zoneNow(),
): Axis {
  const now = dayOf(today, zone);
  const back = (day: Day) => (today - midnight(day, zone)) / DAY_MS;
  const days: { day: Day; daysAgo: number }[] = [];
  for (let n = 1; n <= Math.ceil(span) + 1; n++) {
    const day = addDays(now, -n);
    const daysAgo = back(day);
    if (daysAgo >= span) break;
    if (daysAgo > 0) days.push({ day, daysAgo });
  }
  const farDay = addDays(now, -roundedDays(span));
  const pick = (step: Step) => days.filter((each) => isStep(step, each.day));
  // The year on the first tick of a new year, walking from the far end towards today.
  const label = (ticks: { day: Day; daysAgo: number }[], step: Step): Tick[] => {
    let year = farDay.y;
    const labelled = [...ticks].reverse().map(({ day, daysAgo }): Tick => {
      const words =
        step === 'year'
          ? String(day.y)
          : labelOf(day, day.y === year ? day : { ...day, y: day.y + 1 }, zone);
      year = day.y;
      return { daysAgo, label: words, anchor: 'middle' };
    });
    return labelled.reverse();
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
  // A step whose label would run past an edge is quiet: its gridline stays.
  const edged = (ticks: Tick[], px: number): Tick[] =>
    ticks.map((tick) => {
      const [a, b] = extentOf(tick, px);
      return a < 0 || b > px ? { ...tick, quiet: true } : tick;
    });
  const fits = (ticks: Tick[], px: number) => {
    const spans = ticks.filter((tick) => tick.quiet !== true).map((tick) => extentOf(tick, px));
    return spans.every((each, i) => spans.slice(0, i).every((other) => !touches(each, other)));
  };
  const sizes: readonly Step[] = span > LINEAR_DAYS ? COMPRESSED_STEPS : LINEAR_STEPS;
  let steps: Tick[];
  if (width === null || width <= 0) {
    const step: Step =
      span <= 14 ? 'day' : span <= LINEAR_DAYS ? 'week' : span <= 730 ? 'month' : 'year';
    steps = label(pick(step), step);
  } else {
    const tried = sizes.map((step) => edged(label(pick(step), step), width));
    steps = tried.find((ticks) => fits(ticks, width)) ?? tried.at(-1) ?? [];
  }

  // Today: always labelled. Then each step, near to far, keeps its label only where it touches no label kept before
  // it (today's first); a step that gives way keeps its gridline. When the step that carried the year gives way, today
  // carries it (it is then the first label of the new year).
  let todayTick: Tick = { daysAgo: 0, label: labelOf(now, now, zone), anchor: 'end' };
  const thin = (ticks: Tick[]): Tick[] => {
    if (width === null || width <= 0) return ticks;
    const kept: [number, number][] = [extentOf(todayTick, width)];
    return ticks.map((tick) => {
      if (tick.quiet === true) return tick;
      const own = extentOf(tick, width);
      if (kept.some((other) => touches(own, other))) return { ...tick, quiet: true };
      kept.push(own);
      return tick;
    });
  };
  const unthinned = steps;
  steps = thin(steps);
  const yearGone = steps.some((tick) => tick.quiet === true && /\d{4}/.test(tick.label));
  const drawnYear = steps.some((tick) => tick.quiet !== true && /\d{4}/.test(tick.label));
  if (yearGone && !drawnYear && unthinned.some((tick) => /\d{4}/.test(tick.label))) {
    todayTick = { ...todayTick, label: labelOf(now, { ...now, y: now.y + 1 }, zone) };
    steps = thin(unthinned);
  }
  // The far end never repeats today's date: under a day back it carries its year.
  const farWords = labelOf(farDay, farDay, zone);
  let farTick: Tick | null = {
    daysAgo: span,
    label:
      farWords === todayTick.label
        ? labelOf(farDay, { ...farDay, y: farDay.y + 1 }, zone)
        : farWords,
    anchor: 'start',
  };
  if (steps.some((tick) => tick.label === farTick?.label)) farTick = null;
  if (farTick !== null && width !== null && width > 0) {
    const far = extentOf(farTick, width);
    const drawn = [todayTick, ...steps.filter((tick) => tick.quiet !== true)];
    if (drawn.some((tick) => touches(extentOf(tick, width), far))) farTick = null;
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
        : t('retentionTimeline.dated.from', { now: dateAt(numbers.now, today) });
  } else if (numbers.cap !== null) {
    says = t('retentionTimeline.dated.upTo', { cap: formatKeptLength(numbers.cap) });
  } else if (numbers.now === null) {
    says = t('retentionTimeline.dated.fitsBack', { limit: date(limit) });
  } else if (roundedDays(numbers.now) >= roundedDays(limit)) {
    says = t('retentionTimeline.dated.back', { limit: date(limit) });
  } else {
    says = t('retentionTimeline.dated.span', {
      now: dateAt(numbers.now, today),
      limit: date(limit),
    });
  }
  return numbers.spaceShort === true ? t('retentionTimeline.spaceShort', { text: says }) : says;
}

/**
 * A lane's one short muted line (owner, copy budget: the rows carry the numbers): the oldest footage you can go back to
 * now, "since Nov 25"; a capped lane "last 12 h"; "No stream" for a stream the camera lacks.
 */
export function laneNote(regular: KeptNumbers, events: KeptNumbers, today: number): string {
  const t = getI18n().t;
  if (regular.state === 'noStream') return t('retentionTimeline.lane.noStream');
  // As far back as the row's number: footage older than what fits is not counted.
  const reach = (numbers: KeptNumbers) => {
    const limit = limitOf(numbers);
    return numbers.now === null || limit === null ? numbers.now : Math.min(numbers.now, limit);
  };
  const last = (days: number) => t('retentionTimeline.lane.last', { cap: formatKeptLength(days) });
  const eventReach = shownEvents(events) ? reach(events) : null;
  if (shownRegular(regular) && regular.cap !== null) {
    // The cap holds the lane only while no event footage reaches past it.
    const cap = regular.cap;
    if (eventReach === null || eventReach <= cap) {
      return last(Math.max(reach(regular) ?? cap, eventReach ?? 0));
    }
  }
  const nows = [shownRegular(regular) ? reach(regular) : null, eventReach].filter(
    (days): days is number => days !== null,
  );
  if (nows.length === 0) return t('retentionTimeline.lane.unknown');
  const farthest = Math.max(...nows);
  // Under a day back a date would be today's: say the hours instead.
  if (farthest < 1) return last(farthest);
  return t('retentionTimeline.lane.since', { date: dateAt(farthest, today) });
}

/** A drawn thing's tip (owner's copy budget: a short heading, one line of a figure, no sentences). */
export interface LaneTip {
  heading: string;
  line: string;
}

/** A drawn thing that has a tip: a run, a cap (by its kind) or the shortest camera's line. */
export type TipPart = Pick<Run, 'kind' | 'shade'> | { cap: Run['kind'] } | 'range';

/** The one id of a drawn thing's tip: the lane draws it (`data-tip`) and `laneTips` keys its words by it. */
export function laneTipId(quality: 'high' | 'low', part: TipPart): string {
  if (part === 'range') return `${quality}:range`;
  if ('cap' in part) return `${quality}:cap:${part.cap}`;
  return `${quality}:run:${part.kind}-${part.shade}`;
}

/**
 * The tips of a lane's drawn things, by `laneTipId`: a solid regular run "4 d, since Nov 25"; a solid events run its
 * own span, "7 d, Nov 9 to Nov 16"; a faint run "Room for 9 d more"; a cap "Up to 12 h"; the shortest camera's line
 * its reach. The hatched older days and the Fixed-days target (its label says it) have none. Where Max allocated
 * events gain no days, the continuous runs add why ("4 d, since Nov 25. Share full at this camera's event rate").
 */
export function laneTips(
  quality: 'high' | 'low',
  cells: readonly [CellKey, CellKey],
  regular: KeptNumbers,
  events: KeptNumbers,
  range: Range | null,
  today: number,
): Record<string, LaneTip> {
  const t = getI18n().t;
  const heading = (kind: Run['kind']) => cellName(kind === 'regular' ? cells[0] : cells[1]);
  const tips: Record<string, LaneTip> = {};
  const runs = laneSegments(regular, events);
  const note = noGainNote(events);
  runs.forEach((run, index) => {
    let line: string;
    if (run.shade === 'now' && run.near > 0) {
      // Events beyond the regular footage: their own span, both ends dated.
      line = t('retentionTimeline.tip.span', {
        length: formatKeptLength(run.far - run.near),
        from: dateAt(run.far, today),
        to: dateBack(run.near, today),
      });
    } else if (run.shade === 'now') {
      const length = formatKeptLength(run.far);
      // Under a day back the date would be today's: the length alone.
      line =
        run.far < 1
          ? length
          : t('retentionTimeline.tip.kept', { length, date: dateAt(run.far, today) });
    } else {
      // How much more fits beyond what is kept now; "more" only after footage already kept.
      const length = formatKeptLength(run.far - run.near);
      line =
        runs[index - 1]?.shade === 'now' || run.near > 0
          ? t('retentionTimeline.tip.roomMore', { length })
          : t('retentionTimeline.tip.room', { length });
    }
    // Events that gain nothing draw no run of their own: the continuous run's tip says why.
    if (run.kind === 'regular' && note !== null) {
      line = t('retentionTimeline.tip.withNote', { line, note });
    }
    tips[laneTipId(quality, run)] = { heading: heading(run.kind), line };
  });
  for (const cap of laneMarks(regular, events).caps) {
    tips[laneTipId(quality, { cap: cap.kind })] = {
      heading: heading(cap.kind),
      line: t('retentionTimeline.tip.upTo', { value: formatKeptLength(cap.at) }),
    };
  }
  if (range !== null && rangePart(range) !== null) {
    tips[laneTipId(quality, 'range')] = {
      heading: t('retentionTimeline.legend.range'),
      line: formatKeptLength(range.min),
    };
  }
  return tips;
}

/** A global lane's line where cameras differ: "12 h to 4 d"; null where they are shown alike. */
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
