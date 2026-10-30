import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The calendar the time scroller's calendar button opens (Task 82), on the mocked box: a popover
 * below the button on a desktop, a bottom sheet on a phone.
 */

const slider = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' });
const calendarButton = (page: Page) =>
  // In the scroller's head; a phone held upright has it in the top bar.
  page.getByRole('button', { name: /Choose a day$/ });

/** The moment the address says the picture plays from. */
function playingAt(page: Page): number {
  return Number(new URL(page.url()).hash.split('at=')[1]);
}

test('a day picked in the calendar moves the scroller to the start of that day', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Live, /);

  await calendarButton(page).click();
  const dialog = page.getByRole('dialog', { name: 'Choose a day' });
  await expect(dialog).toBeVisible();
  // The popover hangs below the button.
  const button = await calendarButton(page).boundingBox();
  const popover = await dialog.boundingBox();
  expect(popover?.y ?? 0).toBeGreaterThanOrEqual((button?.y ?? 0) + (button?.height ?? 0));
  await expect(dialog.getByRole('button', { name: 'Next month' })).toBeDisabled();
  await expect(dialog.getByRole('button', { name: 'Clear' })).toHaveCount(0);

  await dialog.getByRole('button', { name: 'Previous month' }).click();
  await dialog.locator('button[data-date$="-15"]:not([data-outside])').click();

  await expect(dialog).toHaveCount(0);
  await expect(calendarButton(page)).toBeFocused();
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  const when = await page.evaluate((ms) => {
    const day = new Date(ms);
    return { date: day.getDate(), hours: day.getHours(), minutes: day.getMinutes() };
  }, playingAt(page));
  expect(when).toEqual({ date: 15, hours: 0, minutes: 0 });
});

test('Today plays from the start of today, and Clear goes back to live', async ({ page }) => {
  await page.goto('./#/live/gate');
  await calendarButton(page).click();
  const dialog = page.getByRole('dialog', { name: 'Choose a day' });

  await dialog.getByRole('button', { name: 'Today' }).click();

  await expect(dialog).toHaveCount(0);
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  const sameDay = await page.evaluate((ms) => {
    const day = new Date(ms);
    const now = new Date();
    return day.toDateString() === now.toDateString() && day.getHours() === 0;
  }, playingAt(page));
  expect(sameDay).toBe(true);

  await calendarButton(page).click();
  await expect(
    dialog.locator('button[data-today]').locator('xpath=ancestor::td[1]'),
  ).toHaveAttribute('aria-selected', 'true');
  await dialog.getByRole('button', { name: 'Clear' }).click();

  await expect(dialog).toHaveCount(0);
  await expect(page).toHaveURL(/#\/live\/gate$/);
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Live, /);
});

test('Escape closes the calendar and the focus goes back to the button', async ({ page }) => {
  await page.goto('./#/live/gate');
  await calendarButton(page).click();
  const dialog = page.getByRole('dialog', { name: 'Choose a day' });
  await expect(dialog.locator('button[data-today]')).toBeFocused();

  await page.keyboard.press('ArrowLeft');
  await page.keyboard.press('Escape');

  await expect(dialog).toHaveCount(0);
  await expect(calendarButton(page)).toBeFocused();
  await expect(page).toHaveURL(/#\/live\/gate$/);
});

test.describe('on a phone', () => {
  test.use({ viewport: { width: 390, height: 844 }, hasTouch: true });

  test('the calendar is a bottom sheet with targets of at least 44 pixels', async ({ page }) => {
    await page.goto('./#/live/gate');
    await calendarButton(page).click();

    const sheet = page.getByRole('dialog', { name: 'Choose a day' });
    await expect(page.getByTestId('sheet-scrim')).toBeVisible();
    const box = await sheet.boundingBox();
    // It rises from the bottom edge, across the screen.
    expect((box?.y ?? 0) + (box?.height ?? 0)).toBeGreaterThanOrEqual(844 - 1);
    expect(box?.width ?? 0).toBeGreaterThanOrEqual(390 - 1);
    for (const target of [
      sheet.locator('button[data-today]'),
      sheet.getByRole('button', { name: 'Previous month' }),
      sheet.getByRole('button', { name: 'Today' }),
    ]) {
      const size = await target.boundingBox();
      expect(size?.width ?? 0).toBeGreaterThanOrEqual(44);
      expect(size?.height ?? 0).toBeGreaterThanOrEqual(44);
    }
    const scroll = await page.evaluate(
      () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
    );
    expect(scroll).toBeLessThanOrEqual(0);

    await sheet.getByRole('button', { name: 'Today' }).tap();
    await expect(sheet).toHaveCount(0);
    await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  });
});
