import { expect, test } from './fixtures';

/*
 * The one-camera view in a real browser, on the mocked box (which has no picture: see
 * src/video/mockLive.ts). That the picture is handed over without a blank frame is measured
 * against the real live hub; this is the way in, the way out, and the address.
 */

/** The grid's address: the page as it was opened (`./`, which lands on Live), or `#/live`. */
const GRID = /\/(#\/live)?$/;

test('a tile opens large with its name as the heading, and Escape brings the focus back to it', async ({
  page,
}) => {
  await page.goto('./');
  const grid = page.getByRole('list', { name: 'Cameras' });
  await expect(grid.getByRole('listitem')).toHaveCount(10);
  const before = await grid.getByRole('figure', { name: 'Yard' }).boundingBox();

  await page.getByRole('button', { name: 'Show Gate large' }).click();

  await expect(page).toHaveURL(/#\/live\/gate$/);
  const heading = page.getByRole('heading', { level: 2, name: 'Gate' });
  await expect(heading).toBeFocused();
  // The way back is the Live item of the rail, not a button on the picture.
  await expect(page.getByRole('button', { name: 'Back to all cameras' })).toHaveCount(0);
  await expect(page.getByRole('status').filter({ hasText: 'Gate, shown large' })).toHaveCount(1);
  // It covers the screen area under the top bar, beside the thumbnails and the time scroller
  //, to the right edge and the bottom.
  const main = await page.locator('main').boundingBox();
  const large = await page.locator('figure[data-device="gate"]').boundingBox();
  const scroller = await page.getByRole('region', { name: 'Time' }).boundingBox();
  const viewport = page.viewportSize();
  expect(large?.y).toBeCloseTo(main?.y ?? NaN, 0);
  expect(large?.x).toBeGreaterThan((scroller?.x ?? NaN) + (scroller?.width ?? NaN));
  expect((large?.x ?? NaN) + (large?.width ?? NaN)).toBeCloseTo(viewport?.width ?? NaN, 0);
  expect((large?.y ?? NaN) + (large?.height ?? NaN)).toBeCloseTo(viewport?.height ?? NaN, 0);
  // The grid became the thumbnail list beside it: Yard is there, smaller, and in reach.
  const thumbnail = await grid.getByRole('figure', { name: 'Yard' }).boundingBox();
  expect(thumbnail?.width).toBeLessThan(before?.width ?? NaN);
  expect((thumbnail?.x ?? NaN) + (thumbnail?.width ?? NaN)).toBeLessThanOrEqual(scroller?.x ?? NaN);

  await page.keyboard.press('Escape');

  await expect(page).toHaveURL(GRID);
  await expect(heading).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Show Gate large' })).toBeFocused();
});

test('the way back is the Live item of the rail and the browser’s Back, and the scroll position holds', async ({
  page,
}) => {
  // A small window on its side: the grid's standing scale takes two fifths of the height above the
  // cameras; 480 high leaves a tile tall enough to open.
  await page.setViewportSize({ width: 520, height: 480 });
  await page.goto('./');
  const orchard = page.getByRole('figure', { name: 'Orchard' });
  await orchard.scrollIntoViewIfNeeded();
  // Too many cameras for one screen this small: the grid scrolls itself, in whole rows.
  const main = page.getByRole('list', { name: 'Cameras' });
  const top = () => main.evaluate((element) => element.scrollTop);
  // The grid comes to rest on a half row by itself: measured once it has.
  let scrolled = -1;
  await expect
    .poll(
      async () => {
        const before = scrolled;
        scrolled = await top();
        return scrolled === before;
      },
      { intervals: [300] },
    )
    .toBe(true);
  expect(scrolled).toBeGreaterThan(0);

  await page.getByRole('button', { name: 'Show Orchard large' }).click();
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Live' }).click();
  await expect(page).toHaveURL(GRID);
  await expect.poll(top).toBe(scrolled);
  // The focus goes to the grid, not left on the rail's Live item that was pressed.
  await expect(page.getByRole('list', { name: 'Cameras' })).toBeFocused();

  await page.getByRole('button', { name: 'Show Orchard large' }).click();
  await expect(page.getByRole('heading', { level: 2, name: 'Orchard' })).toBeVisible();
  await page.goBack();
  await expect(page).toHaveURL(GRID);
  await expect(page.getByRole('heading', { level: 2, name: 'Orchard' })).toHaveCount(0);
  await expect.poll(top).toBe(scrolled);
});

test('the view has an address of its own that can be linked to and reloaded', async ({ page }) => {
  await page.goto('./#/live/yard');
  await expect(page.getByRole('heading', { level: 2, name: 'Yard' })).toBeVisible();
  // The mocked box has no main stream for this camera, and the tile says so in words. A browser
  // without H.265 (Chrome on the Linux runner) says first that it cannot play this camera's video.
  await expect(page.locator('figure[data-device="yard"]')).toContainText(
    /Waiting for camera|cannot play this camera's video/,
  );

  await page.reload();
  await expect(page.getByRole('heading', { level: 2, name: 'Yard' })).toBeVisible();
  // There being no grid behind it in this tab's history, the way back goes to the grid.
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Live' }).click();
  await expect(page).toHaveURL(/#\/live$/);
  await expect(page.getByRole('list', { name: 'Cameras' }).getByRole('listitem')).toHaveCount(10);
});
