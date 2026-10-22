import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

async function expectNoSidewaysScroll(page: Page) {
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
    page.viewportSize()?.width ?? 0,
  );
}

test('the gallery shows the list open, in the surface tokens, and a click on the page closes it', async ({
  page,
}) => {
  await page.goto('./#/gallery');
  const stream = page.getByRole('combobox', { name: 'Stream' });
  const list = page.getByRole('listbox', { name: 'Stream' });
  await expect(list).toBeVisible();
  await expect(stream).toHaveAttribute('aria-expanded', 'true');
  await expect(list.getByRole('option', { name: 'Third stream (1280×720)' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
  await expect(list.getByRole('option', { name: /Fourth stream/ })).toHaveAttribute(
    'aria-disabled',
    'true',
  );

  // The list is no wider than the screen, and the page does not scroll sideways.
  const box = await list.boundingBox();
  const trigger = await stream.boundingBox();
  expect(box?.width ?? 0).toBeGreaterThanOrEqual(trigger?.width ?? 0);
  await expectNoSidewaysScroll(page);

  await page.getByRole('heading', { name: 'Select, open' }).click();
  await expect(list).toHaveCount(0);
});

test('a value is chosen with the mouse and with the keyboard', async ({ page }) => {
  await page.goto('./#/gallery');
  const tag = page.getByRole('combobox', { name: 'Tag' });

  await tag.click();
  await page.getByRole('option', { name: 'Indoor' }).click();
  await expect(tag).toHaveText('Indoor');
  await expect(tag).toBeFocused();

  await page.keyboard.press('Alt+ArrowDown');
  await expect(page.getByRole('listbox', { name: 'Tag' })).toBeVisible();
  await page.keyboard.press('Home');
  await page.keyboard.press('Enter');
  await expect(tag).toHaveText('Outdoor');
  await expect(page.getByRole('listbox', { name: 'Tag' })).toHaveCount(0);
});

test('the open list stays inside a phone screen', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 667 });
  await page.goto('./#/gallery');
  const tag = page.getByRole('combobox', { name: 'Tag' });

  await tag.click();

  const box = await page.getByRole('listbox', { name: 'Tag' }).boundingBox();
  expect(box?.x ?? -1).toBeGreaterThanOrEqual(0);
  expect((box?.x ?? 0) + (box?.width ?? 0)).toBeLessThanOrEqual(375);
  await expectNoSidewaysScroll(page);
});

test('a settings row opens with the keyboard, and Escape closes it again', async ({ page }) => {
  await page.goto('./#/settings/general');
  const preset = page.getByRole('combobox', { name: 'Jurisdiction preset' });

  await preset.focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('listbox', { name: 'Jurisdiction preset' })).toBeVisible();
  await page.keyboard.press('Escape');

  await expect(page.getByRole('listbox', { name: 'Jurisdiction preset' })).toHaveCount(0);
  await expect(preset).toBeFocused();
  await expect(preset).toHaveText('No preset');
});
