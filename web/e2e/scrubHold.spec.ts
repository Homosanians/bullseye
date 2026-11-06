import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * A fast drag of the event player's handle never shows the picture's grey background (the owner,
 * 2026-11-03). The drag plays another stream and the release the one wanted, so the video changes
 * source; the last frame is held on a canvas over it until the new source has one. The mocked box
 * has no picture to decode, so no frame can be read back: the page pretends its videos have a
 * decoded 640 x 360 picture (a canvas copy of an empty video draws nothing and does not fail), as
 * switchFade.spec.ts does. What is checked: the frame is held in the same task as the press, before
 * the browser can paint the empty video; the video is never hidden or faded while the handle
 * flies; and the hold's fade is the switch fade, none under reduced motion. That the hold waits
 * for the new source's first frame is in the unit tests (they have the frames).
 */

const NOW = new Date('2026-10-24T12:00:00Z');

async function pretendPictures(page: Page) {
  await page.addInitScript(() => {
    Object.defineProperty(HTMLMediaElement.prototype, 'readyState', {
      configurable: true,
      get: () => 4,
    });
    Object.defineProperty(HTMLVideoElement.prototype, 'videoWidth', { get: () => 640 });
    Object.defineProperty(HTMLVideoElement.prototype, 'videoHeight', { get: () => 360 });
  });
}

async function openPlayer(page: Page) {
  await page.clock.setFixedTime(NOW);
  await page.goto('./#/search?camera=gate');
  const region = page.getByRole('region', { name: 'Events' });
  await expect(region.getByText(/^[\d,]+\+? results?$/)).toBeVisible();
  const rows = region.locator('section[aria-label] > ul > li');
  const playable = rows.filter({ hasNotText: /Footage expired|Live view only/ });
  await playable.first().getByRole('button').first().click();
  // A dialog (a sheet on a phone), or the Events page's player pane on a wider screen.
  const player = page
    .getByRole('dialog', { name: 'Gate' })
    .or(page.getByRole('complementary', { name: 'Player' }).getByRole('region', { name: 'Gate' }));
  await expect(player).toBeVisible();
  await expect(player.getByRole('slider', { name: 'Position in the clip' })).toBeVisible();
  return player;
}

for (const width of [1280, 360]) {
  test.describe(`at ${String(width)} px`, () => {
    test.use({ viewport: { width, height: 800 } });

    test('pressing the handle far away holds the frame in the same task, shown over the whole picture', async ({
      page,
    }) => {
      await pretendPictures(page);
      await openPlayer(page);

      const now = await page.evaluate(() => {
        const slider = document.querySelector<HTMLElement>('[role="slider"]');
        const hold = document.querySelector<HTMLCanvasElement>('[data-testid="picture-hold"]');
        const video = document.querySelector<HTMLVideoElement>('video[aria-label^="Recording"]');
        if (!slider || !hold || !video) return null;
        const box = slider.getBoundingClientRect();
        const at = (fraction: number) => ({
          bubbles: true,
          pointerId: 1,
          pointerType: 'mouse',
          button: 0,
          clientX: box.left + box.width * fraction,
          clientY: box.top + box.height / 2,
        });
        slider.dispatchEvent(new PointerEvent('pointerdown', at(0.8)));
        // No paint can come between the press and here: what the next frame shows is this.
        const style = getComputedStyle(hold);
        const shown = hold.getBoundingClientRect();
        const picture = video.getBoundingClientRect();
        const result = {
          held: hold.hasAttribute('data-held'),
          visible: style.visibility === 'visible' && Number(style.opacity) === 1,
          copied: hold.width > 0 && hold.height > 0,
          covers:
            Math.abs(shown.left - picture.left) < 1 &&
            Math.abs(shown.top - picture.top) < 1 &&
            Math.abs(shown.width - picture.width) < 1 &&
            Math.abs(shown.height - picture.height) < 1,
        };
        slider.dispatchEvent(new PointerEvent('pointerup', at(0.8)));
        return result;
      });

      expect(now).toEqual({ held: true, visible: true, copied: true, covers: true });
    });

    test('a fast drag across the bar never hides or fades the video', async ({ page }) => {
      await pretendPictures(page);
      const player = await openPlayer(page);
      const slider = player.getByRole('slider', { name: 'Position in the clip' });
      const box = await slider.boundingBox();
      if (!box) throw new Error('the scrub bar has no box');

      // Sampled at every animation frame of the page while the handle flies.
      await page.evaluate(() => {
        const w = window as unknown as { __samples: boolean[]; __sampling: boolean };
        w.__samples = [];
        w.__sampling = true;
        const video = document.querySelector<HTMLVideoElement>('video[aria-label^="Recording"]');
        const sample = () => {
          if (!w.__sampling) return;
          const style = video ? getComputedStyle(video) : null;
          const rect = video?.getBoundingClientRect();
          w.__samples.push(
            style !== null &&
              style.display !== 'none' &&
              style.visibility !== 'hidden' &&
              Number(style.opacity) === 1 &&
              (rect?.width ?? 0) > 0 &&
              (rect?.height ?? 0) > 0,
          );
          requestAnimationFrame(sample);
        };
        requestAnimationFrame(sample);
      });
      const y = box.y + box.height / 2;
      await page.mouse.move(box.x + 2, y);
      await page.mouse.down();
      for (let step = 1; step <= 30; step++) {
        await page.mouse.move(box.x + 2 + ((box.width - 4) * step) / 30, y);
      }
      for (let step = 29; step >= 0; step--) {
        await page.mouse.move(box.x + 2 + ((box.width - 4) * step) / 30, y);
      }
      await page.mouse.up();
      const samples = await page.evaluate(() => {
        const w = window as unknown as { __samples: boolean[]; __sampling: boolean };
        w.__sampling = false;
        return w.__samples;
      });

      expect(samples.length).toBeGreaterThan(0);
      expect(samples.every(Boolean)).toBe(true);
    });
  });
}

test('the held frame fades out over the switch fade, and at once under reduced motion', async ({
  page,
}) => {
  await openPlayer(page);
  const fade = () =>
    page.evaluate(() => {
      const hold = document.querySelector('[data-testid="picture-hold"]');
      return hold ? getComputedStyle(hold).transitionDuration : null;
    });
  expect(await fade()).toMatch(/^0\.15s/);
  await page.emulateMedia({ reducedMotion: 'reduce' });
  expect(await fade()).toMatch(/^0s(, 0s)?$/);
});
