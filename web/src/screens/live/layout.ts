import { DESKTOP_MIN_PX, TABLET_MIN_PX, WIDE_MIN_PX, XWIDE_MIN_PX } from '../../breakpoints';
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

/**
 * 160 px below 1024 px wide, else MIN_TILE_PX (200). Q6 for a phone; a tablet keeps the 160 px
 * floor its grid had before Task 5a, so that held upright it shows two beside the cards.
 */
export function minTileWidth(viewportWidth: number): number {
  return viewportWidth < DESKTOP_MIN_PX ? 160 : MIN_TILE_PX;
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

/** The browser's Columns choice for All cameras and automatic views (D5 as amended, L7). */
export type ColumnsChoice = 'auto' | 1 | 2 | 3 | 4 | 5 | 6;
export const COLUMNS_CHOICES: readonly ColumnsChoice[] = ['auto', 1, 2, 3, 4, 5, 6];

/** A choice written as text ('auto', '1' to '6'), as storage and radio values hold it; anything else is Auto. */
export function parseColumnsChoice(raw: string | null): ColumnsChoice {
  return COLUMNS_CHOICES.find((choice) => String(choice) === raw) ?? 'auto';
}

/**
 * Auto's number by the viewport's width class (D5 as amended): 1 on a phone, 2 on a tablet,
 * 3 on a desktop, 4 from 1920 px and 5 from 2560 px. A phone held sideways gets 2 at any width.
 */
export function autoClassColumns(viewportWidth: number, landscapePhone: boolean): number {
  if (landscapePhone) return 2;
  if (viewportWidth < TABLET_MIN_PX) return 1;
  if (viewportWidth < DESKTOP_MIN_PX) return 2;
  if (viewportWidth < WIDE_MIN_PX) return 3;
  if (viewportWidth < XWIDE_MIN_PX) return 4;
  return 5;
}

/** D4's fit: the most columns of at least `min` px that a box of `width` holds, at least 1. */
function fitColumns(width: number, min: number, gap: number): number {
  return Math.max(1, Math.floor((width + gap) / (min + gap)));
}

/**
 * D5 as amended: min(choice or Auto's class number, count, fit(gridWidth, minTileWidth(viewportWidth))), at least 1.
 *
 * Two widths: the width class that gives Auto its number is the viewport's; the fit is the grid's
 * own box (with the cards and the scroller open, a 1024 px window has a grid of about 510 px, so
 * Auto's 3 is capped to 2). Computing the fit from the viewport would draw tiles under the minimum.
 */
export function autoColumns(input: {
  viewportWidth: number;
  gridWidth: number;
  count: number;
  choice: ColumnsChoice;
  landscapePhone: boolean;
  gap: number;
}): number {
  const { viewportWidth, gridWidth, count, choice, landscapePhone, gap } = input;
  const wanted = choice === 'auto' ? autoClassColumns(viewportWidth, landscapePhone) : choice;
  const fit = fitColumns(gridWidth, minTileWidth(viewportWidth), gap);
  return Math.max(1, Math.min(wanted, count, fit));
}

/**
 * How a page of an automatic view is drawn: the browser's Columns choice, the viewport (Auto's
 * width class and the minimum tile come from it, never from the grid's box), whether the phone is
 * held sideways, and whether the grid is in full screen.
 */
export interface PageFit {
  columns: ColumnsChoice;
  viewportWidth: number;
  landscapePhone: boolean;
  fullScreen: boolean;
}

/**
 * The columns a page of an automatic view shows (D5 as amended). Full screen on Auto keeps
 * `wallColumns` (Task 81): the biggest tiles that fit every camera on the screen. Everywhere else,
 * and in full screen with a number chosen, `autoColumns` on the grid's box. Without `fit`, the
 * full-screen wall fit on Auto (Task 4's form).
 */
export function pageColumns(
  count: number,
  screen: { width: number; height: number },
  gap: number,
  fit?: PageFit,
): number {
  if (fit === undefined || (fit.columns === 'auto' && fit.fullScreen)) {
    return wallColumns(count, screen, gap, 1);
  }
  return autoColumns({
    viewportWidth: fit.viewportWidth,
    gridWidth: screen.width,
    count,
    choice: fit.columns,
    landscapePhone: fit.landscapePhone,
    gap,
  });
}

/**
 * The columns All cameras shows for the browser's Columns choice (design 2.7, L7), on a phone too:
 * the number chosen, capped by the cameras and by what fits the grid's box (`pageColumns`). Null
 * on Auto: the grid keeps its own columns (the wall's number and the width classes of its style).
 * Before the box is measured, the viewport stands for it.
 */
export function chosenColumns(input: {
  choice: ColumnsChoice;
  count: number;
  box: { width: number; height: number } | null;
  gap: number;
  viewportWidth: number;
  landscapePhone: boolean;
  fullScreen: boolean;
}): number | null {
  const { choice, count, box, gap, viewportWidth, landscapePhone, fullScreen } = input;
  if (choice === 'auto' || count <= 0) return null;
  const screen = box !== null && box.width > 0 ? box : { width: viewportWidth, height: 0 };
  return pageColumns(count, screen, gap, {
    columns: choice,
    viewportWidth,
    landscapePhone,
    fullScreen,
  });
}

/**
 * Tiles per screen of an automatic view with cycling on (D5 as amended): the columns shown
 * (`pageColumns`) times the rows that fit without scrolling, at least one full row. `count` is the
 * number of cameras and `screen` the grid's own box. Pass `fit` whenever the page is drawn with
 * the Columns choice; so a page on Auto at 1440 px holds 3 columns by the rows that fit, and never
 * scrolls. The minimum tile is `minTileWidth` of `fit.viewportWidth` (160 px on a phone), except
 * for the full-screen wall fit on Auto, which keeps `wallColumns`' 200 px.
 */
export function autoPerPage(
  count: number,
  screen: { width: number; height: number },
  gap: number,
  fit?: PageFit,
): number {
  if (count <= 0 || screen.width <= 0 || screen.height <= 0) return 1;
  const shown = pageColumns(count, screen, gap, fit);
  const tile = (screen.width - (shown - 1) * gap) / shown;
  const rows = Math.floor((screen.height + gap) / ((tile * 9) / 16 + gap));
  // Where not even one row fits, a page is one full row: the wall scrolls.
  return shown * Math.max(1, rows);
}

/** Pages of a fixed view: its `pages`. Pages of an automatic view with cycling on: how many screens its cameras need at the columns shown (D5); 1 otherwise. */
export function pageCount(
  view: Pick<LiveViewShape, 'layout' | 'slots' | 'cycle'>,
  screen: { width: number; height: number },
  gap: number,
  fit?: PageFit,
): number {
  if (view.layout.kind === 'fixed') return view.layout.pages;
  if (!view.cycle.on) return 1;
  const perPage = autoPerPage(view.slots.length, screen, gap, fit);
  return Math.max(1, Math.ceil(view.slots.length / perPage));
}

/** The slots of one page of an automatic view with cycling on. */
export function autoPage(cameras: readonly string[], page: number, perPage: number): string[] {
  const start = page * perPage;
  return cameras.slice(start, start + perPage);
}

/** What `gridScreens` needs: the grid's room, its cameras and the columns it shows otherwise. */
export interface GridScreensInput {
  /** The grid's room: its width, and the height from its top to the bottom of what scrolls it. */
  box: { width: number; height: number };
  count: number;
  /** The columns the grid shows otherwise (Columns, Auto's width class, the full-screen wall's). */
  columns: number;
  /** True when Columns has a number: exactly those columns, never another count. */
  chosen: boolean;
  gap: number;
  /**
   * The least cell (`minTileWidth`): its width, and that width at the cameras' shape for its
   * height. Cells under it make the grid scroll; Auto takes no count with cells under it.
   */
  minTile: number;
  /** The width of the grid's scroll bar, taken from the room where the rows scroll; 0 by default. */
  scrollbar?: number;
  /** The cameras' width over their height; 16:9 by default. */
  aspect?: number;
}

export interface GridScreens {
  columns: number;
  /** The whole rows on one screen, at least 1 and at most every row: a PageDown's step. */
  rowsPerScreen: number;
  /** One row's height, in px: `rowsPerScreen` rows and their gaps fill the room's height. */
  rowHeight: number;
  /** A cell's size, in px: a column's width by a row's height, any shape. */
  tileWidth: number;
  tileHeight: number;
  /** All the rows the cameras take. */
  rows: number;
  /** Screens of `rowsPerScreen` rows. */
  screens: number;
  /** The cells would be under the least cell: the grid scrolls, in rows of whole cells. */
  scrolls: boolean;
}

/** Cells that miss the least cell by less than this still hold it: the room is in whole px. */
const FIT_SLACK_PX = 0.5;

/** The share of `length` that each of `parts` takes, `gap` between them. */
const share = (length: number, parts: number, gap: number) =>
  Math.max(0, (length - (parts - 1) * gap) / parts);

/**
 * The Live grid at `columns`, in cells that fill the room (cells fill the
 * screen, as other recorders do): the columns share the room's width and the rows its
 * height, nothing left over and nothing between the cells but the gap, every row as high as the
 * others. A cell is any shape; the picture in it follows the Fit, Fill or Stretch option. Only
 * where the cells would be lower than the least cell (`minTile` at the cameras' shape) does the
 * grid scroll: then the rows are the whole rows of at least that height that fill the room's
 * height, and the scroll bar takes its width from the columns.
 */
function screensAt(input: GridScreensInput, columns: number): GridScreens {
  const { box, count, gap, minTile, scrollbar = 0, aspect = 16 / 9 } = input;
  const rows = Math.max(1, Math.ceil(count / columns));
  const allRows = share(box.height, rows, gap);
  const leastHeight = minTile / aspect;
  if (allRows + FIT_SLACK_PX >= leastHeight) {
    const tileWidth = share(box.width, columns, gap);
    return {
      columns,
      rowsPerScreen: rows,
      rowHeight: allRows,
      tileWidth,
      tileHeight: allRows,
      rows,
      screens: 1,
      scrolls: false,
    };
  }
  const fit = Math.floor((box.height + gap + FIT_SLACK_PX) / (leastHeight + gap));
  const rowsPerScreen = Math.min(rows, Math.max(1, fit));
  const rowHeight = share(box.height, rowsPerScreen, gap);
  return {
    columns,
    rowsPerScreen,
    rowHeight,
    tileWidth: share(box.width - scrollbar, columns, gap),
    tileHeight: rowHeight,
    rows,
    screens: Math.ceil(rows / rowsPerScreen),
    // One row in a room lower than the least cell: there is nothing to scroll to, and a scroll
    // bar would only take a strip of the width.
    scrolls: rows > rowsPerScreen,
  };
}

/** The picture a cell shows whole (Fit): the biggest rectangle of the cameras' shape inside it. */
function pictureArea(at: GridScreens, aspect: number): number {
  const width = Math.min(at.tileWidth, at.tileHeight * aspect);
  return width * (width / aspect);
}

/**
 * The Live grid's cells (`screensAt`) at the columns it shows: a number under Columns exactly. On
 * Auto, of the counts that show every camera on one screen in cells of at least `minTile`, the
 * one whose cells hold the biggest picture of the cameras' shape (`pictureArea`: the cell's size
 * and how near it is to 16:9 in one number), then the fewest empty cells, then the fewest
 * columns. Where no count shows every camera, the width class's (or the full-screen wall's),
 * which scrolls.
 */
export function gridScreens(input: GridScreensInput): GridScreens {
  const { box, count, minTile, chosen, aspect = 16 / 9 } = input;
  const leastHeight = minTile / aspect;
  const kept = Math.max(1, Math.floor(input.columns));
  if (count <= 0 || box.width <= 0 || box.height <= 0) {
    return {
      columns: kept,
      rowsPerScreen: 1,
      rowHeight: Math.max(0, box.height),
      tileWidth: 0,
      tileHeight: 0,
      rows: 1,
      screens: 1,
      scrolls: false,
    };
  }
  const keptAt = screensAt(input, kept);
  if (chosen) return keptAt;
  let best: { at: GridScreens; area: number; empty: number } | null = null;
  for (let columns = 1; columns <= count; columns += 1) {
    const at = screensAt(input, columns);
    if (
      at.scrolls ||
      at.tileWidth + FIT_SLACK_PX < minTile ||
      at.tileHeight + FIT_SLACK_PX < leastHeight
    ) {
      continue;
    }
    const area = pictureArea(at, aspect);
    const empty = columns * at.rows - count;
    const better =
      best === null ||
      area > best.area * 1.005 ||
      (area >= best.area * 0.995 && empty < best.empty);
    if (better) best = { at, area, empty };
  }
  return best?.at ?? keptAt;
}
