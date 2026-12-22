import { TriangleAlert } from 'lucide-react';
import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { Health, SettingData, StreamEstimate } from '../../api/types';
import { SettingNote, SettingSubheading } from '../../components/SettingRow';
import { current, type Layer } from './fields';
import {
  CAP_PATHS,
  CELL_KEYS,
  GRID_PATHS,
  cellName,
  cellProblem,
  draftsFor,
  gridOf,
  gridOwnPaths,
  resetCell,
  type CellKey,
  type CellRule,
  type GridState,
  type GridStrategy,
} from './retentionGrid';
import { useRetentionGridEdit, type RetentionGridEditReport } from './retentionGridEdit';
import { RetentionGrid } from './RetentionGridView';
import {
  acrossCameras,
  cameraNumbers,
  cellNumbers,
  footageAges,
  keptEstimates,
} from './retentionNumbers';
import { laneRange } from './retentionCalendar';
import { SETTING_DEFAULTS } from '../../api/settingDefaults';
import { RetentionTimeline } from './RetentionTimeline';
import { useEventFootageCost } from './RetentionEvents';
import { eventLogCapDays } from './EventLogCap';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

/*
 * "Kept footage": the retention grid on the global Retention page and a camera's Retention
 * panel, in place of the day rows, the event footage mode and its days. The screen holds the grid's drafts as the
 * grid's contract says (`useRetentionGridEdit`, components.md "Added for the retention grid").
 *
 * The scope's drafts are the grid's one record (PR 530 review): the grid is read from the saved values and the scope's
 * drafts on its paths at every render, so it survives a remount (a visit to another page, a camera's tab); every report
 * clears all of the grid's paths in the scope and writes exactly what it reports; a held grid is a draft too.
 */

/**
 * The row the settings search files the grid under (one entry, "Kept footage"), and the path its heading carries.
 * Every other path the grid writes is on its cell (`data-setting-paths`).
 */
export const KEPT_FOOTAGE_PATH = 'retention.total_days';

/**
 * Not a setting: the draft that holds a grid with a problem, the grid itself as its wire (JSON). It is never complete, so
 * the Save bar keeps Save off and says why (`reason`); it counts as an unsaved change, so Discard is offered and drops
 * it. Never sent: an incomplete layer is not saved. A remount reads the held grid back from it.
 */
export const GRID_HOLD_PATH = 'retention.grid';

const MODE = 'recording.mode';
const HOLD_WINDOW = 'events.hold_window';
const TIERED = 'retention.tiered';
const HQ_DAYS = 'retention.high_quality_days';
const TOTAL_DAYS = 'retention.total_days';
const EVENT_MODE = 'retention.event_mode';
const EVENT_QUALITY = 'retention.event_quality';
const EVENT_DAYS: Record<'eventHigh' | 'eventLow', string> = {
  eventHigh: 'retention.event_hq_days',
  eventLow: 'retention.event_lq_days',
};

/** Every setting the grid writes: a report clears them all and writes what it says. `recording.mode` is shared (below). */
const OWNED = GRID_PATHS.filter((path) => path !== HOLD_WINDOW && path !== MODE);

/** Whether a change of the setting changes how long footage is kept: then the page previews it, not for another page's. */
const movesFootage = (path: string) =>
  path.startsWith('retention.') ||
  path === MODE ||
  path === HOLD_WINDOW ||
  path === 'logs.event_days';

const isEvent = (key: CellKey): key is 'eventHigh' | 'eventLow' =>
  key === 'eventHigh' || key === 'eventLow';
const rowOf = (key: CellKey): readonly CellKey[] =>
  isEvent(key) ? ['eventHigh', 'eventLow'] : ['regularHigh', 'regularLow'];

/** The settings a cell is read from or writes, its row's shared ones included; `tiered` says the main stream's days. */
function pathsOf(key: CellKey, strategy: GridStrategy, tiered: boolean): string[] {
  const cap = CAP_PATHS[key];
  if (isEvent(key)) {
    return strategy === 'space'
      ? [cap, EVENT_MODE, EVENT_QUALITY]
      : [cap, EVENT_DAYS[key], EVENT_MODE, EVENT_QUALITY];
  }
  if (strategy === 'space') return [cap];
  if (key === 'regularLow') return [cap, TOTAL_DAYS];
  return tiered ? [cap, HQ_DAYS, TIERED] : [cap, TOTAL_DAYS, TIERED];
}

const same = (a: SettingData | null | undefined, b: SettingData | null | undefined) =>
  JSON.stringify(a ?? null) === JSON.stringify(b ?? null);

const sameRule = (a: CellRule, b: CellRule) => JSON.stringify(a) === JSON.stringify(b);

/** The event qualities a row keeps apart, as `retention.event_quality` says it; null when neither. */
function qualityOf(high: CellRule, low: CellRule): 'split' | 'hq' | 'lq' | null {
  const keepsHigh = high.kind !== 'apart';
  const keepsLow = low.kind !== 'apart';
  if (keepsHigh && keepsLow) return 'split';
  if (keepsHigh) return 'hq';
  if (keepsLow) return 'lq';
  return null;
}

/** The held grid a hold draft carries, or null. */
function heldOf(wire: SettingData | null | undefined): GridState | null {
  if (typeof wire !== 'string') return null;
  try {
    return JSON.parse(wire) as GridState;
  } catch {
    return null;
  }
}

/**
 * The grid of one layer. `strategy` is the one on screen: the global page's choice saved or not, a camera's the global
 * layer's. Both the saved grid and the drafted grid are read under it, so an edit after an unsaved switch writes.
 */

export function KeptFootage({
  scope,
  layer,
  strategy,
  health,
  cameraId,
  adjust,
  cameraOwn,
}: {
  scope: SettingsScope;
  layer: Layer;
  strategy: GridStrategy;
  /** The global page's health, for the estimates; read here otherwise. */
  health?: Health | null;
  cameraId?: string;
  /** Under Automatic, the streams' budgets as the drafted split divides them: the rows preview what it is expected to give. */
  adjust?: (streams: readonly StreamEstimate[]) => readonly StreamEstimate[];
  /**
   * The global page: each camera's own values (set on it), for the rows and the lanes, each camera worked out on its
   * own and shown as the range across cameras; where a camera inherits, the global layer on screen says, its draft
   * included.
   */
  cameraOwn?: ReadonlyMap<string, ReadonlyMap<string, SettingData | null>>;
}) {
  const { t } = useTranslation('core');
  const [drawn] = useState(() => Date.now());
  const saved = gridOf((path) => scope.stored(path)?.value ?? null, strategy);
  const drafted = gridOf((path) => current(scope, path), strategy);
  const inherited = gridOf((path) => scope.inherited(path) ?? null, strategy);
  const held = heldOf(scope.draft[GRID_HOLD_PATH]?.wire);
  // A grid held under the other strategy (switched since) is no longer the one on screen.
  const shown = held !== null && held.strategy === strategy ? held : drafted;
  const tiered = current(scope, TIERED) === true;

  /** Writes a value: on a camera the inherited one is inheriting (a `{ wire }` would pin it as the camera's own). */
  const write = (path: string, wire: SettingData | null) => {
    if (layer === 'camera' && same(wire, scope.inherited(path))) {
      scope.reset(path);
      return;
    }
    scope.setDraft(path, {
      wire,
      complete: true,
      ...(typeof wire === 'number' ? { text: String(wire) } : {}),
    });
  };

  /** What the recording mode's draft says: its value, or the inherited one for a reset; undefined with no draft. */
  const modeDrafted = () => {
    const mode = scope.draft[MODE];
    if (mode === undefined) return undefined;
    return mode.inherit ? scope.inherited(MODE) : mode.wire;
  };

  /**
   * Clears the grid's paths in the scope, all but `keep`. `recording.mode` is the Recording rows' too: its draft (a value or
   * a reset to the inherited mode) goes only when it says another Kept than the grid now does (a `never` from Recording
   * stays).
   */
  const clear = (grid: GridState, keep: ReadonlySet<string>) => {
    for (const path of OWNED) {
      if (!keep.has(path) && scope.draft[path] !== undefined) scope.forget(path);
    }
    // A reset of it from the Recording rows says the inherited mode: it goes too when that disagrees. A `never` is the
    // Recording rows' and always stays.
    const mode = scope.draft[MODE];
    const says = modeDrafted();
    if (
      !keep.has(MODE) &&
      mode !== undefined &&
      says !== 'never' &&
      (says === 'events_only') !== !grid.regularKept
    ) {
      scope.forget(MODE);
    }
  };

  /**
   * The resets an edit leaves in place: a path reset to inheriting whose cells the edit did not change. A camera's own
   * value equal to the global one changes no rule, so the report cannot carry its reset.
   */
  const keptResets = (before: GridState, next: GridState, reported: ReadonlySet<string>) => {
    const keep = new Set<string>();
    for (const path of [...OWNED, MODE]) {
      if (reported.has(path) || scope.draft[path]?.inherit !== true) continue;
      const touched =
        path === MODE
          ? before.regularKept !== next.regularKept
          : CELL_KEYS.some(
              (key) =>
                (pathsOf(key, strategy, true).includes(path) ||
                  pathsOf(key, strategy, false).includes(path)) &&
                !sameRule(before.cells[key], next.cells[key]),
            );
      if (!touched) keep.add(path);
    }
    return keep;
  };

  const firstProblem = (grid: GridState) => {
    for (const key of CELL_KEYS) {
      const problem = cellProblem(grid, key);
      if (problem !== null) return t('retentionGrid.problemOf', { cell: cellName(key), problem });
    }
    return undefined;
  };

  const onEdit = (report: RetentionGridEditReport) => {
    const reported = new Set(report.drafts.map(([path]) => path));
    const keep = keptResets(shown, report.grid, reported);
    // Nothing the grid drafted before may stay beside what it reports now, held or not.
    clear(report.grid, keep);
    if (report.blocked) {
      const reason = firstProblem(report.grid);
      scope.setDraft(GRID_HOLD_PATH, {
        wire: JSON.stringify(report.grid),
        complete: false,
        ...(reason !== undefined ? { reason } : {}),
      });
      return;
    }
    scope.forget(GRID_HOLD_PATH);
    for (const [path, wire] of report.drafts) {
      // A camera that does not record, as drafted or as inherited by a reset, is never made to by the grid.
      if (path === MODE && modeDrafted() === 'never') continue;
      write(path, wire);
    }
  };

  const edit = useRetentionGridEdit({ saved, drafted, onEdit });

  // Discard (or a reload) dropped the hold: the edit hook drops what it held too.
  const holding = scope.draft[GRID_HOLD_PATH] !== undefined;
  const { blocked, discard } = edit;
  useEffect(() => {
    if (blocked && !holding) discard();
  }, [blocked, holding, discard]);
  // A grid held under the other strategy (switched since) is not on screen: its problem must not keep Save off.
  const stale = held !== null && held.strategy !== strategy;
  const { forget } = scope;
  useEffect(() => {
    if (stale) {
      forget(GRID_HOLD_PATH);
      discard();
    }
  }, [stale, forget, discard]);

  /**
   * A reset is an edit of the cell to its inherited rule (PR 530 review). Its paths are read as the inherited grid has
   * them (the global tiered, not the camera's), and each goes back to inheriting, but for what the other cell of the row
   * still needs (the event mode and quality). When that leaves the row refused (a mixed Fixed-days event row, high
   * quality past low quality), or an event row at the global rule anyway, the whole row inherits. A reset never changes
   * the other cell: when inheriting a shared path would, the row is written as the reset grid says instead.
   */
  const onReset = (key: CellKey) => {
    const inheritedTiered = scope.inherited(TIERED) === true;
    const row = rowOf(key);
    const rowPaths = [
      ...new Set(
        // Tiered or not: the reset may write the high-quality days of a row that has none yet.
        row.flatMap((each) => [
          ...pathsOf(each, strategy, true),
          ...pathsOf(each, strategy, false),
        ]),
      ),
    ];
    const targets = new Map<string, SettingData | null>();
    for (const path of pathsOf(key, strategy, inheritedTiered)) {
      targets.set(path, scope.inherited(path) ?? null);
    }
    const next = resetCell(shown, inherited, key);
    if (isEvent(key)) {
      const quality = qualityOf(next.cells.eventHigh, next.cells.eventLow);
      const kinds = new Set([next.cells.eventHigh.kind, next.cells.eventLow.kind]);
      const mode =
        quality === null ? 'off' : strategy === 'space' || !kinds.has('upTo') ? 'share' : 'days';
      targets.set(EVENT_MODE, mode);
      if (quality !== null) targets.set(EVENT_QUALITY, quality);
    }
    const value = (path: string) => (targets.has(path) ? targets.get(path) : current(scope, path));
    const result = gridOf((path) => value(path) ?? null, strategy);
    const refused = row.some(
      (each) => cellProblem(next, each) !== null || cellProblem(result, each) !== null,
    );
    // An event row the reset leaves at the global rule (read before any shared path is inherited) shares nothing of
    // its own: its mode and quality inherit too.
    const global =
      isEvent(key) && row.every((each) => sameRule(next.cells[each], inherited.cells[each]));
    if (refused || global) {
      for (const path of rowPaths) targets.set(path, scope.inherited(path) ?? null);
    } else if (
      row.some((each) => each !== key && !sameRule(result.cells[each], next.cells[each]))
    ) {
      // Inheriting a shared path (the total days of an untiered layer) would change the other cell: a reset never does.
      // The row is written as the reset grid says it, from what is saved (high quality apart, low quality as it was).
      for (const path of rowPaths) if (scope.draft[path] !== undefined) scope.forget(path);
      targets.clear();
      for (const [path, wire] of draftsFor(next, saved)) {
        if (rowPaths.includes(path)) targets.set(path, wire);
      }
    }
    scope.forget(GRID_HOLD_PATH);
    discard();
    for (const [path, wire] of targets) {
      if (same(wire, scope.inherited(path))) scope.reset(path);
      else write(path, wire);
    }
  };

  /** A path set on this camera, or edited to a value it does not inherit anyway. */
  const own = (path: string) => {
    const draft = scope.draft[path];
    if (draft?.inherit) return false;
    if (draft !== undefined) {
      if (scope.followsInherited(path, draft.wire)) return false;
      return (
        scope.stored(path)?.source === 'camera' ||
        !same(draft.wire, scope.stored(path)?.value ?? null)
      );
    }
    return scope.stored(path)?.source === 'camera';
  };
  /**
   * Global on a camera: chosen while it holds none of the grid's paths and no held grid. Pressing it is the cells' resets
   * at once: each path of its own back to inheriting (a draft Save sends as `inherit`), every other draft of the grid's
   * dropped. A `never` from the Recording rows is never touched.
   */
  const ownPaths =
    layer === 'camera'
      ? gridOwnPaths(own, current(scope, MODE), scope.inherited(MODE) ?? null)
      : [];
  const global =
    layer === 'camera'
      ? {
          selected: held === null && ownPaths.length === 0,
          onSelect: () => {
            scope.forget(GRID_HOLD_PATH);
            discard();
            for (const path of OWNED) {
              if (!ownPaths.includes(path) && scope.draft[path] !== undefined) scope.forget(path);
            }
            for (const path of ownPaths) {
              if (scope.stored(path)?.source === 'camera') scope.reset(path);
              else scope.forget(path);
            }
          },
        }
      : undefined;
  const shared = new Set([EVENT_MODE, EVENT_QUALITY, TIERED, TOTAL_DAYS]);
  const marks = Object.fromEntries(
    CELL_KEYS.map((key) => {
      const paths = pathsOf(key, strategy, tiered);
      // A cell is the camera's when a path of its own is, or a path it shares is and its rule is not the global one.
      const overridden =
        layer === 'camera' &&
        paths.some(
          (path) =>
            own(path) && (!shared.has(path) || !sameRule(shown.cells[key], inherited.cells[key])),
        );
      const error = paths.map((path) => scope.errors[path]).find((text) => text !== undefined);
      return [key, { overridden, ...(error !== undefined ? { error } : {}) }];
    }),
  ) as Record<CellKey, { overridden: boolean; error?: string }>;
  const cellPaths = Object.fromEntries(
    CELL_KEYS.map((key) => [key, pathsOf(key, strategy, tiered)]),
  ) as Record<CellKey, string[]>;

  const { cost, short, streams, deleted } = useEventFootageCost({
    scope,
    layer,
    strategy,
    health,
    cameraId,
    ...(adjust ? { adjust } : {}),
  });
  const maxDays = current(scope, 'retention.max_days');
  // The global page: each camera worked out on its own, from its own settings and streams, as its panel and the
  // per-camera table do; never the cameras pooled into one (a pooled share gives numbers no camera has).
  // The draft as a key: the numbers follow every edit of the global layer (Saver, Events only, the split).
  const draftKey = JSON.stringify(scope.draft);
  const cameras = useMemo(() => {
    if (cameraOwn === undefined) return undefined;
    const storage = health?.storage;
    // Not read yet, or read under the other strategy: nothing is estimated, never a pooled number.
    if (!storage || storage.strategy !== strategy) return [];
    const all = adjust ? adjust(storage.streams) : storage.streams;
    const gone = new Set(storage.deletedCameras.map((camera) => camera.cameraId));
    return [...cameraOwn].flatMap(([id, own]) => {
      if (gone.has(id)) return [];
      // A camera's own value, else what the global layer on screen says (its draft included), else the default.
      const read = (path: string): SettingData | null =>
        own.has(path)
          ? (own.get(path) ?? null)
          : (current(scope, path) ?? SETTING_DEFAULTS[path] ?? null);
      const numbers = cameraNumbers({ id, read, storage, streams: all, today: drawn });
      return numbers === null ? [] : [numbers];
    });
    // eslint-disable-next-line react-hooks/exhaustive-deps -- the scope is read through the draft's key
  }, [cameraOwn, health, strategy, drawn, adjust, draftKey, scope.settings]);
  // Look C: one source for the timeline and the rows; on the global page the cameras' range, and what a change
  // not saved yet is expected to give.
  const numbers =
    cameras === undefined
      ? cellNumbers(
          shown,
          cost,
          footageAges(streams, drawn, deleted),
          strategy === 'space' && typeof maxDays === 'number' ? maxDays : null,
        )
      : acrossCameras(shown, cameras, { preview: scope.changed().some(movesFootage) });
  const estimates = keptEstimates(shown, numbers);
  // A camera just added is estimated from what it records now until an hour is measured: the timeline says so once.
  const provisional = streams.some((stream) => stream.provisional === true && !stream.settled);
  const ranges =
    cameras === undefined
      ? undefined
      : { high: laneRange(cameras, 'high'), low: laneRange(cameras, 'low') };

  // The heading's mark: any cell set on this camera; the resets are the cells'.
  const marked = layer === 'camera' && CELL_KEYS.some((key) => marks[key].overridden);
  return (
    // Its own section (PR 533 review): a hairline above, so it never reads as Storage per camera's content.
    <div className={styles.keptSection}>
      <SettingSubheading path={KEPT_FOOTAGE_PATH} info={t('retentionGrid.info')} marked={marked}>
        {t('retentionGrid.label')}
      </SettingSubheading>
      <RetentionGrid
        header={
          <RetentionTimeline
            numbers={numbers}
            today={drawn}
            provisional={provisional}
            {...(ranges !== undefined ? { ranges } : {})}
          />
        }
        grid={shown}
        estimates={estimates}
        marks={marks}
        presets={strategy === 'space'}
        onChange={edit.change}
        custom={edit.custom}
        cellPaths={cellPaths}
        eventLogDays={eventLogCapDays(scope, strategy)}
        {...(layer === 'camera' ? { onReset } : {})}
        {...(global ? { global } : {})}
      />
      {short !== null && <SettingNote icon={TriangleAlert}>{short}</SettingNote>}
    </div>
  );
}
