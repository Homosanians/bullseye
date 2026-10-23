import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The one-camera Live view draws the footage on its scroller (Task 78): the recorded bar reaches
 * the now end of the scale at the default zoom and at the finest one. The mocked box records up
 * to now, with its last segment still being written.
 */

const scale = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' });

/** The bar nearest the now end, and the scale it lies on. */
async function newestBar(page: Page) {
  const bar = page.getByTestId('track').first();
  await expect(bar).toBeVisible();
  const [barBox, scaleBox] = await Promise.all([bar.boundingBox(), scale(page).boundingBox()]);
  if (!barBox || !scaleBox) throw new Error('the bar or the scale has no box');
  return { barBox, scaleBox, bar };
}

for (const [name, zoomIns] of [
  ['the default zoom', 0],
  ['the finest zoom', 3],
] as const) {
  test(`the one-camera Live scroller draws the recorded bar up to now at ${name}`, async ({
    page,
  }) => {
    await page.goto('./#/live/gate');
    const region = page.getByRole('region', { name: 'Time' });
    for (let step = 0; step < zoomIns; step += 1) {
      await region.getByRole('button', { name: 'Zoom in' }).click();
    }
    const { barBox, scaleBox, bar } = await newestBar(page);
    // The bar starts at the now end of the scale (the room above it is a few pixels) ...
    expect(barBox.y - scaleBox.y).toBeLessThan(40);
    // ... is a visible line, in the accent and not transparent ...
    expect(barBox.width).toBeGreaterThan(2);
    expect(barBox.height).toBeGreaterThan(20);
    const colour = await bar.evaluate((element) => getComputedStyle(element).backgroundColor);
    expect(colour).not.toBe('rgba(0, 0, 0, 0)');
    // ... and lies on the scale.
    expect(barBox.x).toBeGreaterThanOrEqual(scaleBox.x);
    expect(barBox.x + barBox.width).toBeLessThanOrEqual(scaleBox.x + scaleBox.width);
  });
}

test('a box that fails the first coverage calls shows a note and then the bar, without a reload', async ({
  page,
}) => {
  await page.goto('./?coverageFail=2#/live/gate');
  await expect(page.getByTestId('coverage-note')).toBeVisible();
  await expect(page.getByTestId('track').first()).toBeVisible({ timeout: 20_000 });
  await expect(page.getByTestId('coverage-note')).toHaveCount(0);
});

test('the grid in live draws the recorded bar before the scroller is touched, on the left of the pictures', async ({
  page,
}) => {
  await page.goto('./#/live');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const [scaleBox, listBox] = await Promise.all([
    scale(page).boundingBox(),
    page.getByRole('list', { name: 'Cameras' }).boundingBox(),
  ]);
  if (!scaleBox || !listBox) throw new Error('the scale or the grid has no box');
  expect(scaleBox.x + scaleBox.width).toBeLessThanOrEqual(listBox.x + 1);
});

test('another camera picked in Playback opens at the same moment, and one picked in live stays live', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  await scale(page).focus();
  await page.keyboard.press('ArrowDown');
  await expect(page).toHaveURL(/#\/live\/gate\?at=(\d+)$/);
  const at = /at=(\d+)$/.exec(page.url())?.[1];
  await page.getByRole('button', { name: 'Show Yard large' }).click();
  await expect(page).toHaveURL(new RegExp(`#/live/yard\\?at=${at ?? ''}$`));
  await expect(page.getByRole('button', { name: 'Back to live' })).toBeVisible();

  await page.goto('./#/live/gate');
  await page.getByRole('button', { name: 'Show Yard large' }).click();
  await expect(page).toHaveURL(/#\/live\/yard$/);
});
