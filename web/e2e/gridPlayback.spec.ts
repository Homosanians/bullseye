import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectBoxesKept, fontsReady, settledBoxes } from './boxes';

/*
 * The grid in Playback on the mocked box (Task 68). The mocked box has no files to play, so the
 * pictures and the tiles' agreement within half a second are proven against a real box by
 * e2e-full/small-recorder.spec.ts; here are the mode, the address, the shared label, the
 * controls and the opening of a tile.
 */

const slider = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' });
const tiles = (page: Page) => page.locator('ul[aria-label="Cameras"] figure[data-device]');

/** What each tile says of its state, in the order of the grid. */
async function labels(page: Page): Promise<string[]> {
  return tiles(page).evaluateAll((figures) =>
    figures.map((figure) => /Playback · [\d:]+ [AP]M/.exec(figure.textContent)?.[0] ?? ''),
  );
}

test('a past time on the grid’s scroller puts every tile in Playback at the same time; a tile opens at that time; Back and Back to live return', async ({
  page,
}) => {
  await page.goto('./#/live');
  await expect(tiles(page).first()).toBeVisible();
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Live, /);

  await slider(page).focus();
  await page.keyboard.press('ArrowDown');

  await expect(page).toHaveURL(/#\/live\?at=\d+$/);
  const at = Number(new URL(page.url()).hash.split('at=')[1]);
  const count = await tiles(page).count();
  expect(count).toBeGreaterThan(1);
  await expect(page.locator('ul[aria-label="Cameras"] figure[data-mode="playback"]')).toHaveCount(
    count,
  );
  // Every tile says Playback and the same second.
  await expect.poll(async () => new Set(await labels(page)).size).toBe(1);
  expect((await labels(page))[0]).toMatch(/^Playback · \d{1,2}:\d{2}:\d{2} [AP]M$/);
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Playback, /);
  await expect(page.getByRole('toolbar', { name: 'Controls of all cameras' })).toBeVisible();
  // The rail follows the mode.
  await expect(
    page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Recordings' }),
  ).toHaveAttribute('aria-current', 'page');

  // Opening a tile keeps the time, in Playback.
  await page.getByRole('button', { name: 'Show Gate large' }).click();
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  expect(Math.abs(Number(new URL(page.url()).hash.split('at=')[1]) - at)).toBeLessThan(5000);
  await expect(page.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
  await expect(page.locator('figure[data-device="gate"]')).toHaveAttribute('data-mode', 'playback');

  await page.getByRole('button', { name: 'Back to all cameras' }).click();
  await expect(page).toHaveURL(/#\/live\?at=\d+$/);
  await expect(tiles(page).first()).toHaveAttribute('data-mode', 'playback');

  await page
    .getByRole('region', { name: 'Time' })
    .getByRole('button', { name: 'Back to live' })
    .click();
  await expect(page).toHaveURL(/#\/live$/);
  await expect(page.locator('figure[data-mode="playback"]')).toHaveCount(0);
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Live, /);
});

test('a reload keeps the grid in Playback, and the browser’s Back returns to live', async ({
  page,
}) => {
  await page.goto('./#/live');
  await slider(page).focus();
  await page.keyboard.press('ArrowDown');
  await expect(page).toHaveURL(/#\/live\?at=\d+$/);
  const url = page.url();

  await page.reload();

  await expect(page).toHaveURL(url);
  await expect(tiles(page).first()).toHaveAttribute('data-mode', 'playback');
  await expect(page.getByRole('button', { name: 'Back to live' })).toBeVisible();
  await page.goBack();
  await expect(page).not.toHaveURL(/\?at=/);
});

test('pause and speed are one control for the whole grid', async ({ page }) => {
  await page.goto(`./#/live?at=${Date.now() - 3 * 3_600_000}`);
  const bar = page.getByRole('toolbar', { name: 'Controls of all cameras' });
  await expect(bar).toBeVisible();

  const boxes = () =>
    bar.locator('> *, > * > button, > * > [role="radiogroup"]').evaluateAll((items) =>
      items.map((item) => {
        const { x, y, width, height } = item.getBoundingClientRect();
        return [x, y, width, height].map((value) => Math.round(value * 100) / 100);
      }),
    );
  await fontsReady(page);
  const before = await settledBoxes(boxes);

  await bar.getByRole('button', { name: 'Pause' }).click();
  await expect(bar.getByRole('button', { name: 'Play', exact: true })).toBeVisible();
  await expect(bar.getByText('Paused', { exact: true })).toBeVisible();
  // Pausing moves nothing: the Play button, the badge and the rest are where they were.
  await expectBoxesKept(boxes, before);
  // The word sits in the capsule beside the time, on its line: it was once on a second line of
  // the capsule, half out of it, over its bottom right corner.
  const capsule = await bar.locator('> *').first().boundingBox();
  const time = await bar.locator('time').boundingBox();
  const word = await bar.getByText('Paused', { exact: true }).boundingBox();
  if (!capsule || !time || !word) throw new Error('The capsule, the time or the word has no box.');
  expect(word.y).toBeGreaterThanOrEqual(capsule.y);
  expect(word.y + word.height).toBeLessThanOrEqual(capsule.y + capsule.height);
  expect(word.x).toBeGreaterThanOrEqual(time.x + time.width);
  expect(word.x + word.width).toBeLessThanOrEqual(capsule.x + capsule.width);
  expect(Math.abs(word.y + word.height / 2 - (time.y + time.height / 2))).toBeLessThanOrEqual(2);
  await bar.getByRole('button', { name: 'Play', exact: true }).click();
  await expect(bar.getByRole('button', { name: 'Pause' })).toBeVisible();
  await expectBoxesKept(boxes, before);
  await bar.getByRole('button', { name: 'Pause' }).click();
  await expect(bar.getByText('Paused', { exact: true })).toBeVisible();

  await bar.getByRole('button', { name: /^Playback speed, 1×/ }).focus();
  await page.keyboard.press(']');
  await expect(bar.getByRole('button', { name: /^Playback speed, 2×/ })).toBeVisible();
  // Nothing was added to the address by the clock.
  await expect(page).toHaveURL(/#\/live\?at=\d+$/);
});

test('a camera with no footage at the time says No recording, and the one that has it plays', async ({
  page,
}) => {
  // The mocked box keeps footage of one camera two weeks back: no other camera has any then.
  await page.goto(`./#/live?at=${Date.now() - Math.round(13.5 * 24 * 3_600_000)}`);

  const quiet = page.locator('figure[data-device="gate"]');
  await expect(quiet).toHaveAttribute('data-state', 'noRecording');
  await expect(quiet).toContainText('No recording');
  await expect(quiet).toContainText('Gate');
  const kept = page.locator('figure[data-device="orchard"]');
  await expect(kept).not.toHaveAttribute('data-state', 'noRecording');
  await expect(kept).toContainText(/^.*Playback · /);
});

test('the Recordings item opens the camera last watched, and the grid after none was', async ({
  page,
}) => {
  await page.goto('./#/live/yard');
  await expect(page.getByRole('heading', { level: 2, name: 'Yard' })).toBeVisible();
  await page.getByRole('button', { name: 'Back to all cameras' }).click();

  await page
    .getByRole('navigation', { name: 'Main' })
    .getByRole('link', { name: 'Recordings' })
    .click();

  await expect(page).toHaveURL(/#\/live\/yard\?at=\d+$/);
});
