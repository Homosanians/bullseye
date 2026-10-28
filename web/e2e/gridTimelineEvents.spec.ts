import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The grid's timeline over the mocked box: the Alerts of the grid's cameras
 * as marks, named by camera, with the same picture strip as one camera's timeline; View options
 * turn them off or leave cameras out, for this browser.
 */

const grid = (page: Page) => page.getByRole('region', { name: /time scroller/i }).first();
const marks = (page: Page) => page.getByTestId('event-mark');
const tiles = (page: Page) => page.locator('ul[aria-label="Cameras"] figure[data-device]');

async function openGrid(page: Page) {
  await page.goto('./#/live');
  await expect(tiles(page).first()).toBeVisible();
  await expect(marks(page).first()).toBeVisible();
}

test('the grid timeline marks the cameras’ alerts, and a mark opens its camera at the event', async ({
  page,
}) => {
  await openGrid(page);
  const label = (await marks(page).first().getAttribute('aria-label')) ?? '';
  expect(label).not.toBe('');

  // The strip of pictures opens on the grid too.
  await page.getByRole('button', { name: 'Show event pictures' }).click();
  await expect(page.getByTestId('event-strip')).toBeVisible();
  await expect(page.getByTestId('event-thumb').first()).toBeVisible();

  // A single mark says its camera; its dialog names it and plays it there.
  const single = page.locator('[data-testid="event-mark"]:not([data-count])').first();
  await single.click();
  const dialog = page.getByRole('dialog', { name: 'Camera event' });
  await expect(dialog).toBeVisible();
  await dialog.getByRole('button', { name: 'Play from here' }).click();
  await expect(page).toHaveURL(/#\/live\/[\w-]+\?at=\d+$/);
});

test('view options turn the grid timeline’s marks off, and leave a camera out, for this browser', async ({
  page,
}) => {
  await openGrid(page);
  const before = await marks(page).count();

  await page.getByRole('button', { name: 'View options' }).click();
  const options = page.getByRole('dialog', { name: 'View options' });
  const show = options.getByRole('radiogroup', { name: 'Timeline events' });
  await expect(show.getByRole('radio', { name: 'Alerts' })).toBeChecked();
  await show.getByText('Off', { exact: true }).click();
  await expect(marks(page)).toHaveCount(0);

  await show.getByText('Alerts', { exact: true }).click();
  await expect(marks(page)).toHaveCount(before);
  // Every camera cleared: no marks, and it is kept over a reload.
  await options.getByRole('checkbox', { name: 'All cameras' }).click();
  await expect(marks(page)).toHaveCount(0);
  await page.reload();
  await expect(tiles(page).first()).toBeVisible();
  await expect(grid(page)).toBeVisible();
  await expect(marks(page)).toHaveCount(0);
});
