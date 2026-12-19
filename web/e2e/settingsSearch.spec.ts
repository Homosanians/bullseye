import { expect, test } from './fixtures';
import type { Page } from '@playwright/test';

const SPACE = 'Storage & Retention › Storage › Space';

/** The settings content scrolls inside `main`: it must not scroll sideways. */
async function expectNoSidewaysScroll(page: Page) {
  const { scrollWidth, clientWidth } = await page.evaluate(() => {
    const main = document.querySelector('main');
    return { scrollWidth: main?.scrollWidth ?? 0, clientWidth: main?.clientWidth ?? 0 };
  });
  expect(scrollWidth, 'main scrolls sideways').toBeLessThanOrEqual(clientWidth);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
    page.viewportSize()?.width ?? 0,
  );
}

test('Ctrl+K from another area opens the settings search; a control in a result saves', async ({
  page,
}) => {
  await page.goto('./#/devices');
  await expect(page.getByRole('table', { name: 'Devices' })).toBeVisible();

  await page.keyboard.press('ControlOrMeta+k');
  const field = page.getByRole('searchbox', { name: 'Search settings' });
  await expect(field).toBeFocused();
  expect(new URL(page.url()).hash).toBe('#/settings');

  await page.keyboard.type('disk too low');
  const results = page.getByRole('list', { name: 'Settings found' });
  const first = results.getByRole('listitem').first();
  await expect(first.getByRole('link').first()).toHaveText(SPACE);
  await expect(first.locator('[data-search-hit]')).toHaveAttribute(
    'data-setting-path',
    'storage.slow_disk_priority',
  );
  await expect(first.locator('[data-search-hit] mark')).toHaveText(['disk', 'slow']);
  expect(new URL(page.url()).hash).toBe('#/settings?q=disk%20too%20low');

  await first.getByRole('radio', { name: 'Equal' }).check();
  await expect(page.getByRole('button', { name: 'Save' })).toHaveAccessibleDescription(
    '1 unsaved change',
  );
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();
  await expect(first.getByRole('radio', { name: 'Equal' })).toBeChecked();
});

test('Ctrl+K inside the settings focuses the field; arrows and Enter go to the card', async ({
  page,
}) => {
  await page.goto('./#/settings/recording');
  await expect(page.getByRole('form', { name: 'Recording' })).toBeVisible();
  await page.keyboard.press('ControlOrMeta+k');
  const field = page.getByRole('searchbox', { name: 'Search settings' });
  await expect(field).toBeFocused();

  await page.keyboard.type('locked clips');
  await expect(page.getByRole('list', { name: 'Settings found' })).toBeVisible();
  await page.keyboard.press('ArrowDown');
  await expect(page.getByRole('link', { name: SPACE })).toBeFocused();
  await page.keyboard.press('Enter');

  expect(new URL(page.url()).hash).toBe('#/settings/storage/storage');
  await expect(page.getByRole('spinbutton', { name: 'Warn about locked clips at' })).toBeFocused();
  await expect(field).toHaveValue('');
});

test('Ctrl+K works with the Russian layout on, and a query typed in it is read as Latin', async ({
  page,
}) => {
  await page.goto('./#/devices');
  await expect(page.getByRole('table', { name: 'Devices' })).toBeVisible();
  // The K key with the Russian layout gives "л"; its place is still KeyK.
  await page.evaluate(() => {
    window.dispatchEvent(
      new KeyboardEvent('keydown', { key: 'л', code: 'KeyK', ctrlKey: true, bubbles: true }),
    );
  });
  const field = page.getByRole('searchbox', { name: 'Search settings' });
  await expect(field).toBeFocused();
  await page.keyboard.insertText('вшыл');
  await expect(page.getByText('Showing results for: disk')).toBeVisible();
  await expect(
    page.getByRole('list', { name: 'Settings found' }).getByRole('link').first(),
  ).toHaveText(SPACE);
});

test('Escape clears the search and the page comes back', async ({ page }) => {
  await page.goto('./#/settings/recording?q=audio');
  const field = page.getByRole('searchbox', { name: 'Search settings' });
  await expect(page.getByRole('list', { name: 'Settings found', exact: true })).toBeVisible();
  await field.focus();
  await page.keyboard.press('Escape');
  await expect(field).toHaveValue('');
  await expect(page.getByRole('form', { name: 'Recording' })).toBeVisible();
  expect(new URL(page.url()).hash).toBe('#/settings/recording');
});

for (const width of [375, 1280]) {
  test(`the results do not scroll sideways at ${width} px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 812 });
    await page.goto('./#/settings?q=disk');
    const field = page.getByRole('searchbox', { name: 'Search settings' });
    await expect(field).toBeVisible();
    await expect(page.getByRole('list', { name: 'Settings found' })).toBeVisible();
    await expect(page.getByRole('link', { name: SPACE })).toBeVisible();
    await expectNoSidewaysScroll(page);

    // Nothing found, with a long word, does not push the page sideways either.
    await field.fill('supercalifragilisticexpialidociousandmoresupercalifragilistic');
    await expect(page.getByText(/^Try other words/)).toBeVisible();
    await expectNoSidewaysScroll(page);
  });
}
