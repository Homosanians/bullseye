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

/** R rows and their gaps: the room's height, exactly. */
const filled = (fit: { rowsPerScreen: number; rowHeight: number }, gap: number) =>
  fit.rowsPerScreen * fit.rowHeight + (fit.rowsPerScreen - 1) * gap;

describe('gridScreens', () => {
  it('shows 7 cameras in 3 columns on one screen, tiles shrunk to 16:9 so 3 rows fit', () => {
    const fit = gridScreens(room);
    expect(fit).toMatchObject({
      columns: 3,
      rowsPerScreen: 3,
      rows: 3,
      screens: 1,
      scrolls: false,
    });
    expect(filled(fit, 8)).toBeCloseTo(970, 6);
    // Narrower than the 588 px columns: 318 px high at 16:9.
    expect(fit.tileWidth).toBeCloseTo(565.33, 1);
    expect(fit.tileHeight).toBeCloseTo(318, 1);
  });

  it('shows 7 cameras in 2 columns 2 x 2 per screen: cameras 1 to 4, then 5 to 7', () => {
    const fit = gridScreens({ ...room, columns: 2 });
    expect(fit).toMatchObject({ columns: 2, rowsPerScreen: 2, rows: 4, screens: 2, scrolls: true });
    expect(filled(fit, 8)).toBeCloseTo(970, 6);
    expect(fit.tileWidth).toBeCloseTo(855.11, 1);
    expect(fit.tileHeight).toBeCloseTo(481, 1);
  });

  it('shows 1 column one camera per screen, 16:9', () => {
    const fit = gridScreens({ ...room, columns: 1 });
    expect(fit).toMatchObject({ columns: 1, rowsPerScreen: 1, rows: 7, screens: 7, scrolls: true });
    expect(fit.tileHeight).toBeCloseTo(970, 6);
    expect(fit.tileWidth).toBeCloseTo(1724.44, 1);
  });

  it('scrolls 40 cameras in 4 columns in screens of whole rows', () => {
    const fit = gridScreens({ ...room, count: 40, columns: 4 });
    expect(fit).toMatchObject({
      columns: 4,
      rowsPerScreen: 4,
      rows: 10,
      screens: 3,
      scrolls: true,
    });
    expect(filled(fit, 8)).toBeCloseTo(970, 6);
    expect(fit.tileWidth).toBeLessThanOrEqual((1780 - 24) / 4);
  });

  it('keeps a chosen number of columns even where another would show bigger tiles', () => {
    expect(gridScreens({ ...room, count: 4, columns: 3 })).toMatchObject({
      columns: 3,
      rowsPerScreen: 2,
      scrolls: false,
    });
  });

  it('on Auto takes other columns only to fit every camera on one screen at bigger tiles', () => {
    // 4 cameras: 2 x 2 (855 px) beats 3 + 1 (588 px).
    expect(gridScreens({ ...room, count: 4, chosen: false })).toMatchObject({
      columns: 2,
      rowsPerScreen: 2,
      scrolls: false,
    });
    // 7 cameras: 3 columns (565 px) beat 4 (2 rows, 437 px) and 2 (4 rows, 420 px).
    expect(gridScreens({ ...room, chosen: false })).toMatchObject({ columns: 3, scrolls: false });
    // 64 cameras: none fits on one screen at 200 px, so the width class's columns scroll.
    expect(gridScreens({ ...room, count: 64, columns: 4, chosen: false })).toMatchObject({
      columns: 4,
      scrolls: true,
    });
  });

  it('rounds the rows that fit to the nearest whole number, at least 1', () => {
    // 1.4 rows of 16:9 at 1280 px fit 1000 px: 1 row, the tile as wide as the column.
    const one = gridScreens({ ...room, box: { width: 1280, height: 1000 }, columns: 1 });
    expect(one).toMatchObject({ rowsPerScreen: 1, tileWidth: 1280, tileHeight: 720 });
    const short = gridScreens({ ...room, box: { width: 1280, height: 100 }, count: 9 });
    expect(short).toMatchObject({ rowsPerScreen: 1, scrolls: true, rowHeight: 100 });
  });

  it('always keeps the cameras’ 16:9, within 1 px', () => {
    for (const width of [360, 768, 1024, 1280, 1600, 1780, 1920, 2560]) {
      for (const height of [200, 480, 720, 970, 1080, 1440]) {
        for (const count of [1, 2, 3, 4, 5, 7, 9, 13, 40, 64]) {
          for (const columns of [1, 2, 3, 4, 5, 6]) {
            for (const chosen of [true, false]) {
              const fit = gridScreens({ ...room, box: { width, height }, count, columns, chosen });
              expect(Math.abs(fit.tileWidth - (fit.tileHeight * 16) / 9)).toBeLessThanOrEqual(1);
              expect(fit.tileHeight).toBeLessThanOrEqual(fit.rowHeight + 1e-6);
              // Scrolling, the rows fill the room exactly; on one screen they may leave room.
              if (fit.scrolls) expect(filled(fit, 8)).toBeCloseTo(height, 6);
              else expect(filled(fit, 8)).toBeLessThanOrEqual(height + 1e-6);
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

describe('rows that all fit on one screen', () => {
  it('are the tiles own height, so no row looks skipped (owner: "did miss 2nd row")', () => {
    const at = gridScreens({ ...room, columns: 5 });
    expect(at.rows).toBe(2);
    expect(at.scrolls).toBe(false);
    expect(at.rowHeight).toBeCloseTo(at.tileHeight, 5);
    expect(at.tileWidth / at.tileHeight).toBeCloseTo(16 / 9, 5);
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
