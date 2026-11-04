import type { Page } from '@playwright/test';
import { fontsReady, settledBox } from './boxes';
import { expect, test } from './fixtures';

/*
 * The widest time the 12-hour clock writes, 11:41:03 PM, in the two pills of the time scroller:
 * the playhead's and the one under the pointer. Neither may be cut, and neither may leave the
 * scroller. The scale always stands, on a desktop, an upright
 * tablet and a phone.
 */

const scale = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' });

/** Yesterday at 23:41:03 in the browser's zone, which the demo box shows times in. */
function lateYesterday() {
  const day = new Date();
  day.setDate(day.getDate() - 1);
  return new Date(day.getFullYear(), day.getMonth(), day.getDate(), 23, 41, 3).getTime();
}

async function expectPillsFit(page: Page) {
  await page.goto(`./#/live/gate?at=${lateYesterday()}`);
  await expect(scale(page)).toBeVisible();
  await fontsReady(page);
  const track = await settledBox(scale(page));

  const playheadPill = page.getByTestId('playhead').locator('span');
  await expect(playheadPill).toHaveText('11:41:03 PM');
  const head = await settledBox(playheadPill);
  expect(head.x).toBeGreaterThanOrEqual(track.x - 1);
  expect(head.x + head.width).toBeLessThanOrEqual(track.x + track.width + 1);
  expect(head.y).toBeGreaterThanOrEqual(track.y - 1);
  expect(head.y + head.height).toBeLessThanOrEqual(track.y + track.height + 1);
  expect(await playheadPill.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true);

  // The pointer rests on the scale where it is bare: away from the playhead and its pill, and not
  // on the gap chip. In a gap the chip (a button with its own tooltip) lies beside the playhead,
  // and a pointer on it is on the chip, not on the track; the hover pill is the track's.
  await page
    .getByTestId('gap-chip')
    .waitFor({ timeout: 1500 })
    .catch(() => undefined);
  // The chip is there only when the moment is in a gap; boundingBox() would wait for it otherwise.
  const chip = page.getByTestId('gap-chip');
  const chipBox = (await chip.count()) > 0 ? await chip.first().boundingBox() : null;
  const covered = [chipBox, head].filter((box) => box !== null);
  const spots = [1 / 3, 1 / 2, 1 / 4, 2 / 3, 3 / 4, 1 / 8, 7 / 8].flatMap((along) =>
    [1 / 3, 1 / 2, 1 / 4, 3 / 4].map((across) => ({
      x: track.x + track.width * (along === 1 / 3 ? across : along),
      y: track.y + track.height * (along === 1 / 3 ? 1 / 3 : across),
    })),
  );
  const clear = (spot: { x: number; y: number }) =>
    covered.every(
      (box) =>
        spot.x < box.x - 8 ||
        spot.x > box.x + box.width + 8 ||
        spot.y < box.y - 8 ||
        spot.y > box.y + box.height + 8,
    );
  const bare = spots.find(clear);
  if (bare === undefined) throw new Error('no bare spot on the scale');
  await page.mouse.move(bare.x, bare.y);
  const pill = page.getByTestId('hover-pill');
  await expect(pill).toBeVisible();
  const time = pill.locator('span').first();
  await expect(time).toHaveText(/^\d{1,2}:\d{2}:\d{2} [AP]M$/);
  const hover = await settledBox(pill);
  expect(hover.x).toBeGreaterThanOrEqual(track.x - 1);
  expect(hover.x + hover.width).toBeLessThanOrEqual(track.x + track.width + 1);
  expect(await time.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true);
  return { hover, track };
}

test('the widest 12-hour time fits the playhead pill and the hover pill on the vertical scale', async ({
  page,
}) => {
  await expectPillsFit(page);
});

test.describe('on a phone held upright, where the scale stands', () => {
  test.use({ viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true });

  test('the widest 12-hour time fits the pills of the standing scale', async ({ page }) => {
    await expectPillsFit(page);
    await expect(scale(page)).toHaveAttribute('aria-orientation', 'vertical');
  });
});

test.describe('on an upright tablet, where the scale stands under the picture', () => {
  test.use({ viewport: { width: 768, height: 1024 }, hasTouch: true, isMobile: true });

  test('the widest 12-hour time fits the pills of the standing scale, inside the scale', async ({
    page,
  }) => {
    const { hover, track } = await expectPillsFit(page);
    await expect(scale(page)).toHaveAttribute('aria-orientation', 'vertical');
    expect(hover.y).toBeGreaterThanOrEqual(track.y - 1);
    expect(hover.y + hover.height).toBeLessThanOrEqual(track.y + track.height + 1);
  });
});
