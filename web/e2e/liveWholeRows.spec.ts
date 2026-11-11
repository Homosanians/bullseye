import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The Live grid in cells that fill the screen (cells fill the screen, as
 * other recorders do), on the mocked box: the cells share the grid's box, nothing left
 * over and nothing between them but the gap, the rows all as high, each tile its whole cell, from
 * the top left, the grid's bottom on the room's bottom, no option and no pages. Only cells under
 * the least cell make the grid scroll, in whole rows that fill its height: half a row a wheel
 * notch and a screen of whole rows a PageDown.
 */

const grid = (page: Page) => page.getByRole('list', { name: 'Cameras' });

/** Opens Live with `cameras` cameras, and `columns` under Columns (Auto when left out). */
async function openLive(page: Page, cameras: number, columns?: number): Promise<void> {
  if (columns !== undefined) {
    await page.addInitScript((value) => {
      window.localStorage.setItem('bullseye.liveColumns', value);
    }, String(columns));
  }
  await page.goto(`./?cameras=${String(cameras)}#/live`);
  await expect(grid(page).getByRole('figure')).toHaveCount(cameras);
  await expect(grid(page)).toHaveAttribute('data-whole-rows', '');
}

/**
 * At rest: the grid's bottom on the bottom of its room (what scrolls it, less its padding), ±1 px,
 * and every tile wholly inside it or wholly outside it, where it does not scroll and, where it
 * does, at its top (whole rows fill the room). Returns the tiles shown whole.
 */
async function wholeAtRest(page: Page): Promise<number> {
  return grid(page).evaluate((list) => {
    let scroller: HTMLElement | null = null;
    for (let at = list.parentElement; at !== null; at = at.parentElement) {
      const { overflowY } = getComputedStyle(at);
      if (overflowY === 'auto' || overflowY === 'scroll') {
        scroller = at;
        break;
      }
    }
    const outer = scroller?.getBoundingClientRect() ?? new DOMRect(0, 0, innerWidth, innerHeight);
    const pad = scroller === null ? 0 : parseFloat(getComputedStyle(scroller).paddingBottom);
    const roomBottom = Math.min(
      innerHeight,
      outer.top + (scroller?.clientTop ?? 0) + (scroller?.clientHeight ?? innerHeight) - pad,
    );
    const box = list.getBoundingClientRect();
    if (Math.abs(box.bottom - roomBottom) > 1) {
      throw new Error(`the grid ends at ${String(box.bottom)}, the room at ${String(roomBottom)}`);
    }
    if (scroller !== null && scroller.scrollHeight > scroller.clientHeight + 1) {
      throw new Error('the page scrolls under the grid');
    }
    const top = Math.max(box.top, outer.top, 0);
    const bottom = Math.min(box.bottom, innerHeight);
    let whole = 0;
    for (const tile of list.querySelectorAll('figure')) {
      const at = tile.getBoundingClientRect();
      const inside = at.top >= top - 1 && at.bottom <= bottom + 1;
      const outside = at.bottom <= top + 1 || at.top >= bottom - 1;
      if (!inside && !outside && (!list.hasAttribute('data-scrolls') || list.scrollTop === 0)) {
        throw new Error(
          `a tile is cut: ${JSON.stringify({ top: at.top, bottom: at.bottom, from: top, to: bottom })}`,
        );
      }
      if (inside && at.right <= innerWidth + 1 && at.left >= -1) whole += 1;
    }
    return whole;
  });
}

async function noOptionNoPages(page: Page): Promise<void> {
  await expect(page.getByRole('navigation', { name: 'Camera pages' })).toHaveCount(0);
  await page.getByRole('button', { name: 'View options' }).click();
  const options = page.getByRole('dialog', { name: 'View options' });
  await expect(options).toBeVisible();
  await expect(options.getByRole('switch', { name: /Fit whole tiles/ })).toHaveCount(0);
  await page.keyboard.press('Escape');
  await expect(options).toBeHidden();
}

async function fullScreen(page: Page): Promise<void> {
  await page.getByRole('button', { name: 'Full screen' }).click();
  await expect
    .poll(() => page.evaluate(() => document.fullscreenElement?.hasAttribute('data-whole-rows')))
    .toBe(true);
}

/**
 * The cells fill the grid's box from its top left, ±1 px: the first at the top left, the first
 * row's last on the right edge of what shows them (its scroll bar left out), the rows all as high
 * with nothing between them but the gap, each tile its whole cell, and, where the grid does not
 * scroll, the last row on the grid's bottom.
 */
async function cellsFill(page: Page): Promise<void> {
  const off = await grid(page).evaluate((list) => {
    const box = list.getBoundingClientRect();
    const gap = parseFloat(getComputedStyle(list).rowGap || '0');
    const cells = [...list.querySelectorAll(':scope > li')].map((li) => ({
      cell: li.getBoundingClientRect(),
      tile: li.querySelector('figure')?.getBoundingClientRect() ?? li.getBoundingClientRect(),
    }));
    const first = cells[0]?.cell;
    const last = cells.at(-1)?.cell;
    if (first === undefined || last === undefined) throw new Error('no cells');
    const rows: DOMRect[] = [];
    for (const { cell } of cells) {
      if (!rows.some((row) => Math.abs(row.top - cell.top) < 1)) rows.push(cell);
    }
    const row = cells.filter(({ cell }) => Math.abs(cell.top - first.top) < 1);
    const heights = rows.map((cell) => cell.height);
    // From the content's origin: the grid may be scrolled.
    const top = box.top + list.clientTop - list.scrollTop;
    return {
      top: first.top - top,
      left: first.left - box.left,
      right:
        box.left + list.clientLeft + list.clientWidth - Math.max(...row.map((c) => c.cell.right)),
      between: Math.max(
        0,
        ...rows.slice(1).map((cell, at) => Math.abs(cell.top - (rows[at]?.bottom ?? 0) - gap)),
      ),
      uneven: Math.max(...heights) - Math.min(...heights),
      tile: Math.max(
        ...cells.map(({ cell, tile }) =>
          Math.max(Math.abs(cell.width - tile.width), Math.abs(cell.height - tile.height)),
        ),
      ),
      bottom: list.hasAttribute('data-scrolls') ? 0 : box.bottom - last.bottom,
    };
  });
  for (const [what, by] of Object.entries(off)) {
    expect(Math.abs(by), what).toBeLessThanOrEqual(1);
  }
}

/** Waits until the grid's scroll stops moving; returns where it rests and its screen's height. */
async function rest(page: Page) {
  let last = -1;
  await expect
    .poll(
      async () => {
        const now = await grid(page).evaluate((list) => list.scrollTop);
        const still = now === last;
        last = now;
        return still;
      },
      { intervals: [200] },
    )
    .toBe(true);
  return grid(page).evaluate((list) => {
    const style = getComputedStyle(list);
    const rows = Number(list.dataset.rowsPerScreen ?? '1');
    const row =
      parseFloat(style.getPropertyValue('--live-row-height')) + parseFloat(style.rowGap || '0');
    const max = list.scrollHeight - list.clientHeight;
    return { top: list.scrollTop, screen: rows * row, half: row / 2, rows, max };
  });
}

/**
 * The rows per screen by the owner's rule, from the grid as drawn: every row where every row fits
 * in cells of at least the least cell (200 px wide at 16:9, 160 px under 1024 px), else the whole
 * rows of that height that fit the room, at least 1.
 */
async function rowsByRule(page: Page): Promise<number> {
  return grid(page).evaluate((list) => {
    const style = getComputedStyle(list);
    const height = parseFloat(style.getPropertyValue('--live-room'));
    const gap = parseFloat(style.rowGap || '0');
    const columns = style.gridTemplateColumns.split(' ').length;
    const all = Math.ceil(list.querySelectorAll('figure').length / columns);
    const least = ((innerWidth < 1024 ? 160 : 200) * 9) / 16;
    if ((height - (all - 1) * gap) / all + 0.5 >= least) return all;
    return Math.min(all, Math.max(1, Math.floor((height + gap + 0.5) / (least + gap))));
  });
}

/** One wheel notch over the grid, then where it rests. */
async function wheelNotch(page: Page, by: number) {
  await grid(page).hover();
  await page.mouse.wheel(0, by);
  return rest(page);
}

/**
 * The cameras of screen `at` (from 0), `perScreen` of them, wholly on the grid's box with the
 * screen's first row on its top, ±1 px, and the cameras before them out of it. The last screen
 * may rest higher, at the grid's end: then its cameras are whole and the last row on the bottom.
 */
async function onScreen(page: Page, at: number, perScreen: number): Promise<void> {
  const placed = await grid(page).evaluate((list) => {
    const box = list.getBoundingClientRect();
    return [...list.querySelectorAll(':scope > li')].map((li) => {
      const cell = li.getBoundingClientRect();
      const tile = li.querySelector('figure')?.getBoundingClientRect() ?? cell;
      return {
        top: cell.top - box.top,
        whole: tile.top >= box.top - 1 && tile.bottom <= box.bottom + 1,
        gone: tile.bottom <= box.top + 1 || tile.top >= box.bottom - 1,
      };
    });
  });
  const first = at * perScreen;
  const shown = placed.slice(first, first + perScreen);
  expect(shown.length).toBeGreaterThan(0);
  // The rows run to whole screens (`--live-rows`), so the last screen too rests on its top.
  expect(Math.abs(shown[0]?.top ?? Infinity)).toBeLessThanOrEqual(1);
  expect(shown.every((cell) => cell.whole)).toBe(true);
  expect(placed.slice(0, first).every((cell) => cell.gone)).toBe(true);
  expect(placed.slice(first + perScreen).every((cell) => cell.gone)).toBe(true);
}

for (const size of [
  { width: 1280, height: 720 },
  { width: 1920, height: 1080 },
]) {
  test.describe(`at ${String(size.width)} x ${String(size.height)}`, () => {
    test.use({ viewport: size });

    test('7 cameras on Auto fill the window and the full screen, nothing cut', async ({ page }) => {
      await openLive(page, 7);
      await expect(grid(page)).not.toHaveAttribute('data-scrolls');
      await expect.poll(() => wholeAtRest(page)).toBe(7);
      await cellsFill(page);
      await noOptionNoPages(page);

      await fullScreen(page);
      await expect.poll(() => wholeAtRest(page)).toBe(7);
      await cellsFill(page);
      await expect(page.getByRole('navigation', { name: 'Camera pages' })).toHaveCount(0);
    });

    test('3 columns fill the room with 7 cameras, without scrolling', async ({ page }) => {
      await openLive(page, 7, 3);
      for (const step of ['window', 'full screen']) {
        if (step === 'full screen') await fullScreen(page);
        await expect
          .poll(() => grid(page).evaluate((list) => getComputedStyle(list).gridTemplateColumns))
          .toMatch(/^\S+ \S+ \S+$/);
        await cellsFill(page);
        // 3 rows of at least the least cell fit both sizes, in the window and in full screen.
        await expect(grid(page)).not.toHaveAttribute('data-scrolls');
        await expect.poll(() => wholeAtRest(page)).toBe(7);
      }
    });

    test('2 columns of 24 cameras scroll: a wheel notch moves half a row, PageDown one screen', async ({
      page,
    }) => {
      await openLive(page, 24, 2);
      for (const step of ['window', 'full screen']) {
        if (step === 'full screen') await fullScreen(page);
        // The whole rows of the tiles as drawn that fit the room.
        const rows = await rowsByRule(page);
        await expect(grid(page)).toHaveAttribute('data-rows-per-screen', String(rows));
        await cellsFill(page);
        if (rows >= 12) {
          await expect(grid(page)).not.toHaveAttribute('data-scrolls');
          expect(await wholeAtRest(page)).toBe(24);
          continue;
        }
        await expect(grid(page)).toHaveAttribute('data-scrolls', '');
        const perScreen = rows * 2;
        let at = await rest(page);
        if (at.top > 0) {
          await grid(page).evaluate((list) => {
            list.scrollTop = 0;
          });
          at = await rest(page);
        }
        expect(at.top).toBe(0);
        await onScreen(page, 0, perScreen);
        await wholeAtRest(page);

        // One notch: half a row down (owner: "snap like 1/2 of single tile height").
        at = await wheelNotch(page, 100);
        expect(Math.abs(at.top - Math.min(at.half, at.max))).toBeLessThanOrEqual(1);

        await page.keyboard.press('PageUp');
        expect((await rest(page)).top).toBe(0);
        await page.keyboard.press('PageDown');
        at = await rest(page);
        expect(Math.abs(at.top - at.screen)).toBeLessThanOrEqual(1);
        await onScreen(page, 1, perScreen);
        await cellsFill(page);
      }
    });

    test('1 column of 12 cameras scrolls half a camera at a time', async ({ page }) => {
      await openLive(page, 12, 1);
      for (const step of ['window', 'full screen']) {
        if (step === 'full screen') await fullScreen(page);
        await expect(grid(page)).toHaveAttribute('data-scrolls', '');
        await cellsFill(page);
        const from = await rest(page);
        const at = await wheelNotch(page, 100);
        // From the nearest half row, one half row on (full screen may leave it between stops).
        const next = Math.min(at.max, (Math.round(from.top / at.half) + 1) * at.half);
        expect(Math.abs(at.top - next)).toBeLessThanOrEqual(1);
      }
    });

    test('64 cameras scroll and rest on a half row', async ({ page }) => {
      await openLive(page, 64);
      await expect(grid(page)).toHaveAttribute('data-scrolls', '');
      await expect.poll(() => wholeAtRest(page)).toBeGreaterThan(0);
      await cellsFill(page);
      await noOptionNoPages(page);

      const at = await wheelNotch(page, 170);
      expect(at.top).toBeGreaterThan(0);
      const off = at.top % at.half;
      expect(Math.min(off, at.half - off)).toBeLessThanOrEqual(1);

      // Full screen has more room: the 64 may all fit (1920 x 1080), or scroll in half rows.
      await fullScreen(page);
      await cellsFill(page);
      if ((await grid(page).getAttribute('data-scrolls')) === '') {
        const there = await wheelNotch(page, 100);
        const offThere = there.top % there.half;
        expect(Math.min(offThere, there.half - offThere)).toBeLessThanOrEqual(1);
      } else {
        expect(await wholeAtRest(page)).toBe(64);
      }
    });
  });
}
