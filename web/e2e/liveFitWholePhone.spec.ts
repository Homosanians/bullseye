import type { Locator } from '@playwright/test';
import { expect, test } from './fixtures';
import { openFitted, wholeTilesShown } from './liveFitWhole';

/*
 * "Fit whole tiles" on a phone held upright (project `mobile`): the grid's
 * one column shows only whole tiles above the bottom bar, and the arrows and a swipe across the
 * grid turn the pages.
 */

/** A finger moved across `target` from right to left (`forward`) or the other way. */
async function swipe(target: Locator, forward: boolean) {
  await target.evaluate((element, ahead) => {
    const box = element.getBoundingClientRect();
    const y = box.top + box.height / 2;
    const [from, to] = ahead ? [box.right - 20, box.left + 20] : [box.left + 20, box.right - 20];
    const at = (type: string, x: number) =>
      new PointerEvent(type, {
        bubbles: true,
        pointerId: 7,
        pointerType: 'touch',
        isPrimary: true,
        clientX: x,
        clientY: y,
      });
    const under = document.elementFromPoint(from, y) ?? element;
    under.dispatchEvent(at('pointerdown', from));
    under.dispatchEvent(at('pointerup', to));
  }, forward);
}

test('8 cameras on a phone are whole tiles, and the arrows and a swipe turn the pages', async ({
  page,
}) => {
  await openFitted(page, 8);
  const pages = page.getByRole('navigation', { name: 'Camera pages' });
  await expect(pages).toBeVisible();
  await expect(pages).toContainText('Page 1 of');
  const shown = await wholeTilesShown(page);
  expect(shown).toBeGreaterThan(0);
  expect(shown).toBeLessThan(8);
  // The bar is above the bottom bar, in sight.
  await expect(pages.getByRole('button', { name: 'Next page' })).toBeInViewport({ ratio: 1 });

  await pages.getByRole('button', { name: 'Next page' }).tap();
  await expect(pages).toContainText('Page 2 of');
  await wholeTilesShown(page);

  const grid = page.getByRole('list', { name: 'Cameras' });
  await swipe(grid, false);
  await expect(pages).toContainText('Page 1 of');
  await swipe(grid, true);
  await expect(pages).toContainText('Page 2 of');
  // The swipe opened no camera.
  await expect(page).toHaveURL(/#\/live$/);
});
