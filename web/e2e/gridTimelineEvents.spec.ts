import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The grid's timeline over the mocked box: the Alerts of the grid's cameras
 * as marks, named by camera, with the same picture strip as one camera's timeline; View options
 * turn them off or leave cameras out, for this browser.
 */

const grid = (page: Page) => page.getByRole('region', { name: 'Time' });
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
  await expect(page.getByRole('button', { name: 'Hide event pictures' })).toHaveAttribute(
    'aria-expanded',
    'true',
  );

  // A mark's dialog names each event's camera, and its play opens that camera at the event.
  await marks(page).first().click();
  const dialog = page.getByRole('dialog', { name: /camera events?$/ });
  await expect(dialog).toBeVisible();
  const camera = (await dialog.locator('dd').nth(1).textContent()) ?? '';
  expect(camera).not.toBe('');
  await dialog.getByRole('button', { name: 'Play from here' }).first().click();
  await expect(page).toHaveURL(/#\/live\/[\w-]+\?at=\d+$/);
  await expect(page.getByRole('heading', { level: 2, name: camera })).toBeVisible();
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
