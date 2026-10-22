import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * Digital zoom of the one-camera view in a real browser, on the mocked box (which has no
 * picture: see src/video/mockLive.ts). The zoom is a transform of the box that holds the
 * pictures, so it is measured on the box itself; that the pictures stay lined up through a
 * hand-over is measured with the real hub (e2e-full).
 */

const region = (page: Page) => page.getByRole('group', { name: /^Picture of Gate/ });
const layer = (page: Page) => region(page).locator('> div');
const transform = (page: Page) => layer(page).evaluate((element) => element.style.transform);

test('the wheel zooms, a drag pans, the minimap follows, 0 resets, and a quality switch keeps the transform', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  const picture = region(page);
  await expect(picture).toBeVisible();
  expect(await transform(page)).toBe('');
  await expect(page.getByTestId('zoom-minimap')).toHaveCount(0);

  const box = await picture.boundingBox();
  if (!box) throw new Error('the picture has no box');
  const centre = { x: box.x + box.width / 2, y: box.y + box.height / 2 };

  // Wheel in at the centre.
  await page.mouse.move(centre.x, centre.y);
  await page.mouse.wheel(0, -600);
  await expect.poll(() => transform(page)).toMatch(/^translate\(.+\) scale\(\d/);
  const zoomed = await transform(page);
  expect(Number(/scale\(([\d.]+)\)/.exec(zoomed)?.[1])).toBeGreaterThan(2);

  // The map shows, with the viewport smaller than the map.
  const map = page.getByTestId('zoom-minimap');
  await expect(map).toBeVisible();
  const mapBox = await map.boundingBox();
  const viewport = await page.getByTestId('zoom-viewport').boundingBox();
  expect(viewport?.width).toBeLessThan((mapBox?.width ?? 0) * 0.6);

  // Drag the picture left: it pans, and the viewport moves right on the map.
  const before = viewport;
  await page.mouse.down();
  await page.mouse.move(centre.x - 120, centre.y - 40, { steps: 6 });
  await page.mouse.up();
  const panned = await transform(page);
  expect(panned).not.toBe(zoomed);
  const after = await page.getByTestId('zoom-viewport').boundingBox();
  expect(after?.x).toBeGreaterThan(before?.x ?? Infinity);

  // A quality switch keeps the transform: the box that carries it is not touched.
  await page
    .getByRole('toolbar', { name: 'Controls of Gate' })
    .getByRole('radio', { name: /Low quality/ })
    .check({ force: true });
  await expect(
    page.getByRole('toolbar', { name: 'Controls of Gate' }).getByRole('radio', { name: /Low/ }),
  ).toBeChecked();
  expect(await transform(page)).toBe(panned);

  // 0 resets, with the picture focused; the map goes.
  await picture.focus();
  await page.keyboard.press('0');
  expect(await transform(page)).toBe('');
  await expect(map).toHaveCount(0);
});

test('a double-click toggles 2.5× and the zoom control resets', async ({ page }) => {
  await page.goto('./#/live/gate');
  const picture = region(page);
  await picture.dblclick({ position: { x: 200, y: 150 } });
  await expect(page.getByRole('button', { name: 'Zoom', exact: true })).toHaveAttribute(
    'title',
    'Zoom, 2.5×',
  );

  await page.getByRole('button', { name: 'Zoom', exact: true }).click();
  await page.getByRole('button', { name: 'Reset', exact: true }).click();
  expect(await transform(page)).toBe('');
});
