import { getI18n } from 'react-i18next';
import type { SettingData, StreamEstimate } from '../../api/types';
import { eventCost, type EventChoice, type EventCost, type RetentionContext } from './eventCost';
import {
  CELL_KEYS,
  cellName,
  formatCap,
  type CellEstimate,
  type CellKey,
  type CellRule,
  type GridState,
} from './retentionGrid';
import { sharedBudgets, type PreviewOptions } from './retentionPreview';

/*
 * The numbers of kept footage (retention grid plan, Task 7, look C): one source for the timeline,
 * the four rows and the per-camera table, in one format, "now of fits".
 *
 * - **Now** is the age of the oldest footage of that stream and kind: the stream's `eventOldest` for event footage, its
 *   `oldest` for regular footage (the storage figures the per-camera table reads). `oldest` is the oldest footage of any
 *   kind, so while a stream's oldest footage is event footage, the regular row shows "–" for now until it reaches its
 *   limit. On the Retention page the stream with the oldest footage decides: one camera whose oldest footage is an event
 *   makes that quality's regular now unknown.
 * - **Fits** is the projection the grid's estimates use: `eventCost` over the streams' budgets, the event share
 *   included, so regular footage gives up the room events take. Under Automatic a drafted split moves the budgets
 *   first (`reallocate`), so the slider previews the timeline.
 * - **A cap binds** when it is shorter than what fits: the cell's own Up to, or the age limit (`retention.max_days`).
 *   An event cell's cap binds only while it keeps events longer than their regular footage (the longer-of rule).
 *
 * "27 of 144 d"; one number once the footage has reached its limit ("144 d"); "8 h of up to 12 h" and "up to 12 h" when
 * a cap binds. Hours under 48 h, days from 48 h. Never "≈".
 */

export interface KeptNumbers {
  /** Days the oldest footage of this stream and kind has reached; null when there is none to say. */
  now: number | null;
  /** Days the projection says fit; null while not estimated. */
  fits: number | null;
  /** Days of a cap that binds (shorter than what fits); null when none does. */
  cap: number | null;
  /** Regular footage not kept (events only), or event footage kept as regular footage is (Not kept apart). */
  state?: 'notKept' | 'sameAsRegular';
  /** Fixed days: the space holds less than the row's days, so it, not the days, is the limit. */
  spaceShort?: boolean;
  /** Fixed days with the space short: the row's days, the target the space does not meet. */
  target?: number;
}
export type CellNumbers = Record<CellKey, KeptNumbers>;

export interface FootageAges {
  regular: { high: number | null; low: number | null };
  events: { high: number | null; low: number | null };
  /**
   * The stream's oldest footage is event footage (its `eventOldest` is no younger than its `oldest`): its `oldest` says
   * nothing of the regular footage, unless that has reached its limit.
   */
  eventsOldest?: { high: boolean; low: boolean };
}

const DAY_MS = 86_400_000;
/** A length as it is shown: whole hours under 48 h, whole days from 48 h. */
function shown(days: number): { value: number; unit: 'hours' | 'days' } {
  const hours = days * 24;
  if (Math.round(hours) < 48) return { value: Math.max(0, Math.round(hours)), unit: 'hours' };
  return { value: Math.round(days), unit: 'days' };
}

/** A count in the one format's unit: "12 h", "13 d" (`retentionTimeline.length.*`, ICU). */
const lengthOf = (value: number, unit: 'hours' | 'days') =>
  unit === 'hours'
    ? getI18n().t('retentionTimeline.length.hours', { count: value })
    : getI18n().t('retentionTimeline.length.days', { count: value });
const short = (days: number) => {
  const { value, unit } = shown(days);
  return lengthOf(value, unit);
};
const spoken = (days: number) => {
  const { value, unit } = shown(days);
  return unit === 'hours'
    ? getI18n().t('retentionTimeline.spoken.hours', { count: value })
    : getI18n().t('retentionTimeline.spoken.days', { count: value });
};
/** A length in the one format: "6 h", "13 d". */
export const formatKeptLength = short;
/** Whole days as the one format writes them: "7 d". */
export const formatWholeDays = (days: number) => lengthOf(days, 'days');
const sameShown = (a: number, b: number) => short(a) === short(b);

/** What the footage is held to: a binding cap, else what fits. */
const limitOf = (numbers: KeptNumbers) => numbers.cap ?? numbers.fits;

/** True once the footage is as old as its limit, as the two are shown. */
function reached(numbers: KeptNumbers): boolean {
  const limit = limitOf(numbers);
  if (limit === null || numbers.now === null) return false;
  return numbers.now >= limit || sameShown(numbers.now, limit);
}

/**
 * The one format, built from ICU messages (`retentionTimeline.of`):
 * "27 of 144 d", "20 h of 6 d", one number at the limit ("144 d"), "8 h of up to 12 h" and "up to 12 h" under a cap,
 * "– of 144 d" with no age known, "5 d of –" with nothing estimated; Fixed days with the space short adds its reason,
 * "4 of 5 d, space runs out first".
 */
export function formatKept(numbers: KeptNumbers): string {
  if (numbers.state === 'notKept') return getI18n().t('retentionTimeline.notKept');
  const { now, cap } = numbers;
  const limit = limitOf(numbers);
  const t = getI18n().t;
  const why = (text: string) =>
    numbers.spaceShort === true ? t('retentionTimeline.spaceShort', { text }) : text;
  if (limit === null) {
    return now === null
      ? t('retentionTimeline.notEstimated')
      : t('retentionTimeline.of', { now: short(now), limit: t('retentionTimeline.unknown') });
  }
  const limitText =
    cap !== null ? t('retentionTimeline.upTo', { value: short(cap) }) : short(limit);
  if (now === null) {
    return why(
      t('retentionTimeline.of', { now: t('retentionTimeline.unknown'), limit: limitText }),
    );
  }
  if (reached(numbers)) return why(limitText);
  if (cap === null) {
    const a = shown(now);
    const b = shown(limit);
    // One unit, said once: "27 of 144 d".
    if (a.unit === b.unit) {
      return why(t('retentionTimeline.of', { now: String(a.value), limit: limitText }));
    }
  }
  return why(t('retentionTimeline.of', { now: short(now), limit: limitText }));
}

/** The same in words, for the timeline's text alternative: "27 days kept of 144 days that fit". */
export function spokenKept(numbers: KeptNumbers): string {
  if (numbers.state === 'notKept') return getI18n().t('retentionTimeline.spoken.notKept');
  const { now, cap, fits } = numbers;
  const limit = limitOf(numbers);
  let says: string;
  if (limit === null) {
    says =
      now === null
        ? getI18n().t('retentionTimeline.spoken.notEstimated')
        : getI18n().t('retentionTimeline.spoken.nowOnly', { now: spoken(now) });
  } else if (now === null) {
    says =
      cap !== null
        ? getI18n().t('retentionTimeline.spoken.capOnly', { cap: spoken(cap) })
        : getI18n().t('retentionTimeline.spoken.fitsOnly', { fits: spoken(limit) });
  } else if (reached(numbers)) {
    says =
      cap !== null
        ? getI18n().t('retentionTimeline.spoken.atCap', { cap: spoken(cap) })
        : getI18n().t('retentionTimeline.spoken.full', { limit: spoken(limit) });
  } else {
    says =
      cap !== null
        ? getI18n().t('retentionTimeline.spoken.upTo', { now: spoken(now), cap: spoken(cap) })
        : getI18n().t('retentionTimeline.spoken.of', {
            now: spoken(now),
            fits: spoken(fits ?? limit),
          });
  }
  return numbers.state === 'sameAsRegular'
    ? getI18n().t('retentionTimeline.spoken.sameAsRegular', { rest: says })
    : says;
}

/** The axis's ticks in days: 0, 12 h, 2 d, 7 d, 30 d, 150 d, and past 150 d as far as the longest value. */
const BASE_TICKS = [0, 0.5, 2, 7, 30, 150];
const LONG_TICKS = [365, 730, 1825, 3650];

/** Where the axis ends: 150 days, or the first long tick that holds the longest value. */
export function timelineEnd(numbers: CellNumbers): number {
  const longest = Math.max(
    0,
    ...CELL_KEYS.flatMap((key) => {
      const each = numbers[key];
      if (each.state === 'notKept') return [];
      return [each.now, each.fits, each.cap].filter((days): days is number => days !== null);
    }),
  );
  if (longest <= 150) return 150;
  return LONG_TICKS.find((tick) => tick >= longest) ?? LONG_TICKS[LONG_TICKS.length - 1] ?? 3650;
}

/** The ticks up to `end`. */
export function timelineTicks(end: number): number[] {
  return [...BASE_TICKS, ...LONG_TICKS].filter((tick) => tick <= end);
}

/** The least room between two tick labels' centres, in pixels: "150 d" and "1 y" side by side. */
const TICK_ROOM_PX = 40;

/**
 * The ticks an axis `width` pixels wide has room for: 0 and the end always, and between them each tick at least
 * `TICK_ROOM_PX` from the one kept before it and from the end. With no width known (a test's DOM), every tick.
 */
export function visibleTicks(end: number, width: number | null): number[] {
  const ticks = timelineTicks(end);
  if (width === null || width <= 0) return ticks;
  const at = (tick: number) => (timelineX(tick, end) / 100) * width;
  const kept: number[] = [];
  for (const tick of ticks) {
    const last = kept.at(-1);
    if (tick === end) {
      while (kept.length > 1 && at(end) - at(kept.at(-1) ?? 0) < TICK_ROOM_PX) kept.pop();
      kept.push(tick);
    } else if (last === undefined || at(tick) - at(last) >= TICK_ROOM_PX) {
      kept.push(tick);
    }
  }
  return kept;
}

/** A length's place on the log axis, 0 to 100 (percent): log(1 + hours) over log(1 + the axis's hours). */
export function timelineX(days: number, end: number): number {
  const clamped = Math.min(Math.max(0, days), end);
  return (Math.log1p(clamped * 24) / Math.log1p(end * 24)) * 100;
}

/** A tick's label: "0", "12 h", "2 d", and from a year on in years, "1 y", "5 y". */
export function tickLabel(days: number): string {
  if (days === 0) return '0';
  if (days >= 365) {
    return getI18n().t('retentionTimeline.length.years', { count: Math.round(days / 365) });
  }
  return short(days);
}

/**
 * The age of the oldest footage of each stream and kind, in days, over the streams given (a camera's own, or every
 * recording camera's: then the oldest of them). A stream that no longer records, or a deleted camera's, is left out.
 */
export function footageAges(
  streams: readonly StreamEstimate[],
  now: number,
  leaveOut: ReadonlySet<string> = new Set(),
): FootageAges {
  const mine = (role: 'main' | 'sub') =>
    streams.filter(
      (stream) => stream.stream === role && !stream.settled && !leaveOut.has(stream.cameraId),
    );
  const age = (at: string) => Math.max(0, now - Date.parse(at)) / DAY_MS;
  const ageOf = (role: 'main' | 'sub', field: 'oldest' | 'eventOldest'): number | null => {
    const ages = mine(role)
      .map((stream) => stream[field])
      .filter((at): at is string => typeof at === 'string')
      .map(age);
    return ages.length === 0 ? null : Math.max(...ages);
  };
  /** The stream with the oldest footage has events as that footage. */
  const eventsOldest = (role: 'main' | 'sub'): boolean => {
    const oldest = mine(role)
      .filter((stream) => typeof stream.oldest === 'string')
      .toSorted((a, b) => Date.parse(a.oldest ?? '') - Date.parse(b.oldest ?? ''))[0];
    if (oldest?.oldest == null || typeof oldest.eventOldest !== 'string') return false;
    return Date.parse(oldest.eventOldest) <= Date.parse(oldest.oldest);
  };
  return {
    regular: { high: ageOf('main', 'oldest'), low: ageOf('sub', 'oldest') },
    events: { high: ageOf('main', 'eventOldest'), low: ageOf('sub', 'eventOldest') },
    eventsOldest: { high: eventsOldest('main'), low: eventsOldest('sub') },
  };
}

/**
 * The streams with their budgets divided again for the split asked (`sharedBudgets`, as the recorder divides the
 * space): the drafted share, split and sharing move what fits before they are saved. A stream that no longer records,
 * or a deleted camera's (`leaveOut`), keeps its own figures and takes no share.
 */
export function reallocate(
  streams: readonly StreamEstimate[],
  options: PreviewOptions,
): StreamEstimate[] {
  const { budgets } = sharedBudgets(streams, options);
  return streams.map((stream) => {
    if (stream.settled || options.leaveOut?.has(stream.cameraId) === true) return stream;
    const given = budgets.get(stream.cameraId);
    if (given === undefined) return stream;
    return { ...stream, budgetBytes: stream.stream === 'main' ? given.main : given.sub };
  });
}

const numberOr = (value: SettingData | null | undefined, fallback: number) =>
  typeof value === 'number' ? value : fallback;
const known = (values: (number | null)[]) => values.filter((days): days is number => days !== null);

/**
 * Each cell's numbers: the grid's rules over the projection (`cost`, from `eventCost`) and the footage's ages, the age
 * limit bounding every cell under Automatic. The rules are the planner's (EventFootageRules): a regular cell keeps
 * what its room holds, no longer than its cap; an event lives the longer of its event cell and its regular cell.
 */
export function cellNumbers(
  grid: GridState,
  cost: EventCost | null,
  ages: FootageAges,
  maxDays: number | null,
): CellNumbers {
  const capOf = (rule: CellRule) => (rule.kind === 'upTo' ? rule.hours / 24 : null);
  const bounded = (cap: number | null) => {
    const caps = known([cap, maxDays]);
    return caps.length === 0 ? null : Math.min(...caps);
  };

  const regular = (
    rule: CellRule,
    room: number | null,
    age: number | null,
    eventsOldest: boolean,
  ): KeptNumbers => {
    if (!grid.regularKept) return { now: null, fits: null, cap: null, state: 'notKept' };
    const cap = bounded(capOf(rule));
    // What fits, bounded by the age limit as every estimate is.
    const fits = room === null ? null : maxDays === null ? room : Math.min(room, maxDays);
    const binds = cap !== null && (fits === null || cap <= fits);
    const limit = binds ? cap : fits;
    // The stream's oldest footage is an event: its age is the regular footage's only once that is at its limit.
    const now =
      eventsOldest &&
      age !== null &&
      (limit === null || !reached({ now: age, fits: limit, cap: null }))
        ? null
        : age;
    // Fixed days: the row is an age, and the space that holds less than it is the limit; it says why.
    const spaceShort = grid.strategy === 'days' && cap !== null && !binds;
    return { now, fits, cap: binds ? cap : null, ...(spaceShort ? { spaceShort } : {}) };
  };

  /** Fixed days: the stream's own days, before its regular cap. */
  const streamDays = (stream: 'high' | 'low'): number | null => {
    const read = grid.read;
    if (read === undefined) return null;
    const total = numberOr(read['retention.total_days'], 30);
    return stream === 'high' && read['retention.tiered'] === true
      ? numberOr(read['retention.high_quality_days'], total)
      : total;
  };

  const event = (
    rule: CellRule,
    own: KeptNumbers,
    reach: number | null,
    now: number | null,
    stream: 'high' | 'low',
  ): KeptNumbers => {
    // How long the stream's regular footage lives: an event never goes before it.
    const regularLife = own.state === 'notKept' ? null : limitOf(own);
    if (rule.kind === 'apart') {
      if (own.state === 'notKept') return { now, fits: null, cap: null, state: 'sameAsRegular' };
      return { now, fits: own.fits, cap: own.cap, state: 'sameAsRegular' };
    }
    // What event footage itself reaches: its share, or under Fixed days the stream's own days (EventFootageRules).
    const own_ = rule.kind === 'space' && grid.strategy === 'days' ? streamDays(stream) : reach;
    const cap = bounded(capOf(rule));
    const binds =
      cap !== null && (regularLife === null || regularLife < cap) && (own_ === null || cap <= own_);
    if (binds) {
      // Held to the cap; what more would fit is the longer of its reach and its regular footage.
      const longer = known([own_, regularLife]);
      return { now, fits: longer.length === 0 ? null : Math.max(...longer), cap };
    }
    // Not binding: the longer of the event cell (its reach, no longer than its cap) and the regular cell.
    const kept = own_ === null ? cap : cap === null ? own_ : Math.min(own_, cap);
    const lives = known([kept, regularLife]);
    return { now, fits: lives.length === 0 ? null : Math.max(...lives), cap: null };
  };

  const { regularHigh, regularLow, eventHigh, eventLow } = grid.cells;
  const high = regular(
    regularHigh,
    cost?.main?.regular ?? null,
    ages.regular.high,
    ages.eventsOldest?.high === true,
  );
  const low = regular(
    regularLow,
    cost?.sub?.regular ?? null,
    ages.regular.low,
    ages.eventsOldest?.low === true,
  );
  return {
    regularHigh: high,
    regularLow: low,
    eventHigh: event(eventHigh, high, cost?.main?.events ?? null, ages.events.high, 'high'),
    eventLow: event(eventLow, low, cost?.sub?.events ?? null, ages.events.low, 'low'),
  };
}

/** The rule a cell's row says: As space allows, Up to 12 h, Not kept apart; Not kept (events only). */
function ruleText(grid: GridState, key: CellKey): string {
  const rule = grid.cells[key];
  const isEvent = key === 'eventHigh' || key === 'eventLow';
  if (!isEvent && !grid.regularKept) return getI18n().t('retentionGrid.notKept');
  if (rule.kind === 'space') return getI18n().t('retentionGrid.rule.space');
  if (rule.kind === 'apart') return getI18n().t('retentionGrid.rule.apart');
  return getI18n().t('retentionGrid.rule.upTo', { cap: formatCap(rule.hours) });
}

/**
 * What each row shows: its rule, and under it the cell's numbers ("27 of 144 d"). A cell at its own Up to says the cap
 * once, in its rule; footage not kept says so in its rule alone; an event cell not kept apart says Same as regular.
 */
export function keptEstimates(
  grid: GridState,
  numbers: CellNumbers,
): Record<CellKey, CellEstimate> {
  const entries = CELL_KEYS.map((key): [CellKey, CellEstimate] => {
    const rule = ruleText(grid, key);
    const each = numbers[key];
    const cellRule = grid.cells[key];
    const atOwnCap =
      cellRule.kind === 'upTo' &&
      each.cap !== null &&
      Math.abs(each.cap - cellRule.hours / 24) < 1e-9 &&
      reached(each);
    // Not kept apart: its numbers are its regular row's, so the row says that instead of repeating them.
    const detail =
      each.state === 'notKept' || atOwnCap
        ? null
        : cellRule.kind === 'apart'
          ? getI18n().t('retentionGrid.sameAsRegular')
          : formatKept(each);
    return [key, { rule, detail }];
  });
  return Object.fromEntries(entries) as Record<CellKey, CellEstimate>;
}

/** The timeline's text alternative: every cell's value in words. */
export function timelineText(numbers: CellNumbers): string {
  const cells = CELL_KEYS.map((key) =>
    getI18n().t('retentionTimeline.cell', { cell: cellName(key), says: spokenKept(numbers[key]) }),
  ).join(' ');
  return getI18n().t('retentionTimeline.label', { cells });
}

/** The event footage values as the settings say them. */
export function choiceFromRead(read: (path: string) => SettingData | null): EventChoice {
  const mode = read('retention.event_mode');
  const quality = read('retention.event_quality');
  return {
    mode: mode === 'days' || mode === 'share' ? mode : 'off',
    hqDays: numberOr(read('retention.event_hq_days'), 30),
    lqDays: numberOr(read('retention.event_lq_days'), 30),
    percent: numberOr(read('retention.event_space_percent'), 20),
    quality: quality === 'hq' || quality === 'lq' ? quality : 'split',
    own: read('retention.event_quality_own') === true,
    hqShare: numberOr(read('retention.event_hq_share'), 30),
  };
}

/** What else the projection needs, from the settings: the strategy's days and the age limit. */
export function contextFromRead(
  read: (path: string) => SettingData | null,
  strategy: 'space' | 'days',
  limitBytes: number,
): RetentionContext {
  const total = numberOr(read('retention.total_days'), 30);
  const maxDays = read('retention.max_days');
  return {
    strategy,
    mainDays:
      read('retention.tiered') === true ? numberOr(read('retention.high_quality_days'), 14) : total,
    subDays: total,
    limitBytes,
    maxDays: typeof maxDays === 'number' ? maxDays : null,
  };
}

/** One camera's projection from its own streams and settings, as its Retention panel works it out. */
export function cameraCost(
  streams: readonly StreamEstimate[],
  all: readonly StreamEstimate[],
  read: (path: string) => SettingData | null,
  strategy: 'space' | 'days',
  limitBytes: number,
): EventCost | null {
  // Fixed days: the space a camera's streams can count on is its part of the limit, as much as it holds of what is kept.
  const usedAll = all.reduce((sum, stream) => sum + stream.usedBytes, 0);
  const usedMine = streams.reduce((sum, stream) => sum + stream.usedBytes, 0);
  const mine = usedAll <= 0 ? limitBytes : (limitBytes * usedMine) / usedAll;
  return eventCost(streams, choiceFromRead(read), contextFromRead(read, strategy, mine));
}

/** The most days `retention.max_days` takes (`RetentionLimits.MaxCapDays`). */
export const AGE_LIMIT_MAX_DAYS = 3650;

/**
 * The age limit against a camera's room (`retention.max_days` under automatic retention), decided in the one format so
 * the line never contradicts itself: 7.4 d is shown "7 d", so a 7-day limit does not cut it. Null with no room, no
 * limit, or a limit the server would refuse.
 */
export function ageLimitEffect(
  room: number | null,
  cap: number | null,
): { days: number; capped: boolean } | null {
  if (room === null || cap === null) return null;
  if (!Number.isInteger(cap) || cap < 1 || cap > AGE_LIMIT_MAX_DAYS) return null;
  const { value, unit } = shown(room);
  return { days: room, capped: unit === 'hours' ? value > cap * 24 : value > cap };
}
