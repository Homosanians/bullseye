import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { fontsReady, settledBox } from './boxes';

/*
 * The smooth zoom of the time scroller with Ctrl+wheel (a trackpad's pinch arrives the same way):
 * the scale grows over a few frames around the pointer, settles on a level, and the page behind
 * never scrolls or zooms. The plain wheel still scrolls the time (scrollerGestures.spec.ts).
 */

const slider = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' });
/** Room above the scale's top end, as the scroller draws it. */
const INSET_PX = 12;

async function drawn(page: Page) {
  const scale = slider(page);
  const [top, span] = await Promise.all(
    ['data-top', 'data-span'].map(async (attribute) => Number(await scale.getAttribute(attribute))),
  );
  return { top: top ?? 0, span: span ?? 0 };
}

for (const where of ['#/live/gate', '#/live'] as const) {
  test(`Ctrl+wheel over the scale on ${where} zooms smoothly around the pointer and the page does not scroll`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 1100, height: 520 });
    await page.goto(`./${where}`);
    await expect(page.getByTestId('track').first()).toBeVisible();
    await fontsReady(page);
    const box = await settledBox(slider(page));
    const height = box.height - 2 * INSET_PX;
    const pointerY = box.y + box.height * 0.6;
    await page.mouse.move(box.x + 40, pointerY);
    // Away from now, so that the window is free to move both ways around the pointer.
    await page.mouse.wheel(0, 300);
    await expect.poll(async () => (await drawn(page)).top).toBeLessThan(Date.now() - 60_000);
    await page.waitForTimeout(300);

    const before = await drawn(page);
    const timeAtPointer = (view: { top: number; span: number }) =>
      view.top - ((pointerY - box.y - INSET_PX) / height) * view.span;
    const anchored = timeAtPointer(before);
    const scrolled = await page.evaluate(() => [
      window.scrollY,
      document.querySelector('main')?.scrollTop ?? 0,
    ]);

    await page.keyboard.down('Control');
    await page.mouse.wheel(0, -100);
    await page.keyboard.up('Control');

    // The span shrinks, and settles one level finer.
    await expect.poll(async () => (await drawn(page)).span).toBeLessThan(before.span);
    await expect
      .poll(async () => (await drawn(page)).span, { timeout: 3000 })
      .toBe(before.span / 2);
    const after = await drawn(page);
    // The time under the pointer stayed there, within one minor tick (a minute at half an hour).
    expect(Math.abs(timeAtPointer(after) - anchored)).toBeLessThan(60_000);

    // The page neither scrolled nor zoomed.
    expect(
      await page.evaluate(() => [window.scrollY, document.querySelector('main')?.scrollTop ?? 0]),
    ).toEqual(scrolled);
    expect(await page.evaluate(() => window.visualViewport?.scale ?? 1)).toBe(1);
  });
}

test('the zoom buttons say Ctrl+scroll zooms too', async ({ page }) => {
  await page.goto('./#/live/gate');
  const zoom = page.getByRole('group', { name: 'Zoom' });
  await expect(zoom.getByRole('button', { name: 'Zoom in' })).toHaveAttribute(
    'title',
    'Zoom in (Ctrl + scroll)',
  );
  await expect(zoom.getByRole('button', { name: 'Zoom out' })).toHaveAttribute(
    'title',
    'Zoom out (Ctrl + scroll)',
  );
});
