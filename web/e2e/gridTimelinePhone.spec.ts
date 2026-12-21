import { settledBox } from './boxes';
import { pressToTheEnd } from './layout';
import { expect, test } from './fixtures';

/*
 * The zoom slider of the grid's standing timeline on an upright phone ("Timeline in multi-view"): behind the Zoom button at the top right, as on one camera,
 * its track shows, a finger's target, and a tap or a drag on it sets the zoom.
 */

test('the phone’s grid timeline zooms with − and +, a finger’s targets, from a day to five minutes', async ({
  page,
}) => {
  await page.addInitScript(() => {
    window.localStorage.setItem('bullseye.liveGridTimeline', '1');
  });
  await page.goto('./#/live');
  const dock = page.getByRole('region', { name: 'Time' });
  await expect(dock).toBeVisible();
  const scale = dock.getByRole('slider', { name: 'Time on the scale' });
  const span = async () => Number(await scale.getAttribute('data-span'));
  await expect.poll(span).toBe(3_600_000);
  const zoomIn = dock.getByRole('button', { name: 'Zoom in' });
  const zoomOut = dock.getByRole('button', { name: 'Zoom out' });
  for (const button of [zoomIn, zoomOut]) {
    const box = await settledBox(button);
    expect(box.width).toBeGreaterThanOrEqual(44);
    expect(box.height).toBeGreaterThanOrEqual(44);
  }

  await pressToTheEnd(zoomIn);
  await expect.poll(span).toBe(5 * 60_000);
  await pressToTheEnd(zoomOut);
  await expect.poll(span).toBe(24 * 3_600_000);
});
