import { expect, test } from './fixtures';
import { fontsReady } from './boxes';

/*
 * A choice that does not fit beside its label in a wide row is a "label … value" row there too
 * (the camera panel's Zones tab, Kind): the whole row is its button, so a press
 * on the value's column left of the value opens the choice, in a popover by the row on a desktop
 * window. Checked by what the page itself finds under a point.
 */

test("a press on a wide choice row's value column, left of the value, opens its popover", async ({
  page,
}) => {
  await page.goto('./#/settings/cameras/gate/settings');
  await page.getByRole('tab', { name: 'Zones' }).click();
  const row = page.locator('[data-setting-row="label:Kind"]');
  await expect(row).toHaveAttribute('data-placement', 'sheet');
  await fontsReady(page);
  const rowBox = await row.boundingBox();
  const value = await row.locator('[data-setting-summary]').boundingBox();
  if (!rowBox || !value) throw new Error('no box');
  expect(rowBox.width).toBeGreaterThanOrEqual(420);

  // The column gap and the value's line left of the value: the row's button, nothing else.
  const x = value.x - 24;
  const y = value.y + value.height / 2;
  const hit = await page.evaluate(
    ([px, py]) =>
      Boolean(document.elementFromPoint(px ?? 0, py ?? 0)?.closest('[data-setting-summary]')),
    [x, y],
  );
  expect(hit).toBe(true);

  await page.mouse.click(x, y);
  await expect(page.getByRole('dialog', { name: 'Kind' })).toBeVisible();
});
