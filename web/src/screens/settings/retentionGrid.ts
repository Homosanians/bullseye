import { getI18n } from 'react-i18next';
import { SETTING_DEFAULTS } from '../../api/settingDefaults';
import type { SettingData } from '../../api/types';
import { formatHistory } from './retentionPreview';

/*
 * The retention grid: four kinds of footage (regular and event, each in high and low quality), one keep rule each. The grid
 * is a view over the existing settings plus the four caps (`retention.cap_*`, in hours); it adds no setting of its own.
 *
 * The mapping, both ways (`gridOf` reads, `draftsFor` writes):
 *
 * Automatic (by space):
 * - A regular cell is As space allows when its cap is unset, else Up to its cap.
 * - Event cells: `event_mode` off reads both as Not kept apart. Otherwise a stream the `event_quality` covers is Up to its
 *   cap when one is set, else As space allows; a stream it does not cover is Not kept apart. A stored `days` mode reads as
 *   As space allows and is written back as `share` once an event cell is edited (a pre-release note: Automatic keeps event
 *   footage by its share only).
 * - Writes: `event_mode` off when both event cells are Not kept apart, else share; `event_quality` split, hq or lq; each
 *   cap its hours or unset.
 *
 * Fixed days:
 * - Regular high quality is Up to min(main days × 24, its cap), the main days being `high_quality_days` when tiered and
 *   `total_days` when not; regular low quality is Up to min(`total_days` × 24, its cap). Never As space allows.
 * - Event cells: the days mode reads Up to min(event days × 24, the cap); share reads As space allows, or Up to
 *   min(the stream's days × 24, the cap) when an event cap is set; off or a stream the quality leaves out reads Not
 *   kept apart. Writing the row as share clears both event caps.
 * - Writes: the day settings are whole days, so a cell of h hours writes ceil(h / 24) days, and a cap of h unless the days
 *   say h exactly. Tiered is on when high quality is shorter than low quality and off when they are equal, which leaves
 *   `high_quality_days` as it is.
 *
 * Both strategies:
 * - Regular footage is Not kept exactly when `recording.mode` is `events_only`. `recording.mode` is written only when
 *   that changes: `events_only`, or `always` coming back from it. A camera that does not record (`never`) never has its
 *   mode written by the grid, and `events.hold_window` is never written.
 * - Only what changed is written: the paths of the cells whose rule changed, and of those only the values that differ
 *   from what was read. An edit to one cell never pins the other cells' paths as a camera's own values.
 * - A grid the validation refuses, or one of the other strategy (a preset under Fixed days), writes nothing.
 */

export type CellKey = 'regularHigh' | 'regularLow' | 'eventHigh' | 'eventLow';
/** `apart` is for event cells only: "Not kept apart", the footage ages as regular footage does. */
export type CellRule = { kind: 'space' } | { kind: 'upTo'; hours: number } | { kind: 'apart' };
export type GridStrategy = 'space' | 'days';
export interface GridState {
  strategy: GridStrategy;
  regularKept: boolean;
  cells: Record<CellKey, CellRule>;
  /**
   * The values the grid was read from (`gridOf`), so `draftsFor` writes only what differs from them and knows a camera
   * that does not record. Absent on a grid made in the browser, such as a preset.
   */
  read?: Readonly<Record<string, SettingData | null>>;
}
export type PresetName = 'standard' | 'eventsOnly' | 'saver' | 'custom';

export const CELL_KEYS: readonly CellKey[] = ['regularHigh', 'regularLow', 'eventHigh', 'eventLow'];

export const CAP_PATHS: Record<CellKey, string> = {
  regularHigh: 'retention.cap_regular_hq',
  regularLow: 'retention.cap_regular_lq',
  eventHigh: 'retention.cap_event_hq',
  eventLow: 'retention.cap_event_lq',
};

const MODE = 'recording.mode';
const HOLD = 'events.hold_window';
const TIERED = 'retention.tiered';
const HQ_DAYS = 'retention.high_quality_days';
const TOTAL_DAYS = 'retention.total_days';
const EVENT_MODE = 'retention.event_mode';
const EVENT_QUALITY = 'retention.event_quality';
const EVENT_DAYS: Record<'eventHigh' | 'eventLow', string> = {
  eventHigh: 'retention.event_hq_days',
  eventLow: 'retention.event_lq_days',
};

/** Every path the grid reads or writes. `events.hold_window` is read with Events only, never written. */
export const GRID_PATHS: readonly string[] = [
  MODE,
  HOLD,
  TIERED,
  HQ_DAYS,
  TOTAL_DAYS,
  EVENT_MODE,
  EVENT_QUALITY,
  EVENT_DAYS.eventHigh,
  EVENT_DAYS.eventLow,
  ...CELL_KEYS.map((key) => CAP_PATHS[key]),
];

/** The longest cap, 3650 days in hours (`RetentionLimits.MaxCapDays`). */
export const MAX_CAP_HOURS = 3650 * 24;

/** The longest regular day setting under Fixed days, 100000 days in hours (`RetentionLimits.MaxDays`, the total days). */
export const MAX_DAYS_HOURS = 100_000 * 24;

/**
 * The longest a cell may say, in hours. Under Fixed days a regular cell is the total or high-quality days, which take up to
 * 100000 days; every other cell is a cap or the event days, 3650 days at most.
 */
export function maxHours(grid: GridState, key: CellKey): number {
  return grid.strategy === 'days' && (key === 'regularHigh' || key === 'regularLow')
    ? MAX_DAYS_HOURS
    : MAX_CAP_HOURS;
}

const SPACE: CellRule = { kind: 'space' };
const APART: CellRule = { kind: 'apart' };
const upTo = (hours: number): CellRule => ({ kind: 'upTo', hours });

const numberOr = (value: SettingData | null | undefined, fallback: number) =>
  typeof value === 'number' ? value : fallback;

/** The grid the settings say, under the strategy given (global only, so the caller passes it). */
export function gridOf(
  read: (path: string) => SettingData | null,
  strategy: GridStrategy,
): GridState {
  const values: Record<string, SettingData | null> = {};
  for (const path of GRID_PATHS) values[path] = read(path) ?? SETTING_DEFAULTS[path] ?? null;
  const cap = (key: CellKey) => {
    const value = values[CAP_PATHS[key]];
    return typeof value === 'number' ? value : null;
  };
  const mode = values[EVENT_MODE];
  const quality = values[EVENT_QUALITY];
  const covers = (key: 'eventHigh' | 'eventLow') =>
    mode !== 'off' && (quality === 'split' || quality === (key === 'eventHigh' ? 'hq' : 'lq'));

  const cells = {} as Record<CellKey, CellRule>;
  if (strategy === 'space') {
    for (const key of ['regularHigh', 'regularLow'] as const) {
      const hours = cap(key);
      cells[key] = hours === null ? SPACE : upTo(hours);
    }
    for (const key of ['eventHigh', 'eventLow'] as const) {
      const hours = cap(key);
      cells[key] = !covers(key) ? APART : hours === null ? SPACE : upTo(hours);
    }
  } else {
    const total = numberOr(values[TOTAL_DAYS], 30);
    const main = values[TIERED] === true ? numberOr(values[HQ_DAYS], total) : total;
    const bounded = (days: number, key: CellKey) => Math.min(days * 24, cap(key) ?? Infinity);
    cells.regularHigh = upTo(bounded(main, 'regularHigh'));
    cells.regularLow = upTo(bounded(total, 'regularLow'));
    for (const key of ['eventHigh', 'eventLow'] as const) {
      if (!covers(key)) cells[key] = APART;
      else if (mode === 'share') {
        // Share under Fixed days keeps event footage the stream's own days, uncapped by its regular cap but
        // shortened by the event cap (EventFootageRules).
        cells[key] =
          cap(key) === null ? SPACE : upTo(bounded(key === 'eventHigh' ? main : total, key));
      } else cells[key] = upTo(bounded(numberOr(values[EVENT_DAYS[key]], 30), key));
    }
  }
  return { strategy, regularKept: values[MODE] !== 'events_only', cells, read: values };
}

const sameRule = (a: CellRule, b: CellRule) =>
  a.kind === b.kind && (a.kind !== 'upTo' || b.kind !== 'upTo' || a.hours === b.hours);

const daysFor = (hours: number) => Math.max(1, Math.ceil(hours / 24));
/** The cap that goes with whole days: none when the days say the hours exactly. */
const capWith = (days: number, hours: number) => (days * 24 === hours ? null : hours);

/** Each stream the event cells keep apart, as `retention.event_quality` says it; null when neither is. */
function qualityOf(high: CellRule, low: CellRule): 'split' | 'hq' | 'lq' | null {
  const keepsHigh = high.kind !== 'apart';
  const keepsLow = low.kind !== 'apart';
  if (keepsHigh && keepsLow) return 'split';
  if (keepsHigh) return 'hq';
  if (keepsLow) return 'lq';
  return null;
}

/**
 * The settings to write to turn `before` into `next`: only the paths of the cells whose rule changed, and only where the
 * value differs from what `before` was read from. `null` unsets a path.
 */
export function draftsFor(
  next: GridState,
  before: GridState,
): ReadonlyArray<readonly [path: string, wire: SettingData | null]> {
  // A grid of the other strategy (a preset under Fixed days) or one the validation refuses writes nothing.
  if (next.strategy !== before.strategy) return [];
  if (CELL_KEYS.some((key) => cellProblem(next, key) !== null)) return [];
  const read = before.read;
  const wanted = new Map<string, SettingData | null>();
  const changed = (key: CellKey) => !sameRule(next.cells[key], before.cells[key]);

  if (next.regularKept !== before.regularKept && read?.[MODE] !== 'never') {
    if (!next.regularKept) wanted.set(MODE, 'events_only');
    else if (read === undefined || read[MODE] === 'events_only') wanted.set(MODE, 'always');
  }

  const { regularHigh, regularLow, eventHigh, eventLow } = next.cells;
  const eventsChanged = changed('eventHigh') || changed('eventLow');

  if (next.strategy === 'space') {
    for (const key of ['regularHigh', 'regularLow', 'eventHigh', 'eventLow'] as const) {
      const rule = next.cells[key];
      if (changed(key)) wanted.set(CAP_PATHS[key], rule.kind === 'upTo' ? rule.hours : null);
    }
    if (eventsChanged) {
      const quality = qualityOf(eventHigh, eventLow);
      wanted.set(EVENT_MODE, quality === null ? 'off' : 'share');
      if (quality !== null) wanted.set(EVENT_QUALITY, quality);
    }
  } else {
    if (
      (changed('regularHigh') || changed('regularLow')) &&
      regularHigh.kind === 'upTo' &&
      regularLow.kind === 'upTo'
    ) {
      const high = regularHigh.hours;
      const low = regularLow.hours;
      let total = numberOr(read?.[TOTAL_DAYS], daysFor(low));
      if (changed('regularLow')) {
        total = daysFor(low);
        wanted.set(TOTAL_DAYS, total);
        wanted.set(CAP_PATHS.regularLow, capWith(total, low));
      }
      const tiered = high < low;
      const wasTiered = read?.[TIERED] === true;
      wanted.set(TIERED, tiered);
      if (tiered) {
        if (changed('regularHigh') || !wasTiered) {
          const days = daysFor(high);
          wanted.set(HQ_DAYS, days);
          wanted.set(CAP_PATHS.regularHigh, capWith(days, high));
        }
      } else if (changed('regularHigh') || changed('regularLow') || wasTiered) {
        // Untiered, the main stream keeps the total days; its cap says the rest.
        wanted.set(CAP_PATHS.regularHigh, capWith(total, high));
      }
    }
    const kinds = new Set([eventHigh.kind, eventLow.kind]);
    if (eventsChanged && !(kinds.has('space') && kinds.has('upTo'))) {
      const quality = qualityOf(eventHigh, eventLow);
      const mode = quality === null ? 'off' : kinds.has('upTo') ? 'days' : 'share';
      const modeChanged = read === undefined || read[EVENT_MODE] !== mode;
      wanted.set(EVENT_MODE, mode);
      if (quality !== null) wanted.set(EVENT_QUALITY, quality);
      for (const key of ['eventHigh', 'eventLow'] as const) {
        const rule = next.cells[key];
        if (mode === 'share') {
          // As space allows under Fixed days is Share with no event cap: a cap left behind would still delete.
          wanted.set(CAP_PATHS[key], null);
        } else if (rule.kind === 'upTo' && (changed(key) || modeChanged)) {
          // A cell read from Share and a cap keeps its hours once the row turns to days.
          const days = daysFor(rule.hours);
          wanted.set(EVENT_DAYS[key], days);
          wanted.set(CAP_PATHS[key], capWith(days, rule.hours));
        } else if (changed(key)) {
          wanted.set(CAP_PATHS[key], null);
        }
      }
    }
  }

  return GRID_PATHS.filter(
    (path) => wanted.has(path) && (read === undefined || read[path] !== wanted.get(path)),
  ).map((path) => [path, wanted.get(path) ?? null] as const);
}

const PRESETS: Record<Exclude<PresetName, 'custom'>, Omit<GridState, 'read'>> = {
  standard: {
    strategy: 'space',
    regularKept: true,
    cells: { regularHigh: SPACE, regularLow: SPACE, eventHigh: APART, eventLow: APART },
  },
  eventsOnly: {
    strategy: 'space',
    regularKept: false,
    cells: { regularHigh: SPACE, regularLow: SPACE, eventHigh: SPACE, eventLow: SPACE },
  },
  saver: {
    strategy: 'space',
    regularKept: true,
    cells: { regularHigh: upTo(12), regularLow: SPACE, eventHigh: upTo(168), eventLow: APART },
  },
};

/** The grid a preset fills (Automatic only). */
export function presetGrid(name: Exclude<PresetName, 'custom'>): GridState {
  const preset = PRESETS[name];
  return { ...preset, cells: { ...preset.cells } };
}

/** The preset a grid matches; Custom for any other grid, and always under Fixed days. Events only ignores the regular row. */
export function presetOf(grid: GridState): PresetName {
  if (grid.strategy !== 'space') return 'custom';
  const matches = (name: Exclude<PresetName, 'custom'>, keys: readonly CellKey[]) => {
    const preset = PRESETS[name];
    return (
      grid.regularKept === preset.regularKept &&
      keys.every((key) => sameRule(grid.cells[key], preset.cells[key]))
    );
  };
  if (matches('eventsOnly', ['eventHigh', 'eventLow'])) return 'eventsOnly';
  if (matches('standard', CELL_KEYS)) return 'standard';
  if (matches('saver', CELL_KEYS)) return 'saver';
  return 'custom';
}

/** Why the cell's rule cannot be saved, in words for under the cell; null when it can. */
export function cellProblem(grid: GridState, key: CellKey): string | null {
  const rule = grid.cells[key];
  if (rule.kind === 'upTo') {
    if (rule.hours < 1) return getI18n().t('retentionGrid.problem.zero');
    if (!Number.isInteger(rule.hours)) return getI18n().t('retentionGrid.problem.wholeHours');
    const most = maxHours(grid, key);
    if (rule.hours > most) {
      return getI18n().t('retentionGrid.problem.tooLong', { days: most / 24 });
    }
    // Past 3650 days only whole days: the hours would need a cap, and a cap is 3650 days at most.
    if (rule.hours > MAX_CAP_HOURS && rule.hours % 24 !== 0) {
      return getI18n().t('retentionGrid.problem.wholeDays');
    }
  }
  if (grid.strategy !== 'days') return null;
  if (key === 'regularHigh' || key === 'regularLow') {
    if (rule.kind !== 'upTo') return getI18n().t('retentionGrid.problem.needsTime');
    const low = grid.cells.regularLow;
    if (key === 'regularHigh' && low.kind === 'upTo' && rule.hours > low.hours) {
      return getI18n().t('retentionGrid.problem.hqOverLq');
    }
    return null;
  }
  const kinds = new Set([grid.cells.eventHigh.kind, grid.cells.eventLow.kind]);
  if (rule.kind !== 'apart' && kinds.has('space') && kinds.has('upTo')) {
    return getI18n().t('retentionGrid.problem.eventMix');
  }
  return null;
}

/** A cap as a person reads it: hours under 48, whole days from 48, hours again when the days are not whole. */
export function formatCap(hours: number): string {
  if (hours >= 48 && hours % 24 === 0)
    return getI18n().t('retentionGrid.cap.days', { days: hours / 24 });
  return getI18n().t('retentionGrid.cap.hours', { hours });
}

/** The cell set back to what it inherits; the other cells keep their rules. */
export function resetCell(grid: GridState, inherited: GridState, key: CellKey): GridState {
  return { ...grid, cells: { ...grid.cells, [key]: inherited.cells[key] } };
}

/** A cell's name, "Regular, high quality", for its button and the problem under it. */
export function cellName(key: CellKey): string {
  if (key === 'regularHigh') return getI18n().t('retentionGrid.cell.regularHigh');
  if (key === 'regularLow') return getI18n().t('retentionGrid.cell.regularLow');
  if (key === 'eventHigh') return getI18n().t('retentionGrid.cell.eventHigh');
  return getI18n().t('retentionGrid.cell.eventLow');
}

/** The grid's row and column heads: Regular, Events; High quality, Low quality. */
export function rowName(row: 'regular' | 'events'): string {
  return row === 'regular'
    ? getI18n().t('retentionGrid.row.regular')
    : getI18n().t('retentionGrid.row.events');
}

export function qualityName(quality: 'high' | 'low'): string {
  return quality === 'high'
    ? getI18n().t('retentionGrid.quality.high')
    : getI18n().t('retentionGrid.quality.low');
}

/** A preset's name: Standard, Events only, Saver, Custom. */
export function presetName(name: PresetName): string {
  if (name === 'standard') return getI18n().t('retentionGrid.preset.standard');
  if (name === 'eventsOnly') return getI18n().t('retentionGrid.preset.eventsOnly');
  if (name === 'saver') return getI18n().t('retentionGrid.preset.saver');
  return getI18n().t('retentionGrid.preset.custom');
}

/** The strategy as the camera panel says it: global only, so text, not a toggle. */
export function strategyText(strategy: GridStrategy): string {
  return strategy === 'space'
    ? getI18n().t('retentionGrid.strategy.space')
    : getI18n().t('retentionGrid.strategy.days');
}

/** What a cell shows: its rule, and the estimate under it (null while there is none). */
export interface CellEstimate {
  rule: string;
  detail: string | null;
}

/**
 * What each cell shows. `room` is the days the space has for each stream (`previewHistory`), `events` how far each
 * stream's event footage reaches (`eventCost`), both null while estimating; `maxDays` is the age limit, which bounds every
 * estimate. A capped regular cell shows its room; an event cell lives at least as long as its regular cell (owner,
 * 2026-11-28: an event never goes before the regular footage around it), so it shows the longer of the two.
 */
export function cellEstimates(
  grid: GridState,
  room: { high: number | null; low: number | null },
  events: { high: number | null; low: number | null },
  maxDays: number | null,
): Record<CellKey, CellEstimate> {
  const bound = (days: number) => (maxDays === null ? days : Math.min(days, maxDays));
  const about = (days: number) =>
    getI18n().t('retentionGrid.about', { days: formatHistory(bound(days)) });
  const ruleText = (rule: CellRule) => {
    if (rule.kind === 'space') return getI18n().t('retentionGrid.rule.space');
    if (rule.kind === 'apart') return getI18n().t('retentionGrid.rule.apart');
    return getI18n().t('retentionGrid.rule.upTo', { cap: formatCap(rule.hours) });
  };

  /** How long the stream's regular footage lives, in days; null while unknown or when it is not kept. */
  const regularLife = (rule: CellRule, roomDays: number | null): number | null => {
    if (!grid.regularKept) return null;
    if (rule.kind === 'upTo') return Math.min(rule.hours / 24, roomDays ?? Infinity);
    return roomDays;
  };

  const regular = (rule: CellRule, roomDays: number | null): CellEstimate => {
    if (!grid.regularKept) return { rule: getI18n().t('retentionGrid.notKept'), detail: null };
    if (roomDays === null) return { rule: ruleText(rule), detail: null };
    if (rule.kind === 'upTo' && grid.strategy === 'days') {
      // Under Fixed days the cell is the age: the room is said only when space runs out first.
      return {
        rule: ruleText(rule),
        detail:
          roomDays < rule.hours / 24
            ? getI18n().t('retentionGrid.roomShort', { days: formatHistory(roomDays) })
            : null,
      };
    }
    if (rule.kind === 'upTo') {
      return {
        rule: ruleText(rule),
        detail: getI18n().t('retentionGrid.room', { days: formatHistory(bound(roomDays)) }),
      };
    }
    return { rule: ruleText(rule), detail: about(roomDays) };
  };

  /** Fixed days: the stream's own days, before its regular cap; null when the grid was not read from settings. */
  const streamDays = (stream: 'high' | 'low'): number | null => {
    const read = grid.read;
    if (read === undefined) return null;
    const total = numberOr(read[TOTAL_DAYS], 30);
    return stream === 'high' && read[TIERED] === true ? numberOr(read[HQ_DAYS], total) : total;
  };

  const event = (
    rule: CellRule,
    own: CellRule,
    roomDays: number | null,
    reach: number | null,
    stream: 'high' | 'low',
  ) => {
    if (rule.kind === 'apart') {
      return { rule: ruleText(rule), detail: getI18n().t('retentionGrid.sameAsRegular') };
    }
    // Share under Fixed days keeps event footage the stream's own days, uncapped by its regular cap
    // (EventFootageRules); the regular cell's life still bounds it from below.
    const kept =
      rule.kind === 'upTo'
        ? Math.min(rule.hours / 24, reach ?? rule.hours / 24)
        : grid.strategy === 'days'
          ? streamDays(stream)
          : reach;
    const lives = [kept, regularLife(own, roomDays)].filter(
      (days): days is number => days !== null,
    );
    return { rule: ruleText(rule), detail: lives.length === 0 ? null : about(Math.max(...lives)) };
  };

  const { regularHigh, regularLow, eventHigh, eventLow } = grid.cells;
  return {
    regularHigh: regular(regularHigh, room.high),
    regularLow: regular(regularLow, room.low),
    eventHigh: event(eventHigh, regularHigh, room.high, events.high, 'high'),
    eventLow: event(eventLow, regularLow, room.low, events.low, 'low'),
  };
}
