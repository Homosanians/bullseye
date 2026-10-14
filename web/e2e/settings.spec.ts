import { expect, test } from './fixtures';

const DAYS = 'Total days';

test('the total age is changed and saved', async ({ page }) => {
  await page.goto('./#/settings/storage/retention');
  const form = page.getByRole('form', { name: 'Retention' });

  await form.getByRole('spinbutton', { name: DAYS }).fill('14');
  await form.getByRole('button', { name: 'Save' }).click();

  await expect(page.getByText('Settings saved')).toBeVisible();
  await expect(form.getByText('Set here')).toBeVisible();
  await page.reload();
  // The mock keeps its state for one page load only; after a reload the default is back.
  await expect(
    page.getByRole('form', { name: 'Retention' }).getByRole('spinbutton', { name: DAYS }),
  ).toHaveValue('30');
});

test('a refused value is read out at its field and the field has the focus', async ({ page }) => {
  await page.goto('./#/settings/storage/retention');
  const form = page.getByRole('form', { name: 'Retention' });

  await form.getByRole('spinbutton', { name: DAYS }).fill('0');
  await form.getByRole('button', { name: 'Save' }).click();

  const field = form.getByRole('spinbutton', { name: DAYS });
  await expect(field).toBeFocused();
  await expect(field).toHaveAccessibleDescription(/Must be between 1 and 100000 days\./);
});

test('the page is used by keyboard alone, and a reset returns the default', async ({ page }) => {
  await page.goto('./#/settings/storage/retention');
  const form = page.getByRole('form', { name: 'Retention' });

  await form.getByRole('spinbutton', { name: DAYS }).focus();
  await page.keyboard.press('ControlOrMeta+a');
  await page.keyboard.type('7');
  await page.keyboard.press('Enter');
  await expect(page.getByText('Settings saved')).toBeVisible();

  const reset = form.getByRole('button', { name: `Reset “${DAYS}” to the default` });
  await reset.focus();
  await page.keyboard.press('Enter');

  await expect(form.getByRole('spinbutton', { name: DAYS })).toHaveValue('30');
  await expect(form.getByText('Set here')).toHaveCount(0);
});

test('the menu is reached by keyboard and an info tip opens on focus', async ({ page }) => {
  await page.goto('./#/settings/general');
  const menu = page.getByRole('navigation', { name: 'Settings' });
  await menu.getByRole('link', { name: 'Recording' }).focus();
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(/#\/settings\/recording$/);

  const form = page.getByRole('form', { name: 'Recording' });
  const tip = form.getByRole('button', { name: 'More about Pre-roll' });
  await tip.focus();
  await expect(page.getByRole('tooltip', { name: /Kept before an event starts/ })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(page.getByRole('tooltip', { name: /Kept before an event starts/ })).toBeHidden();
});

test('a camera gets its own total age in its side panel, and the panel gives the focus back', async ({
  page,
}) => {
  await page.goto('./#/settings/cameras');
  const row = page.getByRole('table', { name: 'Cameras' }).getByRole('button', { name: 'Yard' });
  await row.click();

  const panel = page.getByRole('dialog', { name: 'Yard' });
  await expect(panel).toBeVisible();
  const form = panel.getByRole('form', { name: 'Yard settings' });
  await expect(form.getByText('Inherits: 30 days')).toBeVisible();
  await form.getByRole('spinbutton', { name: DAYS }).fill('9');
  await panel.getByRole('button', { name: 'Save' }).click();
  await expect(form.getByText('Set for this camera')).toBeVisible();
  // The page behind the panel is inert, so the panel announces the save in a region of its own.
  const status = panel.getByRole('status');
  await expect(status).toHaveText(/^Saved for this camera at /);
  expect(await status.evaluate((element) => element.closest('[inert]') === null)).toBe(true);

  await page.keyboard.press('Escape');
  await expect(panel).toBeHidden();
  await expect(row).toBeFocused();
  await expect(page).toHaveURL(/#\/settings\/cameras$/);
});

test('at phone width the menu is a page of its own and the rows stack', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await page.goto('./#/settings');
  const menu = page.getByRole('navigation', { name: 'Settings' });
  await expect(menu).toBeVisible();
  await expect(page.getByRole('form', { name: 'General' })).toBeHidden();

  await menu.getByRole('link', { name: 'Storage & Retention' }).click();
  await page.getByRole('tab', { name: 'Retention' }).click();
  await expect(menu).toBeHidden();
  const days = page.getByRole('spinbutton', { name: DAYS });
  const label = page.getByText(DAYS, { exact: true });
  const fieldBox = await days.boundingBox();
  const labelBox = await label.boundingBox();
  expect(fieldBox && labelBox && fieldBox.y > labelBox.y + labelBox.height - 1).toBe(true);
  // No sideways scrolling of the page.
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);

  await page.getByRole('link', { name: 'All settings' }).click();
  await expect(menu).toBeVisible();
});

test('the theme switch in the top bar turns the page dark, and the choice is remembered', async ({
  page,
}) => {
  await page.goto('./#/settings/general');
  const background = () => page.evaluate(() => getComputedStyle(document.body).backgroundColor);
  const light = await background();

  await page.getByRole('button', { name: 'Dark theme' }).click();
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  expect(await background()).not.toBe(light);
  await page.reload();
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  await expect(
    page.getByRole('radiogroup', { name: 'Theme' }).getByRole('radio', { name: 'Dark' }),
  ).toBeChecked();
});
