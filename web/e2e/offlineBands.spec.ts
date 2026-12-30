import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * Gray offline bands on the time scroller (the mocked box): Bullseye lost power until the footage
 * began six hours ago, and was stopped inside the gap two hours ago (both on every camera's
 * timeline and the grid's); Yard was disconnected for an hour ten hours ago (Yard's own timeline
 * only). A band's words show once, in its part on screen, and follow the view.
 */

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;

const scaleOf = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' });
const labelsOf = (where: Page | Locator) => where.getByTestId('offline-band-label');

async function boxOf(locator: Locator) {
  const box = await locator.boundingBox();
  if (box === null) throw new Error('not on screen');
  return box;
}

/**
 * Waits until the scale's window holds still. The page itself counts its frames: two reads from the test can fall within
 * one frame, and a window that glides then looks like one that rests.
 */
async function glideOver(scale: Locator) {
  await scale.evaluate(async (element) => {
    const nextFrame = () => new Promise((resolve) => requestAnimationFrame(resolve));
    let last = element.getAttribute('data-top');
    let still = 0;
    while (still < 5) {
      await nextFrame();
      const now = element.getAttribute('data-top');
      still = now === last ? still + 1 : 0;
      last = now;
    }
  });
}

test('the one-camera timeline shows Server restarting and Lost power bands, each with its words once', async ({
  page,
}) => {
  await page.goto(`./#/live/gate?at=${String(Date.now() - 115 * MINUTE)}`);
  await expect(page.getByTestId('track').first()).toBeVisible();
  const stopped = labelsOf(page).filter({ hasText: 'Server restarting' });
  await expect(stopped).toHaveCount(1);
  await expect(stopped).toBeVisible();
  // A press on the band is the scale's: the band takes none of its own.
  await expect(page.getByTestId('offline-band').first()).toHaveCSS('pointer-events', 'none');
  // The gray spans the whole timeline body: wider than the scale itself, out to the marks' edge.
  const fill = await boxOf(page.getByTestId('offline-band').first());
  const scale = await boxOf(scaleOf(page));
  expect(fill.width).toBeGreaterThanOrEqual(scale.width);
  // The playhead is in the gap: its chip and the band's words never cover each other.
  const chip = page.getByTestId('gap-chip');
  await expect(chip).toBeVisible();
  const [words, under] = [await boxOf(stopped), await boxOf(chip)];
  const apart =
    words.y + words.height <= under.y + 0.5 ||
    under.y + under.height <= words.y + 0.5 ||
    words.x + words.width <= under.x + 0.5 ||
    under.x + under.width <= words.x + 0.5;
  expect(apart).toBe(true);

  await page.goto(`./#/live/gate?at=${String(Date.now() - 7 * HOUR)}`);
  const lost = labelsOf(page).filter({ hasText: 'Lost power' });
  await expect(lost).toHaveCount(1);
  await expect(lost).toBeVisible();
  // Gate was never disconnected: no band of a camera's here.
  await expect(page.locator('[data-testid="offline-band"][data-kind="camera"]')).toHaveCount(0);
});

test('scrolling along a long band keeps its words in view, once', async ({ page }) => {
  // Orchard keeps a day of footage from two weeks ago, so its window scrolls back past the band.
  await page.goto(`./#/live/orchard?at=${String(Date.now() - 7 * HOUR)}`);
  const scale = scaleOf(page);
  const lost = labelsOf(page).filter({ hasText: 'Lost power' });
  await expect(lost).toBeVisible();
  const box = await boxOf(scale);
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  for (const delta of [120, 120, -300, -150]) {
    const before = await scale.getAttribute('data-top');
    await page.mouse.wheel(0, delta);
    await expect.poll(() => scale.getAttribute('data-top')).not.toBe(before);
    await glideOver(scale);
    await expect(lost).toHaveCount(1);
    // The words, the band's gray they lie in and the playhead, read in one frame.
    const { words, bands, times, line } = await lost.evaluate((element) => {
      const rectOf = (one: Element) => {
        const rect = one.getBoundingClientRect();
        return { top: rect.top, bottom: rect.bottom };
      };
      const scale = document.querySelector('[role="slider"][aria-label="Time on the scale"]');
      return {
        words: rectOf(element),
        bands: [...document.querySelectorAll('[data-testid="offline-band"]')].map(rectOf),
        // The scale's time labels ("12:30 PM", "1 PM"), its own spans.
        times: [...(scale?.children ?? [])]
          .filter((one) => /^\d{1,2}(:\d\d)?\s?(AM|PM)?$/.test(one.textContent.trim()))
          .map(rectOf),
        // The playhead may be off the view: then there is nothing to keep clear of.
        line:
          document.querySelector('[data-testid="playhead"]')?.getBoundingClientRect().top ?? null,
      };
    });
    expect(words.top).toBeGreaterThanOrEqual(box.y - 1);
    expect(words.bottom).toBeLessThanOrEqual(box.y + box.height + 1);
    const home = bands.find((band) => words.top >= band.top - 1 && words.bottom <= band.bottom + 1);
    expect(home).toBeDefined();
    // Centred along the band's part on screen (owner): one camera's standing scale always has its
    // pictures, so the words lie on their side, centred. On the scale's side they
    // are moved to the nearest gap between time labels, hiding none; and clear of the playhead's
    // pill (12 px either side of its line) and the gap's chip (64 px its way), the least way.
    expect(times.length).toBeGreaterThan(0);
    const hidesNone = times.every(
      (time) => words.bottom <= time.top + 0.5 || words.top >= time.bottom - 0.5,
    );
    const middle = (one: { top: number; bottom: number }) => (one.top + one.bottom) / 2;
    const centred = home !== undefined && Math.abs(middle(words) - middle(home)) <= 2;
    const edges = line === null ? [] : [line - 64, line - 12, line + 12, line + 64];
    const besideThem = edges.some(
      (edge) => Math.abs(words.bottom - edge) <= 2 || Math.abs(words.top - edge) <= 2,
    );
    expect(centred || besideThem || hidesNone).toBe(true);
  }
});

test('a camera disconnect shows on its own camera only', async ({ page }) => {
  const at = Date.now() - 9.5 * HOUR;
  await page.goto(`./#/live/yard?at=${String(at)}`);
  await expect(labelsOf(page).filter({ hasText: 'Camera disconnected' })).toBeVisible();
  await page.goto(`./#/live/gate?at=${String(at)}`);
  await expect(scaleOf(page)).toBeVisible();
  // Nothing to wait for that would show: give the bands' ask (300 ms after the view rests) its time.
  await page.waitForTimeout(1000);
  await expect(labelsOf(page).filter({ hasText: 'Camera disconnected' })).toHaveCount(0);
});

test('the grid timeline shows the box-wide bands only', async ({ page }) => {
  await page.goto(`./#/live?at=${String(Date.now() - 115 * MINUTE)}`);
  const grid = page.getByTestId('grid-scroller');
  await expect(labelsOf(grid).filter({ hasText: 'Server restarting' })).toBeVisible();
  await expect(grid.locator('[data-testid="offline-band"][data-kind="bullseye"]')).not.toHaveCount(
    0,
  );

  // Yard's disconnect is Yard's: the grid of several cameras has none.
  await page.goto(`./#/live?at=${String(Date.now() - 9.5 * HOUR)}`);
  await expect(grid.getByRole('slider', { name: 'Time on the scale' })).toBeVisible();
  await page.waitForTimeout(1000);
  await expect(grid.locator('[data-testid="offline-band"][data-kind="camera"]')).toHaveCount(0);
  await expect(labelsOf(grid).filter({ hasText: 'Camera disconnected' })).toHaveCount(0);
});

test('on a phone the words of a band never lie over an event picture beside it, and the picture stays tappable', async ({
  page,
}) => {
  // Gate's vehicle two hours ago has its picture beside the short "Server restarting" band just after it.
  // A picture is whole or not drawn: the words keep out of it.
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(`./#/live/gate?at=${String(Date.now() - 115 * MINUTE)}`);
  const stopped = labelsOf(page).filter({ hasText: 'Server restarting' });
  await expect(stopped).toBeVisible();
  await expect(page.getByTestId('event-thumb').first()).toBeVisible();
  const { overlaps, underIsThumb } = await stopped.evaluate((label) => {
    const words = label.getBoundingClientRect();
    const thumbs = [...document.querySelectorAll('[data-testid="event-thumb"]')];
    const overlaps = thumbs.some((thumb) => {
      const rect = thumb.getBoundingClientRect();
      return (
        rect.left < words.right &&
        words.left < rect.right &&
        rect.top < words.bottom &&
        words.top < rect.bottom
      );
    });
    // A tap in the middle of the part in the strip of the picture nearest the words reaches it.
    const nearest = thumbs
      .map((thumb) => thumb.getBoundingClientRect())
      .sort(
        (a, b) =>
          Math.abs(a.top + a.height / 2 - words.top) - Math.abs(b.top + b.height / 2 - words.top),
      )[0];
    const strip = document.querySelector('[data-testid="event-strip"]')?.getBoundingClientRect();
    const under =
      nearest &&
      strip &&
      document.elementFromPoint(
        nearest.left + nearest.width / 2,
        (Math.max(nearest.top, strip.top) + Math.min(nearest.bottom, strip.bottom)) / 2,
      );
    return {
      overlaps,
      underIsThumb: under?.closest('[data-testid="event-thumb"]') !== null,
    };
  });
  expect(overlaps).toBe(false);
  expect(underIsThumb).toBe(true);
});

/*
 * The owner's case (2026-11-04: several labels stacked "feels wrong"): Porch away for 26 minutes,
 * the server restarted twice inside it (deploys), said as the box would, on the events socket. One
 * gap, one label, the cause that explains it, and what happened in it on hover or a tap.
 */
test('a gap of overlapping causes shows one label, and its details on hover', async ({ page }) => {
  const from = Date.now() - 14 * HOUR;
  await page.goto(`./#/live/porch?at=${String(from + 13 * MINUTE)}`);
  await expect(page.getByRole('slider', { name: 'Time on the scale' })).toBeVisible();
  await page.waitForFunction(
    () => typeof (window as unknown as { __cameraSays?: unknown }).__cameraSays === 'function',
  );
  await page.evaluate((startMs) => {
    const iso = (ms: number) => new Date(ms).toISOString();
    const says = (window as unknown as { __cameraSays: (event: unknown) => boolean }).__cameraSays;
    const minute = 60_000;
    says({
      id: 'owner-porch-away',
      source: 'system',
      kind: 'camera_offline',
      cameraId: 'porch',
      severity: 'error',
      start: iso(startMs),
      end: iso(startMs + 26 * minute),
      message: 'Porch was offline for 26 minutes.',
    });
    for (const into of [8, 11]) {
      says({
        id: `owner-restart-${String(into)}`,
        source: 'system',
        kind: 'bullseye_offline',
        cameraId: null,
        severity: 'error',
        start: iso(startMs + into * minute),
        end: iso(startMs + (into + 1) * minute),
        message: 'Bullseye was down: it was restarted.',
        reason: 'stopped',
      });
    }
  }, from);
  const labels = labelsOf(page);
  await expect(labels.filter({ hasText: 'Camera disconnected' })).toHaveCount(1);
  // Never stacked: no other label in the gap.
  await expect(labels.filter({ hasText: 'Server restarting' })).toHaveCount(0);
  const words = page.getByRole('button', { name: 'Camera disconnected. What happened' });
  await words.hover();
  const tip = page.getByRole('tooltip');
  // One paragraph per detail: the camera's gap, then each restart inside it.
  const details = tip.getByRole('paragraph');
  await expect(details).toHaveCount(3);
  await expect(details.nth(0)).toContainText('Camera disconnected');
  await expect(details.nth(1)).toContainText('Server restarted');
  await expect(details.nth(2)).toContainText('Server restarted');
});

/*
 * The owner's screenshot (2026-11-04): a gray box over the scale and the other cameras, holding
 * "Camera disconnected". The open pictures had grown the scroller's track row past its box, and
 * the band's gray spans that row. The bands and the pictures stay inside the scroller, under its
 * head, and the other cameras lie clear of it.
 */
for (const { width, height } of [
  { width: 720, height: 1024 },
  { width: 1440, height: 900 },
]) {
  test(`at ${String(width)} px a band's gray stays inside the scroller, clear of its head and the other cameras`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height });
    await page.goto(`./#/live/yard?at=${String(Date.now() - 10 * HOUR)}`);
    const scroller = page.getByRole('region', { name: 'Time' });
    await expect(labelsOf(page).filter({ hasText: 'Camera disconnected' })).toHaveCount(1);
    const show = scroller.getByRole('button', { name: 'Show event pictures' });
    if ((await show.count()) > 0) await show.click();
    await expect(page.getByTestId('event-strip')).toBeVisible();
    const view = await boxOf(scroller);
    const day = await boxOf(scroller.getByRole('button', { name: /Choose a day$/ }));
    const boxes = [
      await boxOf(page.getByTestId('event-strip')),
      ...(await Promise.all(
        (await page.getByTestId('offline-band').all()).map((band) => boxOf(band)),
      )),
    ];
    for (const box of boxes) {
      expect(box.y).toBeGreaterThanOrEqual(day.y + day.height - 0.5);
      expect(box.y + box.height).toBeLessThanOrEqual(view.y + view.height + 0.5);
    }
    const others = page
      .locator('ul[class*="thumbList"] > li')
      .filter({ hasNot: page.getByRole('region', { name: 'Time' }) });
    expect(await others.count()).toBeGreaterThan(0);
    for (const other of await others.all()) {
      const box = await other.boundingBox();
      if (box === null || box.width === 0) continue;
      const apart =
        box.y >= view.y + view.height - 0.5 ||
        box.y + box.height <= view.y + 0.5 ||
        box.x >= view.x + view.width - 0.5 ||
        box.x + box.width <= view.x + 0.5;
      expect(apart).toBe(true);
    }
  });
}
