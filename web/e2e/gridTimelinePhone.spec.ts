import { settledBox } from './boxes';
import { expect, test } from './fixtures';

/*
 * The zoom slider in the grid's Timeline sheet on an upright phone: its track
 * shows, a finger's target, and a tap or a drag on it sets the zoom.
 */

test('the zoom slider in the phone’s Timeline sheet shows its track and a drag sets the zoom', async ({
  page,
}) => {
  await page.goto('./#/live');
  await page.getByRole('button', { name: 'Timeline' }).tap();
  const sheet = page.getByRole('dialog', { name: 'Timeline' });
  await expect(sheet).toBeVisible();
  const zoom = sheet.getByRole('slider', { name: 'Zoom level' });
  const scale = sheet.getByRole('slider', { name: 'Time on the scale' });
  await expect(zoom).toHaveAttribute('aria-valuetext', '1 h on the scale');

  // The sheet slides up (--motion-sheet): measured once it rests, or a tap lands on the scale.
  const box = await settledBox(zoom);
  // A finger's target, and a track wide enough to drag.
  expect(box.height).toBeGreaterThanOrEqual(44);
  expect(box.width).toBeGreaterThanOrEqual(90);
  const track = await settledBox(zoom.locator('span').first());
  expect(track.width).toBeGreaterThanOrEqual(40);

  // A tap at the track's right end is the finest; a drag to its left end the coarsest.
  const y = box.y + box.height / 2;
  await page.touchscreen.tap(track.x + track.width - 1, y);
  await expect(zoom).toHaveAttribute('aria-valuetext', '5 min on the scale');
  await expect.poll(async () => Number(await scale.getAttribute('data-span'))).toBe(5 * 60_000);

  await page.mouse.move(track.x + track.width - 1, y);
  await page.mouse.down();
  await page.mouse.move(track.x + 1, y, { steps: 6 });
  await page.mouse.up();
  await expect(zoom).toHaveAttribute('aria-valuetext', '24 h on the scale');
});
