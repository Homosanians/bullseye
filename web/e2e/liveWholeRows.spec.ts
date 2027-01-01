import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The Live grid in rows of 16:9 tiles that fill its width (no strip on the
 * right, no space between the rows), on the mocked box: every tile 16:9 and as wide as its column,
 * the rows their tiles' height, from the grid's top left, the grid's bottom on the room's bottom,
 * no option and no pages; with rows taller than the room the grid scrolls itself, half a row a
 * wheel notch and a screen of whole rows a PageDown.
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
 * Waits for the grid to rest (`placedWhole`) and returns the tiles shown whole. A look may fall between
 * two steps of the layout, before the browser draws them; `expect.poll` ends at the first look that throws.
 */
async function wholeAtRest(page: Page): Promise<number> {
  let whole = 0;
  await expect(async () => {
    whole = await placedWhole(page);
  }).toPass({ timeout: 5_000 });
  return whole;
}

/**
 * One look: the grid's bottom on the bottom of its room (what scrolls it, less its padding), ±1 px,
 * and, where the grid does not scroll, every tile wholly inside it. Returns the tiles shown whole.
 */
async function placedWhole(page: Page): Promise<number> {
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
      if (!inside && !outside && !list.hasAttribute('data-scrolls')) {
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

/** Full screen, for the browser and for the app, which hears of it a moment later and then lays the wall out. */
async function fullScreen(page: Page): Promise<void> {
  await page.getByRole('button', { name: 'Full screen' }).click();
  await expect
    .poll(() =>
      page.evaluate(
        () => document.fullscreenElement?.matches('[data-fullscreen][data-whole-rows]') === true,
      ),
    )
    .toBe(true);
}

/**
 * The tiles fill the grid's width from its top left, ±1 px: the first at the top left, the last
 * of the first row on the right edge of what shows the tiles (its scroll bar left out), and each
 * row its tiles' height, nothing between the rows but the gap.
 */
async function fillsWidth(page: Page): Promise<void> {
  const off = await grid(page).evaluate((list) => {
    const box = list.getBoundingClientRect();
    const tiles = [...list.querySelectorAll(':scope > li figure')].map((tile) =>
      tile.getBoundingClientRect(),
    );
    const gap = parseFloat(getComputedStyle(list).rowGap || '0');
    const first = tiles[0];
    if (first === undefined) return { top: 0, left: 0, right: 0, between: 0 };
    const row = tiles.filter((tile) => Math.abs(tile.top - first.top) < 1);
    const below = tiles.find((tile) => tile.top > first.top + 1);
    return {
      // From the content's origin: the grid may be scrolled.
      top: first.top - (box.top + list.clientTop - list.scrollTop),
      left: first.left - box.left,
      right: box.left + list.clientLeft + list.clientWidth - Math.max(...row.map((t) => t.right)),
      between: below === undefined ? 0 : below.top - first.bottom - gap,
    };
  });
  expect(Math.abs(off.top)).toBeLessThanOrEqual(1);
  expect(Math.abs(off.left)).toBeLessThanOrEqual(1);
  expect(Math.abs(off.right)).toBeLessThanOrEqual(1);
  expect(Math.abs(off.between)).toBeLessThanOrEqual(1);
}

/**
 * Every tile at the cameras' 16:9, ±1 px, or, where the rows fill the room exactly (no scroll),
 * within 10% of it (1.6 to 1.96 wide for its height, `CELL_SHAPE_TOLERANCE`); never further.
 */
async function sixteenByNine(page: Page): Promise<void> {
  // Polled: the rows take their size a moment after the room changes (full screen).
  await expect(async () => {
    const { shapes, scrolls } = await grid(page).evaluate((list) => ({
      scrolls: list.hasAttribute('data-scrolls'),
      shapes: [...list.querySelectorAll('figure')].map((tile) => {
        const { width, height } = tile.getBoundingClientRect();
        return { off: Math.abs((width * 9) / 16 - height), shape: width / height };
      }),
    }));
    if (Math.max(...shapes.map((s) => s.off)) <= 1) return;
    expect(scrolls).toBe(false);
    for (const { shape } of shapes) {
      expect(shape).toBeGreaterThanOrEqual(1.6 - 0.01);
      expect(shape).toBeLessThanOrEqual(1.96 + 0.01);
    }
  }).toPass({ timeout: 5_000 });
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
 * The rows per screen, from the grid as drawn: how many whole rows of its tiles fit its room's
 * height, 1 to every row.
 */
async function rowsByRule(page: Page): Promise<number> {
  return grid(page).evaluate((list) => {
    const style = getComputedStyle(list);
    const height = parseFloat(style.getPropertyValue('--live-room'));
    const gap = parseFloat(style.rowGap || '0');
    const columns = style.gridTemplateColumns.split(' ').length;
    const all = Math.ceil(list.querySelectorAll('figure').length / columns);
    const tile = list.querySelector('figure')?.getBoundingClientRect().height ?? 0;
    const fit = Math.floor((height + gap + 0.5) / (tile + gap));
    return Math.min(all, Math.max(1, fit));
  });
}

/**
 * One wheel notch over the grid, then where it rests: over a picture near the top, never on a tile's
 * speaker, where the wheel turns the volume.
 */
async function wheelNotch(page: Page, by: number) {
  const width = await grid(page).evaluate((list) => list.clientWidth);
  await grid(page).hover({ position: { x: width * 0.35, y: 10 } });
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
  expect(shown.every((cell) => cell.whole)).toBe(true);
  if (first + perScreen < placed.length) {
    expect(Math.abs(shown[0]?.top ?? Infinity)).toBeLessThanOrEqual(1);
    expect(placed.slice(0, first).every((cell) => cell.gone)).toBe(true);
  }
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
      await fillsWidth(page);
      await noOptionNoPages(page);

      await fullScreen(page);
      await expect.poll(() => wholeAtRest(page)).toBe(7);
      await sixteenByNine(page);
      await fillsWidth(page);
      await expect(page.getByRole('navigation', { name: 'Camera pages' })).toHaveCount(0);
    });

    test('3 columns fill the width with 7 cameras, 16:9, scrolling only past the room', async ({
      page,
    }) => {
      await openLive(page, 7, 3);
      for (const step of ['window', 'full screen']) {
        if (step === 'full screen') await fullScreen(page);
        await expect
          .poll(() => grid(page).evaluate((list) => getComputedStyle(list).gridTemplateColumns))
          .toMatch(/^\S+ \S+ \S+$/);
        await sixteenByNine(page);
        await fillsWidth(page);
        const taller = await grid(page).evaluate(
          (list) => list.scrollHeight > list.clientHeight + 1,
        );
        if (taller) await expect(grid(page)).toHaveAttribute('data-scrolls', '');
        else {
          await expect(grid(page)).not.toHaveAttribute('data-scrolls');
          await expect.poll(() => wholeAtRest(page)).toBe(7);
        }
      }
    });

    test('4 columns of 7 cameras are 16:9 tiles, never tall cells, the room left under them', async ({
      page,
    }) => {
      await openLive(page, 7, 4);
      await expect(grid(page)).not.toHaveAttribute('data-scrolls');
      await sixteenByNine(page);
      await fillsWidth(page);
      await expect.poll(() => wholeAtRest(page)).toBe(7);
    });

    test('2 columns scroll: a wheel notch moves half a row, PageDown and PageUp one screen', async ({
      page,
    }) => {
      await openLive(page, 7, 2);
      for (const step of ['window', 'full screen']) {
        if (step === 'full screen') await fullScreen(page);
        // The whole rows of the tiles as drawn that fit the room.
        const rows = await rowsByRule(page);
        await expect(grid(page)).toHaveAttribute('data-rows-per-screen', String(rows));
        await sixteenByNine(page);
        await fillsWidth(page);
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

        // One notch: half a row down (owner).
        at = await wheelNotch(page, 100);
        expect(Math.abs(at.top - Math.min(at.half, at.max))).toBeLessThanOrEqual(1);

        await page.keyboard.press('PageUp');
        expect((await rest(page)).top).toBe(0);
        await page.keyboard.press('PageDown');
        at = await rest(page);
        expect(Math.abs(at.top - Math.min(at.screen, at.max))).toBeLessThanOrEqual(1);
        await onScreen(page, 1, perScreen);
        await sixteenByNine(page);
      }
    });

    test('1 column scrolls half a camera at a time, 16:9', async ({ page }) => {
      await openLive(page, 7, 1);
      for (const step of ['window', 'full screen']) {
        if (step === 'full screen') await fullScreen(page);
        await expect(grid(page)).toHaveAttribute('data-scrolls', '');
        await sixteenByNine(page);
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
      await sixteenByNine(page);
      await noOptionNoPages(page);

      const at = await wheelNotch(page, 170);
      expect(at.top).toBeGreaterThan(0);
      const off = at.top % at.half;
      expect(Math.min(off, at.half - off)).toBeLessThanOrEqual(1);

      // Full screen has more room: the 64 may all fit (1920 x 1080), or scroll in half rows.
      await fullScreen(page);
      await sixteenByNine(page);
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
