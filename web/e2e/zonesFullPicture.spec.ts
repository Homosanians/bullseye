import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';
import { dragBy, openZonesOnTheView, shareInDevices, shareOf } from './zonesFullPicture';

/*
 * Camera settings from the one-camera view on a laptop (the phone's run is
 * zonesFullPicturePhone.spec.ts): the panel docks on the right, the zones are drawn on the big
 * picture, and a corner dragged there is the same corner in Devices.
 */

test.use({ viewport: { width: 1280, height: 800 } });

test('an admin drags a zone corner on the big picture, saves, and Devices shows the same corner', async ({
  page,
}) => {
  const { figure, panel, picture } = await openZonesOnTheView(page);
  // The picture stays large beside the docked panel, and the canvas is the bigger by far.
  const stage = await figure.boundingBox();
  const docked = await panel.boundingBox();
  expect(stage && docked && stage.x + stage.width <= docked.x + 1).toBe(true);
  expect((await picture.boundingBox())?.width ?? 0).toBeGreaterThan(600);

  const corner = picture.getByRole('button', { name: 'Corner 1 of Gate' });
  const before = await shareOf(corner, picture);
  await dragBy(page, corner, 60, 40);
  const after = await shareOf(corner, picture);
  expect(after.x).toBeGreaterThan(before.x + 0.02);
  await expect(panel.getByRole('button', { name: 'Save' })).toHaveAccessibleDescription(
    '1 unsaved change',
  );
  await panel.getByRole('button', { name: 'Save' }).click();
  await expect(panel.getByRole('button', { name: 'Save' })).toBeDisabled();
  await expectNoSidewaysScroll(page, '#/live/gate?settings=zones');

  // At this width the list's panel is over the page, not beside it.
  const inDevices = await shareInDevices(page, 'dialog');
  expect(inDevices.x).toBeCloseTo(after.x, 1);
  expect(inDevices.y).toBeCloseTo(after.y, 1);
});

test('the open tab is in the address, and Back closes the panel', async ({ page }) => {
  await page.goto('./#/live/gate');
  const figure = page.locator('figure[data-device="gate"][data-mode="live"]');
  await figure.getByRole('button', { name: 'Camera settings' }).click();
  const panel = page.getByRole('complementary', { name: 'Gate' });
  await panel.getByRole('tab', { name: 'Streams' }).click();
  await expect(page).toHaveURL(/#\/live\/gate\?settings=streams$/);
  await page.goBack();
  await expect(panel).toHaveCount(0);
  await expect(page).toHaveURL(/#\/live\/gate$/);
});

test('a viewer sees no camera settings button', async ({ page }) => {
  // A View only user, invited by the admin, signed in in the same page (the mock lives in it).
  await page.goto('./#/settings/users');
  await page.getByRole('button', { name: 'Add user' }).click();
  const form = page.getByRole('form', { name: 'New user' });
  await form.getByRole('textbox', { name: 'Name' }).fill('Cleo');
  await page.getByRole('button', { name: 'Add and invite' }).click();
  const dialog = page.getByRole('dialog', { name: 'Invite link' });
  const link = await dialog.getByRole('textbox', { name: 'Invite link' }).inputValue();
  await dialog.getByRole('button', { name: 'Done' }).click();
  await page.evaluate(
    (hash) => {
      window.location.hash = hash;
    },
    link.slice(link.indexOf('#')),
  );
  await page.getByLabel('Password', { exact: true }).fill('a-made-up-secret-1');
  await page.getByLabel('Password again').fill('a-made-up-secret-1');
  await page.getByRole('button', { name: 'Set password' }).click();
  await expect(page).toHaveURL(/#\/live$/);

  await page.evaluate(() => {
    window.location.hash = '#/live/gate?settings=zones';
  });
  const bar = page
    .locator('figure[data-device="gate"][data-mode="live"]')
    .getByRole('toolbar', { name: 'Controls of Gate' });
  await expect(bar).toBeVisible();
  await expect(bar.getByRole('button', { name: 'Camera settings' })).toHaveCount(0);
  await expect(page.getByRole('complementary', { name: 'Gate' })).toHaveCount(0);
});
