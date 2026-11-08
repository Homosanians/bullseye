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

test('the shed and feed columns are read in full at 1280', async ({ page }) => {
  await page.goto('./#/settings/intelligence');
  const table = page.getByRole('table', { name: 'Cameras' });
  const header = table.getByRole('columnheader', { name: /^Shed\/hour/ });
  await expect(header).toBeVisible();
  const cell = table.getByRole('cell', { name: '120 frames' });
  await expect(cell).toBeVisible();
  // The feed's longest state on the page: a PTZ camera away from home, one word on one line.
  const feed = table.getByRole('cell', { name: 'Receiving, away from home' });
  await expect(feed).toBeVisible();
  // No words give way to an ellipsis: no box that clips them holds more than it shows.
  const clipped = (element: Element) =>
    [element, ...element.querySelectorAll('*')].some((one) => {
      // The words read out to a screen reader only are clipped on purpose.
      if (one.closest('.sr-only')) return false;
      const style = getComputedStyle(one);
      return (
        (style.overflowX !== 'visible' && one.scrollWidth > one.clientWidth) ||
        (style.overflowY !== 'visible' && one.scrollHeight > one.clientHeight)
      );
    });
  expect(await header.evaluate(clipped)).toBe(false);
  expect(await cell.evaluate(clipped)).toBe(false);
  expect(await feed.evaluate(clipped)).toBe(false);
  if (process.env.SHOT_DIR) {
    await table.scrollIntoViewIfNeeded();
    await table.screenshot({ path: `${process.env.SHOT_DIR}/intelligence-1280-table.png` });
  }
  // The column still fits: the table's own box does not scroll at 1280.
  const scrolls = await table.evaluate((element) => {
    const box = element.parentElement;
    return box ? box.scrollWidth - box.clientWidth : 0;
  });
  expect(scrolls).toBeLessThanOrEqual(0);
});

test('a changed cell keeps its control on the line of its column', async ({ page }) => {
  await page.goto('./#/settings/intelligence');
  const table = page.getByRole('table', { name: 'Cameras' });
  const controls = (name: string) =>
    [
      table.getByRole('switch', { name: `Detection on ${name}` }),
      table.getByRole('spinbutton', { name: `Frames a second on ${name}` }),
      table.getByRole('button', { name: new RegExp(`^Woken by on ${name}:`) }),
    ] as const;
  const lefts = async (name: string) =>
    Promise.all(controls(name).map(async (control) => (await control.boundingBox())?.x));
  const [toggle, rate, source] = controls('Yard');
  await expect(rate).toBeVisible();
  const before = await lefts('Yard');
  await toggle.click();
  await rate.fill('3');
  await source.click();
  await page
    .getByRole('dialog', { name: 'Woken by on Yard' })
    .getByRole('checkbox', { name: 'Camera events', exact: true })
    .click();
  await page.keyboard.press('Escape');
  await expect(page.getByRole('button', { name: 'Save' })).toHaveAccessibleDescription(
    '3 unsaved changes',
  );
  expect(await lefts('Yard')).toEqual(before);
  // Still on the line of the same column in another camera's row.
  expect(await lefts('Gate')).toEqual(before);
});
