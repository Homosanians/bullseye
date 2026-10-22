import { expect, test } from './fixtures';

/** The automatic retention: a slider between longer history and higher quality. */

test('the slider is moved by keyboard in steps of five, Home and End, and the estimate follows', async ({
  page,
}) => {
  await page.goto('./#/settings/storage/retention');
  const form = page.getByRole('form', { name: 'Retention' });
  const slider = form.getByRole('slider', { name: 'History or quality' });
  await expect(slider).toHaveValue('30');
  const estimate = form.getByText(/^High quality ≈/);
  const before = await estimate.innerText();

  await slider.focus();
  await page.keyboard.press('ArrowRight');
  await page.keyboard.press('ArrowRight');
  await expect(slider).toHaveValue('40');
  await expect(slider).toHaveAttribute('aria-valuetext', /^40% high quality, about /);
  expect(await estimate.innerText()).not.toBe(before);

  await page.keyboard.press('Home');
  await expect(slider).toHaveValue('10');
  await page.keyboard.press('End');
  await expect(slider).toHaveValue('90');
  await expect(page.getByText('1 unsaved change')).toBeVisible();
});

test('choosing Fixed days takes the slider away and brings the days, and Save keeps the choice', async ({
  page,
}) => {
  await page.goto('./#/settings/storage/retention');
  const form = page.getByRole('form', { name: 'Retention' });
  await expect(form.getByRole('spinbutton', { name: 'Total days' })).toBeDisabled();

  await form.getByText('Fixed days', { exact: true }).click();

  await expect(form.getByRole('slider')).toHaveCount(0);
  await expect(form.getByRole('spinbutton', { name: 'Total days' })).toBeEnabled();
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText('Settings saved')).toBeVisible();
});

for (const width of [375, 1280]) {
  test(`the retention page does not scroll sideways at ${width} px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await page.goto('./#/settings/storage/retention');
    await expect(page.getByRole('slider', { name: 'History or quality' })).toBeVisible();
    await expect(
      page.getByRole('table', { name: 'Recording history of each camera' }),
    ).toBeVisible();

    const { scrollWidth, clientWidth } = await page.evaluate(() => {
      const main = document.querySelector('main');
      return { scrollWidth: main?.scrollWidth ?? 0, clientWidth: main?.clientWidth ?? 0 };
    });

    expect(scrollWidth, 'main scrolls sideways').toBeLessThanOrEqual(clientWidth);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width,
    );
  });
}
