import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { fontsReady, settledBox } from './boxes';

/*
 * The time scroller's gestures with a mouse, on the vertical scale (Task 71): dragging the track
 * pans the window, the wheel scrolls it, Ctrl+wheel zooms, and a handle held at the end of the
 * track scrolls it further while the picture is previewed. The touch gestures are in
 * scrollerTouch.spec.ts (phone and tablet). The mocked box has no files to play: the preview
 * seeks are seen in the listings of segments they ask for (`window.__segmentLog`, main.tsx).
 */

const slider = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' });

/** What the scale shows now: its oldest moment, its newest and the playhead's. */
async function view(page: Page) {
  const scale = slider(page);
  const [top, span, now] = await Promise.all(
    ['data-top', 'data-span', 'aria-valuenow'].map(async (attribute) =>
      Number(await scale.getAttribute(attribute)),
    ),
  );
  return { top: top ?? 0, min: (top ?? 0) - (span ?? 0), now: now ?? 0, span: span ?? 0 };
}

async function boxOf(page: Page) {
  await fontsReady(page);
  return settledBox(slider(page));
}

test('dragging the track with the mouse pans the window under the pointer, and picks nothing', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const before = await view(page);
  const box = await boxOf(page);

  await page.mouse.move(box.x + 40, box.y + box.height / 2);
  await page.mouse.down();
  await page.mouse.move(box.x + 40, box.y + box.height / 2 - 120, { steps: 6 });
  // The window shows more of the past, by the time that 120 pixels are.
  await expect(page.getByTestId('pan-tip')).toBeVisible();
  const during = await view(page);
  expect(during.min).toBeLessThan(before.min);
  expect(during.span).toBe(before.span);
  await page.mouse.up();

  // Nothing was picked: still live, the address untouched.
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Live, /);
  await expect(page).toHaveURL(/#\/live\/gate$/);
  await expect(page.getByTestId('pan-tip')).toHaveCount(0);
  // A mouse stops where it lets go: no momentum.
  const stopped = await view(page);
  await expect.poll(async () => (await view(page)).top).toBe(stopped.top);
});

test('the wheel scrolls the window and Ctrl+wheel zooms it', async ({ page }) => {
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const box = await boxOf(page);
  await page.mouse.move(box.x + 40, box.y + box.height / 2);
  const before = await view(page);

  await page.mouse.wheel(0, 200);
  await expect.poll(async () => (await view(page)).min).toBeLessThan(before.min);

  const scrolled = await view(page);
  await page.keyboard.down('Control');
  await page.mouse.wheel(0, -100);
  await page.keyboard.up('Control');
  // A notch is one level finer: an hour to half an hour, once the zoom has settled.
  await expect.poll(async () => (await view(page)).span).toBeLessThan(scrolled.span);
  await expect.poll(async () => (await view(page)).span).toBe(30 * 60_000);
  // The page itself did not zoom.
  expect(await page.evaluate(() => window.visualViewport?.scale ?? 1)).toBe(1);
});

test('a handle held at the end of the track scrolls the window on, previewing the picture, and the release seeks once', async ({
  page,
}) => {
  // The scrolling at the end runs a frame at a time, and a slow frame scrolls less: the page's
  // clock is driven (below), so the frames are as many as the test says, on any machine.
  await page.clock.install();
  await page.goto('./?segmentDelay=250#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const box = await boxOf(page);

  // A click in the past plays from there; the mocked box has no files, and says so.
  await page.mouse.click(box.x + 40, box.y + box.height / 2);
  const tile = page.locator('figure[data-device="gate"]');
  await expect(tile).toContainText('The demo has no recordings to play.');
  const picked = await view(page);
  const startUrl = page.url();
  // The click's seek also made the other cameras' thumbnails list (they follow the picture), and
  // under load some of those listings are still open when the gate's own text is up. They are not
  // the preview's: let them end (the page's clock is driven, so run it) before the count begins.
  // The click asked for eight listings (the gate's and seven thumbnails'): wait until all eight
  // were asked and none is open. The page's clock is driven, so the listings only end as it runs:
  // the `runFor` inside the poll is what lets them end, a step at a time.
  await expect
    .poll(async () => {
      await page.clock.runFor(300);
      return page.evaluate(() => {
        const log = (window as unknown as { __segmentLog: { open: number; asked: string[] } })
          .__segmentLog;
        return log.asked.length >= 8 && log.open === 0;
      });
    })
    .toBe(true);
  await page.evaluate(() => {
    const log = (window as unknown as { __segmentLog: { asked: string[]; mostOpen: number } })
      .__segmentLog;
    log.asked.length = 0;
    log.mostOpen = 0;
  });

  // Take the handle where the playhead is, move off the spot, then hold it at the past end.
  const playhead = await page.getByTestId('playhead').boundingBox();
  if (!playhead) throw new Error('no playhead');
  await page.mouse.move(box.x + 40, playhead.y);
  await page.mouse.down();
  await page.mouse.move(box.x + 40, playhead.y + 40, { steps: 4 });
  await page.mouse.move(box.x + 40, box.y + box.height - 8, { steps: 6 });

  // The picture is a preview while it is dragged, and the label says so.
  await expect(tile.getByText(/^Preview · /)).toBeVisible();
  // The window goes on into the past by itself, the pointer still: half a second of frames at a
  // time, until it has gone ten minutes on.
  await expect
    .poll(async () => {
      await page.clock.runFor(500);
      return (await view(page)).min;
    })
    .toBeLessThan(picked.min - 10 * 60_000);
  const held = await view(page);
  expect(held.now).toBeLessThan(picked.now - 10 * 60_000);
  // Nothing was written to the address while dragging.
  expect(page.url()).toBe(startUrl);

  // The previews asked for the low quality, and at most one listing was open at a time.
  const log = await page.evaluate(
    () =>
      (window as unknown as { __segmentLog: { asked: string[]; mostOpen: number } }).__segmentLog,
  );
  expect(log.asked.length).toBeGreaterThan(0);
  expect(log.asked.every((url) => url.includes('stream=sub'))).toBe(true);
  expect(log.mostOpen).toBe(1);

  await page.mouse.up();
  // The release seeks once, to where the handle is, and the address says it.
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  const at = Number(new URL(page.url()).hash.split('at=')[1]);
  expect(at).toBeLessThan(picked.now - 10 * 60_000);
  await expect(tile.getByText(/^Playback · /)).toBeVisible();
  await expect(tile.getByText(/^Preview · /)).toHaveCount(0);
  // The exact picture is the wanted quality (high, the default), not the preview's.
  await expect
    .poll(() =>
      page.evaluate(() =>
        (window as unknown as { __segmentLog: { asked: string[] } }).__segmentLog.asked.some(
          (url) => url.includes('stream=main'),
        ),
      ),
    )
    .toBe(true);
});

/**
 * Holds the handle `pastPx` below the past end of the scale (the pointer is captured, so it is
 * reported outside the element) and says how many milliseconds the window took to go three hours
 * into the past.
 */
async function timeToScrollThreeHours(page: Page, pastPx: number): Promise<number> {
  await page.goto('./?segmentDelay=250#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const box = await boxOf(page);
  await page.mouse.click(box.x + 40, box.y + box.height / 2);
  await expect(page.locator('figure[data-device="gate"]')).toContainText(
    'The demo has no recordings to play.',
  );
  const picked = await view(page);
  const playhead = await page.getByTestId('playhead').boundingBox();
  if (!playhead) throw new Error('no playhead');
  const end = box.y + box.height;
  await page.mouse.move(box.x + 40, playhead.y);
  await page.mouse.down();
  await page.mouse.move(box.x + 40, playhead.y + 40, { steps: 4 });
  const startedAt = Date.now();
  await page.mouse.move(box.x + 40, end + pastPx, { steps: 6 });
  await expect
    .poll(async () => (await view(page)).min, { timeout: 15_000 })
    .toBeLessThan(picked.min - 3 * 60 * 60_000);
  const took = Date.now() - startedAt;
  await page.mouse.up();
  return took;
}

test('a handle held far past the end of the track scrolls the window much faster than one held just past it', async ({
  page,
}) => {
  const slow = await timeToScrollThreeHours(page, 10);
  const fast = await timeToScrollThreeHours(page, 300);
  expect(fast * 3).toBeLessThan(slow);
});

test('the wheel over the scroller never scrolls the grid behind it, not even once the window reaches live; over a tile it does', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1100, height: 420 });
  await page.goto('./#/live');
  await expect(page.getByTestId('track').first()).toBeVisible();
  // The grid scrolls itself, half a row at a time, when it has more rows than a screen
  // (patterns/live-timeline.md); the screen area around it does not scroll.
  const grid = page.locator('ul[aria-label="Cameras"]');
  const room = await grid.evaluate((element) => element.scrollHeight - element.clientHeight);
  expect(room).toBeGreaterThan(40);
  const scrolled = async () => ({
    grid: await grid.evaluate((element) => element.scrollTop),
    main: await page.locator('[data-live-main]').evaluate((element) => element.scrollTop),
    page: await page.evaluate(() => window.scrollY),
    screen: await page.locator('main').evaluate((element) => element.scrollTop),
  });

  const box = await boxOf(page);
  await page.mouse.move(box.x + 40, box.y + box.height / 2);
  const before = await view(page);
  await page.mouse.wheel(0, 200);
  await expect.poll(async () => (await view(page)).min).toBeLessThan(before.min);
  // Back toward now, and on past it: the window is at live and the wheel is simply consumed.
  for (let step = 0; step < 6; step++) await page.mouse.wheel(0, -400);
  await expect.poll(async () => (await view(page)).top).toBeGreaterThanOrEqual(before.top);
  await page.mouse.wheel(0, -400);
  expect(await scrolled()).toEqual({ grid: 0, main: 0, page: 0, screen: 0 });

  // Over a tile, the grid scrolls.
  const tile = await page
    .locator('ul[aria-label="Cameras"] figure[data-device]')
    .first()
    .boundingBox();
  await page.mouse.move((tile?.x ?? 0) + 20, (tile?.y ?? 0) + 20);
  await page.mouse.wheel(0, 100);
  await expect.poll(async () => (await scrolled()).grid).toBeGreaterThan(0);
});

test('Ctrl+wheel over the scroller on the grid zooms the scale and does not scroll or zoom the page', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1100, height: 420 });
  await page.goto('./#/live');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const box = await boxOf(page);
  await page.mouse.move(box.x + 40, box.y + box.height / 2);
  const before = await view(page);
  await page.keyboard.down('Control');
  await page.mouse.wheel(0, -100);
  await page.keyboard.up('Control');
  await expect.poll(async () => (await view(page)).span).toBeLessThan(before.span);
  expect(await page.evaluate(() => window.visualViewport?.scale ?? 1)).toBe(1);
  expect(await page.locator('main').evaluate((element) => element.scrollTop)).toBe(0);
});
