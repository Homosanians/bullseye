import { expect, test } from './fixtures';
import { SCREENS, expectNoSidewaysScroll, expectScreenFits } from './layout';

/*
 * A tablet held upright, 768 x 1024 (playwright.config.ts, project `tablet`): the icon rail
 * stays, and no screen scrolls sideways.
 */

test('the navigation is the icon rail, its names tooltips', async ({ page }) => {
  await page.goto('./#/live');
  const rail = page.getByRole('navigation', { name: 'Main' });

  await expect(rail.getByRole('link')).toHaveCount(8);
  await expect(rail.getByRole('link', { name: 'Live' })).toHaveAttribute('title', 'Live');
  await expect(rail.getByRole('button', { name: 'More' })).toHaveCount(0);
  const box = await rail.boundingBox();
  expect(box?.width).toBeLessThan(80);
});

test('no screen scrolls sideways', async ({ page }) => {
  for (const screen of SCREENS) {
    await expectScreenFits(page, screen);
  }
});

test.describe('at the narrowest tablet, 600 px', () => {
  test.use({ viewport: { width: 600, height: 960 } });

  test('no screen scrolls sideways', async ({ page }) => {
    for (const screen of SCREENS) {
      await expectScreenFits(page, screen);
    }
  });

  // The Space limit's three choices scrolled storage sideways by 9 px.
  test("the Space limit's three choices fit their line and each stays whole", async ({ page }) => {
    await page.goto('./#/settings/storage');
    const group = page.getByRole('radiogroup', { name: 'Space limit as' });
    await expect(group).toBeVisible();
    const fit = await group.evaluate((track) => {
      const line = track.parentElement?.parentElement?.getBoundingClientRect();
      const box = track.getBoundingClientRect();
      // Each choice keeps its words and at least its padding (--space-1-5, 6 px) either side:
      // the longest never gives up more room than the others and runs into its neighbour.
      const words = Array.from(track.querySelectorAll('label')).map((label) => {
        const range = document.createRange();
        const text = Array.from(label.childNodes).find((node) => node.nodeType === Node.TEXT_NODE);
        if (text === undefined) return false;
        range.selectNodeContents(text);
        const at = range.getBoundingClientRect();
        const item = label.getBoundingClientRect();
        return at.left - item.left >= 5.5 && item.right - at.right >= 5.5;
      });
      return { inside: line !== undefined && box.right <= line.right + 0.5, words };
    });
    expect(fit.inside).toBe(true);
    expect(fit.words).toEqual([true, true, true]);
  });

  // ("the icon, as on the phone"): the bar's end did not fit, and its words are
  // never cut to "A c…": the health status is the phone's icon, its name and details on a tap.
  test("Live's top bar fits, its health status the phone's icon with its name", async ({
    page,
  }) => {
    await page.goto('./#/live');
    const health = page.getByRole('button', { name: /^System health: .+/ });
    await expect(health).toBeVisible();
    await expectNoSidewaysScroll(page, 'Live at 600 px');
    await expect(health.locator('[class*="healthIcon"] svg')).toBeVisible();
    await expect(health.locator('[class*="healthReason"]')).toBeHidden();
    // The mode button and View options keep their words.
    await expect(page.getByRole('button', { name: /^Mode: / })).toContainText('mode');
    const options = page.getByRole('button', { name: 'View options' });
    await expect(options).toContainText('View options');
    // The lines of the words themselves: the span is a flex item, a block, one box however it wraps.
    const lines = await options.locator('[class*="optionsButtonText"]').evaluate((span) => {
      const range = document.createRange();
      range.selectNodeContents(span);
      return new Set([...range.getClientRects()].map((rect) => Math.round(rect.top))).size;
    });
    expect(lines, 'View options on one line').toBe(1);

    await health.tap();
    const details = page.getByRole('region', { name: 'System health' });
    await expect(details).toBeVisible();
    const box = await details.boundingBox();
    expect(box?.x ?? -1, 'the details start on the screen').toBeGreaterThanOrEqual(0);
    expect((box?.x ?? 0) + (box?.width ?? 0)).toBeLessThanOrEqual(600);
  });
});

test('at 768 px the health status keeps its words, whole', async ({ page }) => {
  await page.goto('./#/live');
  const health = page.getByRole('button', { name: /^System health: .+/ });
  const reason = health.locator('[class*="healthReason"]');
  await expect(reason).toBeVisible();
  await expect(health.locator('[class*="healthIcon"]')).toBeHidden();
  expect(await reason.evaluate((words) => words.scrollWidth <= words.clientWidth)).toBe(true);
});

test('at 768 px a long camera name in the health status stays whole, the site cell giving way', async ({
  page,
}) => {
  await page.goto('./?varied=1&reconnecting=front-garden#/live');
  const health = page.getByRole('button', {
    name: 'System health: Front garden by the old gate: reconnecting',
  });
  const reason = health.locator('[class*="healthReason"]');
  await expect(reason).toHaveText('Front garden by the old gate: reconnecting');
  expect(await reason.evaluate((words) => words.scrollWidth <= words.clientWidth)).toBe(true);
  await expectNoSidewaysScroll(page, 'Live at 768 px with a long health reason');
});

test('held upright the one-camera view stacks: the picture, the standing scroller, the other cameras', async ({
  page,
}) => {
  await page.goto('./#/live/gate');

  // The scroller stands up.
  const scale = page.getByRole('slider', { name: 'Time on the scale' });
  await expect(scale).toHaveAttribute('aria-orientation', 'vertical');
  const picture = await page.locator('figure[data-device="gate"]').boundingBox();
  expect(picture?.width).toBeGreaterThan(600);
  const scroller = await page.getByRole('region', { name: 'Time' }).boundingBox();
  const scaleBox = await scale.boundingBox();
  const other = await page.locator('figure[data-device="yard"]').boundingBox();
  if (!picture || !scroller || !scaleBox || !other) throw new Error('not on screen');
  // Taller than wide, under the picture, the other cameras under it in their strip.
  expect(scaleBox.height).toBeGreaterThan(scaleBox.width);
  expect(scroller.y).toBeGreaterThanOrEqual(picture.y + picture.height - 1);
  expect(other.y).toBeGreaterThanOrEqual(scroller.y + scroller.height - 1);
  // The pictures beside the scale take the room: bigger than the desktop column's 96 px. The marks
  // follow the Feed's picker: All events, the camera's every event.
  const time = page.getByRole('region', { name: 'Time' });
  await time.getByRole('tab', { name: 'Feed' }).click();
  await time.getByRole('radiogroup', { name: 'Show' }).locator('label', { hasText: 'All' }).click();
  await time.getByRole('tab', { name: 'Timeline' }).click();
  await expect(page.getByTestId('event-thumb').first()).toBeVisible();
  const thumb = await page.getByTestId('event-thumb').first().boundingBox();
  expect(thumb?.width).toBeGreaterThan(96);
});

test('the live grid shows two or three to a row', async ({ page }) => {
  await page.goto('./#/live');
  const tiles = page.getByRole('list', { name: 'Cameras' }).locator('figure');
  await expect(tiles.first()).toBeVisible();
  const boxes = await tiles.evaluateAll((all) =>
    all.slice(0, 6).map((tile) => Math.round(tile.getBoundingClientRect().y)),
  );
  const inFirstRow = boxes.filter((y) => y === boxes[0]).length;
  expect(inFirstRow).toBeGreaterThanOrEqual(2);
  expect(inFirstRow).toBeLessThanOrEqual(3);
});

test('PTZ held upright: the pad and the presets stay inside the screen', async ({ page }) => {
  await page.goto('./#/live/yard');
  await page.getByRole('button', { name: 'PTZ', exact: true }).tap();
  const pad = page.getByRole('application', { name: 'PTZ pad' });
  await expect(pad).toBeVisible();
  await expectNoSidewaysScroll(page, 'tablet, one camera, PTZ shown');
  const box = await pad.boundingBox();
  const view = page.viewportSize();
  if (!box || !view) throw new Error('no boxes');
  expect(box.x + box.width).toBeLessThanOrEqual(view.width);
});

test('the View options open as a sheet, with no sideways scroll', async ({ page }) => {
  await page.goto('./#/live');
  await page.getByRole('button', { name: 'View options' }).tap();

  const sheet = page.getByRole('dialog', { name: 'View options' });
  await expect(sheet).toBeVisible();
  expect((await sheet.boundingBox())?.width).toBe(768);
  await expectNoSidewaysScroll(page, 'live, View options');
  expect(await sheet.evaluate((element) => element.scrollWidth <= element.clientWidth)).toBe(true);
});
