import type { Locator, Page } from '@playwright/test';
import { expect } from './fixtures';

/*
 * Camera settings opened from the one-camera view, with the zones drawn on its big picture (owner,
 * 2026-11-03). Shared by the desktop and the phone runs.
 */

/** Where a handle's centre lies on its picture, as shares of the picture (what the box stores). */
export async function shareOf(handle: Locator, picture: Locator) {
  const box = await handle.boundingBox();
  const frame = await picture.boundingBox();
  if (!box || !frame) throw new Error('not laid out');
  return {
    x: (box.x + box.width / 2 - frame.x) / frame.width,
    y: (box.y + box.height / 2 - frame.y) / frame.height,
  };
}

/** Opens Gate's camera view, its settings from the bar (`⋯` first on a phone), on the Zones tab. */
export async function openZonesOnTheView(page: Page, viaTray: boolean) {
  await page.goto('./#/live/gate');
  const figure = page.locator('figure[data-device="gate"][data-mode="live"]');
  const bar = figure.getByRole('toolbar', { name: 'Controls of Gate' });
  if (viaTray) await bar.getByRole('button', { name: 'More controls' }).click();
  await bar.getByRole('button', { name: 'Camera settings' }).click();
  const panel = page.getByRole('complementary', { name: 'Gate' });
  await panel.getByRole('tab', { name: 'Zones' }).click();
  await expect(page).toHaveURL(/#\/live\/gate\?settings=zones$/);
  const picture = figure.getByRole('group', { name: 'Zones on the picture' });
  await expect(picture.getByRole('button', { name: 'Corner 1 of Gate' })).toBeVisible();
  // Not in the panel's small box as well: one canvas, on the big picture.
  await expect(panel.getByRole('group', { name: 'Zones on the picture' })).toHaveCount(0);
  return { figure, panel, picture };
}

/** Drags a handle by the mouse by `dx`, `dy` pixels. */
export async function dragBy(page: Page, handle: Locator, dx: number, dy: number) {
  const box = await handle.boundingBox();
  if (!box) throw new Error('no handle');
  const x = box.x + box.width / 2;
  const y = box.y + box.height / 2;
  await page.mouse.move(x, y);
  await page.mouse.down();
  await page.mouse.move(x + dx, y + dy, { steps: 6 });
  await page.mouse.up();
}

/** The same corner, after a save, read from Devices' small picture of the camera's panel. */
export async function shareInDevices(page: Page, panelRole: 'complementary' | 'dialog') {
  await page.evaluate(() => {
    window.location.hash = '#/devices/gate';
  });
  const panel = page.getByRole(panelRole, { name: 'Gate' });
  await panel.getByRole('tab', { name: 'Zones' }).click();
  const picture = panel.getByRole('group', { name: 'Zones on the picture' });
  const corner = picture.getByRole('button', { name: 'Corner 1 of Gate' });
  await expect(corner).toBeVisible();
  await expect(panel.getByRole('button', { name: 'Edit on the full picture' })).toBeVisible();
  return shareOf(corner, picture);
}
