import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { pressOnBar } from './layout';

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

/** Picks a quality in the sheet of one camera's phone row: its own button live, a command of "⋯" in Playback. */
async function pickOnSheet(page: Page, bar: Locator, quality: RegExp) {
  const button = bar.getByRole('button', { name: /^Picture quality/ });
  if (await button.isVisible()) await button.click();
  else await pressOnBar(bar, 'Quality');
  const sheet = page.getByRole('dialog', { name: 'Quality' });
  await sheet.getByRole('menuitemradio', { name: quality }).click();
  await expect(sheet).toHaveCount(0);
}

/** The choice on the phone's row: in the live button's name, or the one checked in Playback's sheet. */
async function expectPicked(page: Page, bar: Locator, quality: RegExp) {
  const button = bar.getByRole('button', { name: /^Picture quality/ });
  if (await button.isVisible()) {
    const short = quality.test('Low quality') ? 'LQ' : 'HQ';
    await expect(button).toHaveAccessibleName(new RegExp(`^Picture quality, ${short}`));
    return;
  }
  await pressOnBar(bar, 'Quality');
  const sheet = page.getByRole('dialog', { name: 'Quality' });
  await expect(sheet.getByRole('menuitemradio', { name: quality })).toHaveAttribute(
    'aria-checked',
    'true',
  );
  await sheet.getByRole('button', { name: 'Close' }).click();
  await expect(sheet).toHaveCount(0);
}

/**
 * Presses a quality in the tile's bar, then samples the tile for `steps` steps of 20 ms of the
 * page's clock. On one camera's phone row the quality is a sheet, opened by its button in the row
 * live and by "⋯" in Playback.
 */
async function switchAndSample(page: Page, tile: Locator, quality: RegExp, steps = 15) {
  const seen: boolean[] = [];
  const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
  // The radio is visually hidden inside its segment: the segment is what a person presses.
  const segment = tile.locator('label', { has: page.getByRole('radio', { name: quality }) });
  const phone = (page.viewportSize()?.width ?? 0) < 600;
  if (phone) await pickOnSheet(page, bar, quality);
  else await segment.click();
  // The choice took. (The phone's is looked at after the samples: its sheet would be in their way.)
  if (!phone) await expect(tile.getByRole('radio', { name: quality })).toBeChecked();
  seen.push(await showing(tile));
  for (let step = 0; step < steps; step++) {
    await page.clock.runFor(20);
    seen.push(await showing(tile));
  }
  if (phone) await expectPicked(page, bar, quality);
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

/*
 * The mocked box has no picture, so a recorded video never has a frame. To run the hold in a real
 * browser anyway, the page pretends its videos have a decoded 640 x 360 picture while
 * `window.__frame` is true (a canvas copy of a video with nothing in it draws nothing, and does
 * not fail). The mocked box also says at once that it has nothing to play, which lets the hold go;
 * a switch is therefore sampled while it lasts, and a double switch within one task.
 */
async function pretendPictures(page: Page) {
  await page.addInitScript(() => {
    const w = window as unknown as { __frame: boolean };
    w.__frame = true;
    Object.defineProperty(HTMLMediaElement.prototype, 'readyState', {
      configurable: true,
      get: () => (w.__frame ? 4 : 0),
    });
    Object.defineProperty(HTMLVideoElement.prototype, 'videoWidth', { get: () => 640 });
    Object.defineProperty(HTMLVideoElement.prototype, 'videoHeight', { get: () => 360 });
  });
}

/** What the tile shows of a recording now: the held frame (rendered and visible) and the video's readyState. */
function recordingNow(tile: Locator) {
  return tile.evaluate((figure) => {
    const hold = figure.querySelector<HTMLCanvasElement>('[data-testid="preview-hold"]');
    const video = figure.querySelector<HTMLVideoElement>('video[class*="tileRecorded"]');
    const style = hold ? getComputedStyle(hold) : null;
    return {
      held:
        hold !== null &&
        hold.hasAttribute('data-held') &&
        style?.visibility === 'visible' &&
        Number(style.opacity) > 0,
      ready: (video?.readyState ?? 0) >= 2,
      width: hold?.width ?? -1,
    };
  });
}

test('across a switch in Playback, at every sample the held frame is shown or the recording has a frame; the copy is let go after', async ({
  page,
}) => {
  await pretendPictures(page);
  await page.clock.install();
  await page.goto(`./#/live/gate?at=${Date.now() - 80 * 60_000}`);
  const tile = page.locator('figure[data-device="gate"]');
  await expect(tile).toHaveAttribute('data-mode', 'playback');
  await page.clock.runFor(500);

  await tile.getByRole('radio', { name: /Low quality/ }).check({ force: true });
  const samples = [];
  for (let step = 0; step < 20; step++) {
    samples.push(await recordingNow(tile));
    await page.clock.runFor(15);
  }

  expect(samples.every((sample) => sample.held || sample.ready)).toBe(true);
  // The hold is over (the mocked box has nothing to play) and the fade has run: nothing is kept.
  await page.clock.runFor(500);
  expect((await recordingNow(tile)).width).toBe(0);
});

test('a second switch before the first has a frame keeps the hold', async ({ page }) => {
  await pretendPictures(page);
  await page.goto(`./#/live/gate?at=${Date.now() - 80 * 60_000}`);
  const tile = page.locator('figure[data-device="gate"]');
  await expect(tile).toHaveAttribute('data-mode', 'playback');
  await expect(tile.getByRole('radio', { name: /High quality/ })).toBeChecked();

  const after = await page.evaluate(() => {
    const w = window as unknown as { __frame: boolean };
    const radio = (label: string) =>
      document.querySelector<HTMLInputElement>(`input[type="radio"][aria-label^="${label}"]`);
    const canvas = document.querySelector<HTMLCanvasElement>('[data-testid="preview-hold"]');
    radio('Low quality')?.click();
    const first = { held: canvas?.hasAttribute('data-held'), width: canvas?.width };
    // The new source has no picture yet, and the other quality is asked for.
    w.__frame = false;
    radio('High quality')?.click();
    return { first, held: canvas?.hasAttribute('data-held'), width: canvas?.width };
  });

  expect(after.first.held).toBe(true);
  expect(after.held).toBe(true);
  expect(after.width).toBe(after.first.width);
});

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
