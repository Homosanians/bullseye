import { DEVICES_CAMERA_DOCK_MIN_PX } from '../src/breakpoints';
import { expect, openDevices, test } from './fixtures';

/*
 * An alert is another source than a camera's state. The demo box has one camera, Workshop, that
 * health names (its login cannot be opened); the dashboard counts it as "1 With warnings". The
 * Devices screen shows which camera that is, and the count leads to exactly that camera.
 */

test('the camera health names has an alert badge after its name, with the alert in words', async ({
  page,
}) => {
  const table = await openDevices(page);

  const workshop = table.getByRole('row', { name: /Workshop/ });
  const badge = workshop.getByRole('button', { name: 'Warning on Workshop' });
  await expect(badge).toBeVisible();
  await expect(badge).toHaveText('Warning');
  // The state is still the connection; the dot is not turned into a warning.
  await expect(workshop.locator('[data-tone]')).toHaveAttribute('data-tone', 'neutral');
  // No other camera has one.
  await expect(table.getByRole('button', { name: /^Warning on / })).toHaveCount(1);

  // The keyboard reaches it and opens the tip, which lists the alert in the top bar's words.
  await badge.focus();
  const tip = page.getByRole('tooltip').filter({ hasText: 'A camera needs its login' });
  await expect(tip).toBeVisible();
  await expect(badge).toHaveAccessibleDescription('A camera needs its login');
  await page.keyboard.press('Escape');
  await expect(tip).toBeHidden();

  // The row's button is still the name, apart from the badge.
  await expect(workshop.locator('button[data-row-select]')).toHaveText('Workshop');
});

test('the dashboard count leads to the list of the cameras with alerts, which is that camera', async ({
  page,
}) => {
  await page.goto('./');
  const cards = page.getByRole('complementary', { name: 'System status' });
  await cards.getByRole('link', { name: '1 With warnings' }).click();

  await expect(page).toHaveURL(/#\/devices\?alerts=with$/);
  const table = page.getByRole('table', { name: 'Devices' });
  await expect(table.locator('tbody tr')).toHaveCount(1);
  await expect(table.getByRole('row', { name: /Workshop/ })).toBeVisible();
  const filter = page.getByRole('region', { name: 'Device filters' });
  await expect(filter.getByRole('checkbox', { name: 'With warnings (1)' })).toBeChecked();

  // Unchecking it is the whole list again, and the address forgets it.
  await filter.getByRole('checkbox', { name: 'With warnings (1)' }).uncheck();
  await expect(table.locator('tbody tr')).toHaveCount(10);
  await expect(page).toHaveURL(/#\/devices$/);
});

test('at the narrowest window with the panel beside the list the badge is the glyph alone and the name stays readable', async ({
  page,
}) => {
  await page.setViewportSize({ width: DEVICES_CAMERA_DOCK_MIN_PX, height: 800 });
  const table = await openDevices(page);
  await table
    .getByRole('row', { name: /Workshop/ })
    .getByRole('cell', { name: 'Dome 2K' })
    .click();
  await expect(page.getByRole('complementary', { name: 'Workshop' })).toBeVisible();

  const row = table.getByRole('row', { name: /Workshop/ });
  const badge = row.getByRole('button', { name: 'Warning on Workshop' });
  await expect(badge).toBeVisible();
  // The words are in the name, not on the screen.
  await expect(badge).toHaveText('');
  // The name is whole: it is not cut to an ellipsis.
  const name = row.locator('button[data-row-select]');
  await expect(name).toHaveText('Workshop');
  const cut = await name.evaluate((button) => {
    const text = button.firstElementChild;
    return text ? text.scrollWidth > text.clientWidth : true;
  });
  expect(cut, 'the name is cut').toBe(false);
  // The table does not scroll in its box.
  expect(
    await table.evaluate((element) => {
      const box = element.parentElement;
      return (box?.scrollWidth ?? 0) <= (box?.clientWidth ?? 0);
    }),
  ).toBe(true);
});
