import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * A switch between HQ and LQ never leaves the tile without a picture element showing (the
 * owner's report of 2026-10-25: grey between two videos), on the mocked box. The box has no
 * picture to see, so this samples what is there: in Live, a video in front that is rendered; in
 * Playback, the recording's video that is rendered. That the held frame waits for the new
 * stream's first frame is in the unit tests (they have the frames); here are the structure, the
 * fade as the browser computes it, and none of it under reduced motion. Time is the page's clock,
 * run in steps; the tile is sampled between the steps.
 */

/** Whether a tile shows a picture element now: a rendered video in front (Live) or the recording's (Playback). */
function showing(tile: Locator) {
  return tile.evaluate((figure) => {
    const rendered = (element: Element | null) => {
      if (!element) return false;
      const style = getComputedStyle(element);
      const box = element.getBoundingClientRect();
      return (
        style.display !== 'none' &&
        style.visibility !== 'hidden' &&
        box.width > 0 &&
        box.height > 0 &&
        Number(style.opacity) > 0
      );
    };
    // Mid-fade the front is translucent, over the video it replaces; the one that is in front
    // counts as a picture element, and so does the other one (it is behind, still showing).
    const playback = figure.getAttribute('data-mode') === 'playback';
    return playback
      ? rendered(figure.querySelector('video[class*="tileRecorded"]'))
      : rendered(figure.querySelector('video[data-front]'));
  });
}

/** Presses a quality in the tile's bar, then samples the tile for `steps` steps of 20 ms of the page's clock. */
async function switchAndSample(page: Page, tile: Locator, quality: RegExp, steps = 15) {
  const seen: boolean[] = [];
  await tile.getByRole('radio', { name: quality }).check({ force: true });
  seen.push(await showing(tile));
  for (let step = 0; step < steps; step++) {
    await page.clock.runFor(20);
    seen.push(await showing(tile));
  }
  return seen;
}

for (const size of [
  { name: 'desktop', width: 1440, height: 900 },
  { name: 'phone', width: 390, height: 844 },
]) {
  test.describe(`at ${size.name} width`, () => {
    test.use({ viewport: { width: size.width, height: size.height } });

    test('switching quality on a tile in Live never leaves it without a picture element showing', async ({
      page,
    }) => {
      await page.clock.install();
      await page.goto('./#/live/gate');
      const tile = page.locator('figure[data-device="gate"]');
      await expect(tile.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
      await page.clock.runFor(500);
      expect(await showing(tile)).toBe(true);

      const down = await switchAndSample(page, tile, /Low quality/);
      const up = await switchAndSample(page, tile, /High quality/);

      expect([...down, ...up].every(Boolean)).toBe(true);
      expect(await tile.locator('video[data-front]').count()).toBe(1);
    });

    test('switching quality in Playback never leaves the one-camera view without its recording showing', async ({
      page,
    }) => {
      await page.clock.install();
      await page.goto(`./#/live/gate?at=${Date.now() - 80 * 60_000}`);
      const tile = page.locator('figure[data-device="gate"]');
      await expect(tile).toHaveAttribute('data-mode', 'playback');
      await page.clock.runFor(500);
      expect(await showing(tile)).toBe(true);

      const down = await switchAndSample(page, tile, /Low quality/);
      const up = await switchAndSample(page, tile, /High quality/);

      expect([...down, ...up].every(Boolean)).toBe(true);
    });
  });
}

test('the fade is 150 ms on the held frame and on the picture that takes over, and none under reduced motion', async ({
  page,
}) => {
  await page.goto(`./#/live/gate?at=${Date.now() - 80 * 60_000}`);
  const tile = page.locator('figure[data-device="gate"]');
  await expect(tile).toHaveAttribute('data-mode', 'playback');
  const read = (switching: boolean) =>
    tile.evaluate((figure, switched) => {
      const hold = figure.querySelector('[data-testid="preview-hold"]');
      // The live videos are not in front in Playback, and the first picture of a tile has no fade: only a switch does.
      const front = figure.querySelector('video[data-front]');
      // What the tile marks on a picture that takes over from another one.
      if (front && switched) front.setAttribute('data-fade', '');
      return {
        hold: hold ? getComputedStyle(hold).transitionDuration : null,
        front: front ? getComputedStyle(front).animationDuration : null,
      };
    }, switching);

  expect(await read(false)).toEqual({ hold: '0.15s, 0s', front: '0s' });
  expect(await read(true)).toEqual({ hold: '0.15s, 0s', front: '0.15s' });

  await page.emulateMedia({ reducedMotion: 'reduce' });

  expect(await read(true)).toEqual({ hold: '0s', front: '0s' });
});
