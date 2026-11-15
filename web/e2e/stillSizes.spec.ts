import type { Page } from '@playwright/test';
import { fontsReady } from './boxes';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * A `StillImage` takes the size its caller's class gives it, in the production bundle too, where a
 * lazy screen's sheet can come before the slot's own (`width: 100%`). The Recent reads list on the
 * box (2026-11-15): each crop filled the row and the plate's words ran down one character wide.
 * The specs run against `npm run e2e:build`, the real bundle, so this is the order the box gets.
 */

const NOW = new Date('2026-10-24T12:00:00Z');

/** The first read's crop and the words beside it, in pixels. */
async function readSizes(page: Page) {
  const slot = page.locator('main li [data-still]').first();
  await expect(slot).toBeVisible();
  return slot.evaluate((crop) => {
    const words = crop.nextElementSibling;
    return {
      crop: crop.getBoundingClientRect().width,
      words: words?.getBoundingClientRect().width ?? 0,
    };
  });
}

for (const [width, height] of [
  [375, 812],
  [768, 1024],
  [1440, 900],
] as const) {
  test(`a plate read's crop is 112 px and its words take the rest at ${width} px`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height });
    await page.clock.setFixedTime(NOW);
    await page.goto('./?modules=plates#/plates');
    await fontsReady(page);
    const sizes = await readSizes(page);
    expect(Math.abs(sizes.crop - 112)).toBeLessThanOrEqual(1);
    expect(sizes.words).toBeGreaterThan(100);
    await expectNoSidewaysScroll(page, `#/plates at ${width}px`);
  });
}

test("a search row's picture is 96 px, with no longer selector to win over the slot", async ({
  page,
}) => {
  await page.clock.setFixedTime(NOW);
  await page.goto('./#/search');
  const region = page.getByRole('region', { name: 'Events' });
  await expect(region.getByText(/^[\d,]+\+? results?$/)).toBeVisible();
  await region.getByRole('radio', { name: 'List', exact: true }).check({ force: true });
  const picture = region.locator('section[aria-label] > ul > li [data-still]').first();
  await expect.poll(async () => (await picture.boundingBox())?.width ?? 0).toBeCloseTo(96, 0);
});
