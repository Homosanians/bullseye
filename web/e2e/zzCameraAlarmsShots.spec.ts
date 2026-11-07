import { expect, test } from './fixtures';

// Temporary: the review's pictures of F8 item 7 (not committed).
const SHOTS = process.env.SHOTS_DIR ?? '';

test.describe('Camera alarms, 1280 dark', () => {
  test.use({ viewport: { width: 1280, height: 900 } });
  test.beforeEach(async ({ page }) => {
    await page.addInitScript(() => {
      window.localStorage.setItem('bullseye.theme', 'dark');
    });
  });

  test('the filter list and the Camera alarms editor', async ({ page }) => {
    await page.clock.setFixedTime(new Date('2026-10-24T12:00:00Z'));
    await page.goto('./#/events');
    const list = page.getByRole('navigation', { name: 'Filters' });
    await expect(list.getByText('Camera alarms')).toBeVisible();
    await page.screenshot({ path: `${SHOTS}/filter-list-1280-dark.png` });
    const pencil = list.getByRole('button', { name: 'Edit Camera alarms' });
    await pencil.focus();
    await pencil.click();
    const editor = page.getByRole('region', { name: 'Camera alarms: conditions' });
    await expect(editor).toBeVisible();
    await expect(editor.getByRole('button', { name: 'Delete filter' })).toBeVisible();
    await page.screenshot({ path: `${SHOTS}/camera-alarms-editor-1280-dark.png` });
  });
});
