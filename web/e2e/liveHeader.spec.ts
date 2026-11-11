import type { Page } from '@playwright/test';
import { expectBoxKept, fontsReady, settledBox } from './boxes';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * The Live header in the app's top bar (Task 5a), in a real browser on the mocked box: View
 * options and Full screen sit in the bar (in its "⋯" menu on a phone), there is no toolbar row
 * above the tiles, the tiles never move while the page loads, and nothing scrolls sideways.
 */

const SIZES = [
  { width: 1440, height: 900 },
  { width: 768, height: 1024 },
  { width: 390, height: 844 },
  { width: 360, height: 780 },
] as const;

const firstTile = (page: Page) =>
  page.getByRole('list', { name: 'Cameras', exact: true }).getByRole('figure').first();

/**
 * Records the first tile's box at the first frame it is drawn in, before anything settles: a
 * jump in the first frames (columns worked out late, a row above that comes and goes) would
 * otherwise be over by the time the test looks.
 */
async function recordFirstPaint(page: Page) {
  await page.addInitScript(() => {
    const look = () => {
      const tile = document.querySelector('ul[aria-label="Cameras"] figure');
      if (tile) {
        const box = tile.getBoundingClientRect();
        (window as unknown as { firstTile: number[] }).firstTile = [
          box.x,
          box.y,
          box.width,
          box.height,
        ];
        return;
      }
      requestAnimationFrame(look);
    };
    requestAnimationFrame(look);
  });
}

for (const size of SIZES) {
  test.describe(`at ${size.width} × ${size.height}`, () => {
    test.use({ viewport: size });

    test('the header fits without sideways scroll', async ({ page }) => {
      await page.goto('./#/live');
      await expect(firstTile(page)).toBeVisible();
      const bar = page.getByRole('banner');
      const phone = size.width < 600;
      await expect(
        bar.getByRole('button', { name: phone ? 'More Live options' : 'View options' }),
      ).toBeVisible();
      await fontsReady(page);
      await expectNoSidewaysScroll(page, `live at ${size.width}`);
      // The bar is one row: nothing in it wraps or reaches past its edge.
      const barBox = await settledBox(bar);
      expect(barBox.width).toBeLessThanOrEqual(size.width);
      for (const button of await bar.getByRole('button').all()) {
        const box = await button.boundingBox();
        if (!box) continue;
        expect(box.x + box.width).toBeLessThanOrEqual(size.width + 1);
        expect(box.y).toBeGreaterThanOrEqual(barBox.y - 1);
        expect(box.y + box.height).toBeLessThanOrEqual(barBox.y + barBox.height + 1);
      }
    });

    test('the tiles top edge does not move while the page loads', async ({ page }) => {
      await recordFirstPaint(page);
      await page.goto('./#/live');
      const tile = firstTile(page);
      await expect(tile).toBeVisible();
      const first = await page.waitForFunction(
        () => (window as unknown as { firstTile?: number[] }).firstTile,
      );
      const [x, y, width, height] = (await first.jsonValue()) as number[];
      await fontsReady(page);
      // The box at the first paint is the box once settled, and a second later.
      const settled = await settledBox(tile);
      expect(
        Math.abs(settled.y - (y ?? NaN)),
        `first paint at ${String(y)}, settled at ${String(settled.y)}`,
      ).toBeLessThanOrEqual(1);
      expect(Math.abs(settled.x - (x ?? NaN))).toBeLessThanOrEqual(1);
      expect(Math.abs(settled.width - (width ?? NaN))).toBeLessThanOrEqual(1);
      expect(Math.abs(settled.height - (height ?? NaN))).toBeLessThanOrEqual(1);
      await page.waitForTimeout(1000);
      await expectBoxKept(tile, settled, 'first tile, a second later');
    });

    test('the playback bar stays at the bottom of the live area with few rows', async ({
      page,
    }) => {
      // Six columns: the ten cameras of the mocked box are two or three rows, short of the area.
      await page.addInitScript(() => {
        window.localStorage.setItem('bullseye.liveColumns', '6');
      });
      await page.goto(`./#/live?at=${String(Date.now() - 3 * 3_600_000)}`);
      const bar = page.getByRole('toolbar', { name: 'Controls of all cameras' });
      await expect(bar).toBeVisible();
      await fontsReady(page);
      const barBox = await settledBox(bar);
      const bottom = await page.evaluate(() => {
        const main = document.querySelector('[data-live-main]');
        if (!main) return NaN;
        return (
          main.getBoundingClientRect().bottom - parseFloat(getComputedStyle(main).paddingBottom)
        );
      });
      // The live area's bottom, or the screen area's where the tiles run past it.
      const area = await page.evaluate(
        () => document.querySelector('main')?.getBoundingClientRect().bottom ?? NaN,
      );
      const stage = Math.min(bottom, area);
      expect(
        Math.abs(barBox.y + barBox.height - stage),
        `bar bottom ${String(barBox.y + barBox.height)}, live area ${String(bottom)}, screen area ${String(area)}`,
      ).toBeLessThanOrEqual(1);
      // A change of columns does not move it.
      await page.evaluate(() => {
        window.localStorage.setItem('bullseye.liveColumns', '2');
        window.dispatchEvent(new StorageEvent('storage', { key: 'bullseye.liveColumns' }));
      });
      const grid = page.getByRole('list', { name: 'Cameras', exact: true });
      // The choice has reached the grid (what it draws is capped by its box).
      await expect(grid).toHaveAttribute('data-columns', '2');
      await expectBoxKept(bar, barBox, 'playback bar after a change of columns');
    });
  });
}

test.describe('on a phone with touch', () => {
  test.use({ viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true });

  test('every top bar target is at least 44 pixels', async ({ page }) => {
    await page.goto('./#/live');
    await expect(firstTile(page)).toBeVisible();
    const bar = page.getByRole('banner');
    const more = bar.getByRole('button', { name: 'More Live options' });
    await expect(more).toBeVisible();
    for (const target of await bar.locator('button, a[href], [role="button"]').all()) {
      if (!(await target.isVisible())) continue;
      const box = await target.boundingBox();
      const name = (await target.getAttribute('aria-label')) ?? (await target.textContent());
      expect(box?.width, `${String(name)} wide`).toBeGreaterThanOrEqual(44);
      expect(box?.height, `${String(name)} high`).toBeGreaterThanOrEqual(44);
    }
    // And the menu's rows.
    await more.tap();
    const sheet = page.getByRole('dialog', { name: 'More Live options' });
    for (const row of await sheet.getByRole('listitem').getByRole('button').all()) {
      expect((await row.boundingBox())?.height).toBeGreaterThanOrEqual(44);
    }
  });
});

test.describe('at 1440 × 900', () => {
  test('the tiles gain the toolbar’s height', async ({ page }) => {
    await page.goto('./#/live');
    const tile = firstTile(page);
    await expect(tile).toBeVisible();
    await fontsReady(page);
    const bar = await settledBox(page.getByRole('banner'));
    const box = await settledBox(tile);
    const grid = await settledBox(page.getByRole('list', { name: 'Cameras', exact: true }));
    // The page's padding is all there is between the top bar and the grid.
    expect(grid.y - (bar.y + bar.height)).toBeLessThanOrEqual(16 + 1);
    // Every camera fits one screen here, so the rows are the tiles' height and the block is
    // centred in the grid (patterns/live-timeline.md): as much room under the
    // last row as over the first.
    const tiles = page.locator('ul[aria-label="Cameras"] figure[data-device]');
    const last = await settledBox(tiles.last());
    const over = box.y - grid.y;
    const under = grid.y + grid.height - (last.y + last.height);
    expect(Math.abs(over - under)).toBeLessThanOrEqual(2);
    await expect(page.getByRole('main').getByRole('button', { name: 'View options' })).toHaveCount(
      0,
    );
  });
});
