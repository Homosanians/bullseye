import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The grid's time panel on a wider screen: the one-camera panel's Timeline and
 * Feed tabs, the Feed listing every camera of the grid in one list, each row naming its
 * camera; a row opens its camera at the event. A phone keeps its own head.
 */

const DAY_MS = 24 * 3_600_000;
const panel = (page: Page) => page.getByRole('region', { name: 'Time' });
const tiles = (page: Page) => page.locator('ul[aria-label="Cameras"] figure[data-device]');

for (const { width, height, cameras } of [
  { width: 1280, height: 800, cameras: 4 },
  { width: 1920, height: 1080, cameras: 16 },
]) {
  test(`the grid of ${String(cameras)} at ${String(width)} px lists every camera's alerts in its feed, and a row opens its camera`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height });
    // The grid plays yesterday, a whole day of a busy demo box (today may have just begun).
    await page.goto(
      `./?cameras=${String(cameras)}&events=3000#/live?at=${String(Date.now() - DAY_MS)}`,
    );
    await expect(tiles(page)).toHaveCount(cameras);
    const time = panel(page);
    await expect(time.getByRole('tab', { name: 'Timeline' })).toHaveAttribute(
      'aria-selected',
      'true',
    );
    const before = (await time.boundingBox())?.width ?? 0;

    await time.getByRole('tab', { name: 'Feed' }).click();
    const rows = time.getByTestId('feed-row');
    await expect(rows.first()).toBeVisible();
    const names = await time.getByTestId('feed-camera').allTextContents();
    expect(new Set(names).size).toBeGreaterThan(1);
    // The column keeps its width from one tab to the other, and nothing scrolls sideways.
    expect((await time.boundingBox())?.width ?? 0).toBeCloseTo(before, 0);
    expect(
      await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
    ).toBe(true);
    // SHOTS_DIR (a local run's choice) keeps a picture of the panel for a review.
    const shots = process.env.SHOTS_DIR;
    if (shots) {
      await page.screenshot({
        path: `${shots}/grid-detections-${String(width)}-${String(cameras)}.png`,
      });
    }

    // A row of a camera known by name: newer rows may still come in over the first one.
    const camera = names[0] ?? '';
    await rows
      .filter({ has: page.getByTestId('feed-camera').getByText(camera, { exact: true }) })
      .first()
      .getByRole('button', { name: /Play$/ })
      .click();
    await expect(page).toHaveURL(/#\/live\/[\w-]+\?at=\d+$/);
    await expect(page.getByRole('heading', { level: 2, name: camera })).toBeVisible();
  });
}

test('the grid of one camera has the tabs too', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto('./?cameras=1#/live');
  await expect(tiles(page)).toHaveCount(1);
  await expect(panel(page).getByRole('tab', { name: 'Feed' })).toBeVisible();
});

test('a phone held upright keeps its grid head, with no tabs', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('./#/live');
  await expect(tiles(page).first()).toBeVisible();
  await expect(page.getByRole('tab', { name: 'Feed' })).toHaveCount(0);
});
