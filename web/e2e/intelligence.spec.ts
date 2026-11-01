import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * Settings › Intelligence on a laptop: the camera table is the one thing that may scroll sideways,
 * inside its own box.
 */

test.use({ viewport: { width: 1280, height: 900 } });

test('the intelligence page scrolls sideways only inside the camera table', async ({ page }) => {
  await page.goto('./#/settings/intelligence');
  const table = page.getByRole('table', { name: 'Cameras' });
  await expect(table.getByRole('switch', { name: 'Detection on Gate' })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Advice' })).toBeVisible();
  await expectNoSidewaysScroll(page, '#/settings/intelligence');
  if (process.env.SHOT_DIR) {
    await page.screenshot({
      path: `${process.env.SHOT_DIR}/intelligence-1280.png`,
      fullPage: true,
    });
    await table.scrollIntoViewIfNeeded();
    await page.screenshot({ path: `${process.env.SHOT_DIR}/intelligence-1280-cameras.png` });
  }
});
