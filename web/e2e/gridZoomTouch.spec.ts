import { expect, test } from './fixtures';

/*
 * A tile of the grid pinches to zoom on a touch screen: run by the mobile and the
 * tablet project (playwright.config.ts). The mocked box has no picture, so the zoom is measured
 * on the box that holds the pictures.
 */

test('a tile pinches to zoom, the page keeps the swipe at 1×, and the badge resets it', async ({
  page,
}) => {
  await page.goto('./#/live');
  const gate = page.getByRole('figure', { name: 'Gate' });
  const region = gate.locator('[data-zoomable]');
  await expect(region).toBeVisible();
  // At 1× the page keeps the vertical swipe; zoomed, the touch is the tile's.
  expect(await region.evaluate((element) => getComputedStyle(element).touchAction)).toBe('pan-y');

  const box = await region.boundingBox();
  if (!box) throw new Error('no box');
  const session = await page.context().newCDPSession(page);
  // Ready when both fingers would land on the picture's button, not on a label over it.
  const fingerSpots = [box.x + box.width / 2 - 15, box.x + box.width / 2 + 15].map((x) => ({
    x,
    y: box.y + box.height / 2,
  }));
  await expect
    .poll(() =>
      page.evaluate(
        (spots) =>
          spots.every(({ x, y }) => document.elementFromPoint(x, y)?.hasAttribute('data-open')),
        fingerSpots,
      ),
    )
    .toBe(true);
  // Two fingers inside the tile (a tablet's tile is small), moving apart.
  const cx = box.x + box.width / 2;
  const cy = box.y + box.height / 2;
  const fingers = (spread: number) => [
    { x: cx - spread, y: cy, id: 1 },
    { x: cx + spread, y: cy, id: 2 },
  ];
  await session.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: fingers(15) });
  for (const spread of [25, 35, 45, 55]) {
    await session.send('Input.dispatchTouchEvent', {
      type: 'touchMove',
      touchPoints: fingers(spread),
    });
  }
  await session.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
  await expect(gate.getByTestId('zoom-badge')).toBeVisible();
  await expect
    .poll(() => region.locator('> div').evaluate((element) => element.style.transform))
    .toMatch(/scale\(/);
  expect(await region.evaluate((element) => getComputedStyle(element).touchAction)).toBe('none');
  await expect(page.getByRole('figure', { name: 'Yard' }).getByTestId('zoom-badge')).toHaveCount(0);

  // The reset is a target a finger can hit, and it does not open the tile.
  const reset = gate.getByRole('button', { name: 'Reset zoom of Gate' });
  // On a small tile it is drawn in a chip's square, its target still a finger's, grown into the
  // tile (down and left): 40 px in from its top right corner is still the reset, at any tile size.
  const size = await reset.boundingBox();
  if (!size) throw new Error('No reset button');
  const hit = await page.evaluate(
    ({ x, y }) => document.elementFromPoint(x, y)?.closest('button')?.getAttribute('aria-label'),
    { x: size.x + size.width - 40, y: size.y + 40 },
  );
  expect(hit).toBe('Reset zoom of Gate');
  await reset.tap();
  await expect(gate.getByTestId('zoom-badge')).toHaveCount(0);
  expect(new URL(page.url()).hash).toBe('#/live');
});
