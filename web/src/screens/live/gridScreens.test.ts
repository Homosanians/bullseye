import { describe, expect, it } from 'vitest';
import { gridScreens, type GridScreensInput } from './layout';
import { nearestStop, stepFrom } from './useScreenSteps';

/** The owner's room: about 1780 x 970 on his screen. */
const room: GridScreensInput = {
  box: { width: 1780, height: 970 },
  count: 7,
  gap: 8,
  minTile: 200,
  columns: 3,
  chosen: true,
};

/** All the rows and their gaps, at the tiles' own height. */
const tall = (fit: { rows: number; rowHeight: number }, gap: number) =>
  fit.rows * fit.rowHeight + (fit.rows - 1) * gap;

/*
 * 16:9 tiles that fill the grid's width, as another recorder draws them (after
 * cells stretched to the room gave 1 column of thin strips and 4 columns of tall cells): equal
 * columns of the room's width, 16:9 tiles as wide as them, rows as tall as the tiles from the top
 * left. Rows taller than the room scroll; shorter, the rest of the room is under them.
 */
describe('gridScreens', () => {
  it('1 column stacks the cameras in full-width 16:9 tiles and scrolls', () => {
    const fit = gridScreens({ ...room, columns: 1 });
    expect(fit).toMatchObject({ columns: 1, rows: 7, rowsPerScreen: 1, scrolls: true });
    expect(fit.tileWidth).toBe(1780);
    expect(fit.tileHeight).toBeCloseTo(1001.25, 6);
  });

  it('4 columns of 7 cameras are 16:9 tiles of 439 px, never tall cells', () => {
    const fit = gridScreens({ ...room, columns: 4 });
    expect(fit).toMatchObject({ columns: 4, rows: 2, rowsPerScreen: 2, scrolls: false });
    expect(fit.tileWidth).toBeCloseTo(439, 6);
    expect(fit.tileHeight).toBeCloseTo(246.9375, 6);
  });

  it('fills the width: 7 cameras in 3 columns of 588 px, 331 px rows, scrolling by 39 px', () => {
    const fit = gridScreens(room);
    expect(fit).toMatchObject({ columns: 3, rows: 3, rowsPerScreen: 2, screens: 2, scrolls: true });
    expect(fit.tileWidth).toBeCloseTo((1780 - 16) / 3, 6);
    expect(fit.tileHeight).toBeCloseTo((((1780 - 16) / 3) * 9) / 16, 6);
    expect(fit.rowHeight).toBe(fit.tileHeight);
  });

  it('takes the scroll bar from the width where the rows scroll, and only there', () => {
    const fit = gridScreens({ ...room, scrollbar: 10 });
    expect(fit.scrolls).toBe(true);
    expect(fit.tileWidth).toBeCloseTo((1780 - 10 - 16) / 3, 6);
    const fits = gridScreens({ ...room, columns: 5, scrollbar: 10 });
    expect(fits.scrolls).toBe(false);
    expect(fits.tileWidth).toBeCloseTo((1780 - 32) / 5, 6);
  });

  it('shows 7 cameras in 2 columns of 886 px, one row a screen', () => {
    const fit = gridScreens({ ...room, columns: 2 });
    expect(fit).toMatchObject({ columns: 2, rowsPerScreen: 1, rows: 4, scrolls: true });
    expect(fit.tileWidth).toBeCloseTo(886, 6);
    expect(fit.rowHeight).toBeCloseTo(498.375, 6);
  });

  it('keeps a chosen number of columns even where another would show bigger tiles', () => {
    expect(gridScreens({ ...room, count: 4, columns: 3 })).toMatchObject({
      columns: 3,
      rows: 2,
      scrolls: false,
    });
  });

  it('on Auto takes the columns with the biggest tiles that show every camera', () => {
    // 4 cameras: 2 x 2 is 994 px high, over 970; 3 + 1 (588 px tiles) fits.
    expect(gridScreens({ ...room, count: 4, chosen: false })).toMatchObject({
      columns: 3,
      scrolls: false,
    });
    // 7 cameras: 3 columns need 1009 px; 4 columns (2 rows of 248 px) fit.
    expect(gridScreens({ ...room, chosen: false })).toMatchObject({ columns: 4, scrolls: false });
    // 2 cameras in a tall room: one column of 1780 px tiles, 2 rows fit 2010 px.
    expect(
      gridScreens({ ...room, box: { width: 1780, height: 2100 }, count: 2, chosen: false }),
    ).toMatchObject({ columns: 1, scrolls: false });
  });

  it('on Auto keeps the width class where no count shows every camera at the least tile', () => {
    // 64 cameras: none fits on one screen at 200 px, so the width class's columns scroll.
    expect(gridScreens({ ...room, count: 64, columns: 4, chosen: false })).toMatchObject({
      columns: 4,
      scrolls: true,
    });
  });

  it('counts the rows that fit whole, at least 1', () => {
    const one = gridScreens({ ...room, box: { width: 1280, height: 1000 }, columns: 1 });
    expect(one).toMatchObject({ rowsPerScreen: 1, tileWidth: 1280, tileHeight: 720 });
    const short = gridScreens({ ...room, box: { width: 1280, height: 100 }, count: 9 });
    expect(short).toMatchObject({ rowsPerScreen: 1, scrolls: true });
    expect(short.rowHeight).toBeCloseTo(((1280 - 16) / 3 / 16) * 9, 6);
  });

  it('always fills the width with 16:9 tiles, rows their height, scrolling only past the room', () => {
    for (const width of [360, 768, 1024, 1280, 1600, 1780, 1920, 2560]) {
      for (const height of [200, 480, 720, 970, 1080, 1440]) {
        for (const count of [1, 2, 3, 4, 5, 7, 9, 13, 40, 64]) {
          for (const columns of [1, 2, 3, 4, 5, 6]) {
            for (const chosen of [true, false]) {
              const fit = gridScreens({ ...room, box: { width, height }, count, columns, chosen });
              const filledWidth = fit.columns * fit.tileWidth + (fit.columns - 1) * 8;
              expect(filledWidth).toBeCloseTo(width, 6);
              expect(fit.tileWidth / fit.tileHeight).toBeCloseTo(16 / 9, 6);
              expect(fit.rowHeight).toBe(fit.tileHeight);
              expect(fit.scrolls).toBe(tall(fit, 8) > height + 0.5);
              expect(fit.rowsPerScreen).toBeGreaterThanOrEqual(1);
              expect(fit.rowsPerScreen).toBeLessThanOrEqual(fit.rows);
              // The most whole rows that fit the room's height (at least 1).
              if (fit.rowsPerScreen < fit.rows) {
                const more = fit.rowsPerScreen + 1;
                expect(more * fit.rowHeight + (more - 1) * 8).toBeGreaterThan(height + 0.5);
              }
              if (chosen) expect(fit.columns).toBe(columns);
              else {
                // Auto: the fewest columns whose tiles (at least 200 px) show every camera
                // without scrolling, which are the biggest tiles; where none do, the width class.
                const fits = Array.from({ length: count }, (_, at) => at + 1).filter((c) => {
                  const w = (width - (c - 1) * 8) / c;
                  const rows = Math.ceil(count / c);
                  return w + 0.5 >= 200 && rows * ((w * 9) / 16) + (rows - 1) * 8 <= height + 0.5;
                });
                expect(fit.columns).toBe(fits[0] ?? columns);
                if (fits.length > 0) expect(fit.scrolls).toBe(false);
              }
            }
          }
        }
      }
    }
  });

  it('draws nothing odd before the room is known', () => {
    expect(gridScreens({ ...room, box: { width: 0, height: 0 } })).toMatchObject({
      columns: 3,
      scrolls: false,
    });
    expect(gridScreens({ ...room, count: 0 })).toMatchObject({ columns: 3, scrolls: false });
  });
});

describe('grid scroll stops (owner: "snap like 1/2 of single tile height")', () => {
  it('a step moves one stop from the nearest stop and stays in the grid', () => {
    // Half rows of a 489 px row pitch.
    expect(stepFrom(0, 244.5, 1500, 1)).toBe(244.5);
    expect(stepFrom(244.5, 244.5, 1500, 1)).toBe(489);
    expect(stepFrom(244.5, 244.5, 1500, -1)).toBe(0);
    expect(stepFrom(0, 244.5, 1500, -1)).toBe(0);
    expect(stepFrom(1467, 244.5, 1500, 1)).toBe(1500);
    // A screen step from mid-way: from the nearer screen.
    expect(stepFrom(600, 978, 3000, 1)).toBe(1956);
  });

  it('a free scroll settles on the nearest half row, never past the end', () => {
    expect(nearestStop(100, 244.5, 1500)).toBe(0);
    expect(nearestStop(130, 244.5, 1500)).toBe(244.5);
    expect(nearestStop(1490, 244.5, 1500)).toBe(1500);
    expect(nearestStop(50, 0, 1500)).toBe(50);
  });
});
