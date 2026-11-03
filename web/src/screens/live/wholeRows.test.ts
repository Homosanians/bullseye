import { describe, expect, it } from 'vitest';
import { wholeRows, type WholeRowsInput } from './layout';

/** The grid's height its rows take: whole rows and the gaps between them. */
const used = (rows: number, rowHeight: number, gap: number) => rows * rowHeight + (rows - 1) * gap;

const desk: WholeRowsInput = {
  box: { width: 1600, height: 970 },
  count: 7,
  gap: 8,
  minTile: 200,
  columns: 3,
  chosen: false,
};

describe('wholeRows', () => {
  it('fits 7 cameras at 1600 x 970 on one screen in whole rows that fill the height', () => {
    const fit = wholeRows(desk);
    // 3 + 3 + 1: pictures about 528 px wide, against about 394 px for 4 + 3.
    expect(fit).toMatchObject({ columns: 3, rows: 3, scrolls: false });
    expect(used(fit.rows, fit.rowHeight, 8)).toBeCloseTo(970, 6);
  });

  it('picks the biggest pictures among the layouts that fit, not the width class', () => {
    expect(wholeRows({ ...desk, count: 8, columns: 3 })).toMatchObject({ columns: 3, rows: 3 });
    expect(wholeRows({ ...desk, count: 4, columns: 3 })).toMatchObject({ columns: 2, rows: 2 });
    expect(wholeRows({ ...desk, count: 1 })).toMatchObject({ columns: 1, rows: 1 });
    expect(wholeRows({ ...desk, count: 1 }).rowHeight).toBe(970);
  });

  it('prefers, among near equal pictures, the cells closest to the cameras’ shape', () => {
    // At 1500 x 554, 3 cameras in one row (cells 495 x 554, pictures 495 wide) or 2 + 1 (cells
    // 746 x 273, pictures 485 wide): near equal, and the second is nearer 16:9.
    const fit = wholeRows({ ...desk, box: { width: 1500, height: 554 }, count: 3, columns: 3 });
    expect(fit).toMatchObject({ columns: 2, rows: 2, scrolls: false });
  });

  it('keeps an explicit Columns choice and adapts only the rows’ height', () => {
    const fit = wholeRows({ ...desk, count: 7, columns: 4, chosen: true });
    expect(fit).toMatchObject({ columns: 4, rows: 2, scrolls: false });
    expect(fit.rowHeight).toBe(481);
  });

  it('scrolls 40 cameras in whole rows that fill the room exactly, at the columns kept', () => {
    const fit = wholeRows({
      ...desk,
      box: { width: 1280, height: 720 },
      count: 40,
      columns: 3,
    });
    expect(fit.scrolls).toBe(true);
    expect(fit.columns).toBe(3);
    expect(Number.isInteger(fit.rows)).toBe(true);
    expect(fit.rows).toBeGreaterThanOrEqual(1);
    expect(used(fit.rows, fit.rowHeight, 8)).toBeCloseTo(720, 6);
  });

  it('scrolls an explicit choice too, never adding columns', () => {
    const fit = wholeRows({
      ...desk,
      box: { width: 1280, height: 720 },
      count: 40,
      columns: 2,
      chosen: true,
    });
    expect(fit).toMatchObject({ columns: 2, scrolls: true });
    expect(used(fit.rows, fit.rowHeight, 8)).toBeCloseTo(720, 6);
  });

  it('never fits rows under the minimum tile: a short room scrolls one row', () => {
    const fit = wholeRows({ ...desk, box: { width: 1280, height: 150 }, count: 9, columns: 3 });
    expect(fit).toMatchObject({ columns: 3, rows: 1, scrolls: true, rowHeight: 150 });
  });

  it('keeps the gap out where the tiles are seamless', () => {
    const fit = wholeRows({ ...desk, gap: 0 });
    expect(fit).toMatchObject({ columns: 3, rows: 3 });
    expect(fit.rowHeight).toBeCloseTo(970 / 3, 6);
  });

  it('draws nothing odd before the room is known', () => {
    expect(wholeRows({ ...desk, box: { width: 0, height: 0 } })).toMatchObject({
      columns: 3,
      scrolls: false,
    });
    expect(wholeRows({ ...desk, count: 0 })).toMatchObject({ columns: 3, scrolls: false });
  });
});
