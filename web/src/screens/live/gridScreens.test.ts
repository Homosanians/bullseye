import { describe, expect, it } from 'vitest';
import { CELL_SHAPE_TOLERANCE, gridScreens, type GridScreensInput } from './layout';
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

/** All the rows and their gaps, at the rows' height. */
const tall = (fit: { rows: number; rowHeight: number }, gap: number) =>
  fit.rows * fit.rowHeight + (fit.rows - 1) * gap;

/** The share of `length` each of `parts` takes, `gap` between them. */
const share = (length: number, parts: number, gap: number) =>
  Math.max(0, (length - (parts - 1) * gap) / parts);

const LOW = (16 / 9) * (1 - CELL_SHAPE_TOLERANCE);
const HIGH = (16 / 9) * (1 + CELL_SHAPE_TOLERANCE);

/*
 * 16:9 tiles that fill the grid's width, as another recorder draws them (after cells
 * stretched to the room gave 1 column of thin strips and 4 columns of tall cells): equal columns
 * of the room's width, from the top left. Where rows sharing the room's height give cells within
 * 10% of 16:9, they fill it exactly; otherwise the tiles are exactly 16:9, rows as tall as the
 * tiles, scrolling where taller than the room and leaving the rest of it under them otherwise.
 */
describe('gridScreens', () => {
  it('the tolerance is a cell of 1.6 to 1.96 wide for its height', () => {
    expect(LOW).toBeCloseTo(1.6, 6);
    expect(HIGH).toBeCloseTo(1.956, 3);
  });

  it('fills the owner’s room: 7 cameras in 3 columns of 588 x 318 px cells, no scroll', () => {
    for (const chosen of [true, false]) {
      const fit = gridScreens({ ...room, chosen });
      expect(fit).toMatchObject({ columns: 3, rows: 3, rowsPerScreen: 3, scrolls: false });
      expect(fit.tileWidth).toBeCloseTo(588, 6);
      expect(fit.rowHeight).toBeCloseTo(318, 6);
      expect(tall(fit, 8)).toBeCloseTo(970, 6);
    }
    // Seamless (no gap), as the owner's box: 593 x 323.
    const seamless = gridScreens({ ...room, gap: 0, chosen: false });
    expect(seamless.columns).toBe(3);
    expect(seamless.tileWidth).toBeCloseTo(593.33, 1);
    expect(seamless.rowHeight).toBeCloseTo(323.33, 1);
  });

  it('just outside the tolerance the tiles stay 16:9: 3 columns scroll in a 900 px room', () => {
    // 3 rows of 294.7 px would be 588 / 294.7 = 2.0 wide for their height, over 1.96.
    const box = { width: 1780, height: 900 };
    const fit = gridScreens({ ...room, box });
    expect(fit).toMatchObject({ columns: 3, rows: 3, scrolls: true });
    expect(fit.tileWidth / fit.tileHeight).toBeCloseTo(16 / 9, 6);
    // Auto: 4 columns of 16:9 tiles, the rest of the room under them.
    const auto = gridScreens({ ...room, box, chosen: false });
    expect(auto).toMatchObject({ columns: 4, scrolls: false });
    expect(auto.tileWidth / auto.tileHeight).toBeCloseTo(16 / 9, 6);
    // Just inside, at 940 px: 588 / 308 = 1.91, so the 3 rows fill it.
    const inside = gridScreens({ ...room, box: { width: 1780, height: 940 }, chosen: false });
    expect(inside).toMatchObject({ columns: 3, scrolls: false });
    expect(inside.rowHeight).toBeCloseTo(308, 6);
  });

  it('1 column stacks the cameras in full-width 16:9 tiles and scrolls, never strips', () => {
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

  it('takes the scroll bar from the width where the rows scroll, and only there', () => {
    const fit = gridScreens({ ...room, columns: 2, scrollbar: 10 });
    expect(fit.scrolls).toBe(true);
    expect(fit.tileWidth).toBeCloseTo((1780 - 10 - 8) / 2, 6);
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

  it('on Auto takes the columns with the biggest cells that show every camera', () => {
    // 4 cameras: 2 x 2 cells of 886 x 481 (1.84) fill the room.
    expect(gridScreens({ ...room, count: 4, chosen: false })).toMatchObject({
      columns: 2,
      rowHeight: 481,
      scrolls: false,
    });
    // 2 cameras in a tall room: one column of 1780 x 1046 cells (1.70).
    expect(
      gridScreens({ ...room, box: { width: 1780, height: 2100 }, count: 2, chosen: false }),
    ).toMatchObject({ columns: 1, scrolls: false });
  });

  it('on Auto keeps the width class where no count shows every camera at the least tile', () => {
    // 100 cameras: none fits on one screen at 200 px, so the width class's columns scroll.
    expect(gridScreens({ ...room, count: 100, columns: 4, chosen: false })).toMatchObject({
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

  it('a camera in a wide room is a 16:9 tile capped by its height, never scrolling', () => {
    for (const chosen of [true, false]) {
      const fit = gridScreens({
        ...room,
        box: { width: 1700, height: 850 },
        count: 1,
        columns: 1,
        chosen,
      });
      expect(fit).toMatchObject({ columns: 1, rows: 1, scrolls: false, capped: true });
      expect(fit.tileWidth).toBeCloseTo((850 * 16) / 9, 6);
      expect(fit.tileHeight).toBeCloseTo(850, 6);
    }
  });

  it('a few cameras in a wide room on Auto: the biggest tiles capped by the height', () => {
    // 2 cameras in 2400 x 500: 1 column would scroll, 2 in a row are capped at 889 x 500.
    const fit = gridScreens({
      ...room,
      box: { width: 2400, height: 500 },
      count: 2,
      chosen: false,
    });
    expect(fit).toMatchObject({ columns: 2, rows: 1, scrolls: false, capped: true });
    expect(fit.tileWidth).toBeCloseTo((500 * 16) / 9, 6);
    // Chosen 1 column of 2 rows keeps scrolling.
    expect(
      gridScreens({ ...room, box: { width: 2400, height: 500 }, count: 2, columns: 1 }),
    ).toMatchObject({ scrolls: true, capped: false });
  });

  it('a phone held sideways (800 x 360, least tile 160) never scrolls on Auto', () => {
    const phone = { ...room, box: { width: 800, height: 360 }, minTile: 160, chosen: false };
    const one = gridScreens({ ...phone, count: 1 });
    expect(one).toMatchObject({ columns: 1, scrolls: false, capped: true });
    expect(one.tileWidth).toBeCloseTo(640, 6);
    // 4 cameras: 3 + 1 of 261 x 147 fit at the whole width; 2 x 2 would scroll.
    const four = gridScreens({ ...phone, count: 4 });
    expect(four).toMatchObject({ columns: 3, rows: 2, scrolls: false, capped: false });
  });

  it('always fills the width, the cells 16:9 or filling the room within the tolerance', () => {
    for (const width of [360, 768, 1024, 1280, 1600, 1700, 1780, 1920, 2400, 2560]) {
      for (const height of [200, 360, 480, 500, 600, 720, 850, 900, 970, 1080, 1440]) {
        for (const count of [1, 2, 3, 4, 5, 7, 9, 13, 40, 64]) {
          for (const columns of [1, 2, 3, 4, 5, 6]) {
            for (const chosen of [true, false]) {
              const fit = gridScreens({ ...room, box: { width, height }, count, columns, chosen });
              const at = `${String(width)}x${String(height)} ${String(count)} ${String(columns)} ${String(chosen)}`;
              const filledWidth = fit.columns * fit.tileWidth + (fit.columns - 1) * 8;
              if (fit.capped) {
                // Capped by the height: every row on the screen, the spare room on the right.
                expect(filledWidth, at).toBeLessThanOrEqual(width + 1e-6);
                expect(tall(fit, 8), at).toBeCloseTo(Math.min(height, tall(fit, 8)), 6);
                expect(tall(fit, 8), at).toBeLessThanOrEqual(height + 1e-6);
                expect(fit.scrolls, at).toBe(false);
              } else expect(filledWidth, at).toBeCloseTo(width, 6);
              expect(fit.rowHeight, at).toBe(fit.tileHeight);
              const shape = fit.tileWidth / fit.tileHeight;
              const filled = share(height, fit.rows, 8);
              const fills = shape >= LOW - 1e-9 && shape <= HIGH + 1e-9;
              if (Math.abs(shape - 16 / 9) > 1e-9) {
                // Off 16:9 only to fill the room exactly, within the tolerance.
                expect(fills, at).toBe(true);
                expect(fit.rowHeight, at).toBeCloseTo(filled, 6);
                expect(fit.scrolls, at).toBe(false);
              } else {
                // Exactly 16:9: filling would be off the tolerance (or 16:9 fills exactly).
                const fillShape = fit.tileWidth / filled;
                if (fillShape >= LOW && fillShape <= HIGH) {
                  expect(fit.rowHeight, at).toBeCloseTo(filled, 6);
                }
                expect(fit.scrolls, at).toBe(tall(fit, 8) > height + 0.5);
              }
              expect(fit.rowsPerScreen, at).toBeGreaterThanOrEqual(1);
              expect(fit.rowsPerScreen, at).toBeLessThanOrEqual(fit.rows);
              if (fit.rowsPerScreen < fit.rows) {
                const more = fit.rowsPerScreen + 1;
                expect(more * fit.rowHeight + (more - 1) * 8, at).toBeGreaterThan(height + 0.5);
              }
              // One row never scrolls: the room's height caps it.
              if (fit.rows === 1) expect(fit.scrolls, at).toBe(false);
              if (chosen) expect(fit.columns, at).toBe(columns);
              else {
                // Auto: the biggest cells that show every camera without scrolling, tiles at
                // least 200 px wide; where none do, the width class.
                const areas = Array.from({ length: count }, (_, i) => i + 1).flatMap((c) => {
                  const w = share(width, c, 8);
                  const rows = Math.ceil(count / c);
                  if (w + 0.5 < 200) return [];
                  const h = share(height, rows, 8);
                  if (h > 0 && w / h >= LOW && w / h <= HIGH) return [w * h];
                  const t = (w * 9) / 16;
                  return rows * t + (rows - 1) * 8 <= height + 0.5 ? [w * t] : [];
                });
                if (areas.length === 0) {
                  // None fills or fits: the biggest 16:9 tiles capped by the room's height;
                  // only where those are under the least tile too, the width class.
                  const capped = Array.from({ length: count }, (_, i) => i + 1)
                    .map((c) =>
                      Math.min(
                        share(width, c, 8),
                        (share(height, Math.ceil(count / c), 8) * 16) / 9,
                      ),
                    )
                    .filter((w) => w + 0.5 >= 200);
                  if (capped.length === 0) expect(fit.columns, at).toBe(columns);
                  else {
                    expect(fit.capped, at).toBe(true);
                    expect(fit.scrolls, at).toBe(false);
                    expect(fit.tileWidth + 0.5, at).toBeGreaterThanOrEqual(Math.max(...capped));
                  }
                } else {
                  expect(fit.scrolls, at).toBe(false);
                  expect(fit.tileWidth * fit.tileHeight, at).toBeGreaterThanOrEqual(
                    Math.max(...areas) / 1.01,
                  );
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
