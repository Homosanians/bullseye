import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The Feed tab beside one camera's timeline, on an upright tablet and a laptop: the
 * picker and the list fit with no sideways scroll; the feed has no filter sheet of its own.
 */

const noSidewaysScroll = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);

for (const { width, height } of [
  { width: 768, height: 1024 },
  { width: 1280, height: 800 },
]) {
  test.describe(`at ${String(width)} px`, () => {
    test.use({ viewport: { width, height } });

    test('the feed fits without sideways scroll, with no filter sheet of its own', async ({
      page,
    }) => {
      await page.goto('./?events=3000#/live/gate');
      const time = page.getByRole('region', { name: 'Time' });
      await time.getByRole('tab', { name: 'Feed' }).click();
      // The phone's picker in the panel too: All | Detections and the menu.
      await expect(time.getByRole('radiogroup', { name: 'Show' })).toBeVisible();
      await expect(time.getByRole('button', { name: /^Saved filter/ })).toBeVisible();
      await expect(time.getByTestId('feed-row').first()).toBeVisible();
      expect(await noSidewaysScroll(page)).toBe(true);
      // A project decision, one Filter: the feed shows the saved filter chosen, nothing more.
      await expect(time.getByRole('button', { name: /^Filter/ })).toHaveCount(0);
      await expect(time.getByRole('menuitem', { name: /^Edit conditions/ })).toHaveCount(0);
    });
  });
}

/** Where a box's text starts: its words, not its padding. */
const textLeft = (locator: Locator) =>
  locator.evaluate((element) => {
    const range = document.createRange();
    range.selectNodeContents(element);
    return range.getBoundingClientRect().left;
  });

/*
 * The narrow docked panel beside one camera: the picker
 * inside the panel, one left edge for the date, the day labels and the rows, a gutter of its own
 * for the scrollbar, and nothing scrolling sideways.
 */
for (const { width, height } of [
  { width: 1280, height: 800 },
  { width: 1920, height: 1080 },
]) {
  test.describe(`the narrow panel at ${String(width)} px`, () => {
    test.use({ viewport: { width, height }, feedChoice: null });

    test('every control of the feed fits the panel, on one left edge', async ({ page }) => {
      await page.goto('./?events=3000#/live/gate');
      const time = page.getByRole('region', { name: 'Time' });
      await time.getByRole('tab', { name: 'Feed' }).click();
      const list = time.getByTestId('feed-list');
      // The Feed opens on Detections.
      await expect(list.getByTestId('feed-row').first()).toBeVisible();

      // The panel holds the picker: the segments and the saved filters' button on one line.
      const panel = await time.getByTestId('feed-panel').boundingBox();
      const segments = await time.getByRole('radiogroup', { name: 'Show' }).boundingBox();
      const picker = await time.getByRole('button', { name: /^Saved filter/ }).boundingBox();
      if (panel === null || picker === null || segments === null) throw new Error('no box');
      expect(picker.x + picker.width).toBeLessThanOrEqual(panel.x + panel.width + 0.5);
      expect(
        Math.abs(picker.y + picker.height / 2 - (segments.y + segments.height / 2)),
      ).toBeLessThan(2);

      // The date's words, the day label's and the rows' pictures start at one edge.
      const date = await textLeft(
        time
          .getByRole('button', { name: /Choose a day$/ })
          .locator('span')
          .first(),
      );
      const day = await textLeft(list.getByTestId('feed-day').first().locator('h3'));
      const picture = await list
        .getByTestId('feed-row')
        .first()
        .locator('[data-still]')
        .boundingBox();
      expect(Math.abs(day - date)).toBeLessThanOrEqual(1);
      expect(Math.abs((picture?.x ?? 0) - date)).toBeLessThanOrEqual(1);

      // The scrollbar has its own gutter. (An alert row's quiet "⋯" came with the Alerts list,
      // which a project decision retired: FeedList's unit tests keep it.)
      expect(await list.evaluate((element) => getComputedStyle(element).scrollbarGutter)).toBe(
        'stable',
      );
      expect(await list.evaluate((element) => element.scrollWidth <= element.clientWidth)).toBe(
        true,
      );
      expect(await noSidewaysScroll(page)).toBe(true);
    });
  });
}
