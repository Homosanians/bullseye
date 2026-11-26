import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

// The app's own default: the Feed starts on Alerts.
test.use({ feedChoice: null });

/*
 * The feed on a phone: the strip over the Live grid is the phone's feed, its picker
 * All | Detections and a menu of the saved filters, in a row of their own. Over the
 * mocked box, at a phone's widths.
 */

const noSidewaysScroll = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);

for (const { width, height } of [
  { width: 360, height: 780 },
  { width: 375, height: 812 },
]) {
  test.describe(`a phone ${String(width)} px wide`, () => {
    test.use({ viewport: { width, height }, hasTouch: true, isMobile: true });

    test('the feed fits a phone without sideways scroll: All | Detections and the saved filters menu', async ({
      page,
    }) => {
      await page.goto('./#/live');
      const segments = page.getByRole('radiogroup', { name: 'Show' });
      await expect(segments).toBeVisible();
      await expect(segments.locator('label')).toHaveText(['All', 'Detections']);
      // Detections, the default for Live with many cameras.
      await expect(segments.getByRole('radio', { name: 'Detections' })).toBeChecked();
      // Each segment is a finger's size.
      const box = await segments.locator('label').nth(1).boundingBox();
      expect(box?.height ?? 0).toBeGreaterThanOrEqual(40);
      expect(await noSidewaysScroll(page)).toBe(true);

      // The Events page's list: the public filters, behind one button.
      const saved = page.getByRole('button', { name: /^Saved filter/ });
      await expect(saved).toHaveText('Filters');
      await saved.click();
      await page.getByRole('menuitemradio', { name: 'Gate', exact: true }).click();
      await expect(saved).toHaveText('Gate');
      await expect(segments.getByRole('radio', { name: 'Detections' })).not.toBeChecked();
      expect(await noSidewaysScroll(page)).toBe(true);

      await segments.locator('label', { hasText: 'Detections' }).click();
      await expect(segments.getByRole('radio', { name: 'Detections' })).toBeChecked();
      await expect(saved).toHaveText('Filters');
      await expect(page.getByRole('region', { name: 'Detections today' })).toBeVisible();
      expect(await noSidewaysScroll(page)).toBe(true);
    });
  });
}
