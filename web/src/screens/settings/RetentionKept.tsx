import { TriangleAlert } from 'lucide-react';
import { useEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import type { Health, SettingData } from '../../api/types';
import { SettingNote, SettingSubheading } from '../../components/SettingRow';
import { current, type Layer } from './fields';
import {
  CAP_PATHS,
  CELL_KEYS,
  cellEstimates,
  draftsFor,
  gridOf,
  resetCell,
  type CellKey,
  type GridState,
  type GridStrategy,
} from './retentionGrid';
import { useRetentionGridEdit, type RetentionGridEditReport } from './retentionGridEdit';
import { RetentionGrid } from './RetentionGridView';
import { useEventFootageCost } from './RetentionEvents';
import type { SettingsScope } from './useSettingsScope';

/*
 * "Kept footage" (retention grid plan, Task 6): the retention grid on the global Retention page and a camera's Retention
 * panel, in place of the day rows, the event footage mode and its days. The screen holds the grid's drafts as the
 * grid's contract says (`useRetentionGridEdit`, components.md "Added for the retention grid").
 */

/**
 * The row the settings search files the grid under (one entry, "Kept footage"), and the path its heading carries.
 * Every other path the grid writes is on its cell (`data-setting-paths`).
 */
export const KEPT_FOOTAGE_PATH = 'retention.total_days';

/**
 * Not a setting: the draft that stands for a grid held with a problem. It is never complete, so the Save bar keeps Save
 * off while it is there, and it counts as an unsaved change, so Discard is offered; Discard drops it, and the grid then
 * drops what it held (`discard`). Never sent: an incomplete layer is not saved.
 */
export const GRID_HOLD_PATH = 'retention.grid';

const TIERED = 'retention.tiered';
const HQ_DAYS = 'retention.high_quality_days';
const TOTAL_DAYS = 'retention.total_days';
const EVENT_MODE = 'retention.event_mode';
const EVENT_QUALITY = 'retention.event_quality';
const EVENT_DAYS: Record<'eventHigh' | 'eventLow', string> = {
  eventHigh: 'retention.event_hq_days',
  eventLow: 'retention.event_lq_days',
};

const isEvent = (key: CellKey): key is 'eventHigh' | 'eventLow' =>
  key === 'eventHigh' || key === 'eventLow';

/** The paths that are the cell's alone: a reset returns them to inheriting. */
function ownPaths(key: CellKey, strategy: GridStrategy, tiered: boolean): string[] {
  const cap = CAP_PATHS[key];
  if (strategy === 'space') return [cap];
  if (key === 'regularHigh') return tiered ? [cap, HQ_DAYS] : [cap];
  if (key === 'regularLow') return [cap, TOTAL_DAYS];
  return [cap, EVENT_DAYS[key]];
}

/** The paths the cell shares with the other cell of its row: a reset keeps the other cell's rule through them. */
function sharedPaths(key: CellKey, strategy: GridStrategy, tiered: boolean): string[] {
  if (isEvent(key)) return [EVENT_MODE, EVENT_QUALITY];
  if (strategy === 'space') return [];
  // Untiered, the main stream keeps the total days.
  return key === 'regularHigh' && !tiered ? [TIERED, TOTAL_DAYS] : [TIERED];
}

const same = (a: SettingData | null | undefined, b: SettingData | null | undefined) =>
  JSON.stringify(a ?? null) === JSON.stringify(b ?? null);

const sameRule = (grid: GridState, other: GridState, key: CellKey) =>
  JSON.stringify(grid.cells[key]) === JSON.stringify(other.cells[key]);

/**
 * The grid of one layer. `strategy` is the one on screen: the global page's choice saved or not, a camera's the global
 * layer's (Q8). Both the saved grid and the drafted grid are read under it, so an edit after an unsaved switch writes.
 */
export function KeptFootage({
  scope,
  layer,
  strategy,
  health,
  cameraId,
}: {
  scope: SettingsScope;
  layer: Layer;
  strategy: GridStrategy;
  /** The global page's health, for the estimates; read here otherwise. */
  health?: Health | null;
  cameraId?: string;
}) {
  const { t } = useTranslation('core');
  const saved = gridOf((path) => scope.stored(path)?.value ?? null, strategy);
  const drafted = gridOf((path) => current(scope, path), strategy);
  const inherited = gridOf((path) => scope.inherited(path) ?? null, strategy);
  const tiered = current(scope, TIERED) === true;

  // What the grid itself drafted, by path, so a later report replaces it and nothing else: the camera's Recording rows
  // edit `recording.mode` too.
  const drafts = useRef(new Map<string, SettingData | null>());
  const forgetOwn = (path: string) => {
    const wrote = drafts.current.get(path);
    drafts.current.delete(path);
    const edit = scope.draft[path];
    if (edit !== undefined && wrote !== undefined && same(edit.wire, wrote)) scope.forget(path);
  };
  /** A value the grid writes: on a camera, the inherited value is inheriting (a `{ wire }` would pin it). */
  const write = (path: string, wire: SettingData | null) => {
    if (layer === 'camera' && same(wire, scope.inherited(path))) {
      scope.reset(path);
      drafts.current.set(path, scope.inherited(path) ?? null);
      return;
    }
    scope.setDraft(path, {
      wire,
      complete: true,
      ...(typeof wire === 'number' ? { text: String(wire) } : {}),
    });
    drafts.current.set(path, wire);
  };

  // The paths a cell's reset returned to inheriting. A reset stays until an edit writes its path: a camera's own
  // value equal to the global one is no change of the grid, so no report carries it, and dropping the reset with the
  // grid's other drafts would leave the camera pinned.
  const resets = useRef(new Set<string>());

  const onEdit = (report: RetentionGridEditReport) => {
    if (report.blocked) {
      // Nothing the grid drafted before a problem may be saved; the hold keeps Save off.
      for (const path of [...drafts.current.keys()]) if (!resets.current.has(path)) forgetOwn(path);
      scope.setDraft(GRID_HOLD_PATH, { wire: 'held', complete: false });
      return;
    }
    scope.forget(GRID_HOLD_PATH);
    const next = new Map(report.drafts);
    for (const path of [...drafts.current.keys()]) {
      if (!next.has(path) && !resets.current.has(path)) forgetOwn(path);
    }
    for (const [path, wire] of report.drafts) {
      resets.current.delete(path);
      write(path, wire);
    }
  };

  const edit = useRetentionGridEdit({ saved, drafted, onEdit });

  // Discard (or a reload) dropped the hold: the grid drops what it held, and shows the drafts again.
  const held = scope.draft[GRID_HOLD_PATH] !== undefined;
  const { blocked, discard } = edit;
  useEffect(() => {
    if (blocked && !held) discard();
  }, [blocked, held, discard]);

  /**
   * The cell back to inheriting (controller note on PR 527): its own paths through the settings reset, never through
   * `draftsFor`, which would pin each of them to the camera's value now. What it shares with the other cell of its row is
   * written for the rule the other cell keeps.
   */
  const onReset = (key: CellKey) => {
    const next = resetCell(edit.grid, inherited, key);
    for (const path of ownPaths(key, strategy, tiered)) {
      scope.reset(path);
      drafts.current.set(path, scope.inherited(path) ?? null);
      resets.current.add(path);
    }
    const shared = sharedPaths(key, strategy, tiered);
    const wanted = new Map(draftsFor(next, saved).filter(([path]) => shared.includes(path)));
    for (const path of shared) {
      const wire = wanted.get(path);
      const stored = scope.stored(path);
      if (wire !== undefined) write(path, wire);
      else if (stored?.source === 'camera' && same(stored.value, scope.inherited(path))) {
        // The camera's own value is the global one: the row follows it again.
        scope.reset(path);
        drafts.current.set(path, scope.inherited(path) ?? null);
        resets.current.add(path);
      } else if (stored?.source === 'camera') {
        // The saved value already says the other cell's rule: no edit of it is left.
        forgetOwn(path);
      }
    }
    scope.forget(GRID_HOLD_PATH);
    edit.discard();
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
  const pathsOf = (key: CellKey) => [
    ...ownPaths(key, strategy, tiered),
    ...sharedPaths(key, strategy, tiered),
  ];
  const marks = Object.fromEntries(
    CELL_KEYS.map((key) => {
      const overridden =
        layer === 'camera' &&
        (ownPaths(key, strategy, tiered).some(own) ||
          (sharedPaths(key, strategy, tiered).some(own) && !sameRule(edit.grid, inherited, key)));
      const error = pathsOf(key)
        .map((path) => scope.errors[path])
        .find((text) => text !== undefined);
      return [key, { overridden, ...(error !== undefined ? { error } : {}) }];
    }),
  ) as Record<CellKey, { overridden: boolean; error?: string }>;
  const cellPaths = Object.fromEntries(CELL_KEYS.map((key) => [key, pathsOf(key)])) as Record<
    CellKey,
    string[]
  >;

  const { cost, short } = useEventFootageCost({
    scope,
    layer,
    strategy,
    health,
    cameraId,
  });
  const space = strategy === 'space';
  const maxDays = current(scope, 'retention.max_days');
  const estimates = cellEstimates(
    edit.grid,
    {
      high: space ? (cost?.main?.regular ?? null) : null,
      low: space ? (cost?.sub?.regular ?? null) : null,
    },
    {
      high: space ? (cost?.main?.events ?? null) : null,
      low: space ? (cost?.sub?.events ?? null) : null,
    },
    space && typeof maxDays === 'number' ? maxDays : null,
  );

  // The heading's mark: any cell set on this camera; the resets are the cells'.
  const marked = layer === 'camera' && CELL_KEYS.some((key) => marks[key].overridden);
  return (
    <>
      <SettingSubheading path={KEPT_FOOTAGE_PATH} info={t('retentionGrid.info')} marked={marked}>
        {t('retentionGrid.label')}
      </SettingSubheading>
      <RetentionGrid
        grid={edit.grid}
        estimates={estimates}
        marks={marks}
        presets={space}
        onChange={edit.change}
        cellPaths={cellPaths}
        {...(layer === 'camera' ? { onReset } : {})}
      />
      {short !== null && <SettingNote icon={TriangleAlert}>{short}</SettingNote>}
    </>
  );
}
