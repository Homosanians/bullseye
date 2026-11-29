import { useCallback, useState } from 'react';
import type { SettingData } from '../../api/types';
import { CELL_KEYS, cellProblem, draftsFor, presetOf, type GridState } from './retentionGrid';

/** What an edit of the grid means for the screen. */
export interface RetentionGridEditReport {
  /** The grid the person made, problems and all. */
  grid: GridState;
  /**
   * Every draft the grid's paths should hold, worked out from the saved grid: the screen puts these
   * in place of what the grid drafted before, and drops the grid's other drafts. None while blocked.
   */
  drafts: ReadonlyArray<readonly [path: string, wire: SettingData | null]>;
  /** A cell has a problem: the screen keeps Save off until an edit makes the grid valid. */
  blocked: boolean;
}

export interface RetentionGridEdit {
  /** The grid to draw: the one held while it has a problem, else the one the drafts say. */
  grid: GridState;
  /** A cell has a problem: Save stays off. */
  blocked: boolean;
  /** The grid's `onChange`. */
  change: (next: GridState) => void;
  /** Drops a held grid (the screen's Discard): the cells show the drafts again. */
  discard: () => void;
  /** The grid's `custom`: the last Custom grid of this visit, which Custom puts back; null while there is none. */
  custom: GridState | null;
}

const hasProblem = (grid: GridState) => CELL_KEYS.some((key) => cellProblem(grid, key) !== null);

/** A grid Custom can put back: one of the person's own under Automatic (presets show there only), valid. */
const customOf = (grid: GridState): GridState | null =>
  grid.strategy === 'space' && presetOf(grid) === 'custom' && !hasProblem(grid) ? grid : null;

/** The saved grid's identity for the hold: its strategy and what it was read from. */
const savedKey = (grid: GridState) =>
  JSON.stringify([grid.strategy, grid.regularKept, grid.cells, grid.read ?? null]);

/**
 * The edit contract of `RetentionGrid` (PR 527 review). The grid itself keeps no state; a screen
 * drives it through this hook:
 *
 * - `saved` is the grid read from the saved settings, `drafted` the same with the screen's drafts.
 * - An edit that leaves every cell valid reports the drafts from `saved` (`draftsFor`), and the
 *   cells show `drafted` again once the screen has put them in.
 * - An edit that leaves a cell with a problem is held: the cells show it with its problems, the
 *   report carries no drafts (so nothing stale, such as the 24 h typed before a field was cleared,
 *   can be saved) and `blocked` is true, so the screen keeps Save off. A change that passes through
 *   a refused grid (the Fixed-days event row turned to Up to cell by cell, high quality made longer
 *   than low quality before low quality) goes on from the held grid and ends valid.
 * - A new saved grid (after a save) or `discard` drops what is held.
 * - Custom is a choice that puts the person's own grid back: `custom` is the
 *   last Custom grid of this visit, the one on screen when it opened if that was Custom, then every
 *   valid edit that leaves the grid Custom. Pressing Custom hands it to `change`, as a preset is.
 *   A new `owner` (another camera on the same page) starts a new visit.
 */
export function useRetentionGridEdit({
  saved,
  drafted,
  onEdit,
  owner,
}: {
  saved: GridState;
  drafted: GridState;
  onEdit: (report: RetentionGridEditReport) => void;
  /** Whose grid this is: the camera on a camera's page; none on the global page. */
  owner?: string;
}): RetentionGridEdit {
  const [held, setHeld] = useState<GridState | null>(null);
  const key = savedKey(saved);
  const [heldFor, setHeldFor] = useState(key);
  const [custom, setCustom] = useState(() => customOf(drafted) ?? customOf(saved));
  const [customFor, setCustomFor] = useState(owner);
  if (customFor !== owner) {
    setCustomFor(owner);
    setCustom(customOf(drafted) ?? customOf(saved));
  }
  if (heldFor !== key) {
    // Saved again: what was held belonged to the settings before.
    setHeldFor(key);
    setHeld(null);
  }
  const change = useCallback(
    (next: GridState) => {
      const blocked = hasProblem(next);
      setHeld(blocked ? next : null);
      const own = customOf(next);
      if (own !== null) setCustom(own);
      onEdit({ grid: next, drafts: blocked ? [] : draftsFor(next, saved), blocked });
    },
    [onEdit, saved],
  );
  const discard = useCallback(() => {
    setHeld(null);
  }, []);
  return { grid: held ?? drafted, blocked: held !== null, change, discard, custom };
}
