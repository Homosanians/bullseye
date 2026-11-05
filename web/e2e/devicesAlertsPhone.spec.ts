import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * The alert badge on a phone (the mobile project: a touch screen), at 360 px, the narrowest the
 * app supports. The demo box has one camera health names, Workshop.
 */

test('on a 360 px phone the card carries the badge, the tap opens its tip, and nothing scrolls sideways', async ({
  page,
}) => {
  await page.setViewportSize({ width: 360, height: 740 });
  await page.goto('./');
  // The cards are behind "System status" in the header's "⋯" on a phone.
  await page.getByRole('button', { name: 'More Live options' }).click();
  await page.getByRole('button', { name: 'System status', exact: true }).click();
  await page
    .getByRole('complementary', { name: 'System status' })
    .getByRole('link', { name: '1 With warnings' })
    .click();

  await expect(page).toHaveURL(/#\/devices\?alerts=with$/);
  const cards = page.getByRole('list', { name: 'Devices' });
  await expect(cards.getByRole('listitem')).toHaveCount(1);
  const badge = cards.getByRole('button', { name: 'Warning on Workshop' });
  await expect(badge).toBeVisible();
  await expectNoSidewaysScroll(page, 'Devices, with alerts');

  // A tap opens the tip (it does not open the camera), inside the screen.
  await badge.tap();
  const tip = page.getByRole('tooltip').filter({ hasText: 'A camera needs its login' });
  await expect(tip).toBeVisible();
  const box = await tip.boundingBox();
  expect(box && box.x).toBeGreaterThanOrEqual(0);
  expect(box && box.x + box.width).toBeLessThanOrEqual(360);
  await expect(page).toHaveURL(/#\/devices\?alerts=with$/);
  await expectNoSidewaysScroll(page, 'Devices, with alerts and the tip open');

  // The unfiltered list has the badge on the same card, and still fits.
  await page.goto('./#/devices');
  await expect(
    page.getByRole('list', { name: 'Devices' }).getByRole('button', { name: /^Warning on / }),
  ).toHaveCount(1);
  await expectNoSidewaysScroll(page, 'Devices');
});
