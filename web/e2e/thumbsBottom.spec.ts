import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * The other cameras of the one-camera view: at 1300 px and below they lie in
 * one row under
 * the picture, in Live and in Playback, whatever View options say; wider, the column on the left
 * stays the default.
 */

async function boxes(page: Page) {
  const picture = await page.locator('figure[data-device="gate"]').boundingBox();
  const others = await page
    .getByRole('list', { name: 'Cameras' })
    .locator('figure:not([data-device="gate"])')
    .evaluateAll((all) =>
      all
        .map((one) => one.getBoundingClientRect())
        .filter((box) => box.width > 0)
        .map((box) => ({ x: box.x, y: box.y, width: box.width, height: box.height })),
    );
  if (!picture || others.length === 0) throw new Error('not on screen');
  return { picture, others };
}

for (const address of ['./#/live/gate', `./#/live/gate?at=${String(Date.now() - 3_600_000)}`]) {
  const mode = address.includes('at=') ? 'Playback' : 'Live';

  test(`${mode} at 1280 px: the other cameras are one row under the picture`, async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 800 });
    await page.goto(address);
    await expect(page.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
    const { picture, others } = await boxes(page);
    const first = others[0];
    if (!first) throw new Error('no other camera');
    for (const other of others) {
      expect(other.y).toBeGreaterThanOrEqual(picture.y + picture.height - 1);
      // One row: every tile on the first one's line.
      expect(Math.abs(other.y - first.y)).toBeLessThanOrEqual(1);
    }
    // View options offer no choice here: it is always the bottom.
    await page.getByRole('button', { name: 'View options' }).click();
    await expect(page.getByRole('radiogroup', { name: 'Other cameras' })).toHaveCount(0);
    await page.keyboard.press('Escape');
    await expectNoSidewaysScroll(page, `${mode} at 1280 px`);
  });

  test(`${mode} at 1440 px: the other cameras stay in the column beside the picture`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(address);
    await expect(page.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
    const { picture, others } = await boxes(page);
    for (const other of others) {
      expect(other.x + other.width).toBeLessThanOrEqual(picture.x + 1);
    }
    await expectNoSidewaysScroll(page, `${mode} at 1440 px`);
  });
}
