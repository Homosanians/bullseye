import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * One scroller on the desktop Live page (Phase 1b, task L0), in a real browser at 1440 x 900 on a
 * mocked box with 32 cameras, so that they do not fit one screen: only the grid scrolls, itself,
 * a screen of whole rows at a time. The page, the shell's screen area and the document stay where they are.
 *
 * The second scroller used to be the document: the screens' absolutely positioned `sr-only`
 * texts have the page as their containing block, `overflow: hidden` on the shell did not clip
 * them, and the one at the end of the long grid made the document taller than the screen.
 */

test.use({ viewport: { width: 1440, height: 900 } });

async function openLong(page: Page): Promise<Locator> {
  await page.goto('./?cameras=32#/live');
  await expect(page.getByRole('list', { name: 'Cameras' }).getByRole('figure')).toHaveCount(32);
  // The grid scrolls itself, a screen of whole rows at a time.
  const box = page.getByRole('list', { name: 'Cameras' });
  await expect
    .poll(() => box.evaluate((element) => element.scrollHeight - element.clientHeight))
    .toBeGreaterThan(200);
  return box;
}

/** The scroll positions of the box, the shell's screen area and the document. */
/** The first camera of the grid's second screen: its open button and its id. */
async function secondScreenCamera(box: Locator) {
  const cell = box.locator(':scope > li[data-screen-start]').nth(1);
  const device = await cell.locator('figure').getAttribute('data-device');
  if (device === null) throw new Error('no second screen');
  return { open: cell.getByRole('button', { name: /^Show .+ large$/ }), device };
}

/** One screen of rows and their gaps: where the grid comes to rest. */
const rowOf = (box: Locator) =>
  box.evaluate((element) => {
    const style = getComputedStyle(element);
    return (
      (parseFloat(style.getPropertyValue('--live-row-height')) + parseFloat(style.rowGap || '0')) *
      Number(element.dataset.rowsPerScreen ?? '1')
    );
  });

const positions = (page: Page, box: Locator) =>
  Promise.all([
    box.evaluate((element) => element.scrollTop),
    page.locator('main').evaluate((element) => element.scrollTop),
    page.evaluate(() => document.scrollingElement?.scrollTop ?? 0),
  ]).then(([grid, screen, documentTop]) => ({ grid, screen, documentTop }));

test('a wheel over the grid scrolls only the grid', async ({ page }) => {
  const box = await openLong(page);
  const area = await box.boundingBox();
  if (area === null) throw new Error('the grid has no box');
  await page.mouse.move(area.x + area.width / 2, area.y + area.height / 2);

  await page.mouse.wheel(0, 300);
  await expect.poll(async () => (await positions(page, box)).grid).toBeGreaterThan(0);
  // Past the end: the rest of the wheel goes nowhere, not to the page.
  for (let at = 0; at < 30; at += 1) {
    await page.mouse.wheel(0, 600);
  }
  const max = await box.evaluate((element) => element.scrollHeight - element.clientHeight);
  await expect.poll(async () => (await positions(page, box)).grid).toBeGreaterThanOrEqual(max - 1);
  await page.waitForTimeout(200);
  expect(await positions(page, box)).toMatchObject({ screen: 0, documentTop: 0 });
});

test("dragging the grid's scrollbar to the end does not scroll the page", async ({ page }) => {
  const box = await openLong(page);
  const area = await box.boundingBox();
  if (area === null) throw new Error('the grid has no box');
  const max = await box.evaluate((element) => element.scrollHeight - element.clientHeight);
  // The scrollbar is the strip at the box's right edge (its gutter is always there).
  const x = area.x + area.width - 4;
  await page.mouse.move(x, area.y + 20);
  await page.mouse.down();
  await page.mouse.move(x, area.y + area.height / 2, { steps: 5 });
  await page.mouse.move(x, area.y + area.height + 200, { steps: 5 });
  await page.mouse.move(x, area.y + area.height + 400, { steps: 5 });
  await page.mouse.up();
  await expect.poll(async () => (await positions(page, box)).grid).toBeGreaterThanOrEqual(max - 1);
  expect(await positions(page, box)).toMatchObject({ screen: 0, documentTop: 0 });
});

test("the page frame is the screen's height", async ({ page }) => {
  const box = await openLong(page);
  const viewport = page.viewportSize();
  const frame = await page.evaluate(() => {
    const main = document.querySelector('main');
    const root = document.documentElement;
    const live = document
      .querySelector('[aria-label="Cameras"]')
      ?.parentElement?.parentElement?.getBoundingClientRect();
    return {
      mainScrollable: (main?.scrollHeight ?? 0) - (main?.clientHeight ?? 0),
      documentScrollable: root.scrollHeight - root.clientHeight,
      pageHeight: live?.height ?? 0,
      mainHeight: main?.clientHeight ?? 0,
    };
  });
  expect(frame.mainScrollable).toBe(0);
  expect(frame.documentScrollable).toBe(0);
  expect(frame.pageHeight).toBe(frame.mainHeight);
  expect(frame.pageHeight).toBeLessThanOrEqual(viewport?.height ?? 0);
  // The grid is taller than its box: that box is what scrolls, with its scrollbar to itself.
  expect(await box.evaluate((element) => getComputedStyle(element).overscrollBehaviorY)).toBe(
    'contain',
  );
});

test("coming back from one camera keeps the grid's scroll", async ({ page }) => {
  const box = await openLong(page);
  const row = Math.round(await rowOf(box));
  await box.evaluate((element, top) => {
    element.scrollTop = top;
  }, row);
  await expect.poll(async () => (await positions(page, box)).grid).toBe(row);
  // A camera of the second screen, shown now: a click on one out of view would scroll to it.
  const { open, device } = await secondScreenCamera(box);
  await open.click();
  await expect(page).toHaveURL(new RegExp(`#/live/${device}$`));
  await page.keyboard.press('Escape');
  await expect(page).toHaveURL(/#\/live$/);
  await expect(open).toBeVisible();
  await expect.poll(async () => (await positions(page, box)).grid).toBe(row);
  expect(await positions(page, box)).toMatchObject({ screen: 0, documentTop: 0 });
});

test("leaving full screen keeps the grid's scroll", async ({ page }) => {
  const box = await openLong(page);
  const row = Math.round(await rowOf(box));
  await box.evaluate((element, top) => {
    element.scrollTop = top;
  }, row);
  await expect.poll(async () => (await positions(page, box)).grid).toBe(row);
  // The F key: the button is at the top of the box, and a click would scroll it into view.
  await page.keyboard.press('f');
  await expect(page.getByRole('button', { name: 'Exit full screen' })).toBeVisible();
  await page.getByRole('button', { name: 'Exit full screen' }).click();
  await expect(page.getByRole('button', { name: 'Full screen' })).toBeVisible();
  await expect.poll(async () => (await positions(page, box)).grid).toBe(row);
  expect(await positions(page, box)).toMatchObject({ screen: 0, documentTop: 0 });
});
