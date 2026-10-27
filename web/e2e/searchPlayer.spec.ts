import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * The event player of Search over the mocked box: the scrub bar seeks, previous and next go
 * through the results, Download saves a file, and the player fits a phone and a desktop.
 */

const NOW = new Date('2026-10-24T12:00:00Z');

async function openPlayer(page: Page) {
  await page.clock.setFixedTime(NOW);
  await page.goto('./#/search?camera=gate');
  const region = page.getByRole('region', { name: 'Search' });
  await expect(region.getByText(/^[\d,]+\+? results?$/)).toBeVisible();
  const rows = region.locator('section[aria-label] > ul > li');
  const playable = rows.filter({ hasNotText: /Footage expired|Live view only/ });
  await playable.first().getByRole('button').first().click();
  const player = page.getByRole('dialog', { name: 'Gate' });
  await expect(player).toBeVisible();
  return player;
}

for (const width of [1280, 360]) {
  test.describe(`at ${String(width)} px`, () => {
    test.use({ viewport: { width, height: 800 }, hasTouch: width < 600 });

    test('the scrub bar seeks where it is clicked and the timeline link follows', async ({
      page,
    }) => {
      const player = await openPlayer(page);
      const slider = player.getByRole('slider', { name: 'Position in the clip' });
      const before = Number(await slider.getAttribute('aria-valuenow'));
      const min = Number(await slider.getAttribute('aria-valuemin'));
      const max = Number(await slider.getAttribute('aria-valuemax'));
      expect(before).toBe(min);

      const box = await slider.boundingBox();
      if (!box) throw new Error('the scrub bar has no box');
      expect(box.height).toBeGreaterThanOrEqual(43.5);
      if (width < 600) await page.touchscreen.tap(box.x + box.width / 2, box.y + box.height / 2);
      else await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);

      await expect
        .poll(async () => Number(await slider.getAttribute('aria-valuenow')))
        .toBeGreaterThan(min + (max - min) * 0.4);
      const now = Number(await slider.getAttribute('aria-valuenow'));
      expect(now).toBeLessThan(min + (max - min) * 0.6);
      await expect(player.getByRole('link', { name: 'Open in timeline' })).toHaveAttribute(
        'href',
        `#/live/gate?at=${String(now)}`,
      );
      await expectNoSidewaysScroll(page, `#/search with the player open at ${String(width)} px`);
    });

    test('previous and next event go through the results', async ({ page }) => {
      const player = await openPlayer(page);
      const link = player.getByRole('link', { name: 'Open in timeline' });
      const first = await link.getAttribute('href');

      await player.getByRole('button', { name: 'Previous event' }).click();
      await expect(link).not.toHaveAttribute('href', first ?? '');
      await player.getByRole('button', { name: 'Next event' }).click();
      await expect(link).toHaveAttribute('href', first ?? '');
    });

    test('download saves the clip as an mp4 named for the camera and the time', async ({
      page,
    }) => {
      const player = await openPlayer(page);
      const saved = page.waitForEvent('download');

      await player.getByRole('button', { name: 'Download clip' }).click();

      const download = await saved;
      expect(download.suggestedFilename()).toMatch(/^gate-\d{4}-\d{2}-\d{2}-\d{6}\.mp4$/);
      await expect(player.getByRole('button', { name: 'Download clip' })).toBeEnabled();
    });
  });
}
