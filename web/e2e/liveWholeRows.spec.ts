import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The Live grid in whole rows filling the screen, on the mocked box: no tile
 * partly visible at rest, the grid's bottom on the room's bottom, no option and no pages; with
 * many cameras the grid scrolls itself and comes to rest on a row boundary.
 */

const grid = (page: Page) => page.getByRole('list', { name: 'Cameras' });

async function openLive(page: Page, cameras: number): Promise<void> {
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

/** Scrolls the grid with the wheel and waits until it rests; returns where it rests and its row. */
async function wheelAndRest(page: Page, by: number) {
  await grid(page).hover();
  await page.mouse.wheel(0, by);
  let last = -1;
  await expect
    .poll(
      async () => {
        const now = await grid(page).evaluate((list) => list.scrollTop);
        const still = now === last;
        last = now;
        return still;
      },
      { intervals: [150] },
    )
    .toBe(true);
  return grid(page).evaluate((list) => {
    const style = getComputedStyle(list);
    const row =
      parseFloat(style.getPropertyValue('--live-row-height')) + parseFloat(style.rowGap || '0');
    return { top: list.scrollTop, row };
  });
}

for (const size of [
  { width: 1280, height: 720 },
  { width: 1920, height: 1080 },
]) {
  test.describe(`at ${String(size.width)} x ${String(size.height)}`, () => {
    test.use({ viewport: size });

    test('7 cameras fill the window and the full screen in whole rows, nothing cut', async ({
      page,
    }) => {
      await openLive(page, 7);
      await expect(grid(page)).not.toHaveAttribute('data-scrolls');
      await expect.poll(() => wholeAtRest(page)).toBe(7);
      await noOptionNoPages(page);

      await fullScreen(page);
      await expect.poll(() => wholeAtRest(page)).toBe(7);
      await expect(page.getByRole('navigation', { name: 'Camera pages' })).toHaveCount(0);
    });

    test('64 cameras scroll in whole rows and rest on a row boundary', async ({ page }) => {
      await openLive(page, 64);
      await expect(grid(page)).toHaveAttribute('data-scrolls', '');
      await expect.poll(() => wholeAtRest(page)).toBeGreaterThan(0);
      await noOptionNoPages(page);

      const rest = await wheelAndRest(page, 170);
      expect(rest.top).toBeGreaterThan(0);
      const off = rest.top % rest.row;
      expect(Math.min(off, rest.row - off)).toBeLessThanOrEqual(1);
      await wholeAtRest(page);

      // Full screen has more room: the 64 may all fit (1920 x 1080), or scroll in whole rows.
      await fullScreen(page);
      await expect.poll(() => wholeAtRest(page)).toBeGreaterThan(0);
      if ((await grid(page).getAttribute('data-scrolls')) === '') {
        const there = await wheelAndRest(page, 90);
        const offThere = there.top % there.row;
        expect(Math.min(offThere, there.row - offThere)).toBeLessThanOrEqual(1);
        await wholeAtRest(page);
      } else {
        expect(await wholeAtRest(page)).toBe(64);
      }
    });
  });
}
