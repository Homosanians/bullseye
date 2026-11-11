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

/** The share of `length` each of `parts` takes, `gap` between them. */
const share = (length: number, parts: number, gap: number) =>
  Math.max(0, (length - (parts - 1) * gap) / parts);
/** The biggest 16:9 picture a cell of `w` x `h` holds whole (Fit). */
const picture = (w: number, h: number) => {
  const pw = Math.min(w, (h * 16) / 9);
  return pw * ((pw * 9) / 16);
};

/** The cells as drawn: their width and height, and what they take of the room. */
const across = (fit: { columns: number; tileWidth: number }, gap: number) =>
  fit.columns * fit.tileWidth + (fit.columns - 1) * gap;
const down = (rows: number, rowHeight: number, gap: number) => rows * rowHeight + (rows - 1) * gap;

/*
 * Cells that fill the room (cells fill the screen, as other recorders
 * do): the columns share the room's width and the rows its height, nothing left over, no gap but
 * the gap, the rows all as high. Only cells lower than the least cell (200 px at 16:9, 112.5 px)
 * make the grid scroll, in whole rows that fill the room's height.
 */
describe('gridScreens', () => {
  it('fills the room: 7 cameras in 3 columns of 588 px, 3 rows of 318 px, no scroll', () => {
    const fit = gridScreens(room);
    expect(fit).toMatchObject({
      columns: 3,
      rows: 3,
      rowsPerScreen: 3,
      screens: 1,
      scrolls: false,
    });
    expect(fit.tileWidth).toBeCloseTo(588, 6);
    expect(fit.rowHeight).toBeCloseTo(318, 6);
    expect(fit.tileHeight).toBe(fit.rowHeight);
  });

  it('fills the room in 2 columns and in 1, the cells any shape', () => {
    expect(gridScreens({ ...room, columns: 2 })).toMatchObject({
      rows: 4,
      scrolls: false,
      tileWidth: 886,
      rowHeight: 236.5,
    });
    const one = gridScreens({ ...room, columns: 1 });
    expect(one).toMatchObject({ rows: 7, scrolls: false, tileWidth: 1780 });
    expect(one.rowHeight).toBeCloseTo(922 / 7, 6);
  });

  it('one camera is the whole room', () => {
    for (const chosen of [true, false]) {
      expect(gridScreens({ ...room, count: 1, columns: 1, chosen })).toMatchObject({
        columns: 1,
        rows: 1,
        tileWidth: 1780,
        tileHeight: 970,
        scrolls: false,
      });
    }
    // An ultrawide in full screen and a phone held sideways: still the whole room.
    expect(
      gridScreens({ ...room, box: { width: 2560, height: 1080 }, count: 1, chosen: false }),
    ).toMatchObject({ columns: 1, tileWidth: 2560, tileHeight: 1080 });
    expect(
      gridScreens({
        ...room,
        box: { width: 600, height: 300 },
        count: 1,
        minTile: 160,
        chosen: false,
      }),
    ).toMatchObject({ columns: 1, tileWidth: 600, tileHeight: 300 });
  });

  it('scrolls only below the least cell, in whole rows that fill the room', () => {
    // 40 cameras in 4 columns: 10 rows would be 89.8 px; 8 rows of 114.25 px a screen instead.
    const fit = gridScreens({ ...room, count: 40, columns: 4 });
    expect(fit).toMatchObject({ rows: 10, rowsPerScreen: 8, screens: 2, scrolls: true });
    expect(fit.rowHeight).toBeCloseTo(114.25, 6);
    expect(fit.tileWidth).toBeCloseTo(439, 6);
    const short = gridScreens({ ...room, box: { width: 1280, height: 100 }, count: 9 });
    expect(short).toMatchObject({ rowsPerScreen: 1, scrolls: true, rowHeight: 100 });
  });

  it('takes the scroll bar from the width where the rows scroll, and only there', () => {
    const fit = gridScreens({ ...room, count: 40, columns: 4, scrollbar: 10 });
    expect(fit.tileWidth).toBeCloseTo((1770 - 24) / 4, 6);
    expect(gridScreens({ ...room, scrollbar: 10 }).tileWidth).toBeCloseTo(588, 6);
  });

  it('keeps a chosen number of columns even where another would show bigger pictures', () => {
    expect(gridScreens({ ...room, count: 4, columns: 3 })).toMatchObject({
      columns: 3,
      rows: 2,
      scrolls: false,
    });
  });

  it('on Auto takes the cells that hold the biggest 16:9 picture, every camera on one screen', () => {
    // 4 cameras: 2 x 2 cells of 886 x 481 (a 855 x 481 picture) beat 3 + 1 and 4 in a row.
    expect(gridScreens({ ...room, count: 4, chosen: false })).toMatchObject({ columns: 2 });
    // 7 cameras: 3 x 3 cells of 588 x 318 beat 4 x 2 (439 x 481, a 439 x 247 picture).
    expect(gridScreens({ ...room, chosen: false })).toMatchObject({ columns: 3, scrolls: false });
    // 64 cameras: 8 columns of 8 rows of 114 px still hold the least cell.
    expect(gridScreens({ ...room, count: 64, chosen: false })).toMatchObject({
      columns: 8,
      scrolls: false,
    });
  });

  it('on Auto keeps the width class where no count shows every camera at the least cell', () => {
    expect(gridScreens({ ...room, count: 100, columns: 4, chosen: false })).toMatchObject({
      columns: 4,
      scrolls: true,
    });
  });

  it('always fills the room, or scrolls the most whole rows of at least the least cell', () => {
    const least = 200 / (16 / 9);
    for (const width of [360, 768, 1024, 1280, 1600, 1780, 1920, 2560]) {
      for (const height of [80, 100, 200, 480, 720, 970, 1080, 1440]) {
        for (const count of [1, 2, 3, 4, 5, 7, 9, 13, 40, 64]) {
          for (const columns of [1, 2, 3, 4, 5, 6]) {
            for (const chosen of [true, false]) {
              const fit = gridScreens({ ...room, box: { width, height }, count, columns, chosen });
              const at = `${String(width)}x${String(height)} ${String(count)} ${String(columns)} ${String(chosen)}`;
              expect(fit.tileHeight, at).toBe(fit.rowHeight);
              expect(down(fit.rowsPerScreen, fit.rowHeight, 8), at).toBeCloseTo(height, 6);
              if (fit.scrolls) {
                expect(fit.rowsPerScreen, at).toBeLessThan(fit.rows);
                if (fit.rowsPerScreen > 1) {
                  expect(fit.rowHeight + 0.5, at).toBeGreaterThanOrEqual(least);
                }
                // The most whole rows that fit: one more would fall under the least cell.
                expect(share(height, fit.rowsPerScreen + 1, 8) + 0.5, at).toBeLessThan(least);
              } else {
                expect(fit.rowsPerScreen, at).toBe(fit.rows);
                expect(across(fit, 8), at).toBeCloseTo(width, 6);
                // Not scrolling, the cells hold the least cell; only a single row in a room
                // lower than it is lower (it has nothing to scroll to).
                if (fit.rows > 1) expect(fit.rowHeight + 0.5, at).toBeGreaterThanOrEqual(least);
              }
              if (!chosen) {
                // Auto: the best of the counts that show every camera, by the picture each
                // cell holds; where none does, the width class.
                const fitting = Array.from({ length: count }, (_, at) => at + 1)
                  .map((c) => {
                    const rows = Math.ceil(count / c);
                    const w = share(width, c, 8);
                    const h = share(height, rows, 8);
                    return { c, w, h };
                  })
                  .filter(({ w, h }) => w + 0.5 >= 200 && h + 0.5 >= least);
                if (fitting.length === 0) {
                  expect(fit.columns, at).toBe(columns);
                } else {
                  const best = Math.max(...fitting.map(({ w, h }) => picture(w, h)));
                  expect(picture(fit.tileWidth, fit.tileHeight), at).toBeGreaterThanOrEqual(
                    best * 0.995,
                  );
                  expect(fit.scrolls, at).toBe(false);
                }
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
