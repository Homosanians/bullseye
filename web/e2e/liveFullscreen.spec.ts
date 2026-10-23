import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * Full screen for the live grid (Task 81), in a real browser on the mocked box. Chromium
 * supports the Fullscreen API headless, with a press as the user's gesture.
 */

const fullscreenElementIs = (page: Page, selector: string) =>
  page.evaluate(
    (css) => document.fullscreenElement !== null && document.fullscreenElement.matches(css),
    selector,
  );

test('the button shows only the tiles full screen, a tile opens large and goes back, then exit', async ({
  page,
}) => {
  await page.goto('./#/live');
  const enter = page.getByRole('button', { name: 'Full screen' });
  await expect(enter).toHaveAttribute('title', 'Full screen (F)');
  await expect(page.getByRole('button', { name: 'Show Gate large' })).toBeVisible();
  const scroller = page.getByRole('region', { name: 'Time' });

  await expect(scroller).toBeVisible();
  await enter.click();
  await expect.poll(() => fullscreenElementIs(page, '[data-fullscreen]')).toBe(true);
  const exit = page.getByRole('button', { name: 'Exit full screen' });
  await expect(exit).toBeVisible();

  // The page covers the screen: the nav column and the header are under it. Of the page itself
  // the cards, the scroller, the header and the bar are not shown.
  const viewport = page.viewportSize();
  const box = await page.locator('[data-fullscreen]').boundingBox();
  expect(box).toMatchObject({ x: 0, y: 0, width: viewport?.width, height: viewport?.height });
  await expect(page.getByRole('complementary', { name: 'System status' })).toBeHidden();
  await expect(page.getByRole('button', { name: 'View options' })).toBeHidden();
  await expect(scroller).toBeHidden();

  // All the cameras are in view without scrolling (three on the mocked box).
  const grid = page.getByRole('list', { name: 'Cameras' });
  const figures = grid.getByRole('figure');
  const count = await figures.count();
  expect(count).toBeGreaterThan(0);
  for (let at = 0; at < count; at += 1) {
    const tileBox = await figures.nth(at).boundingBox();
    expect(tileBox).not.toBeNull();
    expect(tileBox?.y).toBeGreaterThanOrEqual(0);
    expect((tileBox?.y ?? 0) + (tileBox?.height ?? 0)).toBeLessThanOrEqual(
      (viewport?.height ?? 0) + 1,
    );
  }

  // A tile opens large inside full screen; Escape goes back to the grid, still full screen.
  await page.getByRole('button', { name: 'Show Gate large' }).click();
  await expect(page).toHaveURL(/#\/live\/gate/);
  await expect(page.getByRole('button', { name: 'Gate, shown large' })).toBeVisible();
  expect(await fullscreenElementIs(page, '[data-fullscreen]')).toBe(true);
  await page.keyboard.press('Escape');
  await expect(page).toHaveURL(/#\/live$/);
  await expect(page.getByRole('button', { name: 'Show Gate large' })).toBeVisible();
  expect(await fullscreenElementIs(page, '[data-fullscreen]')).toBe(true);

  // Leaving puts the page back, with the focus on the button that entered.
  await exit.click();
  await expect.poll(() => page.evaluate(() => document.fullscreenElement === null)).toBe(true);
  await expect(page.getByRole('button', { name: 'Exit full screen' })).toHaveCount(0);
  await expect(enter).toBeFocused();
  await expect(page.getByRole('button', { name: 'View options' })).toBeVisible();
});

test('F enters full screen, and the pointer and the exit button step aside when it rests', async ({
  page,
}) => {
  await page.goto('./#/live');
  await expect(page.getByRole('button', { name: 'Show Gate large' })).toBeVisible();

  await page.keyboard.press('f');
  await expect.poll(() => fullscreenElementIs(page, '[data-fullscreen]')).toBe(true);
  const exit = page.getByRole('button', { name: 'Exit full screen' });
  await expect(exit).toHaveCSS('opacity', '1');

  // Three seconds without a movement: the exit button is gone, the pointer too.
  await expect(page.locator('[data-fullscreen]')).toHaveAttribute('data-wall-idle', '', {
    timeout: 6000,
  });
  await expect(exit).toHaveCSS('opacity', '0');
  await expect(page.locator('[data-fullscreen]')).toHaveCSS('cursor', 'none');

  await page.mouse.move(300, 300);
  await page.mouse.move(320, 320);
  await expect(page.locator('[data-fullscreen]')).not.toHaveAttribute('data-wall-idle', '');
  await expect(exit).toHaveCSS('opacity', '1');
});
