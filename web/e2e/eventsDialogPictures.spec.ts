import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The "N camera events" dialog a folded mark opens shows each event's picture (
 * "in multiple events both on pc and mobile there should be snapshots in such window"): the strip's
 * still, or its placeholder, named for the event; beside the facts on a desktop, above them on a
 * phone held upright; whole, with nothing scrolling sideways. Over the mocked box (Gate).
 */

async function boxOf(locator: Locator) {
  const box = await locator.boundingBox();
  if (box === null) throw new Error('not on screen');
  return box;
}

/** Zooms the scale out (Ctrl+wheel) until a mark folds several events, and opens its dialog. */
async function openFold(page: Page) {
  await page.goto('./#/live/gate');
  const scale = page.getByRole('slider', { name: 'Time on the scale' });
  await expect(page.getByTestId('event-mark').first()).toBeVisible();
  const box = await boxOf(scale);
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  const fold = page.locator('[data-event-mark][data-count]').first();
  for (let step = 0; step < 6 && (await fold.count()) === 0; step += 1) {
    await page.keyboard.down('Control');
    await page.mouse.wheel(0, 300);
    await page.keyboard.up('Control');
    await page.waitForTimeout(400);
  }
  await expect(fold).toBeVisible();
  const count = Number(await fold.getAttribute('data-count'));
  await fold.click();
  const dialog = page.getByRole('dialog', { name: `${String(count)} camera events` });
  await expect(dialog).toBeVisible();
  return { dialog, count };
}

for (const [label, size, beside] of [
  ['a phone held upright', { width: 375, height: 812 }, false],
  ['a desktop', { width: 1280, height: 800 }, true],
] as const) {
  test.describe(`on ${label}`, () => {
    test.use({ viewport: size });

    test('every event of the dialog has its picture, whole, named for it, with nothing scrolling sideways', async ({
      page,
    }) => {
      const { dialog, count } = await openFold(page);
      const rows = dialog.getByRole('listitem');
      await expect(rows).toHaveCount(count);
      const frame = await boxOf(dialog);
      for (let index = 0; index < count; index += 1) {
        const row = rows.nth(index);
        await row.scrollIntoViewIfNeeded();
        const picture = row.getByRole('button', { name: /^.+ at .+\. Play from here$/ });
        await expect(picture).toBeVisible();
        // The strip's still or its placeholder: never an empty box.
        await expect(picture.locator('[data-still]')).toHaveCount(1);
        const shot = await boxOf(picture);
        const facts = await boxOf(row.locator('dl'));
        // Whole: inside the dialog across, at 16:9.
        expect(shot.x).toBeGreaterThanOrEqual(frame.x - 0.5);
        expect(shot.x + shot.width).toBeLessThanOrEqual(frame.x + frame.width + 0.5);
        expect(Math.abs(shot.width / shot.height - 16 / 9)).toBeLessThan(0.05);
        if (beside) {
          // Beside the facts, on their row.
          expect(facts.x).toBeGreaterThanOrEqual(shot.x + shot.width);
          expect(Math.abs(facts.y - shot.y)).toBeLessThanOrEqual(2);
        } else {
          // Above the facts.
          expect(facts.y).toBeGreaterThanOrEqual(shot.y + shot.height);
        }
        await expect(
          row.getByRole('button', { name: 'Play from here', exact: true }),
        ).toBeVisible();
      }
      // Nothing in the dialog, nor the page, scrolls sideways (a screen reader's 1 px words aside).
      const sideways = await page.evaluate(() =>
        [...document.querySelectorAll<HTMLElement>('[role="dialog"], [role="dialog"] *')]
          .filter((node) => node.clientWidth > 1 && node.scrollWidth > node.clientWidth + 1)
          .filter((node) => getComputedStyle(node).overflowX !== 'visible')
          .map((node) => node.className),
      );
      expect(sideways).toEqual([]);
      const pageSideways = await page.evaluate(
        () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
      );
      expect(pageSideways).toBeLessThanOrEqual(0);
    });

    test('a press on an event’s picture plays it, as its button does', async ({ page }) => {
      const { dialog } = await openFold(page);
      const before = page.url();
      await dialog
        .getByRole('listitem')
        .first()
        .getByRole('button', { name: /\. Play from here$/ })
        .click();
      await expect(dialog).toBeHidden();
      await expect.poll(() => page.url()).not.toBe(before);
    });
  });
}
