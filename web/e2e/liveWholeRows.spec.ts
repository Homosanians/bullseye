import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The Live grid in screens of whole rows of 16:9 tiles (third pass), on the
 * mocked box: no tile partly visible at rest, every tile 16:9, the grid's bottom on the room's
 * bottom, no option and no pages; with more rows than a screen holds the grid scrolls itself and
 * comes to rest only on a screen boundary, one screen per wheel notch or PageDown.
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
 * At rest: every tile wholly inside what shows it or wholly outside it, and the grid's bottom on
 * the bottom of its room (what scrolls it, less its padding), ±1 px. Returns the tiles shown whole.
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
      if (!inside && !outside) {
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

/** Every tile at the cameras' 16:9, ±1 px; never stretched nor squashed. */
async function sixteenByNine(page: Page): Promise<void> {
  const off = await grid(page)
    .getByRole('figure')
    .evaluateAll((tiles) =>
      tiles.map((tile) => {
        const { width, height } = tile.getBoundingClientRect();
        return Math.abs((width * 9) / 16 - height);
      }),
    );
  expect(Math.max(...off)).toBeLessThanOrEqual(1);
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
    return { top: list.scrollTop, screen: rows * row, rows };
  });
}

/**
 * The rows per screen by the owner's rule, from the grid's room as drawn: how many 16:9 rows at
 * the full column width fit its height, rounded to the nearest, 1 to every row.
 */
async function rowsByRule(page: Page): Promise<number> {
  return grid(page).evaluate((list) => {
    const style = getComputedStyle(list);
    const width = list.getBoundingClientRect().width;
    const height = parseFloat(style.getPropertyValue('--live-room'));
    const gap = parseFloat(style.rowGap || '0');
    const columns = style.gridTemplateColumns.split(' ').length;
    const all = Math.ceil(list.querySelectorAll('figure').length / columns);
    const column = (width - (columns - 1) * gap) / columns;
    const fit = Math.round((height + gap) / ((column * 9) / 16 + gap));
    return Math.min(all, Math.max(1, fit));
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
 * screen's first row on its top, ±1 px, and the camera before them out of it.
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

    test('7 cameras on Auto fill the window and the full screen, nothing cut, 16:9', async ({
      page,
    }) => {
      await openLive(page, 7);
      await expect(grid(page)).not.toHaveAttribute('data-scrolls');
      await expect.poll(() => wholeAtRest(page)).toBe(7);
      await sixteenByNine(page);
      await noOptionNoPages(page);

      await fullScreen(page);
      await expect.poll(() => wholeAtRest(page)).toBe(7);
      await sixteenByNine(page);
      await expect(page.getByRole('navigation', { name: 'Camera pages' })).toHaveCount(0);
    });

    test('3 columns show 7 cameras whole on one screen, 16:9, in the window and full screen', async ({
      page,
    }) => {
      await openLive(page, 7, 3);
      for (const step of ['window', 'full screen']) {
        if (step === 'full screen') await fullScreen(page);
        await expect(grid(page)).toHaveAttribute('data-rows-per-screen', '3');
        await expect(grid(page)).not.toHaveAttribute('data-scrolls');
        await expect
          .poll(() => grid(page).evaluate((list) => getComputedStyle(list).gridTemplateColumns))
          .toMatch(/^\S+ \S+ \S+$/);
        await expect.poll(() => wholeAtRest(page)).toBe(7);
        await sixteenByNine(page);
      }
    });

    test('2 columns scroll screens of whole rows: a wheel notch, PageDown and PageUp move one screen', async ({
      page,
    }) => {
      await openLive(page, 7, 2);
      for (const step of ['window', 'full screen']) {
        if (step === 'full screen') {
          await fullScreen(page);
          // The owner's example: 2 x 2 per screen, cameras 1 to 4, then 5 to 7.
          await expect(grid(page)).toHaveAttribute('data-rows-per-screen', '2');
        }
        // In the window the cards and the scroller narrow the room: its rows are the rule's.
        const rows = await rowsByRule(page);
        await expect(grid(page)).toHaveAttribute('data-rows-per-screen', String(rows));
        await sixteenByNine(page);
        if (rows >= 4) {
          await expect(grid(page)).not.toHaveAttribute('data-scrolls');
          expect(await wholeAtRest(page)).toBe(7);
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

        // One notch: exactly screen 2, its cameras whole and their row on the grid's top.
        at = await wheelNotch(page, 100);
        expect(Math.abs(at.top - at.screen)).toBeLessThanOrEqual(1);
        await onScreen(page, 1, perScreen);
        await wholeAtRest(page);

        await page.keyboard.press('PageUp');
        expect((await rest(page)).top).toBe(0);
        await page.keyboard.press('PageDown');
        at = await rest(page);
        expect(Math.abs(at.top - at.screen)).toBeLessThanOrEqual(1);
        await onScreen(page, 1, perScreen);
        await sixteenByNine(page);
      }
    });

    test('1 column scrolls a camera at a time, 16:9', async ({ page }) => {
      await openLive(page, 7, 1);
      for (const step of ['window', 'full screen']) {
        if (step === 'full screen') await fullScreen(page);
        await expect(grid(page)).toHaveAttribute('data-scrolls', '');
        await sixteenByNine(page);
        const from = await rest(page);
        const at = await wheelNotch(page, 100);
        expect(Math.abs(at.top - from.top - at.screen)).toBeLessThanOrEqual(1);
        await onScreen(page, Math.round(at.top / at.screen), at.rows);
        await wholeAtRest(page);
      }
    });

    test('64 cameras scroll in screens of whole rows and rest on a screen boundary', async ({
      page,
    }) => {
      await openLive(page, 64);
      await expect(grid(page)).toHaveAttribute('data-scrolls', '');
      await expect.poll(() => wholeAtRest(page)).toBeGreaterThan(0);
      await sixteenByNine(page);
      await noOptionNoPages(page);

      const at = await wheelNotch(page, 170);
      expect(at.top).toBeGreaterThan(0);
      const off = at.top % at.screen;
      expect(Math.min(off, at.screen - off)).toBeLessThanOrEqual(1);
      await wholeAtRest(page);

      // Full screen has more room: the 64 may all fit (1920 x 1080), or scroll in screens.
      await fullScreen(page);
      await expect.poll(() => wholeAtRest(page)).toBeGreaterThan(0);
      await sixteenByNine(page);
      if ((await grid(page).getAttribute('data-scrolls')) === '') {
        const there = await wheelNotch(page, 90);
        const offThere = there.top % there.screen;
        expect(Math.min(offThere, there.screen - offThere)).toBeLessThanOrEqual(1);
        await wholeAtRest(page);
      } else {
        expect(await wholeAtRest(page)).toBe(64);
      }
    });
  });
}
