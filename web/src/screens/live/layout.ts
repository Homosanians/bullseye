import { PHONE_MAX_PX } from '../../breakpoints';
import { MIN_TILE_PX, wallColumns } from '../wallFit';

/**
 * TODO(1j Task 1): switch these to the import from the live-views contract once Task 1 has merged.
 * Declared locally, with the same literal union, until then.
 */
export const LIVE_VIEW_PRESETS = [
  '1x1',
  '2x1',
  '2x2',
  '3x2',
  '3x3',
  '4x3',
  '4x4',
  '5x5',
  '1+5',
  '1+7',
  '1+12',
] as const;
export type LiveViewPreset = (typeof LIVE_VIEW_PRESETS)[number];
export interface LiveViewShape {
  layout: { kind: 'auto' } | { kind: 'fixed'; preset: LiveViewPreset; pages: number };
  slots: readonly (string | null)[];
  cycle: { on: boolean; seconds: number };
}

export interface PresetShape {
  columns: number;
  rows: number;
  /** 1 for a plain grid; the large tile's side, in cells, for a "one large" preset (D3). */
  largeSpan: number;
  slotsPerPage: number;
}

const SHAPES: Record<LiveViewPreset, PresetShape> = {
  '1x1': { columns: 1, rows: 1, largeSpan: 1, slotsPerPage: 1 },
  '2x1': { columns: 2, rows: 1, largeSpan: 1, slotsPerPage: 2 },
  '2x2': { columns: 2, rows: 2, largeSpan: 1, slotsPerPage: 4 },
  '3x2': { columns: 3, rows: 2, largeSpan: 1, slotsPerPage: 6 },
  '3x3': { columns: 3, rows: 3, largeSpan: 1, slotsPerPage: 9 },
  '4x3': { columns: 4, rows: 3, largeSpan: 1, slotsPerPage: 12 },
  '4x4': { columns: 4, rows: 4, largeSpan: 1, slotsPerPage: 16 },
  '5x5': { columns: 5, rows: 5, largeSpan: 1, slotsPerPage: 25 },
  '1+5': { columns: 3, rows: 3, largeSpan: 2, slotsPerPage: 6 },
  '1+7': { columns: 4, rows: 4, largeSpan: 3, slotsPerPage: 8 },
  '1+12': { columns: 4, rows: 4, largeSpan: 2, slotsPerPage: 13 },
};

export function presetShape(preset: LiveViewPreset): PresetShape {
  return SHAPES[preset];
}

/** 160 px below 600 px wide, else MIN_TILE_PX (200). Q6. */
export function minTileWidth(viewportWidth: number): number {
  return viewportWidth < PHONE_MAX_PX + 1 ? 160 : MIN_TILE_PX;
}

export interface PlacedSlot {
  /** The slot's index in the view's slots. */
  slot: number;
  /** 1 for a small tile; the large tile's span, cut to the columns shown. */
  span: number;
}

export interface FixedLayout {
  /** The columns shown: the preset's, or fewer where it does not fit (D4). */
  columns: number;
  /** True when columns were dropped, so the grid scrolls. */
  reflowed: boolean;
  /** The page's slots in order; a run of empty slots at the end of the last page is left out unless `editing`. */
  placed: PlacedSlot[];
  /** In full screen when it fits, the tile width that fills the screen; null otherwise. */
  fitWidth: number | null;
}

export function fixedLayout(input: {
  preset: LiveViewPreset;
  slots: readonly (string | null)[];
  page: number;
  width: number;
  height: number | null;
  gap: number;
  editing: boolean;
}): FixedLayout {
  const { preset, slots, page, width, height, gap, editing } = input;
  const shape = presetShape(preset);
  const min = minTileWidth(width);
  const columns = Math.min(shape.columns, Math.max(1, Math.floor((width + gap) / (min + gap))));
  const reflowed = columns < shape.columns;

  const start = page * shape.slotsPerPage;
  const end = Math.min(start + shape.slotsPerPage, slots.length);
  const pages = Math.max(1, Math.ceil(slots.length / shape.slotsPerPage));
  let last = end;
  if (!editing && page >= pages - 1) {
    while (last > start && slots[last - 1] === null) last -= 1;
  }
  const placed: PlacedSlot[] = [];
  for (let slot = start; slot < last; slot += 1) {
    placed.push({
      slot,
      span: shape.largeSpan > 1 && slot === start ? Math.min(shape.largeSpan, columns) : 1,
    });
  }

  // Full screen is exempt from the minimum tile width: the grid fills the screen as it fits.
  let fitWidth: number | null = null;
  if (height !== null && !reflowed && width > 0 && height > 0) {
    const byWidth = (width - (shape.columns - 1) * gap) / shape.columns;
    const byHeight = (((height - (shape.rows - 1) * gap) / shape.rows) * 16) / 9;
    fitWidth = Math.min(byWidth, byHeight);
  }
  return { columns, reflowed, placed, fitWidth };
}

/**
 * Tiles per screen of an automatic view with cycling on (D5): as many as fit without scrolling at
 * the minimum tile, at least 1. `count` is the number of cameras.
 *
 * Deliberately uses `wallColumns`' fixed 200 px minimum, not `minTileWidth`, so on a phone an
 * automatic view keeps today's All cameras sizes (Q6 only lowers the minimum of fixed grids;
 * D5 keeps the automatic grid as it is). Do not "fix" this to 160.
 */
export function autoPerPage(
  count: number,
  screen: { width: number; height: number },
  gap: number,
): number {
  if (count <= 0 || screen.width <= 0 || screen.height <= 0) return 1;
  const columns = wallColumns(count, screen, gap, 1);
  const tile = (screen.width - (columns - 1) * gap) / columns;
  const rows = Math.floor((screen.height + gap) / ((tile * 9) / 16 + gap));
  // Where not even one row fits, a page is one full row: the wall scrolls.
  return columns * Math.max(1, rows);
}

/** Pages of a fixed view: its `pages`. Pages of an automatic view with cycling on: how many screens its cameras need at the minimum tile (D5); 1 otherwise. */
export function pageCount(
  view: Pick<LiveViewShape, 'layout' | 'slots' | 'cycle'>,
  screen: { width: number; height: number },
  gap: number,
): number {
  if (view.layout.kind === 'fixed') return view.layout.pages;
  if (!view.cycle.on) return 1;
  const perPage = autoPerPage(view.slots.length, screen, gap);
  return Math.max(1, Math.ceil(view.slots.length / perPage));
}

/** The slots of one page of an automatic view with cycling on. */
export function autoPage(cameras: readonly string[], page: number, perPage: number): string[] {
  const start = page * perPage;
  return cameras.slice(start, start + perPage);
}
