import { MOCK_ADMIN_PASSWORD, MOCK_ADMIN_USERNAME } from '../src/api/mockConstants';
import { expect, openDevices, test } from './fixtures';

test('signing out and in again through the top bar, by keyboard, returns to the same place', async ({
  page,
}) => {
  await openDevices(page);

  await page.getByRole('button', { name: 'Signed in as Admin' }).click();
  await expect(page.getByRole('menuitem', { name: 'Preferences' })).toBeFocused();
  await page.keyboard.press('Tab');
  await page.keyboard.press('Tab');
  await expect(page.getByRole('menuitem', { name: 'Sign out' })).toBeFocused();
  await page.keyboard.press('Enter');

  const form = page.getByRole('form', { name: 'Sign in' });
  await expect(form.getByLabel('Username')).toBeFocused();
  await expect(page.getByRole('table', { name: 'Devices' })).toHaveCount(0);

  await form.getByLabel('Username').fill(MOCK_ADMIN_USERNAME);
  await page.keyboard.press('Tab');
  await page.keyboard.type(MOCK_ADMIN_PASSWORD);
  await page.keyboard.press('Enter');

  await expect(page.getByRole('table', { name: 'Devices' })).toBeVisible();
  expect(new URL(page.url()).hash).toBe('#/devices');
});

test('a wrong password is announced and takes the focus', async ({ page }) => {
  await openDevices(page);
  await page.getByRole('button', { name: 'Signed in as Admin' }).click();
  await page.getByRole('menuitem', { name: 'Sign out' }).click();

  const form = page.getByRole('form', { name: 'Sign in' });
  await form.getByLabel('Username').fill(MOCK_ADMIN_USERNAME);
  await form.getByLabel('Password').fill('not-the-password');
  await form.getByRole('button', { name: 'Sign in' }).click();

  const alert = form.getByRole('alert');
  await expect(alert).toContainText('The user name or password is wrong');
  await expect(alert).toBeFocused();
  await expect(form.getByLabel('Password')).toHaveValue('');
  await expect(form.getByLabel('Username')).toHaveValue(MOCK_ADMIN_USERNAME);
});

test('the health indicator opens and closes', async ({ page }) => {
  await openDevices(page);

  const button = page.getByRole('button', { name: /System health/ });
  await button.click();
  await expect(page.getByRole('region', { name: 'System health' })).toContainText('used');
  await page.keyboard.press('Escape');
  await expect(page.getByRole('region', { name: 'System health' })).toHaveCount(0);
  await expect(button).toBeFocused();
});
