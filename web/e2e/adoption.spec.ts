import { MOCK_ONVIF_PASSWORD, MOCK_ONVIF_USERNAME } from '../src/api/mockConstants';
import type { Page } from '@playwright/test';
import { expect, openDevices, test } from './fixtures';

test('adopts a camera through the modal, after a wrong password', async ({ page }) => {
  const table = await openDevices(page);
  await expect(table.locator('tbody tr')).toHaveCount(10);

  // Find: the cameras discovery reports.
  await page.getByRole('button', { name: 'Add camera' }).click();
  const find = page.getByRole('dialog', { name: 'Add camera' });
  await expect(find.getByRole('list', { name: 'Cameras found' }).getByRole('button')).toHaveText([
    /Barn.*192\.0\.2\.61/,
    /Attic.*192\.0\.2\.62/,
    /Shed.*192\.0\.2\.63/,
  ]);

  // Log in: the credential card.
  await find.getByRole('button', { name: /Barn/ }).click();
  const login = page.getByRole('dialog', { name: 'New camera found' });
  await expect(login).toContainText('Barn');
  await expect(login).toContainText('Bullet 4K at 192.0.2.61');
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
  // The password is not kept: the field is empty, says so, and has the focus although the
  // button was clicked with the mouse.
  await expect(login.getByLabel('Password', { exact: true })).toHaveValue('');
  await expect(login.getByLabel('Password', { exact: true })).toBeFocused();
  await expect(login).toContainText('The password is not kept. Type it again.');
  await expect(proceed).toBeDisabled();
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
  await expect(roles.getByLabel('Main stream')).toHaveAttribute('value', 'profile_1');
  await expect(roles.getByLabel('Sub stream')).toHaveAttribute('value', 'profile_2');
  await roles.getByRole('combobox', { name: 'Sub stream' }).click();
  await roles.getByRole('option', { name: 'Third stream (1280×720)' }).click();
  await roles.getByRole('button', { name: 'Continue' }).click();

  // Tune: the camera's stream settings, left as they are.
  const tune = page.getByRole('dialog', { name: 'Tune streams' });
  await tune.getByRole('button', { name: 'Skip' }).click();

  // Test: both streams are measured, with the storage they will take.
  const testStep = page.getByRole('dialog', { name: 'Test streams' });
  const measured = testStep.getByRole('table', { name: 'Measured streams' });
  await expect(measured.getByRole('row')).toHaveCount(3);
  await expect(measured.getByRole('row').nth(1)).toHaveText(
    /Main.*H\.265, 3840×2160, 20 fps.*Keyframe every 2 s.*6\.0 Mbit\/s/,
  );
  await expect(measured.getByRole('row').nth(2)).toHaveText(
    /Sub.*H\.264, 1280×720, 20 fps.*Keyframe every 2 s.*0\.5 Mbit\/s/,
  );
  await expect(testStep).toContainText('About 70 GB a day for both streams, 2.1 TB for 30 days.');
  await expect(testStep.getByRole('figure')).toBeVisible();
  await expect(testStep.getByRole('button', { name: 'Start recording' })).toBeEnabled();

  // Back keeps the choice, and the test runs again when the step is opened again.
  await testStep.getByRole('button', { name: 'Back' }).click();
  await expect(roles.getByLabel('Sub stream')).toHaveAttribute('value', 'profile_3');
  // The keyboard works the list, and the dialog stays open on the Escape that closes it.
  await roles.getByRole('combobox', { name: 'Sub stream' }).focus();
  await page.keyboard.press('Enter');
  await page.keyboard.press('ArrowUp');
  await page.keyboard.press('Escape');
  await expect(roles.getByLabel('Sub stream')).toHaveAttribute('value', 'profile_3');
  await expect(roles).toBeVisible();
  await page.keyboard.press('Enter');
  await page.keyboard.press('ArrowUp');
  await page.keyboard.press('Enter');
  await expect(roles.getByLabel('Sub stream')).toHaveAttribute('value', 'profile_2');
  await page.keyboard.press('Space');
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');
  await expect(roles.getByLabel('Sub stream')).toHaveAttribute('value', 'profile_3');
  await roles.getByRole('button', { name: 'Continue' }).click();
  await tune.getByRole('button', { name: 'Skip' }).click();
  await expect(measured.getByRole('row')).toHaveCount(3);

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
    'Camera',
    'Barn',
    'Connecting',
    'Bullet 4K',
    '192.0.2.61',
    '–',
    'Always',
    '8MP',
  ]);

  // A camera just added is connecting, in blue; it becomes online (green) when it receives.
  const barn = table.getByRole('row', { name: /Barn/ });
  await expect(barn.locator('[data-tone="info"]')).toHaveCount(1);
  // The words take the text colours of their tones, which keep AA contrast (README rule 12).
  const textColour = (token: string) =>
    page.evaluate((name) => {
      const probe = document.createElement('span');
      probe.style.color = `var(${name})`;
      document.body.append(probe);
      const color = getComputedStyle(probe).color;
      probe.remove();
      return color;
    }, token);
  await expect(barn.getByText('Connecting')).toHaveCSS(
    'color',
    await textColour('--color-text-accent'),
  );
  await expect(barn.getByText('Online')).toHaveCSS(
    'color',
    await textColour('--color-text-success'),
    {
      timeout: 20_000,
    },
  );
  await expect(barn.locator('[data-tone="success"]')).toHaveCount(1);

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

  // Backwards from the first camera: its tick, "Select all", the close button, then around to the last stop.
  await page.keyboard.press('Shift+Tab');
  await expect(dialog.getByRole('checkbox', { name: 'Select Barn' })).toBeFocused();
  await page.keyboard.press('Shift+Tab');
  await expect(dialog.getByRole('checkbox', { name: 'Select all' })).toBeFocused();
  await page.keyboard.press('Shift+Tab');
  await expect(dialog.getByRole('button', { name: 'Close' })).toBeFocused();
  await page.keyboard.press('Shift+Tab');
  await expect(cancel).toBeFocused();

  // Forwards from the last stop wraps to the first.
  await page.keyboard.press('Tab');
  await expect(dialog.getByRole('button', { name: 'Close' })).toBeFocused();

  // Close, "Select all", three cameras with their ticks, the address tip and the address and port
  // fields, "Scan my network", "Add without ONVIF" and Cancel: fourteen stops come back around.
  // (Find is disabled while the address is empty.)
  for (let stop = 0; stop < 14; stop++) await page.keyboard.press('Tab');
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

  await address.fill('198.51.100.99');
  await find.getByRole('button', { name: 'Find' }).click();
  await expect(find.getByRole('alert')).toContainText('No camera answered at that address');

  await address.fill('198.51.100.15');
  await page.keyboard.press('Enter');

  const login = page.getByRole('dialog', { name: 'New camera found' });
  await expect(login).toContainText('Dome 2K at 198.51.100.15');
  await login.getByLabel('Username').fill(MOCK_ONVIF_USERNAME);
  await login.getByLabel('Password', { exact: true }).fill(MOCK_ONVIF_PASSWORD);
  await login.getByRole('button', { name: 'Proceed' }).click();
  await page
    .getByRole('dialog', { name: 'Assign streams' })
    .getByRole('button', { name: 'Continue' })
    .click();
  await page
    .getByRole('dialog', { name: 'Tune streams' })
    .getByRole('button', { name: 'Skip' })
    .click();
  await page
    .getByRole('dialog', { name: 'Test streams' })
    .getByRole('button', { name: 'Start recording' })
    .click();

  await expect(table.getByRole('row', { name: /Quay/ }).getByRole('cell').nth(5)).toHaveText(
    '198.51.100.15',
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

test('a camera without ONVIF is added by its stream address and tested before it records', async ({
  page,
}) => {
  const table = await openDevices(page);
  await page.getByRole('button', { name: 'Add camera' }).click();
  await page
    .getByRole('dialog', { name: 'Add camera' })
    .getByRole('button', { name: 'Add without ONVIF' })
    .click();

  const manual = page.getByRole('dialog', { name: 'Add by stream address' });
  const address = manual.getByLabel('Main stream address');
  await manual.getByLabel('Name', { exact: true }).fill('Old cam');
  await address.fill('rtsp://192.0.2.80/live;password=pw/main');
  await manual.getByRole('button', { name: 'Continue' }).click();
  await expect(manual).toContainText('with no login in its path');
  await expect(address).toBeFocused();
  await expect(address).toHaveAttribute('aria-invalid', 'true');

  await address.fill('rtsp://192.0.2.80/main');
  await manual.getByLabel('Camera password (optional)').fill('made-up-password');
  await manual.getByRole('button', { name: 'Continue' }).click();

  // One stream: no roles to assign, straight to the test.
  const testStep = page.getByRole('dialog', { name: 'Test streams' });
  const measured = testStep.getByRole('table', { name: 'Measured streams' });
  await expect(measured.getByRole('row')).toHaveCount(2);
  await expect(testStep).toContainText('a day for the stream');
  await expect(testStep).not.toContainText('made-up-password');
  await testStep.getByRole('button', { name: 'Start recording' }).click();

  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(
    table
      .getByRole('row', { name: /Old cam/ })
      .getByRole('cell')
      .nth(5),
  ).toHaveText('192.0.2.80');
});

async function startManual(page: Page, main: string, sub: string) {
  await openDevices(page);
  await page.getByRole('button', { name: 'Add camera' }).click();
  await page
    .getByRole('dialog', { name: 'Add camera' })
    .getByRole('button', { name: 'Add without ONVIF' })
    .click();
  const manual = page.getByRole('dialog', { name: 'Add by stream address' });
  await manual.getByLabel('Name', { exact: true }).fill('Old cam');
  await manual.getByLabel('Main stream address').fill(main);
  await manual.getByLabel('Sub stream address (optional)').fill(sub);
  await manual.getByRole('button', { name: 'Continue' }).click();
  await page
    .getByRole('dialog', { name: 'Assign streams' })
    .getByRole('button', { name: 'Continue' })
    .click();
  return page.getByRole('dialog', { name: 'Test streams' });
}

test('a stream that does not connect keeps recording from starting, and the form is one Back away', async ({
  page,
}) => {
  // 192.0.2.99 is the mock's camera that refuses the login for its sub stream.
  const testStep = await startManual(page, 'rtsp://192.0.2.80/main', 'rtsp://192.0.2.99/sub');

  // The test runs on the mock at once, but a loaded machine can be slow to render and focus it.
  const alert = testStep.getByRole('alert');
  await expect(alert).toContainText('Sub: The camera refused the login for this stream.', {
    timeout: 20_000,
  });
  await expect(alert).toBeFocused({ timeout: 20_000 });
  await expect(testStep.getByRole('button', { name: 'Start recording' })).toBeDisabled();
  await expect(testStep.getByRole('figure')).toHaveCount(0);

  await testStep.getByRole('button', { name: 'Test again' }).click();
  await expect(alert).toContainText('Sub: The camera refused the login for this stream.');

  await testStep.getByRole('button', { name: 'Back' }).click();
  await page
    .getByRole('dialog', { name: 'Assign streams' })
    .getByRole('button', { name: 'Back' })
    .click();
  const manual = page.getByRole('dialog', { name: 'Add by stream address' });
  await expect(manual.getByLabel('Sub stream address (optional)')).toHaveValue(
    'rtsp://192.0.2.99/sub',
  );

  // Fixed, the camera is tested again and recording can start.
  await manual.getByLabel('Sub stream address (optional)').fill('rtsp://192.0.2.80/sub');
  await manual.getByRole('button', { name: 'Continue' }).click();
  await page
    .getByRole('dialog', { name: 'Assign streams' })
    .getByRole('button', { name: 'Continue' })
    .click();
  const again = page.getByRole('dialog', { name: 'Test streams' });
  await expect(again.getByRole('button', { name: 'Start recording' })).toBeEnabled();
});

test('a slow keyframe interval is explained under the measured streams', async ({ page }) => {
  // 192.0.2.98 is the mock's camera with a keyframe every 6 s.
  const testStep = await startManual(page, 'rtsp://192.0.2.98/main', 'rtsp://192.0.2.98/sub');

  await expect(testStep.getByRole('table', { name: 'Measured streams' })).toContainText(
    'Keyframe every 6 s',
  );
  await expect(testStep).toContainText(
    'A keyframe every few seconds makes a tile start more slowly',
  );
  await expect(testStep.getByRole('button', { name: 'Start recording' })).toBeEnabled();
});

test('a test that did not pass with every stream connected says so', async ({ page }) => {
  // 192.0.2.97 is the mock's camera that delivers no keyframe in time.
  const testStep = await startManual(page, 'rtsp://192.0.2.97/main', 'rtsp://192.0.2.97/sub');

  await expect(testStep.getByRole('alert')).toContainText('The test did not pass');
  await expect(testStep.getByRole('button', { name: 'Start recording' })).toBeDisabled();
});

test('adopts two found cameras with one login and both appear in the table', async ({ page }) => {
  const table = await openDevices(page);
  await expect(table.locator('tbody tr')).toHaveCount(10);

  await page.getByRole('button', { name: 'Add camera' }).click();
  const find = page.getByRole('dialog', { name: 'Add camera' });
  const found = find.getByRole('list', { name: 'Cameras found' });
  await expect(found.getByRole('button')).toHaveCount(3);

  await found.getByRole('checkbox', { name: 'Select Barn' }).check();
  await found.getByRole('checkbox', { name: 'Select Attic' }).check();
  await find.getByRole('button', { name: 'Adopt 2 cameras' }).click();

  const login = page.getByRole('dialog', { name: 'Adopt 2 cameras' });
  await login.getByLabel('Username').fill(MOCK_ONVIF_USERNAME);
  await login.getByLabel('Password', { exact: true }).fill(MOCK_ONVIF_PASSWORD);
  await login.getByRole('button', { name: 'Adopt', exact: true }).click();

  const batch = page.getByRole('dialog', { name: 'Adopting cameras' });
  await expect(batch).toContainText('2 of 2 adopted');
  await batch.getByRole('button', { name: 'Done' }).click();

  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(table.locator('tbody tr')).toHaveCount(12);
  await expect(table.getByRole('button', { name: 'Barn' })).toBeVisible();
  await expect(table.getByRole('button', { name: 'Attic' })).toBeVisible();
});
