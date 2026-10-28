import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * A phone held upright (project `mobile`): one camera is the camera strip on
 * top, the picture, one row of controls and the time scroller standing up in the rest of the
 * height; the Live grid is one column with its scroller in a sheet a "Timeline" button opens.
 * Both at 390 x 844 and at 360 x 800, and nothing scrolls sideways.
 */

const SIZES = [
  { width: 390, height: 844 },
  { width: 360, height: 800 },
] as const;

const SHOTS = process.env.PHONE_SHOTS;

async function box(page: Page, selector: string) {
  const found = await page.locator(selector).first().boundingBox();
  if (!found) throw new Error(`no box for ${selector}`);
  return found;
}

for (const size of SIZES) {
  test.describe(`${String(size.width)} x ${String(size.height)}`, () => {
    test.beforeEach(async ({ page }) => {
      await page.setViewportSize(size);
    });

    test('one camera in Playback is the strip, the picture, one row of controls and the standing scroller', async ({
      page,
    }) => {
      const at = Date.now() - 2 * 3_600_000;
      await page.goto(`./#/live/gate?at=${String(at)}`);
      const scale = page.getByRole('slider', { name: 'Time on the scale' });
      await expect(scale).toHaveAttribute('aria-orientation', 'vertical');
      await expect(scale).toHaveAttribute('aria-valuetext', /^Playback, /);

      const strip = await box(page, 'ul[aria-label="Cameras"]');
      const picture = await box(page, 'figure[data-device="gate"]');
      const controls = page.getByRole('toolbar', { name: 'Controls of Gate' });
      const bar = await controls.boundingBox();
      const time = await box(page, 'section[aria-label="Time"]');
      const nav = await page.getByRole('navigation', { name: 'Main' }).boundingBox();
      if (!bar || !nav) throw new Error('no boxes');

      // Top to bottom: the strip, the picture with its bar, the scroller down to the bottom bar.
      expect(strip.y + strip.height).toBeLessThanOrEqual(picture.y + 1);
      expect(picture.width).toBe(size.width);
      expect(bar.y + bar.height).toBeLessThanOrEqual(picture.y + picture.height + 1);
      expect(time.y).toBeGreaterThanOrEqual(picture.y + picture.height - 1);
      expect(time.y + time.height).toBeLessThanOrEqual(nav.y);
      expect(nav.y - (time.y + time.height)).toBeLessThan(24);
      expect(time.height).toBeGreaterThan(200);

      // One row: every control of the bar has the same middle, and the bar is one control high.
      expect(bar.height).toBeLessThanOrEqual(48);
      const middles = await controls.evaluate((toolbar) =>
        [...toolbar.children]
          .filter((child) => (child as HTMLElement).offsetParent !== null)
          .map((child) => {
            const rect = child.getBoundingClientRect();
            return Math.round(rect.top + rect.height / 2);
          }),
      );
      expect(new Set(middles).size).toBe(1);
      // The rarer controls are behind "⋯": HQ is out of sight until it opens.
      const more = controls.getByRole('button', { name: 'More controls' });
      await expect(controls.getByRole('radio', { name: /High quality/ })).toBeHidden();
      await more.tap();
      await expect(controls.getByRole('radio', { name: /High quality/ })).toBeVisible();
      await expect(controls.getByRole('button', { name: 'Keyboard shortcuts' })).toBeVisible();
      await expectNoSidewaysScroll(page, 'one camera, the tray open');
      if (SHOTS) {
        await page.screenshot({ path: `${SHOTS}/one-camera-tray-${String(size.width)}.png` });
      }
      await page.mouse.click(size.width / 2, time.y + 8);
      await expect(controls.getByRole('radio', { name: /High quality/ })).toBeHidden();

      await expectNoSidewaysScroll(page, 'one camera, playback');
      if (SHOTS) {
        await page.screenshot({ path: `${SHOTS}/one-camera-${String(size.width)}.png` });
      }
    });

    test('a camera tapped in the strip is shown large at the same moment', async ({ page }) => {
      const at = Date.now() - 2 * 3_600_000;
      await page.goto(`./#/live/gate?at=${String(at)}`);
      const scale = page.getByRole('slider', { name: 'Time on the scale' });
      await expect(scale).toHaveAttribute('aria-valuetext', /^Playback, /);
      await expect(page.getByRole('button', { name: 'Gate, shown large' })).toBeVisible();

      const other = page
        .locator('ul[aria-label="Cameras"] li:not([class*="stageSlot"]) figure[data-device]')
        .first();
      const id = await other.getAttribute('data-device');
      if (id === null) throw new Error('no other camera');
      await other.tap();
      await expect(page).toHaveURL(new RegExp(`#/live/${id}\\?at=\\d+$`));
      const kept = Number(new URL(page.url()).hash.split('at=')[1]);
      expect(Math.abs(kept - at)).toBeLessThan(60_000);
      await expect(page.locator(`figure[data-device="${id}"]`).first()).toHaveAttribute(
        'data-mode',
        'playback',
      );
      await expectNoSidewaysScroll(page, 'another camera from the strip');
    });

    test('the Live grid is the Alert chips, the strip of Alerts, the camera count and one column, with no timeline', async ({
      page,
    }) => {
      await page.goto('./#/live');
      const tiles = page.locator('ul[aria-label="Cameras"] figure[data-device]');
      await expect(tiles.first()).toBeVisible();
      const chips = page.getByRole('group', { name: 'Alert types' }).getByRole('button');
      const strip = page.getByRole('list', { name: 'Recent alerts' });
      await expect(chips.first()).toBeVisible();
      await expect(strip.getByRole('button').first()).toBeVisible();
      const label = page.getByRole('heading', { level: 2, name: /^Cameras \d+$/ });
      await expect(label).toHaveText(`Cameras ${String(await tiles.count())}`);

      // Top to bottom: the chips, the strip, the label, the cameras.
      const top = async (locator: ReturnType<typeof page.locator>) =>
        (await locator.first().boundingBox())?.y ?? Number.NaN;
      expect(await top(chips)).toBeLessThan(await top(strip));
      expect(await top(strip)).toBeLessThan(await top(label));
      expect(await top(label)).toBeLessThan(await top(tiles));

      // One column.
      const boxes = await tiles.evaluateAll((figures) =>
        figures.slice(0, 4).map((figure) => {
          const rect = figure.getBoundingClientRect();
          return { left: Math.round(rect.left), top: Math.round(rect.top) };
        }),
      );
      expect(new Set(boxes.map((each) => each.left)).size).toBe(1);
      expect(new Set(boxes.map((each) => each.top)).size).toBe(boxes.length);

      // No scroller in sight, and no button for one.
      await expect(page.getByRole('slider', { name: 'Time on the scale' })).toBeHidden();
      await expect(page.getByRole('button', { name: 'Timeline' })).toHaveCount(0);

      await expectNoSidewaysScroll(page, 'the grid');
      if (SHOTS) await page.screenshot({ path: `${SHOTS}/grid-${String(size.width)}.png` });

      // A chip is one type: pressed, the strip shows that type only; pressed again, all of them.
      const all = await strip.getByRole('button').count();
      const first = chips.first();
      const name = (await first.getAttribute('aria-label')) ?? '';
      const kind = name.slice(0, name.lastIndexOf(','));
      const count = Number(/(\d+)\+? today$/.exec(name)?.[1]);
      await first.tap();
      await expect(first).toHaveAttribute('aria-pressed', 'true');
      await expect(strip.getByRole('button')).toHaveCount(Math.min(count, all));
      for (const label of await strip
        .getByRole('button')
        .evaluateAll((items) => items.map((item) => item.getAttribute('aria-label') ?? ''))) {
        expect(label.startsWith(`${kind},`)).toBe(true);
      }
      await first.tap();
      await expect(strip.getByRole('button')).toHaveCount(all);
    });

    test('an Alert tapped in the strip opens its camera at its time', async ({ page }) => {
      await page.goto('./#/live');
      const alert = page.getByRole('list', { name: 'Recent alerts' }).getByRole('button').first();
      await expect(alert).toBeVisible();
      const name = (await alert.getAttribute('aria-label')) ?? '';
      const camera = /^[^,]+, ([^,]+), /.exec(name)?.[1] ?? '';
      expect(camera).not.toBe('');
      const tapped = Date.now();
      await alert.tap();
      await expect(page).toHaveURL(/#\/live\/[\w-]+\?at=\d+$/);
      await expect(page.getByRole('heading', { level: 2, name: camera })).toBeVisible();
      const at = Number(new URL(page.url()).hash.split('at=')[1]);
      expect(at).toBeLessThan(tapped);
      await expect(page.locator(`figure[data-device]`).first()).toBeAttached();
      await expectNoSidewaysScroll(page, 'a camera opened from an Alert');
    });

    test('in the grid in Playback the bar ends the list', async ({ page }) => {
      await page.goto(`./#/live?at=${String(Date.now() - 3 * 3_600_000)}`);
      const tiles = page.locator('ul[aria-label="Cameras"] figure[data-device]');
      await expect(tiles.first()).toHaveAttribute('data-mode', 'playback');
      const bar = page.getByRole('toolbar', { name: 'Controls of all cameras' });
      await expect(bar).toBeVisible();
      await expect(bar.getByRole('button', { name: 'Back to live' })).toBeVisible();
      await page.evaluate(() => {
        for (const element of [document.scrollingElement, ...document.querySelectorAll('*')]) {
          if (element && element.scrollHeight > element.clientHeight + 1) {
            element.scrollTop = element.scrollHeight;
          }
        }
      });
      const grid = await page.locator('ul[aria-label="Cameras"]').boundingBox();
      const placed = await bar.boundingBox();
      if (!grid || !placed) throw new Error('no boxes');
      expect(placed.y - (grid.y + grid.height)).toBeLessThanOrEqual(9);
      expect(placed.y - (grid.y + grid.height)).toBeGreaterThanOrEqual(-1);
      await expectNoSidewaysScroll(page, 'the grid in Playback at its end');
    });

    test('a PTZ camera keeps the PTZ button in the one row, and its Presets in the tray', async ({
      page,
    }) => {
      await page.goto('./#/live/yard');
      const controls = page.getByRole('toolbar', { name: 'Controls of Yard' });
      const ptz = controls.getByRole('button', { name: 'PTZ', exact: true });
      await ptz.tap();
      await expect(page.getByTestId('ptz-overlay')).toBeVisible();
      const middles = await controls.evaluate((toolbar) =>
        [...toolbar.children]
          .filter((child) => (child as HTMLElement).offsetParent !== null)
          .map((child) => {
            const rect = child.getBoundingClientRect();
            return Math.round(rect.top + rect.height / 2);
          }),
      );
      expect(new Set(middles).size).toBe(1);
      const row = await controls.boundingBox();
      expect(row?.height).toBeLessThanOrEqual(48);
      await expect(controls.getByRole('button', { name: 'Presets', exact: true })).toBeHidden();
      await expectNoSidewaysScroll(page, 'PTZ shown, tray shut');
      await controls.getByRole('button', { name: 'More controls' }).tap();
      await expect(controls.getByRole('button', { name: 'Presets', exact: true })).toBeVisible();
      await expectNoSidewaysScroll(page, 'PTZ shown, tray open');
      if (SHOTS && size.width === 390) {
        await page.screenshot({ path: `${SHOTS}/one-camera-ptz-${String(size.width)}.png` });
      }
    });

    test('Escape in the zoom of the tray shuts the zoom, and the next one the tray', async ({
      page,
    }) => {
      await page.goto('./#/live/gate');
      const controls = page.getByRole('toolbar', { name: 'Controls of Gate' });
      const more = controls.getByRole('button', { name: 'More controls' });
      await more.tap();
      const zoom = controls.getByRole('button', { name: 'Zoom', exact: true });
      await zoom.tap();
      await expect(zoom).toHaveAttribute('aria-expanded', 'true');
      await page.keyboard.press('Escape');
      await expect(zoom).toHaveAttribute('aria-expanded', 'false');
      await expect(more).toHaveAttribute('aria-expanded', 'true');
      await page.keyboard.press('Escape');
      await expect(more).toHaveAttribute('aria-expanded', 'false');
      // No full screen in the tray: turning the phone sideways is full screen.
      await expect(controls.getByRole('button', { name: 'Full screen' })).toHaveCount(0);
    });
  });
}

test('a phone held sideways: one camera is the picture, the controls on a tap', async ({
  page,
}) => {
  // The project's touch screen: a coarse pointer, as a phone held sideways is told by.
  expect(await page.evaluate(() => window.matchMedia('(pointer: coarse)').matches)).toBe(true);
  await page.setViewportSize({ width: 844, height: 390 });
  await page.goto('./#/live/gate');
  const picture = await box(page, 'figure[data-device="gate"]');
  expect(picture.width).toBeGreaterThan(700);
  expect(picture.height).toBeGreaterThan(300);
  await expectNoSidewaysScroll(page, 'sideways, one camera');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/landscape-844.png` });
  const controls = page.getByRole('toolbar', { name: 'Controls of Gate' });
  await expect(controls).toHaveCSS('opacity', '0', { timeout: 8000 });
  await page.touchscreen.tap(picture.x + 200, picture.y + 100);
  await expect(controls).toHaveCSS('opacity', '1');
});

/** Fingers on the screen, through the DevTools protocol: real touch pointer events for the page. */
async function fingersOn(page: Page) {
  const cdp = await page.context().newCDPSession(page);
  const send = (
    type: 'touchStart' | 'touchMove' | 'touchEnd',
    points: readonly { x: number; y: number }[],
  ) =>
    cdp.send('Input.dispatchTouchEvent', {
      type,
      touchPoints: points.map((point, id) => ({ x: point.x, y: point.y, id })),
    });
  return { send };
}

async function windowOf(page: Page) {
  const scale = page.getByRole('slider', { name: 'Time on the scale' });
  const top = Number(await scale.getAttribute('data-top'));
  const span = Number(await scale.getAttribute('data-span'));
  return { top, span };
}

test('on the standing scale a finger pans, a flick carries on and two fingers zoom', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  const scale = page.getByRole('slider', { name: 'Time on the scale' });
  await expect(scale).toHaveAttribute('aria-orientation', 'vertical');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const area = await scale.boundingBox();
  if (!area) throw new Error('no scale');
  const x = area.x + area.width * 0.15;
  const fingers = await fingersOn(page);
  const before = await windowOf(page);

  // Up pulls the past in: the window moves under the finger.
  await fingers.send('touchStart', [{ x, y: area.y + 300 }]);
  for (let step = 1; step <= 10; step++) {
    await fingers.send('touchMove', [{ x, y: area.y + 300 - step * 14 }]);
    await page.waitForTimeout(12);
  }
  await expect(page.getByTestId('pan-tip')).toBeVisible();
  const panned = await windowOf(page);
  expect(panned.span).toBe(before.span);
  expect(panned.top).toBeLessThan(before.top);
  await fingers.send('touchEnd', []);

  // A flick: moving as it lifts, it carries the window on.
  await fingers.send('touchStart', [{ x, y: area.y + 300 }]);
  for (let step = 1; step < 10; step++) {
    await fingers.send('touchMove', [{ x, y: area.y + 300 - step * 14 }]);
  }
  await Promise.all([
    fingers.send('touchMove', [{ x, y: area.y + 160 }]),
    fingers.send('touchEnd', []),
  ]);
  const released = await windowOf(page);
  await expect.poll(async () => (await windowOf(page)).top).toBeLessThan(released.top - 60_000);

  // Two fingers drawn apart along the scale zoom in.
  await page.waitForTimeout(1500);
  const middle = area.y + area.height / 2;
  await fingers.send('touchStart', [
    { x, y: middle - 30 },
    { x, y: middle + 30 },
  ]);
  for (let step = 1; step <= 8; step++) {
    await fingers.send('touchMove', [
      { x, y: middle - 30 - step * 10 },
      { x, y: middle + 30 + step * 10 },
    ]);
    await page.waitForTimeout(12);
  }
  await fingers.send('touchEnd', []);
  await expect.poll(async () => (await windowOf(page)).span).toBeLessThan(before.span);
  // Nothing was picked.
  await expect(scale).toHaveAttribute('aria-valuetext', /^Live, /);
  await expect(page).toHaveURL(/#\/live\/gate$/);
});
