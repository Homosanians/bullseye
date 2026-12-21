import { MOCK_ONVIF_PASSWORD, MOCK_ONVIF_USERNAME } from '../src/api/mockConstants';
import { expect, openDevices, test } from './fixtures';

/*
 * A Dahua-shaped camera (ONVIF over HTTPS on 443, one H.265 main profile named as Dahua names
 * it) is added through the wizard, and a camera that lists nothing the box can record says why.
 */

test('adds a Dahua-shaped HTTPS camera by its address: certificate, login, its one H.265 stream, test, recording', async ({
  page,
}) => {
  const table = await openDevices(page);
  const before = await table.locator('tbody tr').count();

  await page.getByRole('button', { name: 'Add camera' }).click();
  const find = page.getByRole('dialog', { name: 'Add camera' });
  await find.getByLabel('Add by address').fill('203.0.113.10');
  await find.getByRole('button', { name: 'Find' }).click();

  const trust = page.getByRole('dialog', { name: "Check the camera's certificate" });
  await trust.getByRole('button', { name: 'Trust this certificate' }).click();

  const login = page.getByRole('dialog', { name: 'New camera found' });
  await expect(login).toContainText('203.0.113.10');
  await login.getByLabel('Username').fill(MOCK_ONVIF_USERNAME);
  await login.getByLabel('Password', { exact: true }).fill(MOCK_ONVIF_PASSWORD);
  await login.getByRole('button', { name: 'Proceed' }).click();

  const roles = page.getByRole('dialog', { name: 'Assign streams' });
  await expect(
    roles.getByRole('list', { name: 'Stream profiles' }).getByRole('listitem'),
  ).toHaveText([/MediaProfile_Channel1_MainStream.*H\.265, 1280×720, 25 fps/]);
  await roles.getByRole('button', { name: 'Continue' }).click();
  await page
    .getByRole('dialog', { name: 'Tune streams' })
    .getByRole('button', { name: 'Skip' })
    .click();

  const testStep = page.getByRole('dialog', { name: 'Test streams' });
  await expect(testStep.getByRole('table', { name: 'Measured streams' })).toContainText('H.265');
  await testStep.getByRole('button', { name: 'Start recording' }).click();

  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(page.locator('[data-toasts]')).toContainText('Dahua');
  await expect(table.locator('tbody tr')).toHaveCount(before + 1);
});

test('a camera with a snapshot profile only says that its video format is the reason', async ({
  page,
}) => {
  await openDevices(page);
  await page.getByRole('button', { name: 'Add camera' }).click();
  const find = page.getByRole('dialog', { name: 'Add camera' });
  await find.getByLabel('Add by address').fill('203.0.113.20');
  await find.getByRole('button', { name: 'Find' }).click();

  const login = page.getByRole('dialog', { name: 'New camera found' });
  await login.getByLabel('Username').fill(MOCK_ONVIF_USERNAME);
  await login.getByLabel('Password', { exact: true }).fill(MOCK_ONVIF_PASSWORD);
  await login.getByRole('button', { name: 'Proceed' }).click();

  const alert = login.getByRole('alert');
  await expect(alert).toContainText('The camera has no H.264 or H.265 stream');
  await expect(alert).toContainText('None of the streams it lists is H.264 or H.265');
});
