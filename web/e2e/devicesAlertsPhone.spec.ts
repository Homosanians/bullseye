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

test('on a phone the warning glyph takes the dot’s place: every name starts at the same x, and its 44 px target covers neither the name nor the status', async ({
  page,
}) => {
  await page.goto('./#/devices');
  const list = page.getByRole('list', { name: 'Devices' });
  const names = list.locator('button[data-row-select]');
  await expect(names).toHaveCount(10);
  const starts = await names.evaluateAll((buttons) =>
    buttons.map((button) => Math.round(button.getBoundingClientRect().left)),
  );
  expect(new Set(starts).size, `name starts: ${starts.join(', ')}`).toBe(1);
  // Right after the dot's narrow column: the row's padding, the 20 px mark and one gap, no more.
  const listBox = await list.boundingBox();
  if (!listBox) throw new Error('no list box');
  const [first = Number.NaN] = starts;
  expect(first - listBox.x).toBeLessThanOrEqual(12 + 20 + 12 + 1);

  const badge = list.getByRole('button', { name: 'Warning on Workshop' });
  const row = list
    .getByRole('listitem')
    .filter({ has: page.getByRole('button', { name: 'Warning on Workshop' }) });
  const target = await badge.boundingBox();
  const name = await row.locator('button[data-row-select]').boundingBox();
  const status = await row.locator('[data-status]').boundingBox();
  if (!target || !name || !status) throw new Error('no boxes');
  // A finger's target, laid over the row without moving anything.
  expect(target.width).toBeGreaterThanOrEqual(44);
  expect(target.height).toBeGreaterThanOrEqual(44);
  expect(target.x + target.width).toBeLessThanOrEqual(name.x + 0.5);
  expect(target.x + target.width).toBeLessThanOrEqual(status.x);
  // Its row draws no dot: the glyph is the state's mark there.
  await expect(row.locator('[data-lead] > *')).toHaveCount(1);
});
