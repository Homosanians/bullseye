import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * An (i) tip is drawn at the page's top level and placed against the screen (Floating UI): its
 * width is its own, never its narrow label column's, and it stays on the screen. The owner's
 * report (2026-10-30): the tip of "Button speed" in a camera's PTZ settings opened as a narrow
 * box, cut at the panel's edge.
 */

/** The camera's panel: docked beside the list on a wide screen, a modal one on a phone. */
function yardPanel(page: Page) {
  return page
    .getByRole('complementary', { name: 'Yard' })
    .or(page.getByRole('dialog', { name: 'Yard' }));
}

async function hoverButtonSpeedTip(page: Page) {
  await page.goto('./#/settings/cameras');
  // A table on a wide screen, a list on a phone.
  const cameras = page
    .getByRole('table', { name: 'Cameras' })
    .or(page.getByRole('list', { name: 'Cameras' }));
  await cameras.getByRole('button', { name: 'Yard' }).click();
  const camera = yardPanel(page);
  await camera.getByRole('tab', { name: 'Settings' }).click();
  const info = camera
    .getByRole('region', { name: 'PTZ' })
    .getByRole('button', { name: 'More about Button speed' });
  await info.scrollIntoViewIfNeeded();
  await info.hover();
  const tip = page.getByRole('tooltip');
  await expect(tip).toBeVisible();
  return { info, tip };
}

async function expectOnScreenAndWide(page: Page) {
  const { info, tip } = await hoverButtonSpeedTip(page);
  // Placed once Floating UI has measured it.
  await expect(tip).toHaveCSS('visibility', 'visible');
  const box = await tip.boundingBox();
  const viewport = page.viewportSize();
  if (!box || !viewport) throw new Error('no box');
  expect(box.width).toBeGreaterThan(200);
  expect(box.x).toBeGreaterThanOrEqual(0);
  expect(box.y).toBeGreaterThanOrEqual(0);
  expect(box.x + box.width).toBeLessThanOrEqual(viewport.width);
  expect(box.y + box.height).toBeLessThanOrEqual(viewport.height);
  // Drawn over the panel (a modal one on a phone), not under it.
  const onTop = await page.evaluate(
    ({ x, y }) => document.elementFromPoint(x, y)?.closest('[role="tooltip"]') !== null,
    { x: box.x + box.width / 2, y: box.y + box.height / 2 },
  );
  expect(onTop).toBe(true);
  // It is the button's description, and Escape closes it.
  await expect(info).toHaveAccessibleDescription(/\S/);
  await info.focus();
  await page.keyboard.press('Escape');
  await expect(tip).toBeHidden();
  // The panel around it stays open.
  await expect(yardPanel(page)).toBeVisible();
}

test('the Button speed tip is wider than its label column and lies on the screen', async ({
  page,
}) => {
  await expectOnScreenAndWide(page);
});

test.describe('on a phone', () => {
  test.use({ viewport: { width: 390, height: 844 } });

  test('the Button speed tip is wider than its label column and lies on the screen', async ({
    page,
  }) => {
    await expectOnScreenAndWide(page);
  });
});
