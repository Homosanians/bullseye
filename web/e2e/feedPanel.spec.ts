import type { Locator, Page } from '@playwright/test';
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

/** Where a box's text starts: its words, not its padding. */
const textLeft = (locator: Locator) =>
  locator.evaluate((element) => {
    const range = document.createRange();
    range.selectNodeContents(element);
    return range.getBoundingClientRect().left;
  });

/*
 * The narrow docked panel beside one camera: the filter's
 * count inside its button, one left edge for the date, the day labels and the rows, the rows' "⋯"
 * a quiet row action, a gutter of its own for the scrollbar, and nothing scrolling sideways.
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
      await expect(list.getByTestId('feed-rule').first()).toBeVisible();
      await time.getByRole('button', { name: 'Filter' }).click();
      const sheet = page.getByRole('dialog', { name: 'Filter' });
      await sheet
        .getByRole('region', { name: 'Labels' })
        .getByText('Vehicle', { exact: true })
        .click();
      await sheet.getByRole('button', { name: 'Done' }).click();

      // The filter's button holds its count, and the bar holds the button.
      const panel = await time.getByTestId('feed-panel').boundingBox();
      const filter = time.getByRole('button', { name: 'Filter, 1 set' });
      const button = await filter.boundingBox();
      const count = await filter.locator('span').boundingBox();
      if (panel === null || button === null || count === null) throw new Error('no box');
      expect(count.x + count.width).toBeLessThanOrEqual(button.x + button.width);
      expect(button.x + button.width).toBeLessThanOrEqual(panel.x + panel.width + 0.5);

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

      // The "⋯" is a quiet row action, not a control's column; the scrollbar has its own gutter.
      const more = await list.getByRole('button', { name: 'More' }).first().boundingBox();
      expect(more?.width ?? 99).toBeLessThanOrEqual(24);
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
