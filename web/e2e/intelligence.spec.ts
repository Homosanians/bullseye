import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * Settings › Intelligence on a laptop: the camera table is the one thing that may scroll sideways,
 * inside its own box.
 */

test.use({ viewport: { width: 1280, height: 900 } });

test('the intelligence page scrolls sideways only inside the camera table', async ({ page }) => {
  await page.goto('./#/settings/intelligence');
  const table = page.getByRole('table', { name: 'Cameras' });
  await expect(table.getByRole('switch', { name: 'Detection on Gate' })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Advice' })).toBeVisible();
  await expectNoSidewaysScroll(page, '#/settings/intelligence');
  if (process.env.SHOT_DIR) {
    await page.screenshot({
      path: `${process.env.SHOT_DIR}/intelligence-1280.png`,
      fullPage: true,
    });
    await table.scrollIntoViewIfNeeded();
    await page.screenshot({ path: `${process.env.SHOT_DIR}/intelligence-1280-cameras.png` });
  }
});

test('the shed column says frames in the last hour, in full, at 1280', async ({ page }) => {
  await page.goto('./#/settings/intelligence');
  const table = page.getByRole('table', { name: 'Cameras' });
  const header = table.getByRole('columnheader', { name: /^Shed, 1 h/ });
  await expect(header).toBeVisible();
  const cell = table.getByRole('cell', { name: '120 frames' });
  await expect(cell).toBeVisible();
  // Neither the header's words nor the figure give way to an ellipsis: no box that clips them
  // holds more than it shows.
  const clipped = (element: Element) =>
    [element, ...element.querySelectorAll('*')].some(
      (one) =>
        getComputedStyle(one).overflowX !== 'visible' && one.scrollWidth > one.clientWidth,
    );
  expect(await header.evaluate(clipped)).toBe(false);
  expect(await cell.evaluate(clipped)).toBe(false);
  // The column still fits: the table's own box does not scroll at 1280.
  const scrolls = await table.evaluate((element) => {
    const box = element.parentElement;
    return box ? box.scrollWidth - box.clientWidth : 0;
  });
  expect(scrolls).toBeLessThanOrEqual(0);
});
