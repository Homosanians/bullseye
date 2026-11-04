import type { CDPSession, Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The time scroller's gestures with fingers, on the standing scale of the tablet held upright
 * (Task 71; the phone held upright is in phoneLayout.spec.ts): the
 * track dragged pans the window and a flick carries it on, the handle held at the end scrolls
 * it, and two fingers zoom. The touches are the browser's own, sent through the DevTools
 * protocol, so the page sees real pointer events with touch as their type. The mouse is in
 * scrollerGestures.spec.ts.
 */

const slider = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' });

async function view(page: Page) {
  const scale = slider(page);
  const [top, span, now] = await Promise.all(
    ['data-top', 'data-span', 'aria-valuenow'].map(async (attribute) =>
      Number(await scale.getAttribute(attribute)),
    ),
  );
  return { top: top ?? 0, min: (top ?? 0) - (span ?? 0), now: now ?? 0, span: span ?? 0 };
}

interface Point {
  x: number;
  y: number;
}

/** Fingers on the screen, one call for each change, as the DevTools protocol sends them. */
class Fingers {
  private constructor(private readonly cdp: CDPSession) {}

  static async on(page: Page): Promise<Fingers> {
    return new Fingers(await page.context().newCDPSession(page));
  }

  private async send(type: 'touchStart' | 'touchMove' | 'touchEnd', points: Point[]) {
    await this.cdp.send('Input.dispatchTouchEvent', {
      type,
      touchPoints: points.map((point, id) => ({ x: point.x, y: point.y, id })),
    });
  }

  down(...points: Point[]) {
    return this.send('touchStart', points);
  }

  move(...points: Point[]) {
    return this.send('touchMove', points);
  }

  up() {
    return this.send('touchEnd', []);
  }

  /** One finger from `from` to `to` in `steps` moves, a few milliseconds apart: a swipe. */
  async swipe(page: Page, from: Point, to: Point, steps: number) {
    await this.down(from);
    for (let step = 1; step <= steps; step++) {
      await this.move({
        x: from.x + ((to.x - from.x) * step) / steps,
        y: from.y + ((to.y - from.y) * step) / steps,
      });
      await page.waitForTimeout(12);
    }
  }

  /**
   * A swipe that lifts as it moves. The moves and the lift go out one after the other with no
   * wait of the test between them (a wait is a timer, and under load it can run long enough for
   * the lift to come more than 100 ms after the moves: that is a rest, and leaves no flick), and
   * the last move and the lift go together.
   */
  async flick(from: Point, to: Point, steps: number) {
    await this.down(from);
    for (let step = 1; step < steps; step++) {
      await this.move({
        x: from.x + ((to.x - from.x) * step) / steps,
        y: from.y + ((to.y - from.y) * step) / steps,
      });
    }
    await Promise.all([this.move(to), this.up()]);
  }
}

async function boxOf(page: Page) {
  const box = await slider(page).boundingBox();
  if (!box) throw new Error('the scale has no box');
  return box;
}

test('dragging the track with a finger pans the window 1:1, a flick carries it on, and nothing is picked', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  // The scale stands on the upright tablet too.
  await expect(slider(page)).toHaveAttribute('aria-orientation', 'vertical');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const box = await boxOf(page);
  expect(box.height).toBeGreaterThan(box.width);
  const before = await view(page);
  const fingers = await Fingers.on(page);

  // Up pulls the past in: the window moves under the finger, 1:1 (the scale is the height of the
  // box less 12 px of room at each end).
  const x = box.x + box.width / 2;
  const low = box.y + box.height - 30;
  const high = low - 100;
  await fingers.swipe(page, { x, y: low }, { x, y: high }, 10);
  await expect(page.getByTestId('pan-tip')).toBeVisible();
  const panned = await view(page);
  expect(panned.span).toBe(before.span);
  const moved = (100 / (box.height - 24)) * before.span;
  expect(Math.abs(before.top - panned.top - moved)).toBeLessThan(30_000);

  // A finger that rested before it lifted leaves the window where it is.
  await fingers.up();
  await expect(page.getByTestId('pan-tip')).toHaveCount(0);
  // (a flick would keep the tip, and the window would move on.)
  const rested = await view(page);
  await expect.poll(async () => (await view(page)).top).toBe(rested.top);

  // One that is moving as it lifts carries the window on, slowing, and then it stops.
  await fingers.flick({ x, y: low }, { x, y: high }, 10);
  const released = await view(page);
  await expect.poll(async () => (await view(page)).min).toBeLessThan(released.min - 60_000);
  await expect(page.getByTestId('pan-tip')).toHaveCount(0);

  // Nothing was picked.
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Live, /);
  await expect(page).toHaveURL(/#\/live\/gate$/);
});

test('a finger on the handle held at the end of the track scrolls the window on, and lifting it seeks once', async ({
  page,
}) => {
  await page.goto('./?segmentDelay=250#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const box = await boxOf(page);

  // A tap on the track picks the time there, and plays from it.
  await page.touchscreen.tap(box.x + box.width / 2, box.y + box.height / 2);
  const tile = page.locator('figure[data-device="gate"]');
  await expect(tile).toContainText('The demo has no recordings to play.');
  // The bar of Playback has come in, and moved the scroller: measure it again.
  await expect(page.getByRole('toolbar', { name: 'Controls of Gate' })).toBeVisible();
  const playing = await boxOf(page);
  const picked = await view(page);
  const startUrl = page.url();
  // The pick also made the other cameras' thumbnails list (they follow the picture), and under
  // load some of those listings are still open here. They are not the preview's: let them end
  // before the count begins.
  // The pick asked for a listing for the gate and for each thumbnail in view (3 on a phone, 5 on
  // a tablet): wait until those were asked and none is open. Here the clock is the browser's own,
  // so waiting is enough.
  await expect
    .poll(() =>
      page.evaluate(() => {
        const log = (window as unknown as { __segmentLog: { open: number; asked: string[] } })
          .__segmentLog;
        return log.asked.length >= 3 && log.open === 0;
      }),
    )
    .toBe(true);
  await page.evaluate(() => {
    const log = (window as unknown as { __segmentLog: { asked: string[]; mostOpen: number } })
      .__segmentLog;
    log.asked.length = 0;
    log.mostOpen = 0;
  });

  const playhead = await page.getByTestId('playhead').boundingBox();
  if (!playhead) throw new Error('no playhead');
  const x = playing.x + playing.width / 2;
  const handle = { x, y: playhead.y + playhead.height / 2 };
  const fingers = await Fingers.on(page);
  // Taken at the playhead, moved off the spot, then held at the bottom (past) end.
  await fingers.swipe(page, handle, { x, y: handle.y + 30 }, 4);
  await fingers.swipe(page, { x, y: handle.y + 30 }, { x, y: playing.y + playing.height - 10 }, 8);
  await expect(tile.getByText(/^Preview · /)).toBeVisible();

  // The finger is still; the window goes on into the past, and the handle with it.
  await expect
    .poll(async () => (await view(page)).min, { timeout: 8000 })
    .toBeLessThan(picked.min - 10 * 60_000);
  expect((await view(page)).now).toBeLessThan(picked.now - 10 * 60_000);
  expect(page.url()).toBe(startUrl);

  const log = await page.evaluate(
    () =>
      (window as unknown as { __segmentLog: { asked: string[]; mostOpen: number } }).__segmentLog,
  );
  expect(log.asked.length).toBeGreaterThan(0);
  expect(log.mostOpen).toBe(1);

  await fingers.up();
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  const at = Number(new URL(page.url()).hash.split('at=')[1]);
  expect(at).toBeLessThan(picked.now - 10 * 60_000);
  await expect(tile.getByText(/^Playback · /)).toBeVisible();
});

test('two fingers on the track zoom the scale, apart for finer', async ({ page }) => {
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const box = await boxOf(page);
  const x = box.x + box.width / 2;
  const middle = box.y + box.height / 2;
  const before = await view(page);
  const fingers = await Fingers.on(page);

  await fingers.down({ x, y: middle - 15 }, { x, y: middle + 15 });
  for (let step = 1; step <= 8; step++) {
    await fingers.move({ x, y: middle - 15 - step * 8 }, { x, y: middle + 15 + step * 8 });
    await page.waitForTimeout(12);
  }
  await fingers.up();

  // Fingers 30 px apart and then 158: over five times, so the span fell to under a third.
  await expect.poll(async () => (await view(page)).span).toBeLessThan(before.span);
  expect((await view(page)).span).toBeLessThanOrEqual(before.span / 3);
  // Nothing was picked.
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Live, /);
  await expect(page).toHaveURL(/#\/live\/gate$/);
});

test('a finger on the handle dragged from live puts the view in Playback with one step in the history, previews, and the release seeks once', async ({
  page,
}) => {
  await page.goto('./?segmentDelay=250#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const steps = await page.evaluate(() => window.history.length);
  const box = await boxOf(page);
  const x = box.x + box.width / 2;
  // In live the handle is at the top (now) end of the scale.
  const playhead = await page.getByTestId('playhead').boundingBox();
  if (!playhead) throw new Error('no playhead');
  const handle = { x, y: playhead.y + playhead.height / 2 };
  const fingers = await Fingers.on(page);

  // The first steps play the moment dragged to; the view is in Playback, the address has it.
  await fingers.swipe(page, handle, { x, y: handle.y + 50 }, 8);
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  const tile = page.locator('figure[data-device="gate"]');
  await expect(tile).toContainText('The demo has no recordings to play.');
  expect(await page.evaluate(() => window.history.length)).toBe(steps + 1);
  const entered = page.url();

  // Further steps are previews: the label says so and the address is not written.
  const at = await page.getByTestId('playhead').boundingBox();
  if (!at) throw new Error('no playhead');
  const from = { x, y: at.y + at.height / 2 };
  await fingers.swipe(page, from, { x, y: from.y + 40 }, 6);
  await expect(tile.getByText(/^Preview · /)).toBeVisible();
  expect(page.url()).toBe(entered);

  // Letting go seeks exactly: the address is replaced, no step is added.
  await fingers.up();
  await expect.poll(() => page.url()).not.toBe(entered);
  await expect(tile.getByText(/^Playback · /)).toBeVisible();
  expect(await page.evaluate(() => window.history.length)).toBe(steps + 1);

  // Back to live as usual.
  await page
    .getByRole('region', { name: 'Time' })
    .getByRole('button', { name: 'Back to live' })
    .click();
  await expect(page).toHaveURL(/#\/live\/gate$/);
});

test('a finger dragged on the standing scale of the grid pans the window and does not scroll the page', async ({
  page,
}) => {
  // Short enough that the grid scrolls on the tablet too.
  await page.setViewportSize({ width: page.viewportSize()?.width ?? 390, height: 480 });
  await page.goto('./#/live');
  await expect(slider(page)).toHaveAttribute('aria-orientation', 'vertical');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const main = page.locator('main');
  const room = await main.evaluate((element) => element.scrollHeight - element.clientHeight);
  expect(room).toBeGreaterThan(40);
  const box = await boxOf(page);
  const before = await view(page);
  const fingers = await Fingers.on(page);

  // Mostly up, a little sideways: a drag that would scroll the page anywhere else.
  const x = box.x + box.width / 2;
  const y = box.y + box.height - 20;
  await fingers.down({ x, y });
  for (let step = 1; step <= 8; step++) await fingers.move({ x: x + step * 2, y: y - step * 8 });
  await expect.poll(async () => (await view(page)).top).not.toBe(before.top);
  await fingers.up();
  expect(await main.evaluate((element) => element.scrollTop)).toBe(0);
  expect(await page.evaluate(() => window.scrollY)).toBe(0);
});

/** The centre of the first mark of the camera's events, once the box has told them. */
async function firstMark(page: Page): Promise<Point> {
  const mark = page.getByTestId('event-mark').first();
  await expect(mark).toBeVisible();
  const box = await mark.boundingBox();
  if (!box) throw new Error('the mark has no box');
  return { x: box.x + box.width / 2, y: box.y + box.height / 2 };
}

test('a finger that starts on a mark pans the scale and opens nothing', async ({ page }) => {
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const from = await firstMark(page);
  const before = await view(page);
  const fingers = await Fingers.on(page);

  // Up pulls the past in. It starts at the middle of a mark, which lies over the scale.
  await fingers.swipe(page, from, { x: from.x, y: from.y - 80 }, 10);
  // The pan went on past the first move: the scale took the touch from the mark and kept it.
  await expect.poll(async () => (await view(page)).top).toBeLessThan(before.top - 60_000);
  await fingers.up();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Live, /);
  await expect(page).toHaveURL(/#\/live\/gate$/);
});

test('two fingers, one of them on a mark, zoom the scale and open nothing', async ({ page }) => {
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const from = await firstMark(page);
  const before = await view(page);
  const fingers = await Fingers.on(page);

  await fingers.down(from, { x: from.x, y: from.y + 30 });
  for (let step = 1; step <= 8; step++) {
    await fingers.move(
      { x: from.x, y: from.y - step * 8 },
      { x: from.x, y: from.y + 30 + step * 8 },
    );
    await page.waitForTimeout(12);
  }
  await fingers.up();

  await expect.poll(async () => (await view(page)).span).toBeLessThan(before.span);
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(slider(page)).toHaveAttribute('aria-valuetext', /^Live, /);
  await expect(page).toHaveURL(/#\/live\/gate$/);
});
