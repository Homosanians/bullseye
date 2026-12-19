import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectBoxesKept, fontsReady, sameBoxes, settledBoxes } from './boxes';

/*
 * The control bar of Playback in a real browser, on the mocked box: the step and speed
 * menus by mouse and keyboard, the keys, the shortcuts popover and the recordings before and
 * after. The mocked box has no files to play (src/main.tsx), so the picture itself is proven
 * against a real box by e2e-full; here are the menus, the address and the layout.
 */

const HOUR = 3_600_000;
/** How long the mouse rests on a menu button before its menu opens (HOVER_OPEN_MS in StageMenuButton.tsx). */
const HOVER_OPEN_MS = 400;
const bar = (page: Page) => page.getByRole('toolbar', { name: 'Controls of Gate' });
const atOf = (page: Page) => Number(new URL(page.url()).hash.split('at=')[1]);

/** Playback three hours back; the mocked box recorded from six hours back to two, then from just under two to now. */
async function openPlayback(page: Page) {
  const at = Date.now() - 3 * HOUR;
  await page.goto(`./#/live/gate?at=${at}`);
  await expect(bar(page)).toBeVisible();
  await expect(page.locator('figure[data-device="gate"]')).toHaveAttribute('data-mode', 'playback');
  return at;
}

test('resting the mouse on a step button opens its menu above it; a pick steps and is remembered across a reload', async ({
  page,
}) => {
  const at = await openPlayback(page);
  const forward = bar(page).getByRole('button', { name: 'Forward 10 seconds' });

  await forward.hover();
  const menu = page.getByRole('menu', { name: 'Forward step' });
  await expect(menu).toBeVisible();
  // Above the button: the list ends where the button begins.
  const menuBox = await menu.boundingBox();
  const buttonBox = await forward.boundingBox();
  expect(menuBox && buttonBox && menuBox.y + menuBox.height <= buttonBox.y).toBe(true);
  await expect(menu.getByRole('menuitemradio')).toHaveText([
    '1 frame',
    '1 s',
    '5 s',
    '10 s',
    '30 s',
    '1 min',
    '10 min',
  ]);

  await menu.getByRole('menuitemradio', { name: '1 min' }).click();

  await expect.poll(() => atOf(page)).toBeGreaterThanOrEqual(at + 60_000 - 2000);
  await expect(bar(page).getByRole('button', { name: 'Forward 1 minute' })).toHaveText('+1m');
  await expect(menu).toHaveCount(0);

  await page.reload();
  await expect(bar(page).getByRole('button', { name: 'Forward 1 minute' })).toHaveText('+1m');
  await expect(bar(page).getByRole('button', { name: 'Back 1 minute' })).toHaveText('−1m');
});

test('the step menu by keyboard: Up opens it, the arrows move, Enter picks, Escape closes it and stays in the view', async ({
  page,
}) => {
  await openPlayback(page);
  const back = bar(page).getByRole('button', { name: 'Back 10 seconds' });
  await back.focus();

  await page.keyboard.press('ArrowUp');
  const menu = page.getByRole('menu', { name: 'Back step' });
  await expect(menu).toBeVisible();
  await expect(menu.getByRole('menuitemradio', { name: '10 s' })).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(menu).toHaveCount(0);
  await expect(back).toBeFocused();
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);

  await page.keyboard.press('ArrowUp');
  await page.keyboard.press('End');
  await page.keyboard.press('Enter');
  await expect(bar(page).getByRole('button', { name: 'Back 10 minutes' })).toHaveText('−10m');
});

test('the speed button opens its menu by resting on it; a click toggles; a pick sets the speed', async ({
  page,
}) => {
  // The rest is a timer in the page: its clock is driven, so a slow machine does not decide it.
  await page.clock.install();
  await openPlayback(page);
  const speed = bar(page).getByRole('button', { name: 'Playback speed, 1×' });
  const menu = page.getByRole('menu', { name: 'Playback speed' });

  // From here the page's time moves only when the test moves it, so a slow machine can neither
  // open the menu early on a quick pass nor hold it back from a rest.
  await page.clock.pauseAt(Date.now() + 5000);

  // A pass over the button that leaves before the rest is over opens nothing.
  await speed.hover();
  await page.clock.runFor(HOVER_OPEN_MS - 100);
  await page.mouse.move(5, 5);
  await page.clock.runFor(HOVER_OPEN_MS);
  await expect(menu).toHaveCount(0);

  // Resting on it for the whole rest opens the menu.
  await speed.hover();
  await page.clock.runFor(HOVER_OPEN_MS + 100);
  await expect(menu.getByRole('menuitemradio')).toHaveText([
    '0.25×',
    '0.5×',
    '1×',
    '2×',
    '4×',
    '8×',
    '16×',
    '32×',
    '64×',
    '128×',
  ]);
  await expect(menu.getByRole('menuitemradio', { name: '1×', exact: true })).toHaveAttribute(
    'aria-checked',
    'true',
  );
  await expect(speed).toBeVisible();

  await page.clock.resume();
  await menu.getByRole('menuitemradio', { name: '16×', exact: true }).click();
  await expect(bar(page).getByRole('button', { name: 'Playback speed, 16×' })).toHaveText('16×');
  await expect(menu).toHaveCount(0);
});

test('at 64× the clock runs about 64 s a second over keyframes that change, and 16× plays the video again', async ({
  page,
}) => {
  await openPlayback(page);
  const speed = bar(page).getByRole('button', { name: 'Playback speed, 1×' });
  await speed.hover();
  await page
    .getByRole('menu', { name: 'Playback speed' })
    .getByRole('menuitemradio', { name: '64×', exact: true })
    .click();
  const keyframe = page.getByTestId('keyframe-picture');
  await expect(keyframe).toBeVisible();

  const scale = page.getByRole('slider', { name: 'Time on the scale' });
  const clock = async () => Number(await scale.getAttribute('aria-valuenow'));
  await expect(keyframe).toHaveAttribute('data-picture', /^blob:/);
  const firstPicture = await keyframe.getAttribute('data-picture');
  const from = await clock();
  const began = Date.now();
  await expect.poll(() => keyframe.getAttribute('data-picture')).not.toBe(firstPicture);
  await page.waitForTimeout(2000);
  const rate = ((await clock()) - from) / (Date.now() - began);
  // About 64 s of footage a second (the mocked box records without a gap here).
  expect(rate).toBeGreaterThan(40);
  expect(rate).toBeLessThan(80);

  await bar(page).getByRole('button', { name: 'Playback speed, 64×' }).hover();
  await page
    .getByRole('menu', { name: 'Playback speed' })
    .getByRole('menuitemradio', { name: '16×', exact: true })
    .click();
  await expect(keyframe).toHaveCount(0);
});

test('the keys: arrows step by the button’s step, Shift by a minute, comma and full stop by a frame, brackets change the speed, Space harms nothing', async ({
  page,
}) => {
  const at = await openPlayback(page);
  await page.locator('body').click({ position: { x: 5, y: 5 } });

  await page.keyboard.press('ArrowRight');
  await expect.poll(() => atOf(page)).toBeGreaterThanOrEqual(at + 10_000 - 2000);
  const afterTen = atOf(page);
  await page.keyboard.press('Shift+ArrowRight');
  await expect.poll(() => atOf(page)).toBe(afterTen + 60_000);
  await page.keyboard.press('Shift+ArrowLeft');
  await expect.poll(() => atOf(page)).toBe(afterTen);
  await page.keyboard.press('ArrowLeft');
  await expect.poll(() => atOf(page)).toBe(afterTen - 10_000);

  await page.keyboard.press('.');
  await expect.poll(() => atOf(page)).toBe(afterTen - 10_000 + 50);
  await page.keyboard.press(',');
  await expect.poll(() => atOf(page)).toBe(afterTen - 10_000);

  await page.keyboard.press(']');
  await expect(bar(page).getByRole('button', { name: 'Playback speed, 2×' })).toBeVisible();
  await page.keyboard.press('[');
  await page.keyboard.press('[');
  await expect(bar(page).getByRole('button', { name: 'Playback speed, 0.5×' })).toBeVisible();

  // The mocked box has no picture, so there is nothing for Space to pause: it must not scroll
  // the page or leave the view.
  const before = await page.evaluate(() => window.scrollY);
  await page.keyboard.press('Space');
  expect(await page.evaluate(() => window.scrollY)).toBe(before);
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
});

test('the zoomed picture keeps its arrows for panning: they do not step the playback', async ({
  page,
}) => {
  await openPlayback(page);
  const picture = page.getByRole('group', { name: /^Picture of Gate/ });
  const box = await picture.boundingBox();
  if (!box) throw new Error('the picture has no box');
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.wheel(0, -600);
  await expect(page.getByTestId('zoom-minimap')).toBeVisible();
  await picture.focus();
  const before = atOf(page);

  await page.keyboard.press('ArrowLeft');
  await page.keyboard.press('ArrowRight');

  // A frame step after them is the one thing that moved the address: the arrows did not step.
  await page.keyboard.press('.');
  await expect.poll(() => atOf(page)).toBe(before + 50);
});

test('Space after a click on a bar button is not that button pressed again', async ({ page }) => {
  const start = await openPlayback(page);
  await bar(page).getByRole('button', { name: 'Forward 10 seconds' }).click();
  // The address moves by the step once the click has been handled: wait for that move, as it is the one the keys follow.
  await expect.poll(() => atOf(page)).toBeGreaterThanOrEqual(start + 10_000 - 2000);
  const stepped = atOf(page);

  await page.keyboard.press('Space');

  // The frame step that follows is the only move: Space did not press the button again.
  await page.keyboard.press('.');
  await expect.poll(() => atOf(page)).toBe(stepped + 50);
});

test('the keys leave the scroller’s slider alone', async ({ page }) => {
  await openPlayback(page);
  const slider = page.getByRole('slider', { name: 'Time on the scale' });
  await slider.focus();
  const before = atOf(page);

  await page.keyboard.press('.');
  await page.keyboard.press(']');

  expect(atOf(page)).toBe(before);
  await expect(bar(page).getByRole('button', { name: 'Playback speed, 1×' })).toBeVisible();
});

test('the question mark lists the keys; Escape closes the list and stays in the view', async ({
  page,
}) => {
  await openPlayback(page);

  await bar(page).getByRole('button', { name: 'Keyboard shortcuts' }).click();

  const help = page.getByRole('dialog', { name: 'Keyboard shortcuts' });
  await expect(help).toBeVisible();
  await expect(help.getByText('Play or pause')).toBeVisible();
  await expect(help.getByText('One frame back or forward')).toBeVisible();
  await expect(help.getByText('Next or previous recording')).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(help).toHaveCount(0);
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  await expect(bar(page).getByRole('button', { name: 'Back 10 seconds' })).toHaveAttribute(
    'title',
    'Back 10 s (←)',
  );
});

test('the live bar has the question mark too, with the keys of Live', async ({ page }) => {
  await page.goto('./#/live/gate');
  const live = page.getByRole('toolbar', { name: 'Controls of Gate' });

  await live.getByRole('button', { name: 'Keyboard shortcuts' }).click();

  const help = page.getByRole('dialog', { name: 'Keyboard shortcuts' });
  await expect(help.getByText('Pause or resume')).toBeVisible();
  await expect(help.getByText('One frame back or forward')).toHaveCount(0);
});

/** The moment in the mocked box's gap: footage ended at two hours back, and began again 110 minutes and 20 seconds back. */
const inGap = () => Date.now() - 2 * HOUR + 5 * 60_000;

test('in a gap a chip on the scale jumps to the next footage, and nothing sits in a row under it', async ({
  page,
}) => {
  await page.goto(`./#/live/gate?at=${inGap()}`);
  const scroller = page.getByRole('region', { name: 'Time' });
  const scale = page.getByRole('slider', { name: 'Time on the scale' });

  const chip = scroller.getByTestId('gap-chip');
  await expect(chip).toBeVisible();
  await expect(chip).toHaveText(/^next /);
  await expect(chip).toHaveAccessibleName(/^No footage/);
  // On the scale, at the playhead, not a row of its own: it lies inside the scale's box.
  const chipBox = await chip.boundingBox();
  const scaleBox = await scale.boundingBox();
  if (!chipBox || !scaleBox) throw new Error('no box');
  expect(chipBox.x).toBeGreaterThanOrEqual(scaleBox.x - 1);
  expect(chipBox.y).toBeGreaterThanOrEqual(scaleBox.y - 1);
  expect(chipBox.x + chipBox.width).toBeLessThanOrEqual(scaleBox.x + scaleBox.width + 1);
  expect(chipBox.y + chipBox.height).toBeLessThanOrEqual(scaleBox.y + scaleBox.height + 1);
  // The two big buttons are gone.
  await expect(scroller.getByRole('button', { name: /^(Next|Previous) recording/ })).toHaveCount(0);

  await chip.click();
  const gapEnd = Date.now() - 110 * 60_000 - 20_000;
  await expect.poll(() => Math.abs(atOf(page) - gapEnd)).toBeLessThan(5000);
  // Under footage again: the chip is gone.
  await expect(scroller.getByTestId('gap-chip')).toHaveCount(0);
});

test('a camera event mark beside the gap stays tappable: the chip keeps clear of its column and lies under it', async ({
  page,
}) => {
  const at = inGap();
  await page.goto(`./#/live/gate?at=${at}`);
  const chip = page.getByTestId('gap-chip');
  await expect(chip).toBeVisible();
  // A camera event three minutes after the moment, near the band the chip lies in (a press nearer the playhead takes the handle).
  await page.evaluate(
    (start) => {
      (window as unknown as { __emitBoxEvent: (event: unknown) => void }).__emitBoxEvent({
        id: 'e2e-gap-offline',
        source: 'onvif_profile_t',
        kind: 'audio_alarm',
        cameraId: 'gate',
        severity: 'warning',
        start: new Date(start).toISOString(),
        end: null,
        message: 'Gate: audio alarm',
      });
    },
    at + 3 * 60_000,
  );
  const mark = page.getByRole('button', { name: /^Audio alarm, / });
  await expect(mark).toBeVisible();
  const markBox = await mark.boundingBox();
  const chipBox = await chip.boundingBox();
  if (!markBox || !chipBox) throw new Error('no box');
  // Clear of the marks' column, and the mark is what a tap at its middle reaches.
  expect(chipBox.x + chipBox.width).toBeLessThanOrEqual(markBox.x + 1);
  const hit = await page.evaluate(
    ({ x, y }) => document.elementFromPoint(x, y)?.closest('[data-event-mark]') !== null,
    { x: markBox.x + markBox.width / 2, y: markBox.y + markBox.height / 2 },
  );
  expect(hit).toBe(true);
  // The tap is the mark's: it opens, and does not jump over the gap, as the chip would have.
  await page.waitForTimeout(300);
  const before = atOf(page);
  await mark.click();
  await expect(page.getByRole('dialog', { name: 'Camera event' })).toBeVisible();
  expect(atOf(page)).toBe(before);
});

test('P and N in a gap still jump, from the keyboard', async ({ page }) => {
  await page.goto(`./#/live/gate?at=${inGap()}`);
  await expect(page.getByTestId('gap-chip')).toBeVisible();
  await page.locator('body').click({ position: { x: 5, y: 5 } });
  await page.keyboard.press('p');
  await expect
    .poll(() => Math.abs(atOf(page) - (Date.now() - 2 * HOUR - 10_000)))
    .toBeLessThan(5000);
  await page.goto(`./#/live/gate?at=${inGap()}`);
  await expect(page.getByTestId('gap-chip')).toBeVisible();
  await page.locator('body').click({ position: { x: 5, y: 5 } });
  await page.keyboard.press('n');
  await expect
    .poll(() => Math.abs(atOf(page) - (Date.now() - 110 * 60_000 - 20_000)))
    .toBeLessThan(5000);
});

test('inside footage there is no chip, and the scale does not move when the chip comes and goes', async ({
  page,
}) => {
  await openPlayback(page);
  const scroller = page.getByRole('region', { name: 'Time' });
  const scale = page.getByRole('slider', { name: 'Time on the scale' });
  await expect(page.getByTestId('track').first()).toBeVisible();
  await expect(scroller.getByTestId('gap-chip')).toHaveCount(0);
  const boxes = async () =>
    Promise.all([scale.boundingBox(), scroller.boundingBox(), bar(page).boundingBox()]);
  const before = await boxes();

  // The same view, the picture in a gap: the chip appears.
  await page.evaluate((at) => {
    window.location.hash = `#/live/gate?at=${at}`;
  }, inGap());
  await expect(scroller.getByTestId('gap-chip')).toBeVisible();
  const during = await boxes();
  expect(during).toEqual(before);

  await page.evaluate(
    (at) => {
      window.location.hash = `#/live/gate?at=${at}`;
    },
    Date.now() - 3 * HOUR,
  );
  await expect(scroller.getByTestId('gap-chip')).toHaveCount(0);
  expect(await boxes()).toEqual(before);
});

test('the LIVE pill keeps its place in Playback, outlined, and goes back to live', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  const scroller = page.getByRole('region', { name: 'Time' });
  const pill = scroller.getByRole('button', { name: 'LIVE' });
  await expect(pill).toHaveAttribute('aria-pressed', 'true');
  const liveBox = await pill.boundingBox();

  await page.goto(`./#/live/gate?at=${Date.now() - 5 * 60_000}`);
  const back = scroller.getByRole('button', { name: 'Back to live' });
  await expect(back).toBeVisible();
  await expect(back).toHaveText('LIVE');
  await expect(back).toHaveAttribute('aria-pressed', 'false');
  // The track is drawn from the coverage: once it is there, the chip has had its answer.
  await expect(page.getByTestId('track').first()).toBeVisible();
  await expect(scroller.getByTestId('gap-chip')).toHaveCount(0);
  // The same place as in live, and no arrow.
  const backBox = await back.boundingBox();
  if (!liveBox || !backBox) throw new Error('no box');
  expect(Math.abs(backBox.x - liveBox.x)).toBeLessThan(1);
  expect(Math.abs(backBox.y - liveBox.y)).toBeLessThan(1);
  await expect(back.locator('svg')).toHaveCount(0);
  // Outlined in gray, the accent under the pointer.
  const fill = () => back.evaluate((element) => getComputedStyle(element).backgroundColor);
  const edge = () => back.evaluate((element) => getComputedStyle(element).borderTopColor);
  const quiet = await edge();
  expect(await fill()).toBe('rgba(0, 0, 0, 0)');
  await back.hover();
  await expect.poll(edge).not.toBe(quiet);
  await back.click();
  await expect(page).toHaveURL(/#\/live\/gate$/);
  await expect(scroller.getByRole('button', { name: 'LIVE' })).toHaveAttribute(
    'aria-pressed',
    'true',
  );
});

test('L goes back to live from Playback', async ({ page }) => {
  await page.goto(`./#/live/gate?at=${Date.now() - 5 * 60_000}`);
  await expect(
    page.getByRole('region', { name: 'Time' }).getByRole('button', { name: 'Back to live' }),
  ).toBeVisible();
  await page.keyboard.press('l');
  await expect(page).toHaveURL(/#\/live\/gate$/);
});

test('the scale draws minor ticks between its labels', async ({ page }) => {
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('minor-tick').first()).toBeVisible();
  expect(await page.getByTestId('minor-tick').count()).toBeGreaterThan(20);
});
/** The box of every control in the bar, in order: a label can change, its place may not. */
async function barBoxes(toolbar: Locator) {
  return toolbar.locator('> *, > * > button, > * > [role="radiogroup"]').evaluateAll((items) =>
    items.map((item) => {
      const { x, y, width, height } = item.getBoundingClientRect();
      return [x, y, width, height].map((value) => Math.round(value * 100) / 100);
    }),
  );
}

test('no control in the bar moves or changes size, whatever is pressed', async ({ page }) => {
  await openPlayback(page);
  await fontsReady(page);
  const before = await settledBoxes(() => barBoxes(bar(page)));
  expect(before.length).toBeGreaterThan(5);
  // The text buttons are wide enough for their longest label: it is not cut off.
  const fits = () =>
    bar(page)
      .locator('button[aria-haspopup="menu"]')
      .evaluateAll((buttons) =>
        buttons.every((button) => {
          const text = button.firstElementChild ?? button;
          return text.scrollWidth <= button.clientWidth && button.scrollWidth <= button.clientWidth;
        }),
      );
  expect(await fits()).toBe(true);

  const back = () => bar(page).getByRole('button', { name: /^Back \d+/ });
  const forward = () => bar(page).getByRole('button', { name: /^Forward \d+/ });
  const speed = () => bar(page).getByRole('button', { name: /^Playback speed/ });
  // The mocked box has no picture, so there is no Pause here (the grid's test presses it).
  for (let press = 0; press < 3; press++) await back().click();
  for (let press = 0; press < 3; press++) await forward().click();
  await expectBoxesKept(() => barBoxes(bar(page)), before);

  // The longest labels: ten minutes, and a quarter and sixteen times.
  await page.mouse.move(0, 0);
  await forward().hover();
  await page
    .getByRole('menu', { name: 'Forward step' })
    .getByRole('menuitemradio', { name: '10 min' })
    .click();
  await expect(forward()).toHaveText('+10m');
  await expectBoxesKept(() => barBoxes(bar(page)), before);
  for (const label of ['0.25×', '16×']) {
    await page.mouse.move(0, 0);
    await speed().hover();
    await page
      .getByRole('menu', { name: 'Playback speed' })
      .getByRole('menuitemradio', { name: label })
      .click();
    await expect(speed()).toHaveText(label);
    await expectBoxesKept(() => barBoxes(bar(page)), before);
    expect(await fits()).toBe(true);
  }
});

test('the time capsule keeps its box as the clock goes 9:59:59 AM, 10:00:00 AM, 12:00:00 PM', async ({
  page,
}) => {
  const day = new Date();
  day.setDate(day.getDate() - 1);
  const boxes: number[][][] = [];
  for (const [hour, minute, second, text] of [
    [9, 59, 59, '9:59:59 AM'],
    [10, 0, 0, '10:00:00 AM'],
    [12, 0, 0, '12:00:00 PM'],
    [23, 41, 3, '11:41:03 PM'],
  ] as const) {
    const at = new Date(day.getFullYear(), day.getMonth(), day.getDate(), hour, minute, second);
    await page.goto(`./#/live/gate?at=${at.getTime()}`);
    await expect(bar(page).getByText(text, { exact: true })).toBeVisible();
    await fontsReady(page);
    // The capsule and the play button after it: what follows depends on the footage there (a
    // sound button where the minute has audio, which the mock lays out from the run's clock).
    boxes.push((await settledBoxes(() => barBoxes(bar(page)))).slice(0, 2));
  }
  for (const each of boxes) expect(sameBoxes(each, boxes[0] ?? [])).toBe(true);
});

test('a click on a step button never opens its menu, however often it is repeated', async ({
  page,
}) => {
  const at = await openPlayback(page);
  const forward = bar(page).getByRole('button', { name: /^Forward \d+/ });

  for (let press = 0; press < 4; press++) await forward.click();
  await page.waitForTimeout(700);

  await expect(page.getByRole('menu')).toHaveCount(0);
  await expect.poll(() => atOf(page)).toBeGreaterThanOrEqual(at + 4 * 10_000 - 2000);
});

test('a click on the speed toggles 1× and the last other speed', async ({ page }) => {
  await openPlayback(page);
  const speed = bar(page).getByRole('button', { name: /^Playback speed/ });

  await speed.click();
  await expect(speed).toHaveText('2×');
  await speed.click();
  await expect(speed).toHaveText('1×');
  await expect(page.getByRole('menu')).toHaveCount(0);
});
