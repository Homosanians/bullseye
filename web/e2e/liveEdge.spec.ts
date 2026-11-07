import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The newest minute of the timeline in live. The mocked box answers its coverage up to the moment it
 * is asked (`?growing=1`, as a recording camera's box does), and the block of now is asked again
 * every 30 s (`LIVE_BLOCK_REFRESH_MS`); between two answers the live picture (and the box's word
 * that the camera records, `recordedFramesOf`) draws the footage on to now.
 */

const START = new Date('2026-10-13T12:00:05Z');

const scale = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' }).first();

/** At the finest zoom, where 40 s is a long stretch of the scale; the camera's live picture receives frames. */
async function finest(page: Page) {
  // The mock's streams carry no picture: the page is told what a playing picture would tell it.
  await page.evaluate(() => {
    (window as unknown as { __mockLiveFrames: (id: string) => void }).__mockLiveFrames('gate');
  });
  const region = page.getByRole('region', { name: 'Time' }).first();
  for (let step = 0; step < 3; step += 1) {
    await region.getByRole('button', { name: 'Zoom in' }).click();
  }
}

/** How far below the top of the scale the newest bar starts, in pixels. */
async function newestBarGap(page: Page): Promise<number> {
  const [bar, box] = await Promise.all([
    page.getByTestId('track').first().boundingBox(),
    scale(page).boundingBox(),
  ]);
  if (!bar || !box) throw new Error('the bar or the scale has no box');
  return bar.y - box.y;
}

for (const [name, route] of [
  ['the one-camera view', './?growing=1#/live/gate'],
  ['the grid', './?growing=1#/live'],
] as const) {
  test(`in ${name} the recorded bar keeps up with now while live`, async ({ page }) => {
    await page.clock.install({ time: START });
    await page.goto(route);
    await expect(page.getByTestId('track').first()).toBeVisible();
    await finest(page);
    const atStart = await newestBarGap(page);
    // 40 s on: the box answers again at 30 s, and the live picture draws on past that answer.
    await page.clock.runFor(40_000);
    await expect.poll(() => newestBarGap(page)).toBeLessThanOrEqual(atStart + 4);
  });
}

test('a click in the newest minute plays from there without jumping back, and two clicks after it land where they are made', async ({
  page,
}) => {
  await page.clock.install({ time: START });
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  await finest(page);
  await page.clock.runFor(40_000);
  const box = await scale(page).boundingBox();
  if (!box) throw new Error('the scale has no box');
  const now = await page.evaluate(() => Date.now());
  // A few pixels below the handle: some 20 s ago at this zoom.
  await page.mouse.click(box.x + box.width / 2, box.y + 30);
  await expect(page).toHaveURL(/\?at=\d+$/);
  const at = Number(new URL(page.url()).hash.split('at=')[1]);
  expect(now - at).toBeGreaterThan(5_000);
  expect(now - at).toBeLessThan(60_000);
  let shown = at;
  for (let tick = 0; tick < 20; tick += 1) {
    await page.clock.runFor(500);
    const marker = Number(await scale(page).getAttribute('aria-valuenow'));
    expect(marker).toBeGreaterThanOrEqual(shown - 2_000);
    shown = Math.max(shown, marker);
  }
  expect(Number(new URL(page.url()).hash.split('at=')[1])).toBe(at);

  // Two clicks further down: each plays where it was made.
  let last = shown;
  for (const y of [box.height / 2, box.height / 2 + 60]) {
    await page.mouse.click(box.x + box.width / 2, box.y + y);
    await expect.poll(() => Number(new URL(page.url()).hash.split('at=')[1])).toBeLessThan(last);
    const picked = Number(new URL(page.url()).hash.split('at=')[1]);
    await page.clock.runFor(1_000);
    expect(Math.abs(Number(await scale(page).getAttribute('aria-valuenow')) - picked)).toBeLessThan(
      2_000,
    );
    last = picked;
  }
});
