import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * The time scroller always stands: at every width and orientation, one camera's
 * and the grid's, the scale runs
 * down with now at the top, nothing lies on its side, and nothing scrolls sideways.
 */

const SHAPES = [
  { name: 'a phone, 360 px', width: 360, height: 740, touch: true },
  { name: 'an upright tablet, 768 px', width: 768, height: 1024, touch: true },
  { name: 'a laptop, 1280 px', width: 1280, height: 800, touch: false },
  { name: 'a desktop, 1440 px', width: 1440, height: 900, touch: false },
  { name: 'a phone held sideways, 844 x 390', width: 844, height: 390, touch: true },
];

async function expectStanding(page: Page, where: string) {
  const scale = page.getByRole('slider', { name: 'Time on the scale' }).first();
  await expect(scale).toHaveAttribute('aria-orientation', 'vertical');
  await expect(page.locator('[data-horizontal]')).toHaveCount(0);
  await expect(page.getByRole('button', { name: /event pictures/ })).toHaveCount(0);
  const box = await scale.boundingBox();
  if (!box) throw new Error(`${where}: the scale is not on screen`);
  expect(box.height, `${where}: the scale is taller than it is wide`).toBeGreaterThan(box.width);
  await expectNoSidewaysScroll(page, where);
}

for (const shape of SHAPES) {
  test.describe(shape.name, () => {
    test.use({
      viewport: { width: shape.width, height: shape.height },
      hasTouch: shape.touch,
      isMobile: shape.touch,
    });

    test('one camera’s scroller stands, with nothing sideways', async ({ page }) => {
      await page.goto('./#/live/gate');
      await expect(page.getByTestId('track').first()).toBeVisible();
      await expectStanding(page, `one camera, ${shape.name}`);
    });

    test('the grid’s scroller stands where it shows, with nothing sideways', async ({ page }) => {
      // A phone held upright shows the grid's timeline in Playback (Recordings).
      await page.goto(
        shape.width < 600 && shape.height > shape.width ? './#/timeline' : './#/live',
      );
      await expect(page.getByTestId('track').first()).toBeVisible();
      await expectStanding(page, `the grid, ${shape.name}`);
    });
  });
}
