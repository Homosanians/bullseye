import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll, resultsTitle } from './layout';

/*
 * The event player of Search over the mocked box: the scrub bar seeks, previous and next go
 * through the results, Download saves a file, and the player fits a phone and a desktop.
 */

const NOW = new Date('2026-10-24T12:00:00Z');

async function openPlayer(page: Page, query = '') {
  await page.clock.setFixedTime(NOW);
  await page.goto(`./${query}#/search?camera=gate`);
  const region = page.getByRole('region', { name: 'Events' });
  await expect(resultsTitle(region)).toBeVisible();
  const rows = region.locator('section[aria-label] > ul > li');
  const playable = rows.filter({ hasNotText: /Footage expired|Live view only/ });
  await playable.first().getByRole('button').first().click();
  // A dialog (a sheet on a phone), or the Events page's player pane on a wider screen.
  const player = page
    .getByRole('dialog', { name: 'Gate' })
    .or(page.getByRole('complementary', { name: 'Player' }).getByRole('region', { name: 'Gate' }));
  await expect(player).toBeVisible();
  return player;
}

for (const width of [1280, 360]) {
  test.describe(`at ${String(width)} px`, () => {
    test.use({ viewport: { width, height: 800 }, hasTouch: width < 600 });

    test('the scrub bar seeks where it is clicked and the timeline link follows', async ({
      page,
    }) => {
      const player = await openPlayer(page);
      const slider = player.getByRole('slider', { name: 'Position in the clip' });
      const before = Number(await slider.getAttribute('aria-valuenow'));
      const min = Number(await slider.getAttribute('aria-valuemin'));
      const max = Number(await slider.getAttribute('aria-valuemax'));
      // It plays from the lead-in (2 s) before the event, inside the camera's pre-roll (5 s).
      expect(before).toBe(min + 3000);

      const box = await slider.boundingBox();
      if (!box) throw new Error('the scrub bar has no box');
      expect(box.height).toBeGreaterThanOrEqual(43.5);
      if (width < 600) await page.touchscreen.tap(box.x + box.width / 2, box.y + box.height / 2);
      else await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);

      await expect
        .poll(async () => Number(await slider.getAttribute('aria-valuenow')))
        .toBeGreaterThan(min + (max - min) * 0.4);
      const now = Number(await slider.getAttribute('aria-valuenow'));
      expect(now).toBeLessThan(min + (max - min) * 0.6);
      await expect(player.getByRole('link', { name: 'Open in timeline' })).toHaveAttribute(
        'href',
        `#/live/gate?at=${String(now)}`,
      );
      await expectNoSidewaysScroll(page, `#/search with the player open at ${String(width)} px`);
    });

    test('previous and next event go through the results', async ({ page }) => {
      const player = await openPlayer(page);
      const link = player.getByRole('link', { name: 'Open in timeline' });
      const first = await link.getAttribute('href');

      await player.getByRole('button', { name: 'Previous event' }).click();
      await expect(link).not.toHaveAttribute('href', first ?? '');
      await player.getByRole('button', { name: 'Next event' }).click();
      await expect(link).toHaveAttribute('href', first ?? '');
    });

    test('at the last result a second Enter on the arrow presses nothing else', async ({
      page,
    }) => {
      const player = await openPlayer(page);
      const next = player.getByRole('button', { name: 'Next event' });
      const previous = player.getByRole('button', { name: 'Previous event' });
      // The arrow keeps the focus from one result to the next, so Enter goes on through them.
      await previous.focus();
      await page.keyboard.press('Enter');
      await expect(next).toBeEnabled();
      await expect(previous).toBeFocused();
      await next.focus();
      await page.keyboard.press('Enter');
      await expect(next).toBeDisabled();
      // The arrow says that it leads nowhere and keeps the focus, in a dialog and beside the results.
      await expect(next).toBeFocused();
      await page.keyboard.press('Enter');
      await expect(page.getByRole('dialog', { name: 'Add to case' })).toHaveCount(0);
      await expect(next).toBeFocused();

      // So the player's keys go on working there.
      await page.keyboard.press('[');
      await expect(next).toBeEnabled();
    });

    test('the wheel zooms the picture, with its badge, and the next event of the camera stays zoomed', async ({
      page,
    }) => {
      const player = await openPlayer(page);
      const picture = player.getByRole('group', { name: /^Picture of Gate/ });
      const box = await picture.boundingBox();
      if (box === null) throw new Error('The picture has no box.');
      await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
      await page.mouse.wheel(0, -400);
      const badge = player.getByTestId('zoom-badge');
      await expect(badge).toBeVisible();
      await expect(picture).toHaveAttribute('data-zoomed', '');
      const level = await badge.textContent();

      // The search is of one camera: the previous event is Gate's too.
      const link = player.getByRole('link', { name: 'Open in timeline' });
      const first = await link.getAttribute('href');
      await player.getByRole('button', { name: 'Previous event' }).click();
      await expect(link).not.toHaveAttribute('href', first ?? '');
      await expect(badge).toBeVisible();
      await expect(badge).toHaveText(level ?? '');
      await expect(picture).toHaveAttribute('data-zoomed', '');
    });

    test('a double-tap zooms the picture to 2.5×, with its badge, and the next event of the camera stays zoomed', async ({
      page,
    }) => {
      test.skip(width >= 600, 'A touch screen only.');
      const player = await openPlayer(page);
      const picture = player.getByRole('group', { name: /^Picture of Gate/ });
      const box = await picture.boundingBox();
      if (box === null) throw new Error('The picture has no box.');
      const x = box.x + box.width / 2;
      const y = box.y + box.height / 2;
      await page.touchscreen.tap(x, y);
      await page.touchscreen.tap(x, y);
      const badge = player.getByTestId('zoom-badge');
      await expect(badge).toBeVisible();
      await expect(badge).toHaveText('2.5×');
      await expect(picture).toHaveAttribute('data-zoomed', '');

      // The search is of one camera: the previous event is Gate's too.
      const link = player.getByRole('link', { name: 'Open in timeline' });
      const first = await link.getAttribute('href');
      await player.getByRole('button', { name: 'Previous event' }).tap();
      await expect(link).not.toHaveAttribute('href', first ?? '');
      await expect(badge).toHaveText('2.5×');
      await expect(picture).toHaveAttribute('data-zoomed', '');
    });

    test('download saves the clip as an mp4 named for the camera and the time', async ({
      page,
    }) => {
      const player = await openPlayer(page);
      const saved = page.waitForEvent('download');

      await player.getByRole('button', { name: 'Download clip' }).click();

      const download = await saved;
      expect(download.suggestedFilename()).toMatch(/^gate-\d{4}-\d{2}-\d{2}-\d{6}\.mp4$/);
      await expect(player.getByRole('button', { name: 'Download clip' })).toBeEnabled();
    });
  });
}

/*
 * The player's controls: one row of borderless
 * buttons of one size (play/pause, frames, speed; sound and quality on the right), the time beside
 * the bar, and previous/next, the download and the timeline in the frame's header. A touch screen
 * gets 44 px targets.
 */
for (const width of [375, 768, 1280, 1600]) {
  test.describe(`the event player's controls at ${String(width)} px`, () => {
    const touch = width < 1024;
    test.use({ viewport: { width, height: 900 }, hasTouch: touch, isMobile: touch });

    test('one playback row, the time beside the bar, the other actions in the header', async ({
      page,
    }) => {
      const player = await openPlayer(page, '?recordings=wait');
      const bar = player.getByRole('toolbar', { name: 'Player' });
      const play = bar.getByRole('button', { name: /^(Play|Pause)$/ });
      await expect(play).toBeEnabled();
      await expect(play).toHaveAttribute('title', /\(Space\)$/);

      // The row: play, frame back, frame forward, the speed; the quality last.
      const row = [
        play,
        bar.getByRole('button', { name: 'Previous frame' }),
        bar.getByRole('button', { name: 'Next frame' }),
        bar.getByRole('button', { name: /^Playback speed, / }),
        bar.getByRole('button', { name: /^Picture quality / }),
      ];
      const boxes = await Promise.all(row.map((each) => each.boundingBox()));
      const playerBox = await player.boundingBox();
      if (!playerBox) throw new Error('no player box');
      const min = touch ? 43.5 : 31.5;
      let left = -Infinity;
      for (const box of boxes) {
        if (!box) throw new Error('a control has no box');
        expect(box.x).toBeGreaterThan(left);
        left = box.x;
        expect(box.height).toBeGreaterThanOrEqual(min);
        expect(box.width).toBeGreaterThanOrEqual(min);
        // One line: every control on the first one's.
        expect(Math.abs(box.y - (boxes[0]?.y ?? 0))).toBeLessThan(1);
        expect(box.x + box.width).toBeLessThanOrEqual(playerBox.x + playerBox.width + 0.5);
      }
      // The icon buttons are one size.
      for (const box of boxes.slice(0, 3)) expect(box?.width).toBeCloseTo(boxes[0]?.width ?? 0, 0);
      await expect(bar.getByRole('button', { name: /^Playback speed, / })).toHaveText('1×');
      await expect(bar.getByRole('button', { name: /^Picture quality / })).toHaveText(/^(HQ|LQ)$/);
      for (const each of row) await expect(each).toHaveAttribute('title', /.+/);

      // The time: elapsed / length, on the bar's line.
      const slider = player.getByRole('slider', { name: 'Position in the clip' });
      const time = player.getByText(/^\d+:\d\d \/ \d+:\d\d$/);
      await expect(time).toBeVisible();
      const [sliderBox, timeBox] = await Promise.all([slider.boundingBox(), time.boundingBox()]);
      if (!sliderBox || !timeBox) throw new Error('no box');
      expect(timeBox.x).toBeGreaterThanOrEqual(sliderBox.x + sliderBox.width - 0.5);
      expect(timeBox.y + timeBox.height / 2).toBeGreaterThan(sliderBox.y);
      expect(timeBox.y + timeBox.height / 2).toBeLessThan(sliderBox.y + sliderBox.height);
      await expect(player.getByRole('button', { name: "Go to the event's start" })).toHaveCount(0);

      // The header: previous and next, the download and the timeline, out of the row.
      const header = player.getByRole('group', { name: 'Event actions' });
      const actions = [
        header.getByRole('button', { name: 'Previous event' }),
        header.getByRole('button', { name: 'Next event' }),
        header.getByRole('button', { name: 'Download clip' }),
        header.getByRole('link', { name: 'Open in timeline' }),
      ];
      const heading = player.getByRole('heading', { name: 'Gate' });
      const headingBox = await heading.boundingBox();
      if (!headingBox) throw new Error('no heading box');
      for (const each of actions) {
        const box = await each.boundingBox();
        if (!box) throw new Error('a header action has no box');
        expect(box.height).toBeGreaterThanOrEqual(min);
        // On the title's line.
        expect(box.y).toBeLessThan(headingBox.y + headingBox.height);
        expect(box.y + box.height).toBeGreaterThan(headingBox.y);
      }
      await expect(bar.getByRole('button', { name: 'Download clip' })).toHaveCount(0);
      await expectNoSidewaysScroll(page, `the event player at ${String(width)} px`);
    });
  });
}

for (const width of [1440, 1280, 768, 360]) {
  test.describe(`the event player's sound at ${String(width)} px`, () => {
    test.use({ viewport: { width, height: 800 }, hasTouch: width < 600 });

    test("it has Playback's speaker where the footage has sound, muted at first, and fits", async ({
      page,
    }) => {
      // Recordings on their way (never failing): the player is live, its footage listed.
      const player = await openPlayer(page, '?recordings=wait');
      const bar = player.getByRole('toolbar', { name: 'Player' });
      // The mocked Gate keeps sound in its footage.
      const speaker = bar.getByRole('button', { name: 'Turn sound on' });
      await expect(speaker).toBeVisible();
      await expect(speaker).toBeEnabled();
      const video = player.getByLabel('Recording of Gate');
      expect(await video.evaluate((element: HTMLVideoElement) => element.muted)).toBe(true);
      await speaker.click();
      await expect(bar.getByRole('button', { name: 'Turn sound off' })).toBeVisible();
      await expect
        .poll(() => video.evaluate((element: HTMLVideoElement) => element.muted))
        .toBe(false);
      // The bar stays inside the player, with nothing sideways.
      const [barBox, playerBox] = await Promise.all([bar.boundingBox(), player.boundingBox()]);
      if (!barBox || !playerBox) throw new Error('no box');
      expect(barBox.x).toBeGreaterThanOrEqual(playerBox.x);
      expect(barBox.x + barBox.width).toBeLessThanOrEqual(playerBox.x + playerBox.width + 0.5);
      await expectNoSidewaysScroll(page, 'the event player');
    });
  });
}
