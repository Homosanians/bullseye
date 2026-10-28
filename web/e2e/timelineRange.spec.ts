import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectBoxKept, fontsReady, settledBox } from './boxes';
import { boxOf, expectNoSidewaysScroll, openMoreControls } from './layout';

/*
 * The clip range on the time scale, in the built app with the mocked box: a span is made by
 * dragging its handles on the scale (standing, on the desktop and on the phone project alike),
 * added to a new case and found in it. The scale's box stays where it is when the commit bar
 * appears, the keys work, and Cancel puts the scale back.
 */

const HOUR = 3_600_000;
const bar = (page: Page) => page.getByRole('toolbar', { name: 'Controls of Gate' });
const scale = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' });

async function openPlayback(page: Page) {
  await page.goto(`./#/live/gate?at=${String(Date.now() - 3 * HOUR)}`);
  await openMoreControls(bar(page));
  await expect(bar(page).getByRole('button', { name: 'Add to case' })).toBeVisible();
  await fontsReady(page);
}

/** The Clip button where the bar has room for it (not on a phone), else "Add to case": both begin a clip. */
async function enterRange(page: Page) {
  await openMoreControls(bar(page));
  const clip = bar(page).getByRole('button', { name: 'Clip' });
  if (await clip.isVisible()) await clip.click();
  else await bar(page).getByRole('button', { name: 'Add to case' }).click();
}

async function valueOf(handle: Locator): Promise<number> {
  return Number(await handle.getAttribute('aria-valuenow'));
}

/** Drags `handle` by `by` pixels along the scale: later is up, or right on its side. */
async function drag(page: Page, handle: Locator, by: number) {
  const box = await boxOf(handle);
  const horizontal = (await scale(page).getAttribute('aria-orientation')) === 'horizontal';
  const x = box.x + box.width / 2;
  const y = box.y + box.height / 2;
  await page.mouse.move(x, y);
  await page.mouse.down();
  for (let step = 1; step <= 8; step += 1) {
    const along = (by * step) / 8;
    await page.mouse.move(horizontal ? x + along : x, horizontal ? y : y - along);
  }
  await page.mouse.up();
}

test('a clip is made by dragging its handles on the scale and added to a case', async ({
  page,
}) => {
  await openPlayback(page);
  const host = scale(page);
  const before = await settledBox(host);

  await enterRange(page);
  const clipBar = page.getByRole('group', { name: 'Clip' });
  await expect(clipBar).toBeVisible();
  // The scale's box does not move when the commit bar appears.
  await expectBoxKept(host, before, 'the scale');
  await expectNoSidewaysScroll(page, 'the clip range');

  const start = page.getByRole('slider', { name: 'Start of the clip' });
  const end = page.getByRole('slider', { name: 'End of the clip' });
  await expect(start).toBeVisible();
  // The grips are 44 px targets along the scale.
  const horizontal = (await host.getAttribute('aria-orientation')) === 'horizontal';
  for (const handle of [start, end]) {
    const box = await boxOf(handle);
    expect(horizontal ? box.width : box.height).toBeGreaterThanOrEqual(44);
  }
  expect((await valueOf(end)) - (await valueOf(start))).toBe(60_000);
  await expect(page.getByTestId('clip-length')).toHaveText('1 min');

  // The end goes later and the start earlier: the clip grows.
  await drag(page, end, 40);
  await drag(page, start, -40);
  const from = await valueOf(start);
  const to = await valueOf(end);
  expect(to - from).toBeGreaterThan(60_000);
  expect(from % 1000).toBe(0);
  expect(to % 1000).toBe(0);

  // The span's body moves the whole clip, its length kept.
  const body = page.getByTestId('clip-body');
  await drag(page, body, -30);
  expect((await valueOf(end)) - (await valueOf(start))).toBe(to - from);
  expect(await valueOf(start)).toBeLessThan(from);
  const clipFrom = await valueOf(start);
  const clipTo = await valueOf(end);

  await clipBar.getByRole('button', { name: 'Add to case' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add to case' });
  await expect(dialog).toBeVisible();
  const fields = await page.evaluate(
    ([a, b]) => [new Date(a ?? '').getTime(), new Date(b ?? '').getTime()],
    [await dialog.getByLabel('Start').inputValue(), await dialog.getByLabel('End').inputValue()],
  );
  expect(fields).toEqual([clipFrom, clipTo]);

  await dialog.getByRole('combobox', { name: 'Case' }).click();
  await page.getByRole('option', { name: 'New case…' }).click();
  await dialog.getByLabel('Title of the new case').fill('Range made');
  await dialog.getByRole('button', { name: 'Add' }).click();
  await expect(dialog).toHaveCount(0);
  // The range is done with: the scale is back as it was.
  await expect(clipBar).toHaveCount(0);
  await expect(page.getByTestId('clip-range')).toHaveCount(0);
  await expectBoxKept(host, before, 'the scale after the clip');

  const toast = page.locator('[data-toasts]').filter({ hasText: 'Added to Range made' });
  await toast.getByRole('link', { name: 'Open the case' }).click();
  await expect(page).toHaveURL(/#\/cases\/range-made$/);
  await expect(page.getByRole('button', { name: /^Play the clip from Gate/ })).toBeVisible();
});

test('Cancel and Escape put the scale back as it was', async ({ page }) => {
  await openPlayback(page);
  const host = scale(page);
  const span = await host.getAttribute('data-span');
  const top = Number(await host.getAttribute('data-top'));

  await enterRange(page);
  const clipBar = page.getByRole('group', { name: 'Clip' });
  await expect(clipBar).toBeVisible();
  // A minute's clip opens zoomed in, so that its handles are apart.
  expect(Number(await host.getAttribute('data-span'))).toBeLessThan(Number(span));
  await clipBar.getByRole('button', { name: 'Cancel' }).click();
  await expect(clipBar).toHaveCount(0);
  await expect(host).toHaveAttribute('data-span', span ?? '');
  expect(Math.abs(Number(await host.getAttribute('data-top')) - top)).toBeLessThan(5_000);

  await openMoreControls(bar(page));
  await bar(page).getByRole('button', { name: 'Add to case' }).click();
  await expect(clipBar).toBeVisible();
  // On a phone held upright the tray of "⋯" is still open: the first Escape shuts it, the clip stays.
  const more = bar(page).getByRole('button', { name: 'More controls' });
  if ((await more.count()) > 0 && (await more.getAttribute('aria-expanded')) === 'true') {
    await page.keyboard.press('Escape');
    await expect(more).toHaveAttribute('aria-expanded', 'false');
    await expect(clipBar).toBeVisible();
  }
  await page.keyboard.press('Escape');
  await expect(clipBar).toHaveCount(0);
  // Escape cancelled the clip; the view is still the one-camera view in Playback.
  await expect(bar(page)).toBeVisible();
  await expect(host).toHaveAttribute('data-span', span ?? '');
});

test('the keys set the clip: I and O at the playhead, the arrows on a handle', async ({ page }) => {
  await openPlayback(page);
  await page.keyboard.press('i');
  const start = page.getByRole('slider', { name: 'Start of the clip' });
  const end = page.getByRole('slider', { name: 'End of the clip' });
  await expect(start).toBeVisible();
  const from = await valueOf(start);
  await start.focus();
  await page.keyboard.press('ArrowLeft');
  expect(await valueOf(start)).toBe(from - 1000);
  await page.keyboard.press('Shift+ArrowLeft');
  expect(await valueOf(start)).toBe(from - 11_000);
  const to = await valueOf(end);
  await end.focus();
  await page.keyboard.press('Shift+ArrowRight');
  expect(await valueOf(end)).toBe(to + 10_000);
  await page.keyboard.press('Enter');
  await expect(page.getByRole('dialog', { name: 'Add to case' })).toBeVisible();
  // The dialog's Escape closes the dialog only.
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog', { name: 'Add to case' })).toHaveCount(0);
  await expect(page.getByRole('group', { name: 'Clip' })).toBeVisible();
});

test('at 360 px the clip range scrolls nothing sideways and its buttons are 44 px', async ({
  page,
}) => {
  await page.setViewportSize({ width: 360, height: 740 });
  await openPlayback(page);
  await enterRange(page);
  const clipBar = page.getByRole('group', { name: 'Clip' });
  await expect(clipBar).toBeVisible();
  await expectNoSidewaysScroll(page, 'the clip range at 360 px');
  const box = await boxOf(clipBar);
  expect(box.x).toBeGreaterThanOrEqual(0);
  expect(box.x + box.width).toBeLessThanOrEqual(360);
  const touch = await page.evaluate(() => window.matchMedia('(pointer: coarse)').matches);
  if (touch) {
    for (const name of ['Cancel', 'Add to case']) {
      expect((await boxOf(clipBar.getByRole('button', { name }))).height).toBeGreaterThanOrEqual(
        44,
      );
    }
  }

  // A handle stopped at a limit says so above the bar: the bar keeps its size, and the note fits.
  const end = page.getByRole('slider', { name: 'End of the clip' });
  await end.focus();
  await page.keyboard.press('End');
  await page.keyboard.press('ArrowRight');
  const note = page.getByTestId('clip-note');
  await expect(note).toHaveText('A clip can’t end in the future.');
  const after = await boxOf(clipBar);
  expect(after.height).toBe(box.height);
  const noted = await boxOf(note);
  expect(noted.x).toBeGreaterThanOrEqual(0);
  expect(noted.x + noted.width).toBeLessThanOrEqual(360);
  expect(noted.y + noted.height).toBeLessThanOrEqual(after.y);
  await expectNoSidewaysScroll(page, 'the clip range with its note at 360 px');
});

test.describe('a clip across midnight at 360 px', () => {
  test.use({ timezoneId: 'UTC' });

  test('is dated at both ends, and its times fit the bar without a sideways scroll', async ({
    page,
  }) => {
    await page.setViewportSize({ width: 360, height: 740 });
    // Ten seconds before midnight (UTC, the zone here): the minute around it crosses into today.
    const midnight = new Date();
    midnight.setUTCHours(0, 0, 0, 0);
    await page.goto(`./#/live/gate?at=${String(midnight.getTime() - 10_000)}`);
    await openMoreControls(bar(page));
    await expect(bar(page).getByRole('button', { name: 'Add to case' })).toBeVisible();
    await fontsReady(page);
    await enterRange(page);
    const clipBar = page.getByRole('group', { name: 'Clip' });
    const times = clipBar.getByTestId('clip-times');
    const day = (ms: number) =>
      new Intl.DateTimeFormat('en-US', { month: 'short', day: 'numeric', timeZone: 'UTC' }).format(
        ms,
      );
    await expect(times).toContainText(day(midnight.getTime() - 10_000));
    await expect(times).toContainText(day(midnight.getTime()));
    // Not cut: the text is as wide as its box at most, and the bar is inside the screen.
    const fits = await times.evaluate((element) => element.scrollWidth <= element.clientWidth);
    expect(fits).toBe(true);
    const box = await boxOf(clipBar);
    expect(box.x).toBeGreaterThanOrEqual(0);
    expect(box.x + box.width).toBeLessThanOrEqual(360);
    await expectNoSidewaysScroll(page, 'a clip across midnight at 360 px');
  });
});

test('a finger drags a grip along the phone’s standing scale', async ({ page }) => {
  test.skip(!(test.info().project.use.hasTouch ?? false), 'a touch screen only');
  await openPlayback(page);
  await expect(scale(page)).toHaveAttribute('aria-orientation', 'vertical');
  await enterRange(page);
  const end = page.getByRole('slider', { name: 'End of the clip' });
  const before = await valueOf(end);
  const box = await boxOf(end);
  const x = box.x + box.width / 2;
  const y = box.y + box.height / 2;
  // Real touches, through the browser's own touch emulation: the pointer events are a finger's.
  const cdp = await page.context().newCDPSession(page);
  const touch = async (type: 'touchStart' | 'touchMove' | 'touchEnd', at: number) => {
    await cdp.send('Input.dispatchTouchEvent', {
      type,
      touchPoints: type === 'touchEnd' ? [] : [{ x, y: at }],
    });
  };
  await touch('touchStart', y);
  for (let step = 1; step <= 8; step += 1) await touch('touchMove', y + step * 5);
  await touch('touchEnd', y + 40);
  // Forty pixels down the scale: the end is earlier, the start where it was.
  await expect.poll(() => valueOf(end)).toBeLessThan(before);
  await expect(page.getByRole('group', { name: 'Clip' })).toBeVisible();
});
