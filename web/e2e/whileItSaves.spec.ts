import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * A dialog that closes once its save is answered takes nothing meanwhile. A browser takes the focus from
 * a field that is switched off: the dialog holds it, and the field has it again after a refusal.
 */

const hold = (page: Page, on: boolean) =>
  page.evaluate((value) => {
    (window as unknown as { __holdSaves: (hold: boolean) => void }).__holdSaves(value);
  }, on);
const away = (page: Page, on: boolean) =>
  page.evaluate((value) => {
    (window as unknown as { __mockDown: (down: boolean) => void }).__mockDown(value);
  }, on);

const dialog = (page: Page) => page.getByRole('dialog', { name: 'New case' });
const title = (page: Page) => dialog(page).getByRole('textbox', { name: 'Title' });

/** A new case, sent with Enter and not answered yet. */
async function sendCase(page: Page) {
  await page.goto('./#/cases');
  await page.getByRole('button', { name: 'New case' }).first().click();
  await title(page).fill('Broken gate');
  await hold(page, true);
  await title(page).press('Enter');
  await expect(title(page)).toBeDisabled();
}

test('a field has the focus again after a refusal, and what was typed since went nowhere', async ({
  page,
}) => {
  await sendCase(page);
  await expect(dialog(page)).toBeFocused();
  await page.keyboard.type(' at night');

  await away(page, true);
  await hold(page, false);
  await expect(title(page)).toBeEnabled();
  await expect(title(page)).toBeFocused();
  await expect(title(page)).toHaveValue('Broken gate');
  await away(page, false);
  await page.keyboard.type(' at night');
  await expect(title(page)).toHaveValue('Broken gate at night');
});

test('Tab goes on to Cancel while it saves, and Escape closes the dialog', async ({ page }) => {
  await sendCase(page);
  const cancel = dialog(page).getByRole('button', { name: 'Cancel' });
  for (let presses = 0; presses < 3; presses += 1) {
    if (await cancel.evaluate((button) => button === document.activeElement)) break;
    await page.keyboard.press('Tab');
  }
  await expect(cancel).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(dialog(page)).toHaveCount(0);
  await hold(page, false);
});

test('a second Enter while it saves does not press Cancel', async ({ page }) => {
  await sendCase(page);
  await page.keyboard.press('Enter');
  await expect(dialog(page)).toBeVisible();
  await expect(dialog(page)).toBeFocused();
  await hold(page, false);
  await expect(page).toHaveURL(/#\/cases\/.+/);
});

test('my own password, closed before the answer, says on the page what became of it', async ({
  page,
}) => {
  await page.goto('./#/cases');
  await page.getByRole('button', { name: /^Signed in as/ }).click();
  await page.getByRole('menuitem', { name: 'Change password' }).click();
  const form = page.getByRole('dialog', { name: 'Change password' });
  await form.getByLabel('Current password').fill('not-the-password-1');
  await form.getByLabel('New password', { exact: true }).fill('a-new-password-1');
  await form.getByLabel('New password again').fill('a-new-password-1');
  await hold(page, true);
  const send = form.getByRole('button', { name: 'Change password' });
  await send.focus();
  await page.keyboard.press('Enter');
  await expect(send).toHaveAttribute('aria-busy', 'true');
  // A second Enter does nothing: the busy button keeps the focus.
  await page.keyboard.press('Enter');
  await expect(send).toBeFocused();
  await form.getByRole('button', { name: 'Cancel' }).click();
  await expect(form).toHaveCount(0);

  await hold(page, false);
  await expect(page.getByText('Your password was not changed')).toBeInViewport();
  await expect(page.getByText('The current password is wrong.')).toBeInViewport();
  await page.getByRole('button', { name: 'Dismiss' }).click();
  await expect(page.getByText('Your password was not changed')).toHaveCount(0);
});
