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

test('a changed cell keeps its control on the line of its column', async ({ page }) => {
  await page.goto('./#/settings/intelligence');
  const table = page.getByRole('table', { name: 'Cameras' });
  const controls = (name: string) =>
    [
      table.getByRole('switch', { name: `Detection on ${name}` }),
      table.getByRole('spinbutton', { name: `Frames a second on ${name}` }),
      table.getByRole('combobox', { name: new RegExp(`^Woken by on ${name}`) }),
    ] as const;
  const lefts = async (name: string) =>
    Promise.all(controls(name).map(async (control) => (await control.boundingBox())?.x));
  const [toggle, rate, source] = controls('Yard');
  await expect(rate).toBeVisible();
  const before = await lefts('Yard');
  await toggle.click();
  await rate.fill('3');
  await source.click();
  await page.getByRole('option', { name: 'Camera' }).click();
  await expect(page.getByText('3 unsaved changes')).toBeVisible();
  expect(await lefts('Yard')).toEqual(before);
  // Still on the line of the same column in another camera's row.
  expect(await lefts('Gate')).toEqual(before);
});
