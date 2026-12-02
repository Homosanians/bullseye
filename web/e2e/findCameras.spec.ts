import { expect, openDevices, test } from './fixtures';

/*
 * The ways to a camera that multicast discovery does not list, against the mocked API: Gate
 * answers ONVIF on 8899 at 198.51.100.20, Pier only on 34567 at 198.51.100.30, Quay on 80 at 198.51.100.15.
 */

test('a camera on a usual ONVIF port other than 80 is found by its address alone', async ({
  page,
}) => {
  await openDevices(page);
  await page.getByRole('button', { name: 'Add camera' }).click();
  const find = page.getByRole('dialog', { name: 'Add camera' });
  await expect(find).toContainText('A port may be given here or as address:port.');
  await expect(find.getByLabel('Port (optional)')).toBeVisible();

  await find.getByLabel('Add by address').fill('198.51.100.20');
  await find.getByRole('button', { name: 'Find' }).click();

  await expect(page.getByRole('dialog', { name: 'New camera found' })).toContainText(
    'Bullet 2K at 198.51.100.20',
  );
});

/** The scan polls once a second: a loaded machine needs more than the default 5 s to see it end. */
const LOADED = 20_000;

test('a camera on an unusual port is found by a scan of its ports', async ({ page }) => {
  await openDevices(page);
  await page.getByRole('button', { name: 'Add camera' }).click();
  const find = page.getByRole('dialog', { name: 'Add camera' });

  await find.getByLabel('Add by address').fill('198.51.100.30');
  await find.getByRole('button', { name: 'Find' }).click();
  await expect(find.getByRole('alert')).toContainText('(10 ports)');
  await expect(find).toContainText('Takes up to about 2 minutes.');

  await find.getByRole('button', { name: 'Scan this camera’s ports' }).click();
  await expect(find.getByRole('progressbar', { name: 'Scan progress' })).toBeVisible({
    timeout: LOADED,
  });
  await expect(find).toContainText('Found ONVIF on port 34567.', { timeout: LOADED });
  await find.getByRole('button', { name: /Pier/ }).click();
  await expect(page.getByRole('dialog', { name: 'New camera found' })).toContainText(
    'Turret HD at 198.51.100.30',
  );
});

test('a scan of the network lists what it finds with the discovered cameras', async ({ page }) => {
  await openDevices(page);
  await page.getByRole('button', { name: 'Add camera' }).click();
  const find = page.getByRole('dialog', { name: 'Add camera' });
  await expect(find.getByRole('button', { name: /Barn/ })).toBeVisible();

  await find.getByRole('button', { name: 'Scan my network' }).click();
  const range = find.getByLabel('Network to scan');
  await expect(range).toHaveValue('198.51.100.0/24');
  await find.getByRole('button', { name: 'Scan my network' }).click();

  await expect(find).toContainText('Found 3 cameras.', { timeout: LOADED });
  await expect(find.getByRole('list', { name: 'Cameras found' }).getByRole('button')).toHaveCount(
    6,
  );
  await expect(find.getByRole('button', { name: /Gate/ })).toContainText('198.51.100.20:8899');
  // The HTTPS camera: its certificate is shown to trust before its login is asked for.
  await find.getByRole('button', { name: /Loft/ }).click();
  const trust = page.getByRole('dialog', { name: "Check the camera's certificate" });
  await expect(trust).toContainText('3F:1A:9C:0B:7D:2E:4F:60');
  await trust.getByRole('button', { name: 'Trust this certificate' }).click();
  await expect(page.getByRole('dialog', { name: 'New camera found' })).toContainText(
    '198.51.100.40',
  );
});
