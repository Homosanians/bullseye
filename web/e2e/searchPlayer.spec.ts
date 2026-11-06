import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * The event player of Search over the mocked box: the scrub bar seeks, previous and next go
 * through the results, Download saves a file, and the player fits a phone and a desktop.
 */

const NOW = new Date('2026-10-24T12:00:00Z');

async function openPlayer(page: Page, query = '') {
  await page.clock.setFixedTime(NOW);
  await page.goto(`./${query}#/search?camera=gate`);
  const region = page.getByRole('region', { name: 'Events' });
  await expect(region.getByText(/^[\d,]+\+? results?$/)).toBeVisible();
  const rows = region.locator('section[aria-label] > ul > li');
  const playable = rows.filter({ hasNotText: /Footage expired|Live view only/ });
  await playable.first().getByRole('button').first().click();
  // A dialog (a sheet on a phone), or the Events page's player pane on a wider screen.
  const player = page
    .getByRole('dialog', { name: 'Gate' })
    .or(page.getByRole('complementary', { name: 'Player' }).getByRole('region', { name: 'Gate' }));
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

for (const width of [1440, 1280, 768, 360]) {
  test.describe(`the event player's sound at ${String(width)} px`, () => {
    test.use({ viewport: { width, height: 800 }, hasTouch: width < 600 });

    test("it has Playback's speaker where the footage has sound, muted at first, and fits", async ({
      page,
    }) => {
      // Recordings on their way (never failing): the player is live, its footage listed.
      const player = await openPlayer(page, '?recordings=wait');
      const bar = player.getByRole('toolbar', { name: 'Player' });
      // The mocked Gate keeps sound in its footage.
      const speaker = bar.getByRole('button', { name: 'Turn sound on' });
      await expect(speaker).toBeVisible();
      await expect(speaker).toBeEnabled();
      const video = player.getByLabel('Recording of Gate');
      expect(await video.evaluate((element: HTMLVideoElement) => element.muted)).toBe(true);
      await speaker.click();
      await expect(bar.getByRole('button', { name: 'Turn sound off' })).toBeVisible();
      await expect
        .poll(() => video.evaluate((element: HTMLVideoElement) => element.muted))
        .toBe(false);
      // The bar stays inside the player, with nothing sideways.
      const [barBox, playerBox] = await Promise.all([bar.boundingBox(), player.boundingBox()]);
      if (!barBox || !playerBox) throw new Error('no box');
      expect(barBox.x).toBeGreaterThanOrEqual(playerBox.x);
      expect(barBox.x + barBox.width).toBeLessThanOrEqual(playerBox.x + playerBox.width + 0.5);
      await expectNoSidewaysScroll(page, 'the event player');
    });
  });
}
