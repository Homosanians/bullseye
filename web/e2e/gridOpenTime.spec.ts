import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The moment watched goes with the viewer between the grid in Playback and one camera large, both
 * ways: a click on a tile's picture or on its name opens the camera at the grid's moment, and
 * Escape or the browser's Back opens the grid at the moment the camera had reached, paused or
 * playing as it was, at the same zoom of the scale.
 */

const slider = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' });
const tiles = (page: Page) => page.locator('ul[aria-label="Cameras"] figure[data-device]');
const gridBar = (page: Page) => page.getByRole('toolbar', { name: 'Controls of all cameras' });
const atOf = (page: Page) => Number(/[?&]at=(\d+)/.exec(page.url())?.[1] ?? Number.NaN);
const spanOf = async (page: Page) => Number(await slider(page).getAttribute('data-span'));

/** The grid in Playback, some minutes back. */
async function gridInPlayback(page: Page): Promise<number> {
  await page.goto('./#/live');
  await expect(tiles(page).first()).toBeVisible();
  await slider(page).focus();
  await page.keyboard.press('PageDown');
  await expect(page).toHaveURL(/#\/live\?at=\d+$/);
  const at = atOf(page);
  expect(Date.now() - at).toBeGreaterThan(5 * 60_000);
  return at;
}

// The mocked box has no files to play, so its bar has no Play or Pause: the pause carried into
// the camera's player is pinned by playbackView.test.tsx.
test('a click on a tile’s picture in the paused grid’s Playback opens the camera at that moment, at the same zoom', async ({
  page,
}) => {
  await gridInPlayback(page);
  await page.getByRole('region', { name: 'Time' }).getByRole('button', { name: 'Zoom in' }).click();
  await expect.poll(() => spanOf(page)).toBe(30 * 60_000);
  await gridBar(page).getByRole('button', { name: 'Pause' }).click();
  await expect(gridBar(page).getByText('Paused', { exact: true })).toBeVisible();
  const at = atOf(page);

  // A mouse click on the middle of the picture, as the viewer does it.
  const box = await page.locator('figure[data-device="gate"]').boundingBox();
  if (!box) throw new Error('The tile has no box.');
  await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);

  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  // The grid was paused: the camera opens at the same moment, not live, not an hour ago.
  expect(Math.abs(atOf(page) - at)).toBeLessThan(2000);
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Playback, /);
  await expect(page.getByRole('toolbar', { name: 'Controls of Gate' })).toBeVisible();
  expect(await spanOf(page)).toBe(30 * 60_000);
});

test('a click on a tile’s name in the grid’s Playback opens the camera at the grid’s moment', async ({
  page,
}) => {
  const at = await gridInPlayback(page);
  await page
    .locator('figure[data-device="gate"]')
    .getByRole('link', { name: 'Gate', exact: true })
    .click();
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  // The clock may have run on a little since the pick: never an hour away.
  expect(Math.abs(atOf(page) - at)).toBeLessThan(60_000);
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Playback, /);
});

test('Escape from the camera goes back to the grid at the moment the camera had reached, not the one it was opened at', async ({
  page,
}) => {
  const opened = await gridInPlayback(page);
  await page.getByRole('button', { name: 'Show Gate large' }).click();
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);

  // Somewhere else in the camera's footage.
  await slider(page).focus();
  await page.keyboard.press('PageDown');
  await expect.poll(() => opened - atOf(page)).toBeGreaterThan(5 * 60_000);
  const reached = atOf(page);

  await page.keyboard.press('Escape');
  await expect(page).toHaveURL(/#\/live\?at=\d+$/);
  // The entry behind still says the moment the grid was left at, until arriving there puts the reached one in its place.
  await expect.poll(() => Math.abs(atOf(page) - reached)).toBeLessThan(2000);
  await expect(tiles(page).first()).toHaveAttribute('data-mode', 'playback');
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Playback, /);
});

test('the browser’s Back from the camera goes to the grid at the moment the camera had reached', async ({
  page,
}) => {
  const opened = await gridInPlayback(page);
  await page.getByRole('button', { name: 'Show Gate large' }).click();
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  await slider(page).focus();
  await page.keyboard.press('PageDown');
  await expect.poll(() => opened - atOf(page)).toBeGreaterThan(5 * 60_000);
  const reached = atOf(page);

  await page.goBack();
  await expect(page).toHaveURL(/#\/live\?at=\d+$/);
  await expect.poll(() => Math.abs(atOf(page) - reached)).toBeLessThan(2000);
  await expect(tiles(page).first()).toHaveAttribute('data-mode', 'playback');
});
