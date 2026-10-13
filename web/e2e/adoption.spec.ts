import { MOCK_ONVIF_PASSWORD, MOCK_ONVIF_USERNAME } from '../src/api/mock';
import { expect, openDevices, test } from './fixtures';

test('adopts a camera through the modal, after a wrong password', async ({ page }) => {
  const table = await openDevices(page);
  await expect(table.locator('tbody tr')).toHaveCount(10);

  // Find: the cameras discovery reports.
  await page.getByRole('button', { name: 'Add camera' }).click();
  const find = page.getByRole('dialog', { name: 'Add camera' });
  await expect(find.getByRole('list', { name: 'Cameras found' }).getByRole('button')).toHaveText([
    /Barn.*192\.168\.1\.61/,
    /Attic.*192\.168\.1\.62/,
    /Shed.*192\.168\.1\.63/,
  ]);

  // Log in: the credential card.
  await find.getByRole('button', { name: /Barn/ }).click();
  const login = page.getByRole('dialog', { name: 'New camera found' });
  await expect(login).toContainText('Barn');
  await expect(login).toContainText('Bullet 4K at 192.168.1.61');
  await expect(login).toContainText('Enter the ONVIF credential of the camera');
  const proceed = login.getByRole('button', { name: 'Proceed' });
  await expect(login.getByLabel('Username')).toBeFocused();
  await expect(proceed).toBeDisabled();

  await login.getByLabel('Username').fill(MOCK_ONVIF_USERNAME);
  await expect(proceed).toBeDisabled();
  await login.getByLabel('Password', { exact: true }).fill('a-wrong-password');
  await expect(proceed).toBeEnabled();

  // The password is hidden until the switch is pressed.
  await expect(login.getByLabel('Password', { exact: true })).toHaveAttribute('type', 'password');
  await login.getByRole('button', { name: 'Show password' }).click();
  await expect(login.getByLabel('Password', { exact: true })).toHaveAttribute('type', 'text');
  await login.getByRole('button', { name: 'Show password' }).click();

  // A wrong password: the card stays, with the usual causes.
  await proceed.click();
  const alert = login.getByRole('alert');
  await expect(alert).toContainText('The camera refused the login');
  await expect(alert.getByRole('listitem')).toHaveText([
    'ONVIF is switched off on the camera',
    'The camera needs a separate ONVIF user',
    'The camera expects a different authentication mode',
  ]);
  await expect(login.getByLabel('Username')).toHaveValue(MOCK_ONVIF_USERNAME);
  await expect(proceed).toBeEnabled();
  await expect(table.locator('tbody tr')).toHaveCount(10);

  // The right password, submitted with Enter.
  await login.getByLabel('Password', { exact: true }).fill(MOCK_ONVIF_PASSWORD);
  await page.keyboard.press('Enter');

  // Assign roles: the profiles, with the highest resolution as main and the lowest as sub.
  const roles = page.getByRole('dialog', { name: 'Assign streams' });
  await expect(
    roles.getByRole('list', { name: 'Stream profiles' }).getByRole('listitem'),
  ).toHaveText([
    /Main stream.*H\.265, 3840×2160, 20 fps/,
    /Sub stream.*H\.264, 640×360, 15 fps/,
    /Third stream.*H\.264, 1280×720, 20 fps/,
  ]);
  await expect(roles.getByLabel('Main stream')).toHaveValue('profile_1');
  await expect(roles.getByLabel('Sub stream')).toHaveValue('profile_2');
  await roles.getByLabel('Sub stream').selectOption({ label: 'Third stream (1280×720)' });
  await roles.getByRole('button', { name: 'Continue' }).click();

  // Test: a placeholder that shows what was assigned.
  const testStep = page.getByRole('dialog', { name: 'Test streams' });
  await expect(testStep.getByRole('listitem')).toHaveText([
    /Main.*Main stream \(3840×2160\)/,
    /Sub.*Third stream \(1280×720\)/,
  ]);
  await expect(testStep).toContainText('The stream test is not built yet');

  // Back keeps the choice.
  await testStep.getByRole('button', { name: 'Back' }).click();
  await expect(roles.getByLabel('Sub stream')).toHaveValue('profile_3');
  await roles.getByRole('button', { name: 'Continue' }).click();

  await testStep.getByRole('button', { name: 'Start recording' }).click();

  // The camera is a device now.
  await expect(page.getByRole('dialog')).toHaveCount(0);
  const toasts = page.locator('[data-toasts]');
  await expect(toasts).toHaveRole('status');
  await expect(toasts).toContainText('Camera added');
  await expect(toasts).toContainText('Barn');
  await toasts.getByRole('button', { name: 'Dismiss' }).click();
  await expect(toasts).toBeEmpty();
  await expect(table.locator('tbody tr')).toHaveCount(11);
  await expect(table.getByRole('row', { name: /Barn/ }).getByRole('cell')).toHaveText([
    '',
    'Bullet camera',
    'Barn',
    'Online',
    'Bullet 4K',
    '192.168.1.61',
    'Excellent',
    'None',
    'Always',
  ]);

  // And discovery no longer offers it.
  await page.getByRole('button', { name: 'Add camera' }).click();
  await expect(page.getByRole('list', { name: 'Cameras found' }).getByRole('button')).toHaveText([
    /Attic/,
    /Shed/,
  ]);
});

test('the modal is centered over a scrim that covers the top bar and the rail', async ({
  page,
}) => {
  await openDevices(page);
  await page.getByRole('button', { name: 'Add camera' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add camera' });
  await expect(dialog.getByRole('button', { name: /Barn/ })).toBeVisible();

  const viewport = page.viewportSize();
  const scrim = await page.getByTestId('scrim').boundingBox();
  const box = await dialog.boundingBox();
  if (!viewport || !scrim || !box) throw new Error('nothing to measure');

  expect(scrim).toEqual({ x: 0, y: 0, width: viewport.width, height: viewport.height });
  expect(box.x + box.width / 2).toBeCloseTo(viewport.width / 2, 0);
  expect(box.y + box.height / 2).toBeCloseTo(viewport.height / 2, 0);

  // The page under the scrim cannot be reached with the pointer.
  const covered = await page.evaluate(() => {
    const rail = document.querySelector('nav[aria-label="Main"] a');
    const top = document.elementFromPoint(25, 30);
    return !rail?.contains(top) && top?.getAttribute('data-testid') === 'scrim';
  });
  expect(covered).toBe(true);
});

test('the modal closes on Escape, Cancel and the close button, and gives the focus back', async ({
  page,
}) => {
  const table = await openDevices(page);
  const add = page.getByRole('button', { name: 'Add camera' });

  await add.click();
  await expect(page.getByRole('dialog')).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(add).toBeFocused();

  await page.keyboard.press('Enter');
  await page.getByRole('dialog').getByRole('button', { name: /Attic/ }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);

  await add.click();
  await page.getByRole('dialog').getByRole('button', { name: 'Close' }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(table.locator('tbody tr')).toHaveCount(10);
});

test('Tab stays inside the modal, and the page behind it is out of reach', async ({ page }) => {
  await openDevices(page);
  await page.getByRole('button', { name: 'Add camera' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add camera' });
  const barn = dialog.getByRole('button', { name: /Barn/ });
  const cancel = dialog.getByRole('button', { name: 'Cancel' });
  // The list arrives after the dialog opens; the focus goes to its first camera.
  await expect(barn).toBeFocused();

  // Backwards from the first camera: the close button, then around to the last stop.
  await page.keyboard.press('Shift+Tab');
  await expect(dialog.getByRole('button', { name: 'Close' })).toBeFocused();
  await page.keyboard.press('Shift+Tab');
  await expect(cancel).toBeFocused();

  // Forwards from the last stop wraps to the first.
  await page.keyboard.press('Tab');
  await expect(dialog.getByRole('button', { name: 'Close' })).toBeFocused();

  // Close, three cameras, the address field and Cancel: six stops come back around.
  // (Find is disabled while the address is empty.)
  for (let stop = 0; stop < 6; stop++) await page.keyboard.press('Tab');
  await expect(dialog.getByRole('button', { name: 'Close' })).toBeFocused();

  // The page behind is inert and does not scroll.
  expect(
    await page.evaluate(() => ({
      inert: document.getElementById('root')?.inert,
      overflow: getComputedStyle(document.body).overflow,
    })),
  ).toEqual({ inert: true, overflow: 'hidden' });

  await page.keyboard.press('Escape');
  expect(
    await page.evaluate(() => ({
      inert: document.getElementById('root')?.inert,
      overflow: getComputedStyle(document.body).overflow,
    })),
  ).toEqual({ inert: false, overflow: 'visible' });
  await expect(page.getByRole('button', { name: 'Add camera' })).toBeFocused();
});

test('a camera on another subnet is added by its address', async ({ page }) => {
  const table = await openDevices(page);
  await page.getByRole('button', { name: 'Add camera' }).click();
  const find = page.getByRole('dialog', { name: 'Add camera' });
  const address = find.getByLabel('Add by address');
  await expect(find.getByRole('button', { name: /Quay/ })).toHaveCount(0);
  await expect(find.getByRole('button', { name: 'Find' })).toBeDisabled();

  await address.fill('10.0.8.99');
  await find.getByRole('button', { name: 'Find' }).click();
  await expect(find.getByRole('alert')).toContainText('No camera answered at that address');

  await address.fill('10.0.8.15');
  await page.keyboard.press('Enter');

  const login = page.getByRole('dialog', { name: 'New camera found' });
  await expect(login).toContainText('Dome 2K at 10.0.8.15');
  await login.getByLabel('Username').fill(MOCK_ONVIF_USERNAME);
  await login.getByLabel('Password', { exact: true }).fill(MOCK_ONVIF_PASSWORD);
  await login.getByRole('button', { name: 'Proceed' }).click();
  await page
    .getByRole('dialog', { name: 'Assign streams' })
    .getByRole('button', { name: 'Continue' })
    .click();
  await page
    .getByRole('dialog', { name: 'Test streams' })
    .getByRole('button', { name: 'Start recording' })
    .click();

  await expect(table.getByRole('row', { name: /Quay/ }).getByRole('cell').nth(5)).toHaveText(
    '10.0.8.15',
  );
});

test('the camera credential fields do not invite the browser to fill or save a site login', async ({
  page,
}) => {
  await openDevices(page);
  await page.getByRole('button', { name: 'Add camera' }).click();
  await page.getByRole('dialog').getByRole('button', { name: /Barn/ }).click();
  const login = page.getByRole('dialog', { name: 'New camera found' });
  const username = login.getByLabel('Username');
  const password = login.getByLabel('Password', { exact: true });

  await expect(username).toHaveAttribute('name', 'onvif-user');
  await expect(username).toHaveAttribute('autocomplete', 'off');
  await expect(password).toHaveAttribute('name', 'onvif-password');
  await expect(password).toHaveAttribute('autocomplete', 'new-password');

  await login.getByRole('button', { name: 'Show password' }).click();
  await expect(password).toHaveAttribute('type', 'text');
  for (const field of [username, password]) {
    await expect(field).toHaveAttribute('spellcheck', 'false');
    await expect(field).toHaveAttribute('autocapitalize', 'none');
    await expect(field).toHaveAttribute('autocorrect', 'off');
  }
  await expect(password).toHaveAttribute('autocomplete', 'new-password');
});
