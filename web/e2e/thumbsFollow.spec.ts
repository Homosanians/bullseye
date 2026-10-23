import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The thumbnails beside the large view follow the playback time (Task 84), on the mocked box.
 * The box has no files to play, so the pictures are not seen; the tiles' words, the sockets and
 * the listings of segments the recorded players ask for (`window.__segmentLog`, main.tsx) are.
 */

const AT = () => Date.now() - 3 * 3_600_000;
const thumbs = (page: Page) =>
  page.locator('ul[aria-label="Cameras"] figure[data-device]:not(:has(h2))');
const asked = (page: Page) =>
  page.evaluate(
    () => (window as unknown as { __segmentLog: { asked: string[] } }).__segmentLog.asked.length,
  );

test('in Playback the thumbnails show recorded, not live; seeking asks each camera once; the toggle in View options puts them live', async ({
  page,
}) => {
  await page.goto(`./#/live/gate?at=${AT()}`);
  await expect(page.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
  const others = thumbs(page);
  const count = await others.count();
  expect(count).toBeGreaterThan(1);
  await expect(page.locator('ul[aria-label="Cameras"] figure[data-mode="playback"]')).toHaveCount(
    count + 1,
  );
  for (let at = 0; at < count; at += 1) {
    await expect(others.nth(at)).toContainText(/Playback · \d{1,2}:\d{2}:\d{2} [AP]M/);
    await expect(others.nth(at)).not.toContainText('Live');
  }

  // One seek of the large view: at most one listing for each camera, thumbnails and large.
  await page.waitForTimeout(500);
  const before = await asked(page);
  await page.getByRole('button', { name: 'Forward 10 seconds' }).click();
  await expect(others.first()).toContainText(/Playback/);
  await page.waitForTimeout(1500);
  expect((await asked(page)) - before).toBeLessThanOrEqual(count + 1);

  await page.getByRole('button', { name: 'View options' }).click();
  await page.getByRole('switch', { name: 'Thumbnails follow the playback time' }).click();
  await expect(page.locator('ul[aria-label="Cameras"] figure[data-mode="playback"]')).toHaveCount(
    1,
  );
  await expect(others.first()).not.toContainText(/Playback/);
});
