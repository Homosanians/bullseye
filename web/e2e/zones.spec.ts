import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';
import { expectHandlesOf44, openGateZones } from './zoneEditor';

/*
 * The zone editor in a camera's panel, on a desktop (the phone's run is zonesPhone.spec.ts). The
 * mocked box gives `gate` an alert zone "Gate" and an exclusion zone "Street", and draws its
 * snapshot in memory.
 */

test('the zone editor fits a desktop panel and every handle is at least forty four pixels', async ({
  page,
}) => {
  const { picture } = await openGateZones(page, 'complementary');
  await expect(picture.getByText('Street')).toBeVisible();
  // The snapshot is drawn (in memory, by the mock).
  await expect
    .poll(() =>
      picture
        .locator('img')
        .evaluate((node) => (node as HTMLImageElement).naturalWidth)
        .catch(() => 0),
    )
    .toBeGreaterThan(0);
  await expectHandlesOf44(picture);
  // A handle at the picture's edge stays inside the picture.
  const frame = await picture.boundingBox();
  for (const handle of await picture.getByRole('button', { name: /^Corner/ }).all()) {
    const box = await handle.boundingBox();
    expect(box && frame && box.x + box.width <= frame.x + frame.width + 1).toBe(true);
  }
  await expectNoSidewaysScroll(page, '#/devices/gate zones');
});

test('a corner can be dragged with the mouse, and discard puts it back', async ({ page }) => {
  const { panel, picture } = await openGateZones(page, 'complementary');
  const corner = picture.getByRole('button', { name: 'Corner 1 of Gate' });
  const before = await corner.boundingBox();
  if (!before) throw new Error('no handle');
  const x = before.x + before.width / 2;
  const y = before.y + before.height / 2;
  await page.mouse.move(x, y);
  await page.mouse.down();
  await page.mouse.move(x + 30, y + 20, { steps: 5 });
  await page.mouse.up();
  await expect.poll(async () => (await corner.boundingBox())?.x).toBeGreaterThan(before.x + 10);
  // The zones have no save of their own: the panel's one save bar holds the change.
  const zones = panel.getByRole('region', { name: 'Zones' });
  await expect(zones.getByRole('button', { name: 'Save' })).toHaveCount(0);
  await expect(panel.getByRole('button', { name: 'Save' })).toHaveAccessibleDescription(
    '1 unsaved change',
  );
  await panel.getByRole('button', { name: 'Discard' }).click();
  await expect.poll(async () => (await corner.boundingBox())?.x).toBeCloseTo(before.x, 0);
});
