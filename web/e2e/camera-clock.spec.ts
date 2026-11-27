import type { Page } from '@playwright/test';
import { fontsReady, settledBox } from './boxes';
import { expect, test } from './fixtures';

async function noSidewaysScroll(page: Page) {
  const { scrollWidth, clientWidth } = await page.evaluate(() => {
    const main = document.querySelector('main');
    return { scrollWidth: main?.scrollWidth ?? 0, clientWidth: main?.clientWidth ?? 0 };
  });
  expect(scrollWidth, 'main scrolls sideways').toBeLessThanOrEqual(clientWidth);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
    page.viewportSize()?.width ?? 0,
  );
}

test('the date format is set on the Time page, and a camera shows its offset and is synced', async ({
  page,
}) => {
  await page.goto('./#/settings/time');
  const form = page.getByRole('form', { name: 'Time' });
  // The demo box shows times the way the browser does, and the page says the same.
  const zone = await page.evaluate(() => Intl.DateTimeFormat().resolvedOptions().timeZone);
  await expect(form.getByRole('button', { name: /^Time zone/ })).toContainText(zone);
  await expect(form.getByRole('radio', { name: '12-hour' })).toBeChecked();
  await expect(form.getByRole('radio', { name: 'Month, day, year' })).toBeChecked();

  await form.getByText('Year, month, day', { exact: true }).click();
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();

  await page.evaluate(() => {
    window.location.hash = '#/devices';
  });
  await page.getByRole('button', { name: 'Yard' }).click();
  const panel = page.getByRole('complementary', { name: 'Yard' });
  const clock = panel.getByRole('region', { name: 'Clock' });
  await expect(clock.getByText('12.4 s ahead of the server')).toBeVisible();
  await expect(clock.getByText(/This camera.s clock is 12 seconds off/)).toBeVisible();
  // The measure time follows the new date format.
  await expect(clock.getByText(/\d{4}-\d\d-\d\d, /)).toBeVisible();

  await clock.getByRole('button', { name: 'Sync now' }).click();
  await expect(clock.getByText('In sync (+0.0 s)')).toBeVisible();
  await expect(clock.getByText(/clock is 12 seconds off/)).toHaveCount(0);
});

test.describe('on a phone', () => {
  test.use({ viewport: { width: 375, height: 812 }, hasTouch: true, isMobile: true });

  test('the Time page and the camera clock fit a phone without scrolling sideways', async ({
    page,
  }) => {
    await page.goto('./#/settings/time');
    const form = page.getByRole('form', { name: 'Time' });
    await expect(form.getByRole('button', { name: /^Time zone/ })).toBeVisible();
    await fontsReady(page);
    await noSidewaysScroll(page);
    // A control is 44 px on touch; a tick's row is a list row, 36 px, the whole row the target
    // (layout.md). On a phone the clock's choice is a "label … value ›" row whose
    // sheet holds the radios (settings.md, setting rows by kind).
    expect(
      (await settledBox(form.getByRole('button', { name: /^Time zone/ }))).height,
    ).toBeGreaterThanOrEqual(43);
    const keep = form.getByRole('button', { name: /^Keep cameras on time / });
    expect((await settledBox(keep)).height).toBeGreaterThanOrEqual(43);
    await keep.click();
    const sheet = page.getByRole('dialog', { name: 'Keep cameras on time' });
    const tick = sheet.locator('label', { hasText: /^Sync from the server$/ });
    expect((await settledBox(tick)).height).toBeGreaterThanOrEqual(35);
    await sheet.getByRole('button', { name: 'Done' }).click();
    await expect(sheet).toHaveCount(0);
    await form.getByRole('button', { name: /^Time zone/ }).click();
    const dialog = page.getByRole('dialog', { name: 'Time zone' });
    await expect(dialog).toBeVisible();
    await dialog.getByRole('searchbox', { name: 'Search time zones' }).fill('berlin');
    const option = dialog.getByRole('button', { name: /Berlin/ });
    await expect(option).toBeVisible();
    expect((await settledBox(option)).height).toBeGreaterThanOrEqual(43);
    await page.keyboard.press('Escape');

    await page.goto('./#/devices');
    await page.getByRole('button', { name: 'Yard' }).click();
    await expect(page.getByRole('region', { name: 'Clock' })).toBeVisible();
    const sync = page.getByRole('button', { name: 'Sync now' });
    expect((await settledBox(sync)).height).toBeGreaterThanOrEqual(43);
    await noSidewaysScroll(page);
  });
});
