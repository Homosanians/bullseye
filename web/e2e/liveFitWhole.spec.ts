import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { openFitted, wholeTilesShown } from './liveFitWhole';

/*
 * "Fit whole tiles" (View options) on the desktop, on the mocked box: every
 * tile on the screen whole, in the window and in full screen, the rest on pages turned by the
 * arrows, Page Up and Page Down and the wheel. Off, the grid scrolls as before.
 */

const pages = (page: Page) => page.getByRole('navigation', { name: 'Camera pages' });

/** Turns through every page with `turn`, checking each, and returns the tiles seen. */
async function everyPage(page: Page, turn: () => Promise<void>): Promise<number> {
  const label = await pages(page).textContent();
  const total = Number(/of (\d+)/.exec(label ?? '')?.[1] ?? '1');
  let seen = await wholeTilesShown(page);
  for (let at = 2; at <= total; at += 1) {
    await turn();
    await expect(pages(page)).toContainText(`Page ${String(at)} of ${String(total)}`);
    seen += await wholeTilesShown(page);
  }
  return seen;
}

test.describe('at 1280 x 720', () => {
  test.use({ viewport: { width: 1280, height: 720 } });

  test('8 cameras in the window are whole tiles, paged where they do not all fit', async ({
    page,
  }) => {
    await openFitted(page, 8);
    await expect.poll(() => wholeTilesShown(page)).toBeGreaterThan(0);
    if (await pages(page).isVisible()) {
      expect(await everyPage(page, () => page.keyboard.press('PageDown'))).toBe(8);
    } else {
      expect(await wholeTilesShown(page)).toBe(8);
    }
  });

  test('3 columns of 16 cameras show whole rows, and the arrows, the keys and the wheel turn the pages', async ({
    page,
  }) => {
    await openFitted(page, 16, 3);
    await expect(pages(page)).toContainText('Page 1 of');
    const seen = await everyPage(page, () =>
      pages(page).getByRole('button', { name: 'Next page' }).click(),
    );
    expect(seen).toBe(16);
    await expect(pages(page).getByRole('button', { name: 'Next page' })).toBeDisabled();

    await page.keyboard.press('PageUp');
    await expect(pages(page)).not.toContainText(/Page (\d+) of \1/);
    await page.keyboard.press('PageDown');
    await expect(pages(page)).toContainText(/Page (\d+) of \1/);

    // One turn of the wheel over the grid is one page.
    const grid = page.getByRole('list', { name: 'Cameras' });
    await grid.hover();
    await page.mouse.wheel(0, -120);
    await expect(pages(page)).not.toContainText(/Page (\d+) of \1/);
  });

  test('in full screen the 8 cameras are whole tiles, paged where they do not all fit', async ({
    page,
  }) => {
    await openFitted(page, 8);
    await page.getByRole('button', { name: 'Full screen' }).click();
    await expect
      .poll(() => page.evaluate(() => document.fullscreenElement?.hasAttribute('data-fit')))
      .toBe(true);
    // The screen is the viewport, headless: whole tiles at its size.
    await expect.poll(() => wholeTilesShown(page)).toBeGreaterThan(0);
    if (await pages(page).isVisible()) {
      expect(await everyPage(page, () => page.keyboard.press('PageDown'))).toBe(8);
    } else {
      expect(await wholeTilesShown(page)).toBe(8);
    }
  });

  test('off, the grid of many cameras scrolls as before and has no pages', async ({ page }) => {
    await page.goto('./?cameras=32#/live');
    const grid = page.getByRole('list', { name: 'Cameras' });
    await expect(grid.getByRole('figure')).toHaveCount(32);
    await expect(grid).not.toHaveAttribute('data-fit');
    await expect(pages(page)).toHaveCount(0);
    const box = grid.locator('..');
    await expect
      .poll(() => box.evaluate((element) => element.scrollHeight - element.clientHeight))
      .toBeGreaterThan(200);
  });

  test('the option turned on in View options fits the grid at once', async ({ page }) => {
    await page.goto('./?cameras=32#/live');
    await page.getByRole('button', { name: 'View options' }).click();
    const options = page.getByRole('dialog', { name: 'View options' });
    const fit = options.getByRole('switch', { name: /Fit whole tiles/ });
    await expect(fit).not.toBeChecked();
    await fit.click();
    await expect(fit).toBeChecked();
    await page.keyboard.press('Escape');
    await expect(page.getByRole('list', { name: 'Cameras' })).toHaveAttribute('data-fit', '');
    await expect(pages(page)).toBeVisible();
    await wholeTilesShown(page);
  });
});

test.describe('at 1920 x 1080', () => {
  test.use({ viewport: { width: 1920, height: 1080 } });

  test('32 cameras are pages of whole tiles, in the window and in full screen', async ({
    page,
  }) => {
    await openFitted(page, 32);
    await expect(pages(page)).toBeVisible();
    expect(
      await everyPage(page, () => pages(page).getByRole('button', { name: 'Next page' }).click()),
    ).toBe(32);

    await page.getByRole('button', { name: 'Full screen' }).click();
    await expect
      .poll(() => page.evaluate(() => document.fullscreenElement?.hasAttribute('data-fit')))
      .toBe(true);
    await expect.poll(() => wholeTilesShown(page)).toBeGreaterThan(0);
  });
});
