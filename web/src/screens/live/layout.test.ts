import { describe, expect, it } from 'vitest';
import {
  autoPage,
  autoPerPage,
  fixedLayout,
  LIVE_VIEW_PRESETS,
  minTileWidth,
  pageCount,
  presetShape,
} from './layout';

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
    expect(cols('4x4', 600)[0]).toBe(2);
    expect(cols('1+12', 700)).toEqual([3, 2]);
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

  it('the minimum tile is 160 below 600 pixels and 200 from 600', () => {
    expect(minTileWidth(320)).toBe(160);
    expect(minTileWidth(599)).toBe(160);
    expect(minTileWidth(600)).toBe(200);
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
