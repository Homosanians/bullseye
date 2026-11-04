import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The gray offline bands on a phone (the `mobile` project: 390 x 844, touch): the one-camera view's
 * standing scale carries them without changing its row of controls or the header.
 */

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;

const timeOf = (page: Page) => page.getByRole('region', { name: 'Time' });
const labelsOf = (where: Page | Locator) => where.getByTestId('offline-band-label');

async function boxOf(locator: Locator) {
  const box = await locator.boundingBox();
  if (box === null) throw new Error('not on screen');
  return box;
}

test("on a phone a long outage fills the scale's width and its label stays in view", async ({
  page,
}) => {
  await page.goto(`./#/live/orchard?at=${String(Date.now() - 7 * HOUR)}`);
  const scroller = timeOf(page);
  await expect(scroller).toHaveAttribute('data-phone', '');
  const lost = labelsOf(page).filter({ hasText: 'Lost power' });
  await expect(lost).toHaveCount(1);
  await expect(lost).toBeVisible();
  const view = await boxOf(scroller);
  const band = await boxOf(page.getByTestId('offline-band').first());
  expect(band.width).toBeGreaterThanOrEqual(view.width * 0.95);
  const words = await boxOf(lost);
  expect(words.x).toBeGreaterThanOrEqual(view.x - 1);
  expect(words.x + words.width).toBeLessThanOrEqual(view.x + view.width + 1);
  expect(words.y).toBeGreaterThanOrEqual(view.y - 1);
  expect(words.y + words.height).toBeLessThanOrEqual(view.y + view.height + 1);
  // Centred along the band's part on screen (owner), unless that would cover the playhead's pill
  // (12 px either side of its line): then just clear of it, the least way.
  // The playhead may be off the view: then there is nothing to keep clear of.
  const playhead = page.getByTestId('playhead');
  const line = (await playhead.count()) > 0 ? (await boxOf(playhead)).y : Number.NaN;
  const centred = Math.abs(words.y + words.height / 2 - (band.y + band.height / 2)) <= 2;
  const besidePill =
    Math.abs(words.y + words.height - (line - 12)) <= 2 || Math.abs(words.y - (line + 12)) <= 2;
  expect(centred || besidePill).toBe(true);
});

test("on a phone a short outage's label keeps out of the picture beside it and the picture stays tappable", async ({
  page,
}) => {
  // A picture is whole or not drawn: nothing lies over it, the words neither.
  await page.goto(`./#/live/gate?at=${String(Date.now() - 115 * MINUTE)}`);
  const stopped = labelsOf(page).filter({ hasText: 'Server restarting' });
  await expect(stopped).toBeVisible();
  await expect(page.getByTestId('event-thumb').first()).toBeVisible();
  const spot = await stopped.evaluate((label) => {
    const words = label.getBoundingClientRect();
    const rects = [...document.querySelectorAll('[data-testid="event-thumb"]')].map((thumb) =>
      thumb.getBoundingClientRect(),
    );
    const overlaps = rects.some(
      (rect) =>
        rect.left < words.right &&
        words.left < rect.right &&
        rect.top < words.bottom &&
        words.top < rect.bottom,
    );
    // The picture nearest the words, at the middle of its part in the strip (its edge cuts it).
    const nearest = [...rects].sort(
      (a, b) =>
        Math.abs(a.top + a.height / 2 - words.top) - Math.abs(b.top + b.height / 2 - words.top),
    )[0];
    const strip = document.querySelector('[data-testid="event-strip"]')?.getBoundingClientRect();
    if (!nearest || !strip) throw new Error('no picture');
    const top = Math.max(nearest.top, strip.top);
    const bottom = Math.min(nearest.bottom, strip.bottom);
    return { overlaps, x: nearest.left + nearest.width / 2, y: (top + bottom) / 2 };
  });
  expect(spot.overlaps).toBe(false);
  const under = await page.evaluate(
    ({ x, y }) => document.elementFromPoint(x, y)?.closest('[data-testid="event-thumb"]') !== null,
    { x: spot.x, y: spot.y },
  );
  expect(under).toBe(true);
  // A tap there is the picture's: it plays its event, moving the view to the event's moment.
  const before = page.url();
  await page.touchscreen.tap(spot.x, spot.y);
  await expect.poll(() => page.url()).not.toBe(before);
});

test('on a phone the bands leave the one row of controls and the header as they are', async ({
  page,
}) => {
  await page.goto(`./#/live/gate?at=${String(Date.now() - 115 * MINUTE)}`);
  await expect(labelsOf(page).filter({ hasText: 'Server restarting' })).toBeVisible();
  const controls = page.getByRole('toolbar', { name: 'Controls of Gate' });
  const buttons = await controls.getByRole('button').all();
  const tops: number[] = [];
  for (const button of buttons) {
    if (await button.isVisible()) tops.push((await boxOf(button)).y);
  }
  expect(tops.length).toBeGreaterThan(2);
  // One row: every visible button starts at the same height (to the pixel or two).
  expect(Math.max(...tops) - Math.min(...tops)).toBeLessThanOrEqual(8);
  await expect(page.getByRole('button', { name: /Choose a day$/ })).toBeVisible();
});
