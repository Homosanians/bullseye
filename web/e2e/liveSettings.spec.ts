import type { Locator } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectBoxesKept, fontsReady, settledBoxes } from './boxes';

/*
 * Task 52 in a real browser, on the mocked box (which has no picture): a switch of quality
 * leaves one picture, in a tile whose size and label do not move; the folded column gives its
 * width back; seamless tiles close the grid up. That the old picture is gone from behind the new
 * one is the opaque background of the front video (see liveQuality.test.ts for the rule).
 */

/** Where a tile and its label are, and which of its videos is in front and what it paints. */
async function shape(tile: Locator) {
  return tile.evaluate((figure) => {
    const box = (element: Element | null) => {
      const { x, y, width, height } = (element ?? figure).getBoundingClientRect();
      return { x, y, width, height };
    };
    const fronts = Array.from(figure.querySelectorAll('video[data-front]'));
    return {
      tile: box(figure),
      caption: box(figure.querySelector('figcaption')),
      fronts: fronts.length,
      background: fronts[0] ? getComputedStyle(fronts[0]).backgroundColor : null,
    };
  });
}

/** The tile's box, and where its label starts (as a box without size), to compare within 1 px. */
async function places(tile: Locator) {
  const { tile: box, caption } = await shape(tile);
  return [
    [box.x, box.y, box.width, box.height],
    [caption.x, caption.y, 0, 0],
  ];
}

test('pressing the LQ/HQ buttons leaves one picture in front, and the tile and its label stay where they are', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  const tile = page.locator('figure[data-device="gate"]');
  await expect(tile.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
  await fontsReady(page);
  const placed = await settledBoxes(() => places(tile));

  await tile.getByRole('radio', { name: /Low quality/ }).check({ force: true });
  await tile.getByRole('radio', { name: /High quality/ }).check({ force: true });

  await expectBoxesKept(() => places(tile), placed, 'tile and label');
  const after = await shape(tile);
  expect(after.fronts).toBe(1);
  // The front picture fills its box with the tile's colour: nothing behind it shows round it.
  expect(after.background).not.toBe('rgba(0, 0, 0, 0)');
});

test('resting on a grid tile prepares its main stream without moving the tile or its label', async ({
  page,
}) => {
  await page.clock.install();
  await page.goto('./');
  const tile = page.getByRole('list', { name: 'Cameras' }).getByRole('figure', { name: 'Gate' });
  await expect(tile).toBeVisible();
  await fontsReady(page);
  const placed = await settledBoxes(() => places(tile));

  await tile.getByRole('button', { name: 'Show Gate large' }).hover();
  // The hover is rested on for 300 ms before the main stream is prepared: the page's clock, not ours.
  await page.clock.runFor(400);

  await expectBoxesKept(() => places(tile), placed, 'tile and label');
  const after = await shape(tile);
  expect(after.fronts).toBe(1);
  expect(after.background).not.toBe('rgba(0, 0, 0, 0)');
});

test('a folded column takes no width; its strip at the grid’s edge shows the button on hover and on focus', async ({
  page,
}) => {
  await page.goto('./');
  const grid = page.getByRole('list', { name: 'Cameras', exact: true });
  await expect(grid).toBeVisible();
  const open = (await grid.boundingBox())?.width ?? NaN;

  await page.getByRole('button', { name: 'Hide system status' }).click();
  const expand = page.getByRole('button', { name: 'Show system status' });

  const folded = (await grid.boundingBox())?.width ?? NaN;
  // The grid grew by the column and the gap that was between them.
  expect(folded).toBeGreaterThan(open + 280);
  const strip = await expand.boundingBox();
  const edge = await grid.boundingBox();
  expect(strip?.width).toBeCloseTo(24, 0);
  expect(strip?.height).toBeCloseTo(32, 0);
  expect(strip?.x).toBeCloseTo(edge?.x ?? NaN, 0);

  // Seen only on the strip, and on the keyboard's focus; it fades out when the pointer leaves.
  await page.mouse.move(700, 500);
  await expect(expand).toHaveCSS('opacity', '0');
  // Over the left edge of the grid, below the button: on a tile.
  await page.mouse.move((edge?.x ?? 0) + 8, (edge?.y ?? 0) + 120);
  await expect(expand).toHaveCSS('opacity', '0.85');
  await page.mouse.move(700, 500);
  await expect(expand).toHaveCSS('opacity', '0');
  await expand.focus();
  await page.keyboard.press('Tab');
  await page.keyboard.press('Shift+Tab');
  await expect(expand).toHaveCSS('opacity', '0.85');

  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
  await expand.click();
  await expect(page.getByRole('complementary', { name: 'System status' })).toBeVisible();
});

test('with the column folded, the left edge of the first tiles still takes its clicks', async ({
  page,
}) => {
  await page.addInitScript(() => {
    window.localStorage.setItem('bullseye.live.systemCards', 'folded');
  });
  await page.goto('./');
  const grid = page.getByRole('list', { name: 'Cameras', exact: true });
  await expect(grid).toBeVisible();
  const first = await grid.getByRole('figure').first().boundingBox();
  if (!first) throw new Error('no tile');
  const name = await grid.getByRole('figure').first().getAttribute('data-device');

  // Three pixels in, half way down: under where the strip would be.
  await page.mouse.click(first.x + 3, first.y + first.height / 2);

  await expect(page).toHaveURL(new RegExp(`#/live/${name}$`));
});

for (const width of [1280, 375]) {
  test(`at ${width} px a folded column leaves no sideways scroll`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await page.addInitScript(() => {
      window.localStorage.setItem('bullseye.live.systemCards', 'folded');
    });
    await page.goto('./');
    await expect(page.getByRole('list', { name: 'Cameras', exact: true })).toBeVisible();

    expect(
      await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
    ).toBe(true);
    if (width > 767) {
      await expect(page.getByRole('button', { name: 'Show system status' })).toBeVisible();
    }
  });
}

test('seamless tiles turned off from Settings put the gaps back in the live grid', async ({
  page,
}) => {
  await page.goto('./#/settings/general');
  await page.getByRole('switch', { name: 'Seamless tiles' }).click();
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('button', { name: 'Save' })).toHaveCount(0);

  await page.evaluate(() => {
    window.location.hash = '#/live';
  });
  const tiles = page.getByRole('list', { name: 'Cameras' }).getByRole('figure');
  await expect(tiles).toHaveCount(10);
  const first = await tiles.nth(0).boundingBox();
  const second = await tiles.nth(1).boundingBox();
  // The tile under the first: as many on as the grid has columns.
  const columns = Number(
    await page
      .getByRole('list', { name: 'Cameras' })
      .evaluate((list) => getComputedStyle(list).getPropertyValue('--live-columns')),
  );
  const below = await tiles.nth(columns).boundingBox();
  if (!first || !second || !below) throw new Error('fewer tiles than expected');

  // The rows are a gap apart, each tile 16:9 on its row's top.
  const rowHeight = parseFloat(
    await page
      .getByRole('list', { name: 'Cameras' })
      .evaluate((list) => getComputedStyle(list).getPropertyValue('--live-row-height')),
  );
  expect(second.x - (first.x + first.width)).toBeCloseTo(8, 0);
  expect(below.y - first.y).toBeCloseTo(rowHeight + 8, 0);
});
