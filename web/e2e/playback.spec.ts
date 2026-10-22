import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The one-camera view in Playback, on the mocked box. The mocked box lists segments but has no
 * files to play (src/main.tsx), so the picture itself, and the marker moving with it, are
 * proven against a real box by e2e-full/small-recorder.spec.ts; here are the mode, the
 * address, the controls and the layout.
 */

const slider = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' });

/** A click in the middle of the scale: about half an hour back at the first zoom. */
async function clickPast(page: Page) {
  const box = await slider(page).boundingBox();
  if (!box) throw new Error('the scale has no box');
  await page.mouse.click(box.x + 40, box.y + box.height / 2);
}

test('a click in the past plays from there: the address, the tile and the marker say so, and Back to live returns', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Live, /);
  await expect(page.getByTestId('track').first()).toBeVisible();

  await clickPast(page);

  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  const at = Number(new URL(page.url()).hash.split('at=')[1]);
  const tile = page.locator('figure[data-device="gate"]');
  await expect(tile).toHaveAttribute('data-mode', 'playback');
  await expect(tile.getByText(/^Playback · /)).toBeVisible();
  // Never both: the word Live is not on the tile while a recording is.
  await expect(tile.getByText('Live', { exact: true })).toHaveCount(0);
  // The mocked box has no files; the tile says so, and the marker is where the click was.
  await expect(tile).toContainText('The demo has no recordings to play.');
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Playback, /);
  expect(Math.abs(Number(await slider(page).getAttribute('aria-valuenow')) - at)).toBeLessThan(
    2000,
  );
  const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
  await expect(bar.getByRole('button', { name: 'Back 10 seconds' })).toBeVisible();
  await expect(bar.getByRole('button', { name: 'Forward 10 seconds' })).toBeVisible();
  await expect(bar.getByRole('button', { name: /^Playback speed, 1×/ })).toBeVisible();

  await page
    .getByRole('region', { name: 'Time' })
    .getByRole('button', { name: 'Back to live' })
    .click();
  await expect(page).toHaveURL(/#\/live\/gate$/);
  await expect(tile).toHaveAttribute('data-mode', 'live');
  await expect(tile.getByText(/^Playback/)).toHaveCount(0);
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Live, /);
});

test('the mode is in the address: a reload keeps it, and the browser’s Back and Forward move between live and playback', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  await slider(page).focus();
  await page.keyboard.press('ArrowDown');
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  const url = page.url();

  await page.reload();
  await expect(page).toHaveURL(url);
  await expect(page.locator('figure[data-device="gate"]')).toHaveAttribute('data-mode', 'playback');
  await expect(page.getByRole('button', { name: 'Back to live' })).toBeVisible();

  // Picked again from the keyboard: the address moves, with no new step in the history.
  await slider(page).focus();
  await page.keyboard.press('ArrowDown');
  await expect.poll(() => page.url()).not.toBe(url);
  await page.goBack();
  await expect(page).not.toHaveURL(/\?at=/);
});

test('the Recordings item of the rail lands in Playback at an hour ago', async ({ page }) => {
  await page.goto('./');
  const before = Date.now();

  await page
    .getByRole('navigation', { name: 'Main' })
    .getByRole('link', { name: 'Recordings' })
    .click();

  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  const at = Number(new URL(page.url()).hash.split('at=')[1]);
  expect(Math.abs(at - (before - 3_600_000))).toBeLessThan(60_000);
  await expect(page.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
  await expect(page.locator('figure[data-device="gate"]')).toHaveAttribute('data-mode', 'playback');
  // Back leaves it: the redirect is not a step to come back to.
  await page.goBack();
  await expect(page).toHaveURL(/\/(#\/live)?$/);
});

test('the old Recordings address goes to the new view, keeping the camera and the time', async ({
  page,
}) => {
  await page.goto('./#/timeline/yard?at=1760000000000');
  await expect(page).toHaveURL(/#\/live\/yard\?at=1760000000000$/);

  await page.goto('./#/timeline/yard');
  await expect(page).toHaveURL(/#\/live\/yard\?at=\d+$/);
  await expect(page.getByRole('heading', { level: 2, name: 'Yard' })).toBeVisible();
});

test('the name of a live tile opens that camera in Playback', async ({ page }) => {
  await page.goto('./#/live');

  await page.getByRole('link', { name: 'Yard' }).click();
  await expect(page).toHaveURL(/#\/live\/yard\?at=\d+$/);
  await expect(page.locator('figure[data-device="yard"]')).toHaveAttribute('data-mode', 'playback');
});

test('the pointer on the track is told the time and what exists there', async ({ page }) => {
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const box = await slider(page).boundingBox();
  if (!box) throw new Error('the scale has no box');

  await page.mouse.move(box.x + box.width - 30, box.y + box.height / 2);

  await expect(page.getByRole('tooltip')).toContainText(/\d{1,2}:\d{2}:\d{2} (AM|PM) · /);
});

for (const size of [
  { width: 375, height: 700 },
  { width: 1280, height: 700 },
]) {
  test(`in Playback nothing scrolls sideways and every control is on screen at ${size.width} px`, async ({
    page,
  }) => {
    await page.setViewportSize(size);
    await page.goto('./#/live/gate');
    await slider(page).focus();
    await page.keyboard.press('ArrowDown');
    await expect(page).toHaveURL(/\?at=\d+$/);
    const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
    await expect(bar).toBeVisible();

    const sideways = await page.evaluate(() => {
      const wide = (element: Element | null) =>
        element ? element.scrollWidth > element.clientWidth : false;
      return {
        page: wide(document.documentElement),
        main: wide(document.querySelector('main')),
        bar: wide(document.querySelector('[role="toolbar"]')),
      };
    });
    expect(sideways).toEqual({ page: false, main: false, bar: false });

    // Every control is inside the screen, not cut off its right edge.
    const controls = bar.getByRole('button').or(bar.getByRole('radio'));
    for (const control of await controls.all()) {
      const label = (await control.getAttribute('aria-label')) ?? '';
      const target = (await control.evaluate((element) => element.closest('label') !== null))
        ? control.locator('xpath=ancestor::label[1]')
        : control;
      const rect = await target.boundingBox();
      expect(rect, label).not.toBeNull();
      expect((rect?.x ?? 0) + (rect?.width ?? 0), label).toBeLessThanOrEqual(size.width + 0.5);
    }
    // The scroller is below the picture on a phone, and still a slider that can be reached.
    await expect(slider(page)).toBeVisible();
  });
}
