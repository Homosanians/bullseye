import { expect, test } from './fixtures';

const DAYS = 'Keep recordings for (days)';

test('the total age is changed and saved', async ({ page }) => {
  await page.goto('./#/settings');
  const form = page.getByRole('form', { name: 'Recording storage' });

  await form.getByRole('spinbutton', { name: DAYS }).fill('14');
  await form.getByRole('button', { name: 'Save' }).click();

  await expect(page.getByText('Settings saved')).toBeVisible();
  await expect(form.getByText('Set for this box')).toBeVisible();
  await page.reload();
  // The mock keeps its state for one page load only; after a reload the default is back.
  await expect(
    page.getByRole('form', { name: 'Recording storage' }).getByRole('spinbutton', { name: DAYS }),
  ).toHaveValue('30');
});

test('a refused value is read out at its field and the field has the focus', async ({ page }) => {
  await page.goto('./#/settings');
  const form = page.getByRole('form', { name: 'Recording storage' });

  await form.getByRole('spinbutton', { name: DAYS }).fill('0');
  await form.getByRole('button', { name: 'Save' }).click();

  await expect(form.getByRole('spinbutton', { name: DAYS })).toBeFocused();
  await expect(form.getByRole('spinbutton', { name: DAYS })).toHaveAccessibleDescription(
    'retention.total_days must be at least 1.',
  );
});

test('the page is used by keyboard alone, and a reset returns the default', async ({ page }) => {
  await page.goto('./#/settings');
  const form = page.getByRole('form', { name: 'Recording storage' });

  await form.getByRole('spinbutton', { name: DAYS }).focus();
  await page.keyboard.press('ControlOrMeta+a');
  await page.keyboard.type('7');
  await page.keyboard.press('Enter');
  await expect(page.getByText('Settings saved')).toBeVisible();

  const reset = form.getByRole('button', { name: `Reset “${DAYS}” to the default` });
  await reset.focus();
  await page.keyboard.press('Enter');

  await expect(form.getByRole('spinbutton', { name: DAYS })).toHaveValue('30');
  await expect(form.getByText('Built-in default')).toHaveCount(2);
});
