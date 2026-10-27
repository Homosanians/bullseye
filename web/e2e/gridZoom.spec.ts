import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * Digital zoom of a tile in the grid (Task 76), in a real browser on the mocked box (which has
 * no picture: the zoom is a transform of the box that holds the pictures, measured on the box).
 */

const tile = (page: Page, name: string) => page.getByRole('figure', { name });
const picture = (page: Page, name: string): Locator => tile(page, name).locator('[data-zoomable]');
const transform = (page: Page, name: string) =>
  picture(page, name)
    .locator('> div')
    .evaluate((element) => element.style.transform);
const scale = async (page: Page, name: string) =>
  Number(/scale\(([\d.]+)\)/.exec(await transform(page, name))?.[1] ?? 1);

async function centreOf(locator: Locator) {
  const box = await locator.boundingBox();
  if (!box) throw new Error('no box');
  return { x: box.x + box.width / 2, y: box.y + box.height / 2 };
}

test('Ctrl+wheel zooms the tile under the pointer, a plain wheel does not, and the badge resets', async ({
  page,
}) => {
  await page.goto('./#/live');
  await expect(page.getByRole('button', { name: 'Show Gate large' })).toBeVisible();
  await tile(page, 'Gate').scrollIntoViewIfNeeded();
  const at = await centreOf(tile(page, 'Gate'));
  await page.mouse.move(at.x, at.y);

  // A plain wheel does not zoom.
  await page.mouse.wheel(0, -300);
  // Give the wheel its frames to (wrongly) act before saying it did not.
  await page.evaluate(
    () => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(done))),
  );
  expect(await transform(page, 'Gate')).toBe('');

  await page.keyboard.down('Control');
  await page.mouse.wheel(0, -300);
  await page.keyboard.up('Control');
  await expect.poll(() => scale(page, 'Gate')).toBeGreaterThan(1.5);
  expect(await transform(page, 'Yard')).toBe('');

  // The badge, the map on hover, and the page's own zoom was not used.
  const badge = tile(page, 'Gate').getByTestId('zoom-badge');
  await expect(badge).toBeVisible();
  await expect(tile(page, 'Gate').getByTestId('zoom-minimap')).toBeVisible();
  expect(await page.evaluate(() => window.visualViewport?.scale)).toBe(1);

  // A drag pans without opening the tile.
  const before = await transform(page, 'Gate');
  await page.mouse.down();
  await page.mouse.move(at.x - 60, at.y - 20, { steps: 6 });
  await page.mouse.up();
  expect(await transform(page, 'Gate')).not.toBe(before);
  expect(new URL(page.url()).hash).toBe('#/live');

  await badge.getByRole('button', { name: 'Reset zoom of Gate' }).click();
  expect(await transform(page, 'Gate')).toBe('');
  await expect(badge).toHaveCount(0);
  expect(new URL(page.url()).hash).toBe('#/live');
});

test('a zoomed tile opened large starts at 1x, and the grid is at 1x on the way back', async ({
  page,
}) => {
  await page.goto('./#/live');
  await page.getByRole('button', { name: 'Show Gate large' }).focus();
  await page.keyboard.press('+');
  await page.keyboard.press('+');
  await page.keyboard.press('+');
  await expect.poll(() => scale(page, 'Gate')).toBeGreaterThan(1.5);
  expect(await scale(page, 'Yard')).toBe(1);

  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(/#\/live\/gate$/);
  const large = page.getByRole('group', { name: /^Picture of Gate/ });
  await expect(large).toBeVisible();
  // Digital zoom is for one view only: the large view starts at 1x.
  expect(await large.locator('> div').evaluate((element) => element.style.transform)).toBe('');

  // Zoom there, go back to the grid: the tile is not zoomed and no zoom control is left.
  await large.focus();
  await page.keyboard.press('+');
  await page.keyboard.press('+');
  await expect
    .poll(() => large.locator('> div').evaluate((element) => element.style.transform))
    .toMatch(/scale\(/);
  await page.keyboard.press('Escape');
  await expect(page.getByRole('button', { name: 'Show Gate large' })).toBeVisible();
  expect(await transform(page, 'Gate')).toBe('');
  await expect(tile(page, 'Gate').getByTestId('zoom-badge')).toHaveCount(0);
  await expect(tile(page, 'Gate').getByTestId('zoom-minimap')).toHaveCount(0);
});
