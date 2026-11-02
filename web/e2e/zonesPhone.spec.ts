import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';
import { expectHandlesOf44, openGateZones } from './zoneEditor';

/*
 * The zone editor on a phone (project `mobile`, a touch screen): the camera's panel is a sheet
 * over the page, the form under the picture, and a finger drags a corner.
 */

test.use({ viewport: { width: 375, height: 812 } });

test('the zone editor fits a phone without sideways scroll and every handle is at least forty four pixels', async ({
  page,
}) => {
  const { picture } = await openGateZones(page, 'dialog');
  await expect(picture.getByText('Street')).toBeVisible();
  await expectHandlesOf44(picture);
  await expectNoSidewaysScroll(page, '#/devices/gate zones');
});

test('a corner can be dragged with touch', async ({ page }) => {
  const { panel, picture } = await openGateZones(page, 'dialog');
  const corner = picture.getByRole('button', { name: 'Corner 1 of Gate' });
  await corner.scrollIntoViewIfNeeded();
  const before = await corner.boundingBox();
  if (!before) throw new Error('no handle');
  const x = before.x + before.width / 2;
  const y = before.y + before.height / 2;
  const session = await page.context().newCDPSession(page);
  const finger = (dx: number, dy: number) => [{ x: x + dx, y: y + dy, id: 1 }];
  await session.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: finger(0, 0) });
  for (const step of [5, 10, 15, 20, 25]) {
    await session.send('Input.dispatchTouchEvent', {
      type: 'touchMove',
      touchPoints: finger(step, step),
    });
  }
  await session.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
  await expect.poll(async () => (await corner.boundingBox())?.x).toBeGreaterThan(before.x + 10);
  // The page did not scroll instead: the handle moved with the finger.
  await expect(panel.getByRole('button', { name: 'Save' })).toBeEnabled();
  if (process.env.SHOT_DIR) {
    await page.screenshot({ path: `${process.env.SHOT_DIR}/zones-375.png`, fullPage: true });
  }
});

test('a ptz camera has go home beside refresh and still fits a phone', async ({ page }) => {
  await page.goto('./#/devices/yard');
  const panel = page.getByRole('dialog', { name: 'Yard' });
  await panel.getByRole('tab', { name: 'Zones' }).click();
  const zones = panel.getByRole('region', { name: 'Zones' });
  await expect(zones.getByRole('button', { name: 'Go home and take the picture' })).toBeVisible();
  await expect(zones.getByRole('button', { name: 'Refresh the picture' })).toBeVisible();
  await expectNoSidewaysScroll(page, '#/devices/yard zones');
  if (process.env.SHOT_DIR) {
    await page.screenshot({ path: `${process.env.SHOT_DIR}/zones-ptz-375.png`, fullPage: true });
  }
});
