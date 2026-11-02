import type { Locator, Page } from '@playwright/test';
import { expect } from './fixtures';

/** Opens Gate's panel on its Zones tab and gives the panel and the picture with its zones. */
export async function openGateZones(page: Page, panelRole: 'complementary' | 'dialog') {
  await page.goto('./#/devices/gate');
  const panel = page.getByRole(panelRole, { name: 'Gate' });
  await panel.getByRole('tab', { name: 'Zones' }).click();
  const picture = panel.getByRole('group', { name: 'Zones on the picture' });
  await expect(picture.getByRole('button', { name: 'Corner 1 of Gate' })).toBeVisible();
  return { panel, picture };
}

/** Every corner handle of the picture is a target of at least 44 by 44 pixels. */
export async function expectHandlesOf44(picture: Locator) {
  const handles = picture.getByRole('button', { name: /^Corner \d+ of / });
  const count = await handles.count();
  expect(count).toBeGreaterThanOrEqual(3);
  for (let at = 0; at < count; at += 1) {
    const box = await handles.nth(at).boundingBox();
    expect(box?.width).toBeGreaterThanOrEqual(44);
    expect(box?.height).toBeGreaterThanOrEqual(44);
  }
}
