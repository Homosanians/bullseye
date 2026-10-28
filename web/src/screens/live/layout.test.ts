import { describe, expect, it } from 'vitest';
import {
  autoClassColumns,
  autoColumns,
  autoPage,
  autoPerPage,
  chosenColumns,
  COLUMNS_CHOICES,
  type ColumnsChoice,
  fixedLayout,
  LIVE_VIEW_PRESETS,
  minTileWidth,
  pageColumns,
  pageCount,
  type PageFit,
  parseColumnsChoice,
  presetShape,
} from './layout';
import { wallColumns } from '../wallFit';

const ids = (n: number): string[] => Array.from({ length: n }, (_, i) => `cam${String(i)}`);

describe('layout rule', () => {
  it('every preset has the slots of its shape', () => {
    const expected = [1, 2, 4, 6, 9, 12, 16, 25, 6, 8, 13];
    expect(LIVE_VIEW_PRESETS.map((p) => presetShape(p).slotsPerPage)).toEqual(expected);
    expect(presetShape('1+5')).toEqual({ columns: 3, rows: 3, largeSpan: 2, slotsPerPage: 6 });
    expect(presetShape('1+7')).toEqual({ columns: 4, rows: 4, largeSpan: 3, slotsPerPage: 8 });
    expect(presetShape('1+12')).toEqual({ columns: 4, rows: 4, largeSpan: 2, slotsPerPage: 13 });
  });

  it('no preset at any width from 320 to 2560 makes a tile narrower than the minimum', () => {
    for (const preset of LIVE_VIEW_PRESETS) {
      const slots = ids(presetShape(preset).slotsPerPage);
      for (const gap of [0, 8]) {
        for (let width = 320; width <= 2560; width += 8) {
          const { columns } = fixedLayout({
            preset,
            slots,
            page: 0,
            width,
            height: null,
            gap,
            editing: false,
          });
          const tile = (width - (columns - 1) * gap) / columns;
          expect(tile).toBeGreaterThanOrEqual(minTileWidth(width));
          if (columns < presetShape(preset).columns) {
            const wider = (width - columns * gap) / (columns + 1);
            expect(wider).toBeLessThan(minTileWidth(width));
          }
        }
      }
    }
  });

  it('a preset that fits keeps its columns and does not reflow', () => {
    const r = fixedLayout({
      preset: '3x3',
      slots: ids(9),
      page: 0,
      width: 1200,
      height: null,
      gap: 8,
      editing: false,
    });
    expect(r.columns).toBe(3);
    expect(r.reflowed).toBe(false);
  });

  it('a reflowed second page of a one large view starts with the large tile, span cut to the columns', () => {
    const r = fixedLayout({
      preset: '1+5',
      slots: ids(12),
      page: 1,
      width: 375,
      height: null,
      gap: 8,
      editing: false,
    });
    expect(r.reflowed).toBe(true);
    expect(r.placed.map((p) => p.slot)).toEqual([6, 7, 8, 9, 10, 11]);
    expect(r.placed[0]).toEqual({ slot: 6, span: 2 });
    expect(r.placed.slice(1).every((p) => p.span === 1)).toBe(true);
  });

  it('the columns follow the width at the known breakpoints', () => {
    const cols = (preset: Parameters<typeof fixedLayout>[0]['preset'], width: number) => {
      const r = fixedLayout({
        preset,
        slots: ids(presetShape(preset).slotsPerPage),
        page: 0,
        width,
        height: null,
        gap: 8,
        editing: false,
      });
      return [r.columns, r.placed[0]?.span];
    };
    expect(cols('4x4', 375)[0]).toBe(2);
    expect(cols('4x4', 599)[0]).toBe(3);
    expect(cols('4x4', 600)[0]).toBe(3);
    expect(cols('1+12', 700)).toEqual([4, 2]);
    expect(cols('4x4', 1024)[0]).toBe(4);
    expect(cols('4x4', 800)[0]).toBe(4);
    expect(cols('1+5', 375)).toEqual([2, 2]);
    expect(cols('1+12', 375)).toEqual([2, 2]);
  });

  it('a one large preset reflows with the large tile first and its span cut to the columns', () => {
    const slots = ids(8);
    const narrow = fixedLayout({
      preset: '1+7',
      slots,
      page: 0,
      width: 400,
      height: null,
      gap: 8,
      editing: false,
    });
    expect(narrow.columns).toBe(2);
    expect(narrow.placed[0]).toEqual({ slot: 0, span: 2 });
    expect(narrow.placed.slice(1).every((p) => p.span === 1)).toBe(true);
    const full = fixedLayout({
      preset: '1+7',
      slots,
      page: 0,
      width: 1200,
      height: null,
      gap: 8,
      editing: false,
    });
    expect(full.placed[0]).toEqual({ slot: 0, span: 3 });
  });

  it('an empty slot keeps its place and a run of empty slots at the end of the last page is left out outside edit mode', () => {
    const base = { preset: '2x2' as const, page: 0, width: 1000, height: null, gap: 8 };
    const mid = fixedLayout({ ...base, slots: ['a', null, 'c', null], editing: false });
    expect(mid.placed.map((p) => p.slot)).toEqual([0, 1, 2]);
    const tail = fixedLayout({ ...base, slots: ['a', 'b', null, null], editing: false });
    expect(tail.placed.map((p) => p.slot)).toEqual([0, 1]);
    const notLast = fixedLayout({
      ...base,
      slots: ['a', 'b', null, null, 'e', null, null, null],
      editing: false,
    });
    expect(notLast.placed.map((p) => p.slot)).toEqual([0, 1, 2, 3]);
  });

  it('in edit mode every slot is placed, the empty ones at the end included', () => {
    const r = fixedLayout({
      preset: '2x2',
      slots: ['a', null, null, null],
      page: 0,
      width: 1000,
      height: null,
      gap: 8,
      editing: true,
    });
    expect(r.placed.map((p) => p.slot)).toEqual([0, 1, 2, 3]);
  });

  it('in full screen a fixed grid that fits fills the height or the width whichever is reached first', () => {
    const base = { preset: '2x2' as const, slots: ids(4), page: 0, gap: 8, editing: false };
    // Height reached first: wide, short screen.
    const wide = fixedLayout({ ...base, width: 1920, height: 500 });
    expect(wide.fitWidth).toBeCloseTo(((500 - 8) / 2) * (16 / 9), 6);
    // Width reached first: tall, narrow screen.
    const tall = fixedLayout({ ...base, width: 1000, height: 1200 });
    expect(tall.fitWidth).toBeCloseTo((1000 - 8) / 2, 6);
    // Not in full screen, or reflowed: null.
    expect(fixedLayout({ ...base, width: 1000, height: null }).fitWidth).toBeNull();
    expect(
      fixedLayout({ ...base, preset: '5x5', slots: ids(25), width: 500, height: 900 }).fitWidth,
    ).toBeNull();
  });

  it('the minimum tile is 160 below 1024 pixels and 200 from 1024', () => {
    expect(minTileWidth(320)).toBe(160);
    expect(minTileWidth(599)).toBe(160);
    expect(minTileWidth(600)).toBe(160);
    expect(minTileWidth(1023)).toBe(160);
    expect(minTileWidth(1024)).toBe(200);
    expect(minTileWidth(1920)).toBe(200);
  });

  it('an automatic view with cycling on has as many pages as screens its cameras need', () => {
    const screen = { width: 1000, height: 600 };
    const perPage = autoPerPage(40, screen, 8);
    expect(perPage).toBeGreaterThan(1);
    expect(perPage).toBeLessThan(40);
    const view = {
      layout: { kind: 'auto' as const },
      slots: ids(40),
      cycle: { on: true, seconds: 10 },
    };
    expect(pageCount(view, screen, 8)).toBe(Math.ceil(40 / perPage));
    expect(pageCount({ ...view, slots: ids(2) }, screen, 8)).toBe(1);
    expect(autoPage(ids(40), 1, perPage)).toEqual(ids(40).slice(perPage, perPage * 2));
  });

  it('a screen too short for one row still holds one full row', () => {
    const n = autoPerPage(40, { width: 1000, height: 100 }, 8);
    expect(n).toBe(4);
    expect(
      pageCount(
        { layout: { kind: 'auto' }, slots: ids(40), cycle: { on: true, seconds: 10 } },
        { width: 1000, height: 100 },
        8,
      ),
    ).toBe(Math.ceil(40 / n));
  });

  it('an automatic view without cycling has one page', () => {
    const view = {
      layout: { kind: 'auto' as const },
      slots: ids(40),
      cycle: { on: false, seconds: 10 },
    };
    expect(pageCount(view, { width: 1000, height: 600 }, 8)).toBe(1);
  });

  it('a fixed view has its pages', () => {
    const view = {
      layout: { kind: 'fixed' as const, preset: '2x2' as const, pages: 3 },
      slots: ids(12),
      cycle: { on: false, seconds: 10 },
    };
    expect(pageCount(view, { width: 1000, height: 600 }, 8)).toBe(3);
  });
});

describe('columns of all cameras and automatic views', () => {
  const at = (
    viewportWidth: number,
    count: number,
    choice: ColumnsChoice = 'auto',
    gridWidth: number = viewportWidth,
    landscapePhone = false,
  ) => autoColumns({ viewportWidth, gridWidth, count, choice, landscapePhone, gap: 8 });

  it('auto gives 1 2 3 4 5 by width class and never more than the cameras', () => {
    const edges: [number, number][] = [
      [360, 1],
      [599, 1],
      [600, 2],
      [1023, 2],
      [1024, 3],
      [1919, 3],
      [1920, 4],
      [2559, 4],
      [2560, 5],
      [3840, 5],
    ];
    for (const [width, columns] of edges) {
      expect(autoClassColumns(width, false), `class at ${String(width)}`).toBe(columns);
      expect(at(width, 16), `16 cameras at ${String(width)}`).toBe(columns);
    }
    // Four cameras on a TV are 4 across, not 5 with a hole; one camera is one.
    expect(at(2560, 4)).toBe(4);
    expect(at(1440, 1)).toBe(1);
    expect(at(1920, 2)).toBe(2);
    // A number is capped by the cameras too.
    expect(at(1440, 3, 6)).toBe(3);
    expect(at(1440, 0)).toBe(1);
  });

  it('a chosen number is capped by the minimum tile of the grid box not the viewport', () => {
    for (const gap of [0, 8]) {
      const columns = (choice: ColumnsChoice) =>
        autoColumns({
          viewportWidth: 1024,
          gridWidth: 510,
          count: 9,
          choice,
          landscapePhone: false,
          gap,
        });
      expect(columns('auto')).toBe(2);
      expect(columns(6)).toBe(2);
      expect(columns(1)).toBe(1);
    }
    // The viewport alone would allow 4: the grid's box is what counts.
    expect(at(1024, 9, 6, 1024)).toBe(4);
    // On a phone the minimum is 160: 344 px hold two.
    expect(at(360, 9, 6, 344)).toBe(2);
    // No tile is ever under the minimum, whatever the choice.
    for (const choice of COLUMNS_CHOICES) {
      for (let width = 320; width <= 2560; width += 16) {
        const grid = Math.round(width * 0.7);
        const columns = at(width, 36, choice, grid);
        const tile = (grid - (columns - 1) * 8) / columns;
        if (columns > 1) expect(tile).toBeGreaterThanOrEqual(minTileWidth(width));
      }
    }
  });

  it('a phone held sideways gets two on auto', () => {
    expect(autoClassColumns(568, true)).toBe(2);
    expect(autoClassColumns(568, false)).toBe(1);
    expect(autoClassColumns(1100, true)).toBe(2);
    expect(at(568, 9, 'auto', 568, true)).toBe(2);
    expect(at(844, 9, 'auto', 844, true)).toBe(2);
    // Still never more than the cameras.
    expect(at(844, 1, 'auto', 844, true)).toBe(1);
    // A chosen number is the viewer's, held sideways or not.
    expect(at(844, 9, 3, 844, true)).toBe(3);
  });

  const fit = (
    columns: ColumnsChoice,
    viewportWidth = 1440,
    fullScreen = false,
    landscapePhone = false,
  ): PageFit => ({ columns, viewportWidth, fullScreen, landscapePhone });

  it('a cycling page with a chosen number is that many columns by the rows that fit', () => {
    const screen = { width: 1000, height: 600 };
    // Two columns of 496 px tiles (279 px high): two rows fit.
    expect(autoPerPage(40, screen, 8, fit(2))).toBe(2 * 2);
    // Four columns of 244 px tiles (137 px high): four rows fit.
    expect(autoPerPage(40, screen, 8, fit(4))).toBe(4 * 4);
    // Six do not fit 1000 px at 200 px: the fit caps them to four.
    expect(autoPerPage(40, screen, 8, fit(6))).toBe(4 * 4);
    // In full screen a number is still that many columns.
    expect(autoPerPage(40, screen, 8, fit(2, 1440, true))).toBe(2 * 2);
    const view = {
      layout: { kind: 'auto' as const },
      slots: ids(40),
      cycle: { on: true, seconds: 10 },
    };
    expect(pageCount(view, screen, 8, fit(4))).toBe(3);
    expect(pageCount(view, screen, 8, fit(2))).toBe(10);
    // On a phone the minimum is 160 px of the viewport: 344 px of grid hold two of 168 px.
    expect(autoPerPage(40, { width: 344, height: 700 }, 8, fit(3, 360))).toBe(2 * 6);
    // The minimum comes from the viewport, never the box: a 510 px box on a desktop holds two.
    expect(pageColumns(40, { width: 510, height: 600 }, 8, fit(6, 1024))).toBe(2);
    // A screen too short for a row still holds one full row of the chosen columns.
    expect(autoPerPage(40, { width: 1000, height: 50 }, 8, fit(3))).toBe(3);
  });

  it('a cycling page on auto holds what fits at the columns shown and never scrolls', () => {
    const gap = 8;
    for (const [viewportWidth, box] of [
      [1440, { width: 1000, height: 700 }],
      [1440, { width: 1100, height: 760 }],
      [1024, { width: 510, height: 600 }],
      [1920, { width: 1500, height: 900 }],
      [390, { width: 374, height: 600 }],
    ] as const) {
      const pageFit = fit('auto', viewportWidth);
      const shown = pageColumns(10, box, gap, pageFit);
      // The same columns as the grid that is drawn.
      expect(shown).toBe(
        autoColumns({
          viewportWidth,
          gridWidth: box.width,
          count: 10,
          choice: 'auto',
          landscapePhone: false,
          gap,
        }),
      );
      const perPage = autoPerPage(10, box, gap, pageFit);
      expect(perPage % shown).toBe(0);
      const rows = perPage / shown;
      const tile = (box.width - (shown - 1) * gap) / shown;
      // The rows of a page fit the box: it never scrolls (one row at least, where none fits).
      if (rows > 1)
        expect(rows * ((tile * 9) / 16) + (rows - 1) * gap).toBeLessThanOrEqual(box.height);
    }
    // At 1440 px with 10 cameras: Auto is 3 across, three rows of a 1000 x 700 box, two pages.
    const view = {
      layout: { kind: 'auto' as const },
      slots: ids(10),
      cycle: { on: true, seconds: 10 },
    };
    expect(pageColumns(10, { width: 1000, height: 700 }, 8, fit('auto'))).toBe(3);
    expect(autoPerPage(10, { width: 1000, height: 700 }, 8, fit('auto'))).toBe(9);
    expect(pageCount(view, { width: 1000, height: 700 }, 8, fit('auto'))).toBe(2);
    // Held sideways, Auto is two.
    expect(pageColumns(10, { width: 800, height: 360 }, 8, fit('auto', 844, false, true))).toBe(2);
  });

  it('a choice written as text reads back, and anything else is auto', () => {
    for (const choice of COLUMNS_CHOICES) expect(parseColumnsChoice(String(choice))).toBe(choice);
    for (const raw of [null, '', '0', '7', ' 3', 'Auto'])
      expect(parseColumnsChoice(raw)).toBe('auto');
  });

  it('full screen on auto keeps the wall fit', () => {
    const screen = { width: 1920, height: 1080 };
    expect(pageColumns(10, screen, 8, fit('auto', 1920, true))).toBe(wallColumns(10, screen, 8, 1));
    // Task 4's form, without a fit, is the same wall fit.
    expect(autoPerPage(10, screen, 8)).toBe(autoPerPage(10, screen, 8, fit('auto', 1920, true)));
  });
});

describe('the Columns choice on the All cameras grid', () => {
  const grid = (
    choice: ColumnsChoice,
    viewportWidth: number,
    box: { width: number; height: number } | null,
    count = 8,
  ) =>
    chosenColumns({
      choice,
      count,
      box,
      gap: 8,
      viewportWidth,
      landscapePhone: false,
      fullScreen: false,
    });

  it('leaves Auto to the grid', () => {
    expect(grid('auto', 1440, { width: 1100, height: 700 })).toBeNull();
  });

  it('draws the number chosen on a desktop and on a phone', () => {
    expect(grid(2, 1440, { width: 1100, height: 700 })).toBe(2);
    expect(grid(5, 1440, { width: 1100, height: 700 })).toBe(5);
    // A phone of 375 px: a grid of 343 px holds two tiles of 160 px.
    expect(grid(2, 375, { width: 343, height: 600 })).toBe(2);
  });

  it('is capped by what fits the grid and by the cameras', () => {
    expect(grid(6, 375, { width: 343, height: 600 })).toBe(2);
    expect(grid(6, 1440, { width: 1100, height: 700 })).toBe(5);
    expect(grid(4, 1440, { width: 1100, height: 700 }, 3)).toBe(3);
  });

  it('fits the viewport until the grid is measured', () => {
    expect(grid(3, 1440, null)).toBe(3);
    expect(grid(3, 375, null)).toBe(2);
  });
});
