import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';
import { dragBy, openZonesOnTheView, shareInDevices, shareOf } from './zonesFullPicture';

/*
 * Camera settings from the one-camera view on a phone held upright (project `mobile`): the gear
 * is in the bar's "⋯", the panel is a sheet under the picture, and the zones are drawn on the
 * picture above it, where a corner is dragged.
 */

test.use({ viewport: { width: 360, height: 780 } });

test('on a phone the panel is a sheet under the picture, whose corners are dragged', async ({
  page,
}) => {
  const { panel, picture } = await openZonesOnTheView(page, true);
  // The sheet leaves the picture uncovered.
  const frame = await picture.boundingBox();
  const sheet = await panel.boundingBox();
  expect(frame && sheet && frame.y + frame.height <= sheet.y + 1).toBe(true);

  const corner = picture.getByRole('button', { name: 'Corner 1 of Gate' });
  const before = await shareOf(corner, picture);
  await dragBy(page, corner, 30, 20);
  const after = await shareOf(corner, picture);
  expect(after.x).toBeGreaterThan(before.x + 0.02);
  await panel.getByRole('button', { name: 'Save' }).click();
  await expect(panel.getByRole('button', { name: 'Save' })).toBeDisabled();
  await expectNoSidewaysScroll(page, '#/live/gate?settings=zones');

  const inDevices = await shareInDevices(page, 'dialog');
  expect(inDevices.x).toBeCloseTo(after.x, 1);
  expect(inDevices.y).toBeCloseTo(after.y, 1);
});
