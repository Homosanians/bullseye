import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

// The app's own default: the Feed starts on Alerts.
test.use({ feedChoice: null });

/*
 * The Feed's list and the event pictures: a picture's chip is the time
 * alone, with no mark; a row's second line is its source; a row's picture grows under the pointer
 * as Search's do and stays inside the list; the list runs on across days under day labels. Over
 * the mocked box, on a phone held upright (which has no Feed tab: its events are cards beside
 * the scale, the words beside the picture) and on desktops.
 */

const panel = (page: Page) => page.getByRole('region', { name: 'Time' });

const noSidewaysScroll = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);

test.describe('a phone held upright', () => {
  test.use({ viewport: { width: 375, height: 812 } });

  test('its event cards say their words beside the picture, nothing lies over it, and nothing scrolls sideways', async ({
    page,
  }) => {
    await page.goto('./?events=3000#/live/gate');
    const cards = page.getByTestId('event-thumb');
    await expect(cards.first()).toBeVisible();
    await expect(cards.first().locator('time')).toHaveText(/\d/);
    for (const card of await cards.all()) {
      const picture = card.locator('[data-still]');
      await expect(picture.locator('svg')).toHaveCount(0);
      await expect(picture.locator('[data-still-caption]')).toHaveCount(0);
      const [p, w] = await Promise.all([
        picture.boundingBox(),
        card.getByTestId('event-card-words').boundingBox(),
      ]);
      if (!p || !w) throw new Error('no box');
      expect(w.x).toBeGreaterThanOrEqual(p.x + p.width - 1);
      expect(w.x + w.width).toBeLessThanOrEqual(375);
    }
    expect(await noSidewaysScroll(page)).toBe(true);
  });
});

test.describe('a phone 360 px wide', () => {
  test.use({ viewport: { width: 360, height: 780 } });

  test("a card of several events says how many and shows each kind's glyph among its words, inside the screen", async ({
    page,
  }) => {
    await page.goto('./?events=3000#/live/gate');
    const card = page.getByTestId('event-thumb').and(page.locator('[data-hidden]')).first();
    await expect(card).toHaveAttribute('data-hidden', /\d/);
    const words = card.getByTestId('event-card-words');
    await expect(words).toContainText(/\d+ events/);
    const glyphs = words.locator('[data-kind-icon]');
    await expect(glyphs.first()).toBeVisible();
    const kinds = await glyphs.evaluateAll((all) =>
      all.map((each) => each.getAttribute('data-kind-icon')),
    );
    expect(new Set(kinds).size).toBe(kinds.length);
    const [c, w] = await Promise.all([card.boundingBox(), words.boundingBox()]);
    if (!c || !w) throw new Error('no box');
    expect(w.x).toBeGreaterThanOrEqual(c.x);
    expect(w.x + w.width).toBeLessThanOrEqual(Math.min(c.x + c.width, 360) + 0.5);
    expect(await noSidewaysScroll(page)).toBe(true);
  });
});

for (const { width, height } of [
  { width: 1280, height: 800 },
  { width: 1920, height: 1080 },
]) {
  test.describe(`a desktop at ${String(width)} px`, () => {
    test.use({ viewport: { width, height } });

    test('the list runs across days, a row says its source alone, and a grown picture stays in the list', async ({
      page,
    }) => {
      await page.goto('./?events=3000#/live/gate');
      const time = panel(page);
      await time.getByRole('tab', { name: 'Feed' }).click();
      // The Feed opens on Detections (Alerts is no fixed list any more).
      await expect(time.getByRole('list', { name: 'Detections' })).toBeVisible();
      // The pointer leaves the list the menu was over: no row is grown at rest.
      await page.mouse.move(0, 0);
      const list = time.getByTestId('feed-list');
      await expect(list.getByRole('list', { name: 'Detections' })).toBeVisible();
      const rows = list.getByTestId('feed-row');
      await expect(rows.first()).toBeVisible();
      await expect(list.getByTestId('feed-day').first()).toBeVisible();
      // The kind's line leads with its glyph.
      await expect(rows.first().locator('[data-kind-icon]')).toBeVisible();
      // The second line is the source alone: no time, no dot.
      const words = rows.first().locator('[aria-hidden="true"]').last();
      await expect(words).not.toContainText('·');

      // The first row's picture, once it is there, grows under the pointer and stays in the list.
      const picture = rows.first().locator('[data-still="picture"]');
      await expect(picture).toBeVisible();
      const rest = await picture.boundingBox();
      await rows.first().hover();
      await expect
        .poll(async () => (await picture.boundingBox())?.width ?? 0)
        .toBeGreaterThan((rest?.width ?? 0) + 1);
      const grown = await picture.boundingBox();
      const room = await list.evaluate((node) => {
        const box = node.getBoundingClientRect();
        return {
          left: box.left + node.clientLeft,
          top: box.top + node.clientTop,
          right: box.left + node.clientLeft + node.clientWidth,
          bottom: box.top + node.clientTop + node.clientHeight,
        };
      });
      expect(grown?.x ?? 0).toBeGreaterThanOrEqual(room.left - 1);
      expect(grown?.y ?? 0).toBeGreaterThanOrEqual(room.top - 1);
      expect((grown?.x ?? 0) + (grown?.width ?? 0)).toBeLessThanOrEqual(room.right + 1);
      expect((grown?.y ?? 0) + (grown?.height ?? 0)).toBeLessThanOrEqual(room.bottom + 1);
      // Nothing scrolls sideways: neither the page nor the list.
      expect(await noSidewaysScroll(page)).toBe(true);
      expect(await list.evaluate((node) => node.scrollWidth <= node.clientWidth)).toBe(true);
      const chip = picture.locator('[data-still-caption]');
      expect(await chip.locator('svg').count()).toBe(0);
    });
  });
}
