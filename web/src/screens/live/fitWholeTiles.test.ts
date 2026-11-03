import { describe, expect, it } from 'vitest';
import { fitWholeTiles, type WholeTilesInput } from './layout';

/** A 1280 x 720 screen in full screen, 8 px between tiles, the page bar 40 px with its gap. */
const wall: WholeTilesInput = {
  box: { width: 1280, height: 720 },
  count: 8,
  columns: 4,
  gap: 8,
  minTile: 200,
  barHeight: 40,
};

/** The height `rows` rows of tiles `tileWidth` wide take, with their gaps. */
const rowsHeight = (rows: number, tileWidth: number, gap: number) =>
  rows * ((tileWidth * 9) / 16) + (rows - 1) * gap;

describe('fit whole tiles', () => {
  it('shows every camera on one page when they fit: 8 at 1280 x 720 are 4 by 2', () => {
    expect(fitWholeTiles(wall)).toMatchObject({ columns: 4, rows: 2, perPage: 8, pages: 1 });
  });

  it('keeps 3 columns at 1280 x 720 and shows 2 whole rows, not 2.7: the rest on a second page', () => {
    const fit = fitWholeTiles({ ...wall, columns: 3 });
    expect(fit).toMatchObject({ columns: 3, rows: 2, perPage: 6, pages: 2 });
    expect(rowsHeight(fit.rows, fit.tileWidth, wall.gap)).toBeLessThanOrEqual(fit.height);
  });

  it('never shows a fraction of a row, at any size', () => {
    for (const width of [360, 390, 768, 1024, 1280, 1440, 1920, 2560]) {
      for (const height of [120, 300, 568, 720, 900, 1080, 1440]) {
        for (const count of [1, 3, 8, 13, 32]) {
          for (const columns of [1, 2, 3, 4, 6]) {
            const fit = fitWholeTiles({
              ...wall,
              box: { width, height },
              count,
              columns: Math.min(columns, count),
              minTile: width < 1024 ? 160 : 200,
            });
            expect(fit.rows).toBeGreaterThanOrEqual(1);
            expect(Number.isInteger(fit.rows)).toBe(true);
            expect(fit.height).toBeLessThanOrEqual(height);
            expect(rowsHeight(fit.rows, fit.tileWidth, wall.gap)).toBeLessThanOrEqual(
              fit.height + 0.5,
            );
            expect(fit.columns * fit.tileWidth + (fit.columns - 1) * wall.gap).toBeLessThanOrEqual(
              width + 0.5,
            );
            expect(fit.perPage).toBe(fit.columns * fit.rows);
            expect(fit.pages).toBe(Math.ceil(count / fit.perPage));
          }
        }
      }
    }
  });

  it('keeps room for the page bar only when there is more than one page', () => {
    expect(fitWholeTiles(wall).height).toBe(720);
    // 3 columns: two pages, so the rows fit in the height less the bar.
    expect(fitWholeTiles({ ...wall, columns: 3 }).height).toBe(680);
  });

  it('shows no more rows than the cameras need', () => {
    expect(fitWholeTiles({ ...wall, count: 2, columns: 2 })).toMatchObject({
      columns: 2,
      rows: 1,
      perPage: 2,
      pages: 1,
    });
  });

  it('pages many cameras by the whole rows that fit', () => {
    // 3 columns of 421 px at 1280 x 900: 3 rows of 237 px fit (727 px), less the bar too.
    expect(
      fitWholeTiles({ ...wall, box: { width: 1280, height: 900 }, count: 32, columns: 3 }),
    ).toMatchObject({ columns: 3, rows: 3, perPage: 9, pages: 4 });
  });

  it('adds columns when not even one row fits, as long as the tiles keep the minimum', () => {
    // One column of 1280 px is 720 px high: in 400 px it takes 2 columns (636 x 358).
    const fit = fitWholeTiles({ ...wall, box: { width: 1280, height: 400 }, columns: 1 });
    expect(fit).toMatchObject({ columns: 2, rows: 1 });
    expect(fit.tileWidth).toBeGreaterThanOrEqual(200);
  });

  it('shrinks the tiles to the height when even the smallest row does not fit', () => {
    const fit = fitWholeTiles({ ...wall, box: { width: 400, height: 90 }, columns: 1, count: 3 });
    expect(fit.rows).toBe(1);
    expect((fit.tileWidth * 9) / 16).toBeLessThanOrEqual(fit.height);
  });

  it('keeps the columns given, with one page, before the box is measured or with no cameras', () => {
    expect(fitWholeTiles({ ...wall, box: { width: 0, height: 0 } })).toMatchObject({
      columns: 4,
      pages: 1,
      perPage: 8,
    });
    expect(fitWholeTiles({ ...wall, count: 0 })).toMatchObject({ pages: 1, perPage: 0 });
  });

  it('fits at 1920 x 1080 and on a phone', () => {
    expect(
      fitWholeTiles({ ...wall, box: { width: 1920, height: 1080 }, count: 8, columns: 4 }),
    ).toMatchObject({ columns: 4, rows: 2, pages: 1 });
    // A phone held upright, one column of 358 px (201 px high) in 600 px: 2 rows of 8 cameras.
    expect(
      fitWholeTiles({
        ...wall,
        box: { width: 358, height: 600 },
        count: 8,
        columns: 1,
        minTile: 160,
      }),
    ).toMatchObject({ columns: 1, rows: 2, perPage: 2, pages: 4 });
  });
});
