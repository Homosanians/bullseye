import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * Settings › Intelligence on a phone (project `mobile`): the camera table becomes a card per
 * camera, and nothing scrolls sideways.
 */

// The narrowest phone the app supports.
test.use({ viewport: { width: 360, height: 800 } });

test('the intelligence page fits a phone without sideways scroll', async ({ page }) => {
  await page.goto('./#/settings/intelligence');
  await expect(page.getByRole('region', { name: 'Detection status' })).toBeVisible();
  // The cameras as cards, with their settings as rows: no table on a phone.
  await expect(page.getByRole('region', { name: 'Gate' })).toBeVisible();
  await expect(page.getByRole('table', { name: 'Cameras' })).toHaveCount(0);
  // The shed figure says what it counts.
  await expect(page.getByRole('region', { name: 'Gantry' }).getByText('120 frames')).toBeVisible();
  await expect(page.getByRole('region', { name: 'Gate' }).getByText('0 frames')).toBeVisible();
  await expect(page.getByRole('region', { name: 'Load' })).toBeVisible();
  await expectNoSidewaysScroll(page, '#/settings/intelligence');
  if (process.env.SHOT_DIR) {
    await page.screenshot({ path: `${process.env.SHOT_DIR}/intelligence-360.png`, fullPage: true });
    await page.getByRole('region', { name: 'Gate' }).scrollIntoViewIfNeeded();
    await page.screenshot({ path: `${process.env.SHOT_DIR}/intelligence-360-cameras.png` });
  }
});

test('a changed setting in a camera card keeps its control in place', async ({ page }) => {
  await page.goto('./#/settings/intelligence');
  const card = page.getByRole('region', { name: 'Yard' });
  const rate = card.getByRole('spinbutton', { name: 'Rate cap' });
  await expect(rate).toBeVisible();
  const before = (await rate.boundingBox())?.x;
  await rate.fill('3');
  await expect(page.getByRole('button', { name: 'Save' })).toHaveAccessibleDescription(
    '1 unsaved change',
  );
  expect((await rate.boundingBox())?.x).toBe(before);
});
