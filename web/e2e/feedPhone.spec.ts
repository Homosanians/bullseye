import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

// The app's own default: the Feed starts on Alerts.
test.use({ feedChoice: null });

/*
 * The feed on a phone: the strip over the Live grid is the phone's feed, its picker
 * chips (Alerts, Detections, All events, then the user's views) in a row of their own. Over the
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

    test('the feed fits a phone without sideways scroll and the picker is chips', async ({
      page,
    }) => {
      await page.goto('./#/live');
      const chips = page.getByRole('group', { name: 'Show' });
      await expect(chips).toBeVisible();
      // The Events page's list: All events, Detections, then the box's public filters.
      await expect(chips.getByRole('button').nth(0)).toHaveText('All events');
      await expect(chips.getByRole('button').nth(1)).toHaveText('Detections');
      await expect(chips.getByRole('button', { name: 'Gate' })).toBeVisible();
      // Detections, the default for Live with many cameras.
      await expect(chips.getByRole('button', { name: 'Detections' })).toHaveAttribute(
        'aria-pressed',
        'true',
      );
      // Each chip is a finger's size.
      const box = await chips.getByRole('button', { name: 'Detections' }).boundingBox();
      expect(box?.height ?? 0).toBeGreaterThanOrEqual(44);
      expect(await noSidewaysScroll(page)).toBe(true);

      await chips.getByRole('button', { name: 'Detections' }).click();
      await expect(chips.getByRole('button', { name: 'Detections' })).toHaveAttribute(
        'aria-pressed',
        'true',
      );
      await expect(page.getByRole('region', { name: 'Detections today' })).toBeVisible();
      expect(await noSidewaysScroll(page)).toBe(true);
    });
  });
}
