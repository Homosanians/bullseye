import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The Feed tab beside one camera's timeline, on an upright tablet and a laptop: the
 * picker, the filter sheet and the list fit with no sideways scroll.
 */

const noSidewaysScroll = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);

for (const { width, height } of [
  { width: 768, height: 1024 },
  { width: 1280, height: 800 },
]) {
  test.describe(`at ${String(width)} px`, () => {
    test.use({ viewport: { width, height } });

    test('the feed and its filter sheet fit without sideways scroll', async ({ page }) => {
      await page.goto('./?events=3000#/live/gate');
      const time = page.getByRole('region', { name: 'Time' });
      await time.getByRole('tab', { name: 'Feed' }).click();
      await expect(time.getByRole('combobox', { name: 'Show' })).toBeVisible();
      await expect(time.getByTestId('feed-row').first()).toBeVisible();
      expect(await noSidewaysScroll(page)).toBe(true);

      await time.getByRole('button', { name: 'Filter' }).click();
      const sheet = page.getByRole('dialog', { name: 'Filter' });
      await expect(sheet.getByRole('region', { name: 'Labels' })).toBeVisible();
      const labels = sheet.getByRole('region', { name: 'Labels' });
      await labels.getByText('Leave out', { exact: true }).click();
      await labels.getByText('Vehicle', { exact: true }).click();
      expect(await noSidewaysScroll(page)).toBe(true);
      await sheet.getByRole('button', { name: 'Done' }).click();
      await expect(time.getByRole('button', { name: 'Filter, 1 set' })).toBeVisible();
    });
  });
}
