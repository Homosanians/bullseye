import { getI18n } from 'react-i18next';
import type { SettingData, StorageHealth, StreamEstimate } from '../../api/types';
import { eventCost, type EventChoice, type EventCost, type RetentionContext } from './eventCost';
import {
  CELL_KEYS,
  formatCap,
  gridOf,
  numberOr,
  type CellEstimate,
  type CellKey,
  type CellRule,
  type GridState,
} from './retentionGrid';
import { sharedBudgets, type PreviewOptions } from './retentionPreview';

/*
 * The numbers of kept footage: one source for the timeline,
 * the four rows and the per-camera table, in one format: what is kept now, then what is expected.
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
 * "27 d, 144 d expected"; one number where the two are shown alike ("144 d"); "8 h of up to 12 h" and "up to 12 h" when
 * a cap binds. The Retention page says the range kept now across cameras ("12 to 51 d"), and what is expected only while
 * a change is not saved. Hours under 48 h, days from 48 h. Never "≈".
 *
 * What is expected is never room on the disk: on a full disk event footage grows at the cost of the oldest continuous
 * footage. So the timeline draws none of it.
 */

export interface KeptNumbers {
  /** Days the oldest footage of this stream and kind has reached; null when there is none to say. */
  now: number | null;
  /** Days the projection says fit; null while not estimated. */
  fits: number | null;
  /** Days of a cap that binds (shorter than what fits); null when none does. */
  cap: number | null;
  /** Regular footage not kept (events only), or event footage kept as regular footage is (Same as regular). */
  state?: 'notKept' | 'sameAsRegular' | 'noStream';
  /** Fixed days: the space holds less than the row's days, so it, not the days, is the limit. */
  spaceShort?: boolean;
  /** Fixed days with the space short: the row's days, the target the space does not meet. */
  target?: number;
  /**
   * The global page: the shortest camera's limit, where cameras differ (`fits` is then the longest's). The row reads
   * "4 to 14 d", so it agrees with every camera's own row.
   */
  shortest?: number;
  /** The global page: the least any camera that has this footage keeps now (`now` is then the most). */
  nowShortest?: number;
  /** The global page: the numbers are every camera's, not one camera's. */
  across?: boolean;
  /** The global page, a change not saved yet: the row says what is expected too. */
  preview?: boolean;
  /**
   * A Max allocated event row whose share gains no days over continuous footage: the share is full at the event rate
   * (`full`), or no event rate is measured yet (`noEvents`). Its row and its lane's tip say so (`noGainNote`).
   */
  noGain?: 'full' | 'noEvents';
}
export type CellNumbers = Record<CellKey, KeptNumbers>;

export interface FootageAges {
  regular: { high: number | null; low: number | null };
  events: { high: number | null; low: number | null };
  /**
   * An older server, which does not report the oldest continuous footage: the stream's oldest footage is event footage
   * (its `eventOldest` is no younger than its `oldest`), so its `oldest` says nothing of the regular footage, unless
   * that has reached its limit.
   */
  eventsOldest?: { high: boolean; low: boolean };
  /** Which streams the camera (or any camera) records; a stream absent here is neither drawn nor counted. */
  present?: { high: boolean; low: boolean };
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
/** A length in the one format: "6 h", "13 d". */
export const formatKeptLength = short;
/** Whole days as the one format writes them: "7 d". */
export const formatWholeDays = (days: number) => lengthOf(days, 'days');
const sameShown = (a: number, b: number) => short(a) === short(b);

/** What the footage is held to: a binding cap, else what fits. */
export const limitOf = (numbers: KeptNumbers) => numbers.cap ?? numbers.fits;

/** Whole days as the rows round them: the one rounding of the rows and the timeline's dates. */
export const roundedDays = (days: number) => Math.max(0, Math.round(days));

/** True once the footage is as old as its limit, as the two are shown. */
function reached(numbers: KeptNumbers): boolean {
  const limit = limitOf(numbers);
  if (limit === null || numbers.now === null) return false;
  return numbers.now >= limit || sameShown(numbers.now, limit);
}

/** The shortest to the longest of two lengths: "4 to 14 d" (the unit once when both share it), "12 h to 4 d", "4 d". */
function spanText(min: number, max: number): string {
  if (sameShown(min, max)) return short(max);
  const a = shown(min);
  return getI18n().t('retentionTimeline.range.part', {
    min: a.unit === shown(max).unit ? String(a.value) : short(min),
    max: short(max),
  });
}

/**
 * The one format, built from ICU messages: what is kept now, then what is expected where that is another number,
 * "27 d, 144 d expected"; one number where they are shown alike; "8 h of up to 12 h" and "up to 12 h" under a cap;
 * "144 d expected" with no age known. The global page says the range kept now ("12 to 51 d"), and what is expected only
 * while a change is not saved. Fixed days with the space short adds its reason, "4 d, 5 d expected, space runs out first".
 */
export function formatKept(numbers: KeptNumbers): string {
  const t = getI18n().t;
  if (numbers.state === 'notKept') return t('retentionTimeline.notKept');
  if (numbers.state === 'noStream') return t('retentionTimeline.noStream');
  const { now, cap } = numbers;
  const limit = limitOf(numbers);
  const kept = now === null ? null : spanText(numbers.nowShortest ?? now, now);
  if (limit === null) return kept ?? t('retentionTimeline.notEstimated');
  const why = (text: string) =>
    numbers.spaceShort === true ? t('retentionTimeline.spaceShort', { text }) : text;
  if (cap !== null) {
    const upTo = t('retentionTimeline.upTo', { value: short(cap) });
    return why(
      kept === null || reached(numbers)
        ? upTo
        : t('retentionTimeline.of', { now: kept, limit: upTo }),
    );
  }
  const expected = spanText(numbers.shortest ?? limit, limit);
  if (kept === null) return why(t('retentionTimeline.expected', { length: expected }));
  return why(
    saysExpected(numbers) && kept !== expected
      ? t('retentionTimeline.nowExpected', { now: kept, length: expected })
      : kept,
  );
}

/**
 * Whether a row with an age says what is expected beside it: not the global page's unless it previews a change, and not
 * an event row with no event rate, whose continuous days say nothing of the events it keeps.
 */
export const saysExpected = (numbers: KeptNumbers) =>
  numbers.noGain !== 'noEvents' && (numbers.across !== true || numbers.preview === true);

/**
 * Why a Max allocated event row says the same days as continuous footage, one short muted line: "Share full at this
 * camera's event rate", "No event rate measured yet"; on the global page every camera's. Null when events gain days.
 */
export function noGainNote(numbers: KeptNumbers): string | null {
  if (numbers.noGain === undefined) return null;
  const t = getI18n().t;
  if (numbers.noGain === 'noEvents') return t('retentionGrid.noGain.noEvents');
  return numbers.across === true
    ? t('retentionGrid.noGain.fullCameras')
    : t('retentionGrid.noGain.full');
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
  const ageOf = (role: 'main' | 'sub', kind: 'regular' | 'events'): number | null => {
    const ages = mine(role)
      .map((stream) =>
        kind === 'events'
          ? stream.eventOldest
          : stream.continuousOldest === undefined
            ? stream.oldest
            : stream.continuousOldest,
      )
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
    if (oldest.continuousOldest !== undefined) return false;
    return Date.parse(oldest.eventOldest) <= Date.parse(oldest.oldest);
  };
  return {
    regular: { high: ageOf('main', 'regular'), low: ageOf('sub', 'regular') },
    events: { high: ageOf('main', 'events'), low: ageOf('sub', 'events') },
    eventsOldest: { high: eventsOldest('main'), low: eventsOldest('sub') },
    // Which streams exist, once the streams are read: before that (none at all), nothing is missing.
    ...(streams.length === 0
      ? {}
      : { present: { high: mine('main').length > 0, low: mine('sub').length > 0 } }),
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
    // The stream's oldest footage is an event: the regular footage's age is known only once that is at its limit.
    const now =
      eventsOldest && age !== null
        ? limit !== null && reached({ now: age, fits: limit, cap: null })
          ? Math.min(age, limit)
          : null
        : age;
    // Fixed days: the row is an age, and the space that holds less than it is the limit; it says why.
    return {
      now,
      fits,
      cap: binds ? cap : null,
      ...(grid.strategy === 'days' && cap !== null && !binds
        ? { spaceShort: true, target: cap }
        : {}),
    };
  };

  /** Fixed days: the stream's own days, before its regular cap. */
  const streamDays = (stream: 'high' | 'low'): number | null => {
    const read = grid.read;
    if (read === undefined) return null;
    const total = numberOr(read['retention.total_days'], 30);
    return stream === 'high' && read['retention.tiered'] === true
      ? numberOr(read['retention.high_quality_days'], 14)
      : total;
  };

  const event = (
    rule: CellRule,
    own: KeptNumbers,
    reach: number | null,
    now: number | null,
    stream: 'high' | 'low',
    noGain: 'full' | 'noEvents' | undefined,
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
      cap !== null &&
      (regularLife === null || regularLife <= cap) &&
      (own_ === null || cap <= own_);
    if (binds) {
      // Held to the cap; what more would fit is the longer of its reach and its regular footage.
      const longer = known([own_, regularLife]);
      return { now, fits: longer.length === 0 ? null : Math.max(...longer), cap };
    }
    // Not binding: the longer of the event cell (its reach, no longer than its cap) and the regular cell.
    const kept = own_ === null ? cap : cap === null ? own_ : Math.min(own_, cap);
    const lives = known([kept, regularLife]);
    // Max allocated under Automatic, its share no longer than continuous footage: the row says why the days match.
    const gainless =
      noGain !== undefined &&
      rule.kind === 'space' &&
      grid.strategy === 'space' &&
      regularLife !== null &&
      (kept === null || kept <= regularLife + 1e-9);
    return {
      now,
      fits: lives.length === 0 ? null : Math.max(...lives),
      cap: null,
      ...(gainless ? { noGain } : {}),
    };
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
  // A stream the camera does not record is neither drawn nor counted: no rule makes footage of it.
  const none: KeptNumbers = { now: null, fits: null, cap: null, state: 'noStream' };
  const highMissing = ages.present?.high === false;
  const lowMissing = ages.present?.low === false;
  return {
    regularHigh: highMissing ? none : high,
    regularLow: lowMissing ? none : low,
    eventHigh: highMissing
      ? none
      : event(
          eventHigh,
          high,
          cost?.main?.events ?? null,
          ages.events.high,
          'high',
          cost?.main?.noGain,
        ),
    eventLow: lowMissing
      ? none
      : event(eventLow, low, cost?.sub?.events ?? null, ages.events.low, 'low', cost?.sub?.noGain),
  };
}

/** The rule a cell's row says: Max allocated, Up to 12 h, Same as regular; Not kept (events only). */
function ruleText(grid: GridState, key: CellKey): string {
  const rule = grid.cells[key];
  const isEvent = key === 'eventHigh' || key === 'eventLow';
  if (!isEvent && !grid.regularKept) return getI18n().t('retentionGrid.notKept');
  if (rule.kind === 'space') return getI18n().t('retentionGrid.rule.space');
  if (rule.kind === 'apart') return getI18n().t('retentionGrid.rule.apart');
  return getI18n().t('retentionGrid.rule.upTo', { cap: formatCap(rule.hours) });
}

/**
 * What each row shows: its rule, and under it the cell's numbers ("27 d, 144 d expected"). A cell at its own Up to says the cap
 * once, in its rule; footage not kept says so in its rule alone; an event cell at Same as regular shows no figure, its rule says it.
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
    // Same as regular: its numbers are its regular row's, and its rule says so, so it shows no figure.
    const detail =
      each.state === 'notKept' || atOwnCap || cellRule.kind === 'apart' ? null : formatKept(each);
    // A Max allocated event row at continuous footage's days says why, in a muted line under it.
    const note = cellRule.kind === 'space' ? noGainNote(each) : null;
    return [key, note === null ? { rule, detail } : { rule, detail, note }];
  });
  return Object.fromEntries(entries) as Record<CellKey, CellEstimate>;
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

/** What else the projection needs, from the settings: the strategy's days, the age limit and the event log's days. */
export function contextFromRead(
  read: (path: string) => SettingData | null,
  strategy: 'space' | 'days',
  limitBytes: number,
): RetentionContext {
  const total = numberOr(read('retention.total_days'), 30);
  const maxDays = read('retention.max_days');
  const logDays = read('logs.event_days');
  return {
    strategy,
    mainDays:
      read('retention.tiered') === true ? numberOr(read('retention.high_quality_days'), 14) : total,
    subDays: total,
    limitBytes,
    maxDays: typeof maxDays === 'number' ? maxDays : null,
    eventLogDays: typeof logDays === 'number' ? logDays : null,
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
): { days: number; capped: boolean; same: boolean } | null {
  if (room === null || cap === null) return null;
  if (!Number.isInteger(cap) || cap < 1 || cap > AGE_LIMIT_MAX_DAYS) return null;
  const { value, unit } = shown(room);
  const limit = unit === 'hours' ? cap * 24 : cap;
  return { days: room, capped: value > limit, same: value === limit };
}

/**
 * The camera's age-limit line in the one format: "Room for 12 d, capped at 7 d", "Room for 7 d, the same as the limit",
 * "Room for 5 d, less than the limit"; under 48 h in hours. Null with no room or a limit the field refuses.
 */
export function ageLimitLine(room: number | null, cap: number | null): string | null {
  const effect = ageLimitEffect(room, cap);
  if (effect === null || cap === null) return null;
  const t = getI18n().t;
  const days = short(effect.days);
  if (effect.capped) return t('retentionAgeLimit.capped', { days, cap: formatWholeDays(cap) });
  if (effect.same) return t('retentionAgeLimit.same', { days });
  return t('retentionAgeLimit.under', { days });
}

/**
 * The room the age-limit line compares: low quality's "fits" before the limit; a camera without a sub stream, high
 * quality's; under Events only (no regular footage kept), the events' room, which the limit cuts as well.
 */
export function ageLimitRoom(numbers: CellNumbers): number | null {
  return (
    numbers.regularLow.fits ??
    numbers.regularHigh.fits ??
    numbers.eventLow.fits ??
    numbers.eventHigh.fits ??
    null
  );
}

/**
 * One camera's numbers (the one helper of the per-camera table and the global page's range): its own streams that
 * record (a stream that stopped, or one it lacks, is neither drawn nor counted) under its own settings as `read` gives
 * them, the same rules as its Retention panel. `streams` are every camera's, budgets as the caller has them (a drafted
 * split reallocated). Null for a camera that records nothing.
 */
export function cameraNumbers({
  id,
  read,
  storage,
  streams,
  today,
}: {
  id: string;
  read: (path: string) => SettingData | null;
  storage: StorageHealth;
  streams: readonly StreamEstimate[];
  today: number;
}): CellNumbers | null {
  const own = streams.filter((stream) => stream.cameraId === id && !stream.settled);
  if (own.length === 0) return null;
  const strategy = storage.strategy;
  const maxDays = read('retention.max_days');
  return cellNumbers(
    gridOf(read, strategy),
    cameraCost(own, streams, read, strategy, storage.limitBytes),
    footageAges(own, today),
    strategy === 'space' && typeof maxDays === 'number' ? maxDays : null,
  );
}

/**
 * The global page's numbers, from each camera's own (`cameraNumbers`), never the cameras pooled into one: each row's
 * now is the shortest to the longest any camera keeps ("4 to 14 d"), and its limit likewise, so both agree with every
 * camera's own row. The limit is said only while a change is not saved (`preview`). The rules are the global grid's (`grid`); a camera that keeps a kind its own way
 * (events only, Same as continuous) counts where its footage is. With no camera worked out yet, nothing is estimated.
 */
export function acrossCameras(
  grid: GridState,
  cameras: readonly CellNumbers[],
  { preview = false }: { preview?: boolean } = {},
): CellNumbers {
  const merge = (key: CellKey): KeptNumbers => {
    const all = cameras.map((numbers) => numbers[key]);
    if (all.length > 0 && all.every((each) => each.state === 'noStream')) {
      return { now: null, fits: null, cap: null, state: 'noStream', across: true };
    }
    const counted = all.filter(
      (each) => each.state === undefined || each.state === 'sameAsRegular',
    );
    const nows = known(counted.map((each) => each.now));
    const now = nows.length === 0 ? null : Math.max(...nows);
    // A camera with no event rate is expected to keep the events it has; one with none has nothing to say.
    const rated = known(
      counted.map((each) => (each.noGain === 'noEvents' ? each.now : limitOf(each))),
    );
    const limits = rated.length > 0 ? rated : known(counted.map(limitOf));
    const caps = counted.map((each) => each.cap);
    const first = caps[0] ?? null;
    // One cap on every camera: "up to 12 h"; otherwise the shortest to the longest camera's limit.
    const oneCap = first !== null && caps.every((cap) => cap === first) ? first : null;
    const fits = known(counted.map((each) => each.fits));
    const reach: KeptNumbers =
      oneCap !== null
        ? { now, fits: fits.length === 0 ? null : Math.max(...fits), cap: oneCap }
        : {
            now,
            fits: limits.length === 0 ? null : Math.max(...limits),
            cap: null,
            ...(limits.length === 0 ? {} : { shortest: Math.min(...limits) }),
          };
    const short = counted.filter((each) => each.spaceShort === true);
    const targets = known(short.map((each) => each.target ?? null));
    const gainless = counted.length > 0 && counted.every((each) => each.noGain !== undefined);
    return {
      ...reach,
      ...(nows.length === 0 ? {} : { nowShortest: Math.min(...nows) }),
      across: true,
      ...(preview ? { preview: true } : {}),
      ...(short.length > 0 ? { spaceShort: true } : {}),
      ...(targets.length > 0 ? { target: Math.max(...targets) } : {}),
      ...(gainless
        ? {
            noGain: counted.every((each) => each.noGain === 'noEvents')
              ? ('noEvents' as const)
              : ('full' as const),
          }
        : {}),
    };
  };
  const notKept: KeptNumbers = { now: null, fits: null, cap: null, state: 'notKept', across: true };
  const regularHigh = grid.regularKept ? merge('regularHigh') : notKept;
  const regularLow = grid.regularKept ? merge('regularLow') : notKept;
  /** The global rule Same as continuous: the event row is its continuous row's, as on a camera. */
  const event = (key: 'eventHigh' | 'eventLow', regular: KeptNumbers): KeptNumbers => {
    const merged = merge(key);
    if (merged.state === 'noStream' || grid.cells[key].kind !== 'apart') return merged;
    if (regular.state === 'notKept') {
      return { ...merged, fits: null, cap: null, state: 'sameAsRegular' };
    }
    return { ...regular, now: merged.now, state: 'sameAsRegular' };
  };
  return {
    regularHigh,
    regularLow,
    eventHigh: event('eventHigh', regularHigh),
    eventLow: event('eventLow', regularLow),
  };
}
