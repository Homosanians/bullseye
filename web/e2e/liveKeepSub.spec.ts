import type { Locator, Page } from '@playwright/test';
import { expectBoxKept, fontsReady, settledBox } from './boxes';
import { expect, test } from './fixtures';

/*
 * "Keep sub streams of all cameras open" (a View option, per browser), the status line of a tile,
 * and the way back from one camera, in a real browser at 1440 x 900 on a mocked box with 32
 * cameras, so that the grid is taller than the screen. The mocked box has one camera whose
 * stream stays open (Gate, the first tile); every other stream is refused at once, so the
 * sockets of Gate are what a page keeps open or lets go.
 */

test.use({ viewport: { width: 1440, height: 900 } });

const KEY = 'bullseye.keepSubOpen';

interface MockSocket {
  url: string;
  closed: boolean;
}

/** The mocked box's live sockets to Gate, as the page has made them. */
const gateSockets = (page: Page) =>
  page.evaluate(() => {
    const read = (window as unknown as { __mockLiveSockets: () => MockSocket[] }).__mockLiveSockets;
    return read().filter((socket) => socket.url.includes('/gate/live/'));
  });

const openOf = async (page: Page, stream: 'main' | 'sub') =>
  (await gateSockets(page)).filter(
    (socket) => socket.url.includes(`/live/${stream}`) && !socket.closed,
  ).length;

async function openLong(page: Page): Promise<Locator> {
  // 32 cameras do not fit one screen: the grid scrolls itself, in whole rows.
  await page.goto('./?cameras=32#/live');
  await expect(page.getByRole('list', { name: 'Cameras' }).getByRole('figure')).toHaveCount(32);
  const box = page.getByRole('list', { name: 'Cameras' });
  await expect
    .poll(() => box.evaluate((element) => element.scrollHeight - element.clientHeight))
    .toBeGreaterThan(200);
  return box;
}

const gate = (page: Page) => page.locator('figure[data-device="gate"]');

async function scrollTo(box: Locator, top: number) {
  await box.evaluate((element, to) => {
    element.scrollTop = to;
  }, top);
}

test('by default a tile scrolled out of view lets its stream go, and asks for it again when it is back', async ({
  page,
}) => {
  const box = await openLong(page);
  await expect.poll(() => openOf(page, 'sub')).toBe(1);
  const before = (await gateSockets(page)).length;

  await scrollTo(box, 100_000);
  await expect.poll(() => openOf(page, 'sub'), { timeout: 8000 }).toBe(0);

  await scrollTo(box, 0);
  await expect.poll(() => openOf(page, 'sub')).toBe(1);
  expect((await gateSockets(page)).length).toBeGreaterThan(before);
});

test('with the option on, a tile scrolled out of view keeps its sub stream and shows it again at once', async ({
  page,
}) => {
  await page.addInitScript((key) => {
    window.localStorage.setItem(key, '1');
  }, KEY);
  const box = await openLong(page);
  await expect.poll(() => openOf(page, 'sub')).toBe(1);
  const state = await gate(page).getAttribute('data-state');
  const before = (await gateSockets(page)).length;

  await scrollTo(box, 100_000);
  // Past the 2 s a tile lingers out of view, with room to spare.
  await page.waitForTimeout(3500);
  expect(await openOf(page, 'sub')).toBe(1);
  expect(await openOf(page, 'main')).toBe(0);
  expect(await gate(page).getAttribute('data-state')).not.toBe('paused');

  await scrollTo(box, 0);
  await expect(gate(page)).toBeInViewport();
  await page.waitForTimeout(500);
  // The same stream, never reopened, and no "Catching up…" on the way back.
  expect((await gateSockets(page)).length).toBe(before);
  expect(await gate(page).getAttribute('data-state')).toBe(state);
  await expect(gate(page)).not.toContainText('Catching up');
});

test('the switch is in the View options, off at first, and the choice survives a reload', async ({
  page,
}) => {
  await page.goto('./#/live');
  await page.getByRole('button', { name: 'View options' }).click();
  const dialog = page.getByRole('dialog', { name: 'View options' });
  const keep = dialog.getByRole('switch', { name: 'Keep sub streams of all cameras open' });
  await expect(keep).toHaveAttribute('aria-checked', 'false');
  await expect(dialog).toContainText('Shows every camera at once when you scroll back.');

  await keep.click();
  await expect(keep).toHaveAttribute('aria-checked', 'true');

  await page.reload();
  await page.getByRole('button', { name: 'View options' }).click();
  await expect(
    page
      .getByRole('dialog', { name: 'View options' })
      .getByRole('switch', { name: 'Keep sub streams of all cameras open' }),
  ).toHaveAttribute('aria-checked', 'true');
});

test('the name and the status of a tile are one block: no gap between them, the same height in every state', async ({
  page,
}) => {
  await page.goto('./#/live');
  await fontsReady(page);
  const tiles = page.getByRole('list', { name: 'Cameras' }).getByRole('figure');
  // Gate says "Connecting…" and Yard "Waiting for camera": two states, one block.
  await expect(tiles.filter({ hasText: 'Connecting…' }).first()).toBeVisible();
  await expect(tiles.filter({ hasText: 'Waiting for camera' }).first()).toBeVisible();

  const heights: number[] = [];
  for (const text of ['Connecting…', 'Waiting for camera']) {
    const caption = tiles.filter({ hasText: text }).first().locator('figcaption');
    const name = caption.locator('> span').first();
    const status = caption.locator('> span').nth(1);
    const [c, n, s] = [await settledBox(caption), await settledBox(name), await settledBox(status)];
    expect(Math.abs(s.y - (n.y + n.height))).toBeLessThanOrEqual(1);
    // Two lines of 16 and 12 px between 4 px of padding, in every state.
    expect(Math.abs(c.height - 36)).toBeLessThanOrEqual(1);
    heights.push(c.height);
  }
  expect(Math.abs((heights[0] ?? 0) - (heights[1] ?? 1))).toBeLessThanOrEqual(1);
});

test("Live in the rail returns from one camera to the grid, with the grid's scroll kept", async ({
  page,
}) => {
  const box = await openLong(page);
  // A screen down: the grid comes to rest on screens of whole rows.
  const row = await box.evaluate((element) => {
    const style = getComputedStyle(element);
    return Math.round(
      (parseFloat(style.getPropertyValue('--live-row-height')) + parseFloat(style.rowGap || '0')) *
        Number(element.dataset.rowsPerScreen ?? '1'),
    );
  });
  await scrollTo(box, row);
  await expect.poll(() => box.evaluate((element) => element.scrollTop)).toBe(row);

  // The first camera of the second screen, shown now: a click on one out of view would scroll to it.
  const cell = box.locator(':scope > li[data-screen-start]').nth(1);
  const device = await cell.locator('figure').getAttribute('data-device');
  const open = cell.getByRole('button', { name: /^Show .+ large$/ });
  await open.click();
  await expect(page).toHaveURL(new RegExp(`#/live/${String(device)}$`));
  // No button on the picture: the rail's Live item is the way back.
  await expect(page.getByRole('button', { name: 'Back to all cameras' })).toHaveCount(0);

  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Live' }).click();
  await expect(page).toHaveURL(/#\/live$/);
  await expect(open).toBeVisible();
  await expect.poll(() => box.evaluate((element) => element.scrollTop)).toBe(row);
});

test('the one-camera picture does not move while the view loads', async ({ page }) => {
  await page.goto('./#/live/yard');
  await fontsReady(page);
  const picture = page.locator('figure[data-device="yard"]');
  await expect(picture).toBeVisible();
  const before = await settledBox(picture);
  await page.waitForTimeout(800);
  await expectBoxKept(picture, before, 'the picture of the one-camera view');
});
