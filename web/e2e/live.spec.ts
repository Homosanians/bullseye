import { expect, test } from './fixtures';

/*
 * The live grid in a real browser, on the mocked box. The mock has no picture (see
 * src/video/mockLive.ts): these tests are about the grid, the tiles' states and the browser's
 * real MediaSource being set up without an error. That the media core's output plays is
 * tested against the running stack, in e2e-full.
 */

test('the live grid is the landing page and shows a tile per camera, each saying its state', async ({
  page,
}) => {
  await page.goto('./');

  const grid = page.getByRole('list', { name: 'Cameras' });
  await expect(grid.getByRole('listitem')).toHaveCount(10);

  // The mocked box describes one camera's stream and has "no stream yet" for the others.
  const gate = grid.getByRole('figure', { name: 'Gate' });
  await expect(gate).toHaveAttribute('data-state', 'connecting');
  await expect(gate).toContainText('Connecting…');
  await expect(grid.getByRole('figure', { name: 'Yard' })).toContainText('Waiting for camera');
  await expect(grid.locator('[data-state="waiting"]')).toHaveCount(9);
  // The box has this camera as offline. Its tile asks for the stream all the same.
  await expect(grid.getByRole('figure', { name: 'Workshop' })).toContainText('Unreachable');
});

test('one camera live has "Hold to talk" right after the speaker; Playback and a camera that takes no voice have none', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
  await expect(bar.getByRole('button', { name: 'Hold to talk' })).toBeVisible();
  const next = await bar
    .locator('[data-slot="speaker"]')
    .evaluate((slot) => slot.nextElementSibling?.getAttribute('data-slot'));
  expect(next).toBe('talk');

  await page.goto(`./#/live/gate?at=${String(Date.now() - 2 * 3_600_000)}`);
  await expect(page.getByRole('button', { name: /^Playback speed/ }).first()).toBeVisible();
  await expect(page.getByRole('button', { name: 'Hold to talk' })).toHaveCount(0);

  // Porch has sound, and no speaker of its own to play a voice.
  await page.goto('./#/live/porch');
  await expect(
    page
      .getByRole('toolbar', { name: 'Controls of Porch' })
      .getByRole('button', { name: /^Turn sound/ }),
  ).toBeVisible();
  await expect(page.getByRole('button', { name: 'Hold to talk' })).toHaveCount(0);
});

test('the described stream gets a media source of its own in this browser', async ({ page }) => {
  await page.goto('./');
  const gate = page.getByRole('figure', { name: 'Gate' });

  // An object address on the front video is the media source the player made for the stream.
  await expect(gate.getByLabel('Live view of Gate')).toHaveAttribute('src', /^blob:/);
  await expect(gate.locator('video')).toHaveCount(2);
  // Muted, or the browser would not let it start by itself.
  expect(
    await gate
      .locator('video')
      .evaluateAll((videos: HTMLVideoElement[]) => videos.every((video) => video.muted)),
  ).toBe(true);
});

test('ten cameras on Auto at 1440 px fill the grid in whole rows, touching (seamless is the default)', async ({
  page,
}) => {
  await page.goto('./');
  const grid = page.getByRole('list', { name: 'Cameras' });
  const tiles = grid.getByRole('figure');
  await expect(tiles).toHaveCount(10);
  await expect(grid).toHaveAttribute('data-whole-rows', '');
  await expect(grid).not.toHaveAttribute('data-scrolls');

  const columns = Number(
    await grid.evaluate((list) => getComputedStyle(list).getPropertyValue('--live-columns')),
  );
  const boxes = await tiles.evaluateAll((elements) =>
    elements.map((element) => {
      const { x, y, width, height } = element.getBoundingClientRect();
      return { x, y, width, height };
    }),
  );
  const area = await grid.boundingBox();
  const [first, second] = boxes;
  const below = boxes[columns];
  const last = boxes.at(-1);
  if (!first || !second || !below || !last || !area) throw new Error('fewer tiles than expected');

  // Every camera on one screen, the tiles 16:9 and filling the grid's width, the rows their height
  // and touching, from the grid's top left (no strip on the right, no space
  // between the rows).
  const rowHeight = parseFloat(
    await grid.evaluate((list) => getComputedStyle(list).getPropertyValue('--live-row-height')),
  );
  expect(new Set(boxes.map((box) => Math.round(box.x))).size).toBe(columns);
  // 16:9, or within 10% of it where the rows fill the room exactly.
  for (const box of boxes) {
    expect(box.width / box.height).toBeGreaterThanOrEqual(1.59);
    expect(box.width / box.height).toBeLessThanOrEqual(1.97);
  }
  expect(rowHeight).toBeCloseTo(first.height, 0);
  expect(first.y - area.y).toBeCloseTo(0, 0);
  expect(first.x).toBeCloseTo(area.x, 0);
  const rightmost = Math.max(...boxes.map((box) => box.x + box.width));
  expect(rightmost).toBeCloseTo(area.x + area.width, 0);
  expect(last.y + last.height).toBeLessThanOrEqual(area.y + area.height + 1);
  expect(second.x - (first.x + first.width)).toBeCloseTo(0, 0);
  expect(below.y - first.y).toBeCloseTo(rowHeight, 0);
});
test('a phone gets one column, and never a tile narrower than 200 px', async ({ page }) => {
  await page.setViewportSize({ width: 520, height: 900 });
  await page.goto('./');
  const tiles = page.getByRole('list', { name: 'Cameras' }).getByRole('figure');
  await expect(tiles).toHaveCount(10);

  const widths = await tiles.evaluateAll((elements) =>
    elements.map((element) => element.getBoundingClientRect().width),
  );
  const lefts = await tiles.evaluateAll((elements) =>
    elements.map((element) => Math.round(element.getBoundingClientRect().x)),
  );

  expect(Math.min(...widths)).toBeGreaterThanOrEqual(200);
  expect(new Set(lefts).size).toBe(1);
});

test('a tile’s stream is switched from the keyboard', async ({ page }) => {
  await page.goto('./');
  const yard = page.getByRole('figure', { name: 'Yard' });
  const choice = yard.getByRole('radiogroup', { name: 'Stream of Yard' });
  await expect(choice.getByRole('radio', { name: 'Sub' })).toBeChecked();

  await choice.getByRole('radio', { name: 'Sub' }).focus();
  // The switch is quiet until the tile is pointed at or has the focus.
  await expect(choice).toHaveCSS('opacity', '1');
  await page.keyboard.press('ArrowRight');

  await expect(choice.getByRole('radio', { name: 'Main' })).toBeChecked();
  await expect(choice.getByRole('radio', { name: 'Main' })).toBeFocused();
  // Only this tile changed its stream.
  await expect(
    page.getByRole('figure', { name: 'Hall' }).getByRole('radio', { name: 'Sub' }),
  ).toBeChecked();
  // The state of the tile in use is said in the grid's one polite region.
  await expect(page.getByRole('status').filter({ hasText: 'Yard:' })).toHaveCount(1);
});

test('tiles scrolled out of view let go of their streams, and take them up again when they return', async ({
  page,
}) => {
  await page.setViewportSize({ width: 520, height: 420 });
  await page.goto('./');
  const grid = page.getByRole('list', { name: 'Cameras' });
  const gate = grid.getByRole('figure', { name: 'Gate' });
  const orchard = grid.getByRole('figure', { name: 'Orchard' });

  // The last camera starts below the fold: it has not connected at all.
  await expect(gate).toHaveAttribute('data-state', 'connecting');
  await expect(orchard).toHaveAttribute('data-state', 'paused');
  await expect(orchard).toContainText('Paused');

  await orchard.scrollIntoViewIfNeeded();
  await expect(orchard).toHaveAttribute('data-state', 'waiting');
  // Out of view for two seconds: the first tile's media source is released.
  await expect(gate).toHaveAttribute('data-state', 'paused', { timeout: 5000 });
  await expect(gate.locator('video[src]')).toHaveCount(0);

  await gate.scrollIntoViewIfNeeded();
  await expect(gate).toHaveAttribute('data-state', 'connecting');
});
