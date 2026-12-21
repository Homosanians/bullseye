import type { Locator } from '@playwright/test';
import { expect, test } from './fixtures';
import { resultsTitle } from './layout';

/*
 * Hovering an event's picture loops its action, on the mocked box. The box
 * has no footage to show, so its recordings are kept on their way (`?recordings=wait`): the
 * preview's video stands over the still, waiting for a first frame that never comes, and the
 * still shows through it. That the video shows with its first frame, the clip's range and its
 * speed are in the unit tests (`hoverPreview.test.ts`, `useHoverPreview.test.tsx`).
 */

const NOW = new Date('2026-10-24T12:00:00Z');

test.use({ viewport: { width: 1280, height: 800 } });

const previews = (scope: Locator) => scope.locator('video[data-preview-video]');

/** Whether the hovered card previews within a while after the dwell (none where no footage is). */
async function previewsAfterDwell(card: Locator): Promise<boolean> {
  try {
    await expect(previews(card)).toHaveCount(1, { timeout: 1500 });
    return true;
  } catch {
    return false;
  }
}

test('hovering a Search card shows its video over the still after the dwell, one at a time, none after leaving', async ({
  page,
}) => {
  await page.clock.setFixedTime(NOW);
  await page.goto('./?recordings=wait#/search');
  const region = page.getByRole('region', { name: 'Events' });
  await expect(resultsTitle(region)).toBeVisible();
  const cards = region.locator('section[aria-label] > ul > li');
  /*
   * The two first cards whose camera recorded at the event (the mocked footage has holes, where
   * a picture keeps its still alone): each is hovered until it previews.
   */
  const playing: Locator[] = [];
  for (let index = 0; playing.length < 2 && index < 12; index++) {
    const card = cards.nth(index);
    const picture = card.locator('[data-still="picture"]');
    await expect(picture).toBeVisible();
    await page.mouse.move(2, 2);
    await expect(previews(page.locator('body'))).toHaveCount(0);
    await picture.hover();
    if (playing.length === 0) {
      // Not before the dwell: the still alone.
      expect(await previews(page.locator('body')).count()).toBe(0);
    }
    if (await previewsAfterDwell(card)) playing.push(card);
  }
  expect(playing).toHaveLength(2);
  const [first, second] = playing as [Locator, Locator];

  await page.mouse.move(2, 2);
  await expect(previews(page.locator('body'))).toHaveCount(0);
  await first.locator('[data-still="picture"]').hover();
  await expect(previews(first)).toHaveCount(1);
  // Over the still, which stays under it (no first frame yet: the video is still transparent).
  const still = first.locator('[data-still="picture"]');
  const video = previews(first);
  await expect(video).not.toHaveAttribute('data-shown');
  await expect(still.locator('img')).toBeVisible();
  const [stillBox, videoBox] = await Promise.all([still.boundingBox(), video.boundingBox()]);
  expect(videoBox).not.toBeNull();
  expect(stillBox).not.toBeNull();
  if (videoBox && stillBox) {
    expect(Math.abs(videoBox.x - stillBox.x)).toBeLessThan(1);
    expect(Math.abs(videoBox.width - stillBox.width)).toBeLessThan(1);
  }

  // Another picture's preview replaces it: one video in the whole page.
  await second.locator('[data-still="picture"]').hover();
  await expect(previews(second)).toHaveCount(1);
  await expect(previews(page.locator('body'))).toHaveCount(1);

  // Leaving stops it.
  await page.mouse.move(2, 2);
  await expect(previews(page.locator('body'))).toHaveCount(0);
});

test('under reduced motion a hover shows the still only', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.clock.setFixedTime(NOW);
  await page.goto('./?recordings=wait#/search');
  const region = page.getByRole('region', { name: 'Events' });
  const first = region.locator('section[aria-label] > ul > li').nth(0);
  await expect(first.locator('[data-still="picture"]')).toBeVisible();
  await first.locator('[data-still="picture"]').hover();
  // Well past the dwell.
  await page.waitForTimeout(1000);
  await expect(previews(page.locator('body'))).toHaveCount(0);
});
