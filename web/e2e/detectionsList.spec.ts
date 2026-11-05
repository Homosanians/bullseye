import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

// The app's own default: the Feed starts on Alerts.
test.use({ feedChoice: null });

/*
 * The Feed's list and the event pictures: a picture's chip is the time
 * alone, with no mark; a row's second line is its source; a row's picture grows under the pointer
 * as Search's do and stays inside the list; the list runs on across days under day labels. Over
 * the mocked box, on a phone held upright (which has no Feed tab: its strip's pictures) and
 * on desktops.
 */

const panel = (page: Page) => page.getByRole('region', { name: 'Time' });

const noSidewaysScroll = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);

test.describe('a phone held upright', () => {
  test.use({ viewport: { width: 375, height: 812 } });

  test('its pictures show their time with no mark, and nothing scrolls sideways', async ({
    page,
  }) => {
    await page.goto('./?events=3000#/live/gate');
    const chip = page.locator('[data-still-caption]').first();
    await expect(chip).toBeVisible();
    expect(await chip.locator('svg').count()).toBe(0);
    await expect(chip).toHaveText(/\d/);
    expect(await noSidewaysScroll(page)).toBe(true);
  });
});

test.describe('a phone 360 px wide', () => {
  test.use({ viewport: { width: 360, height: 780 } });

  test("a strip picture shows its kind's glyph only for mixed kinds, at its top left, clear of the time chip", async ({
    page,
  }) => {
    await page.goto('./?events=3000#/live/gate');
    const thumbs = page.getByTestId('event-thumb');
    await expect(thumbs.first()).toBeVisible();
    // A picture of one event has no badge: its mark on the scale shows the kind.
    await expect(
      thumbs.and(page.locator(':not([data-hidden])')).locator('[data-kind-badge]'),
    ).toHaveCount(0);
    // A badge is only ever on a "+N" (one of mixed kinds).
    const thumb = thumbs.filter({ has: page.locator('[data-kind-badge]') }).first();
    await expect(thumb).toHaveAttribute('data-hidden', /\d/);
    const badge = thumb.locator('[data-kind-badge]');
    const chip = thumb.locator('[data-still-caption]');
    await expect(badge.locator('[data-kind-icon]')).toBeVisible();
    await expect(chip).toBeVisible();
    const [b, c, t] = await Promise.all([
      badge.boundingBox(),
      chip.boundingBox(),
      thumb.boundingBox(),
    ]);
    if (!b || !c || !t) throw new Error('no box');
    // Clear of the chip, and inside its picture, at the top left.
    const apart =
      b.x + b.width <= c.x ||
      c.x + c.width <= b.x ||
      b.y + b.height <= c.y ||
      c.y + c.height <= b.y;
    expect(apart).toBe(true);
    expect(b.x).toBeGreaterThanOrEqual(t.x);
    expect(b.y).toBeGreaterThanOrEqual(t.y);
    expect(b.x + b.width).toBeLessThan(t.x + t.width / 2);
    expect(b.y + b.height).toBeLessThan(t.y + t.height / 2);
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
      // The Feed opens on Alerts; Detections is one pick away.
      await expect(time.getByRole('list', { name: 'Alerts' })).toBeVisible();
      await time.getByRole('combobox', { name: 'Show' }).click();
      await page.getByRole('option', { name: 'Detections' }).click();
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
