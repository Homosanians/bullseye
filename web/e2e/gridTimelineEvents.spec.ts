import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The grid's timeline over the mocked box: the Alerts of the grid's cameras
 * as marks, named by camera, with the same picture strip as one camera's timeline; View options
 * turn them off or leave cameras out, for this browser.
 */

const grid = (page: Page) => page.getByRole('region', { name: 'Time' });
const marks = (page: Page) => page.getByTestId('event-mark');
const tiles = (page: Page) => page.locator('ul[aria-label="Cameras"] figure[data-device]');

async function openGrid(page: Page) {
  await page.goto('./#/live');
  await expect(tiles(page).first()).toBeVisible();
  await expect(marks(page).first()).toBeVisible();
}

test('the grid timeline marks the cameras’ alerts, and a mark opens its camera at the event', async ({
  page,
}) => {
  await openGrid(page);
  const label = (await marks(page).first().getAttribute('aria-label')) ?? '';
  expect(label).not.toBe('');

  // The grid's standing scale always has its pictures, with no toggle.
  await expect(page.getByTestId('event-strip')).toBeVisible();
  await expect(page.getByRole('button', { name: /event pictures/ })).toHaveCount(0);

  // A mark's dialog names each event's camera, and its play opens that camera at the event.
  await marks(page).first().click();
  // One event's dialog is "Camera event", a group's "3 camera events".
  const dialog = page.getByRole('dialog', { name: /camera events?$/i });
  await expect(dialog).toBeVisible();
  const camera = (await dialog.locator('dt:text-is("Camera") + dd').first().textContent()) ?? '';
  expect(camera).not.toBe('');
  await dialog.getByRole('button', { name: 'Play from here' }).first().click();
  await expect(page).toHaveURL(/#\/live\/[\w-]+\?at=\d+$/);
  await expect(page.getByRole('heading', { level: 2, name: camera })).toBeVisible();
});

test('view options turn the grid timeline’s marks off, and leave a camera out, for this browser', async ({
  page,
}) => {
  await openGrid(page);
  const before = await marks(page).count();

  await page.getByRole('button', { name: 'View options' }).click();
  const options = page.getByRole('dialog', { name: 'View options' });
  const show = options.getByRole('combobox', { name: 'Timeline events' });
  await expect(show).toHaveText(/Detections/);
  await show.click();
  await page.getByRole('option', { name: 'Off' }).click();
  await expect(marks(page)).toHaveCount(0);

  await show.click();
  await page.getByRole('option', { name: 'Detections' }).click();
  await expect(marks(page)).toHaveCount(before);
  // Every camera cleared in the cameras' picker: no marks, and it is kept over a reload.
  await options.getByRole('button', { name: /^Cameras: All \d+$/ }).click();
  await options.getByRole('checkbox', { name: 'All cameras' }).click();
  await options.getByRole('button', { name: 'Done' }).click();
  await expect(options.getByRole('button', { name: 'Cameras: None' })).toBeVisible();
  await expect(marks(page)).toHaveCount(0);
  await page.reload();
  await expect(tiles(page).first()).toBeVisible();
  await expect(grid(page)).toBeVisible();
  await expect(marks(page)).toHaveCount(0);
});

const scale = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' });
const topOf = async (page: Page) => Number(await scale(page).getAttribute('data-top'));
const spanOf = async (page: Page) => Number(await scale(page).getAttribute('data-span'));

test('the wheel over the open picture strip moves the time as over the scale', async ({ page }) => {
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  // Always open beside the standing scale: no toggle.
  await expect(page.getByRole('button', { name: /event pictures/ })).toHaveCount(0);
  const strip = page.getByTestId('event-strip');
  await expect(strip).toBeVisible();
  const box = await strip.boundingBox();
  if (!box) throw new Error('no strip');
  const before = await topOf(page);

  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.wheel(0, 200);
  await expect.poll(() => topOf(page)).toBeLessThan(before);
});

test('the zoom slider changes the span the scale shows', async ({ page }) => {
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const zoom = page.getByRole('slider', { name: 'Zoom level' });
  await expect(zoom).toHaveAttribute('aria-valuetext', '1 h on the scale');
  const before = await spanOf(page);

  await zoom.focus();
  await page.keyboard.press('ArrowRight');
  await expect.poll(() => spanOf(page)).toBe(30 * 60_000);
  await expect(zoom).toHaveAttribute('aria-valuetext', '30 min on the scale');

  // The wheel over it zooms with no Ctrl: down is out.
  await page.mouse.move(...(await centre(zoom)));
  await page.mouse.wheel(0, 120);
  await expect.poll(() => spanOf(page)).toBeGreaterThan(before);

  // A press at the track's left end is the coarsest.
  const box = await zoom.boundingBox();
  if (!box) throw new Error('no zoom slider');
  await page.mouse.click(box.x + 1, box.y + box.height / 2);
  await expect.poll(() => spanOf(page)).toBe(24 * 60 * 60_000);
});

test('the grid’s standing scroller gives the zoom slider a track a mouse can use', async ({
  page,
}) => {
  await openGrid(page);
  const zoom = grid(page).getByRole('slider', { name: 'Zoom level' });
  // At least `4 × --size-chip` (96 px), the track half a thumb in at each end.
  const width = async (locator: Locator) => (await locator.boundingBox())?.width ?? 0;
  expect(await width(zoom)).toBeGreaterThanOrEqual(96);
  expect(await width(zoom.locator('> span').first())).toBeGreaterThanOrEqual(80);
  // The span is read out; with the Timeline and Feed tabs the column is
  // as wide as one camera's panel, and the span is written too.
  await expect(zoom).toHaveAttribute('aria-valuetext', '1 h on the scale');
  await expect(zoom.getByText('1 h')).toBeVisible();
});

async function centre(locator: Locator): Promise<[number, number]> {
  const box = await locator.boundingBox();
  if (!box) throw new Error('no box');
  return [box.x + box.width / 2, box.y + box.height / 2];
}

test('the playhead scrolled out of view shows a pill at its edge, and the pill brings it back', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const [x, y] = await centre(scale(page));
  await page.mouse.move(x, y);
  // Far into the past: the live playhead is above.
  await page.mouse.wheel(0, 2000);
  const away = page.getByRole('button', { name: /^Playhead at .+, above\. Go to playhead$/ });
  await expect(away).toBeVisible();
  await expect(page.getByTestId('playhead')).toHaveCount(0);

  await away.click();
  await expect(away).toHaveCount(0);
  await expect(page.getByTestId('playhead')).toBeVisible();
});

test('dragging the grid’s handle shows each tile on screen at the dragged moment, and the release seeks', async ({
  page,
}) => {
  await page.goto('./#/live');
  await expect(tiles(page).first()).toBeVisible();
  const handle = page.getByTestId('playhead');
  await expect(handle).toBeVisible();
  const box = await handle.boundingBox();
  if (!box) throw new Error('no handle');

  await page.mouse.move(box.x + box.width / 2, box.y + 1);
  await page.mouse.down();
  await page.mouse.move(box.x + box.width / 2, box.y + 200, { steps: 8 });
  await expect(page.getByTestId('scrub-still').first()).toBeVisible();
  // The handle's own pill says the dragged time.
  await expect(handle).toContainText(/\d{1,2}:\d{2}/);
  await page.mouse.up();
  await expect(page).toHaveURL(/#\/live\?at=\d+$/);
});

test('on an upright tablet the grid’s scale stands too, and the off-screen playhead’s pill is at its top', async ({
  page,
}) => {
  // An upright tablet: the grid's timeline stands in a band above the pictures.
  await page.setViewportSize({ width: 768, height: 1024 });
  await page.goto('./#/live');
  await expect(tiles(page).first()).toBeVisible();
  await expect(scale(page)).toHaveAttribute('aria-orientation', 'vertical');
  await page.mouse.move(...(await centre(scale(page))));
  await page.mouse.wheel(0, 2000);
  const away = page.getByRole('button', { name: /, above\. Go to playhead$/ });
  await expect(away).toBeVisible();
  await away.click();
  await expect(away).toHaveCount(0);
});

test('a drag of the grid’s handle let go at live leaves no stills over the live tiles', async ({
  page,
}) => {
  await page.goto('./#/live');
  await expect(tiles(page).first()).toBeVisible();
  const handle = page.getByTestId('playhead');
  const box = await handle.boundingBox();
  if (!box) throw new Error('no handle');
  const x = box.x + box.width / 2;

  await page.mouse.move(x, box.y + 1);
  await page.mouse.down();
  await page.mouse.move(x, box.y + 200, { steps: 8 });
  await expect(page.getByTestId('scrub-still').first()).toBeVisible();
  // Back up past now, and let go there: live, with the tiles' own pictures.
  await page.mouse.move(x, box.y - 40, { steps: 8 });
  await page.mouse.up();
  await expect(page).toHaveURL(/#\/live$/);
  await expect(page.getByTestId('scrub-still')).toHaveCount(0);
});
