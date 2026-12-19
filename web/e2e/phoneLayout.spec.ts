import type { Locator, Page } from '@playwright/test';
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

/** A block tile's caption: its height, and the shown width of its state's words. */
/** Opens one camera's "⋯" on a phone held upright and taps a row of its sheet. */
async function tapInMore(page: Page, camera: string, row: string) {
  await page
    .getByRole('toolbar', { name: `Controls of ${camera}` })
    .getByRole('button', { name: 'More controls' })
    .tap();
  await page
    .getByRole('dialog', { name: camera })
    .getByRole('menuitem', { name: row, exact: true })
    .tap();
}

/** The controls seen in one camera's phone row, in order: a control unseen has no name. */
async function rowNames(page: Page, camera: string) {
  return page.getByRole('toolbar', { name: `Controls of ${camera}` }).evaluate((toolbar) =>
    [...(toolbar.querySelector(':scope > [data-row]')?.children ?? [])]
      .filter(
        (child) =>
          (child as HTMLElement).offsetParent !== null && !child.className.includes('sr-only'),
      )
      .map((child) => {
        const rect = child.getBoundingClientRect();
        const seen = getComputedStyle(child).visibility !== 'hidden';
        return {
          middle: Math.round(rect.top + rect.height / 2),
          left: Math.round(rect.left),
          width: rect.width,
          height: rect.height,
          name: !seen
            ? ''
            : (child.getAttribute('aria-label') ??
              child.querySelector('button')?.getAttribute('aria-label') ??
              ''),
        };
      }),
  );
}

async function captionOf(page: Page, id: string) {
  return page.locator(`figure[data-device="${id}"] figcaption`).evaluate((caption) => {
    const words = caption.querySelector('[class*="tileState"] > span:last-child');
    return {
      height: caption.getBoundingClientRect().height,
      words: words?.textContent ?? '',
      wordsWidth: words?.getBoundingClientRect().width ?? 0,
    };
  });
}

/**
 * The head row of a phone's standing scale (2026-12-08): one row above the scale, never over it,
 * a finger's height, as wide as the screen at most. All and the filter at the left, the calendar,
 * one Live and the zoom at the right; no LIVE pill, no zoom button with a panel.
 */
async function expectHeadRow(scroller: Locator, scaleBox: { y: number }, size: { width: number }) {
  const head = scroller.getByRole('toolbar', { name: 'Timeline' });
  const row = await head.boundingBox();
  if (!row) throw new Error('no head row');
  expect(row.y + row.height).toBeLessThanOrEqual(scaleBox.y + 1);
  expect(row.height).toBeGreaterThanOrEqual(44);
  expect(row.x + row.width).toBeLessThanOrEqual(size.width + 1);
  const all = await head.getByRole('button', { name: 'All' }).boundingBox();
  const filter = await head.getByRole('button', { name: /^Event marks/ }).boundingBox();
  const date = await head.getByRole('button', { name: /Choose a day$/ }).boundingBox();
  const zoomIn = await head.getByRole('button', { name: 'Zoom in' }).boundingBox();
  if (!all || !filter || !date || !zoomIn) throw new Error('no head controls');
  // One row: every control on one line, each a finger's target.
  for (const box of [all, filter, date, zoomIn]) {
    expect(Math.abs(box.y + box.height / 2 - (row.y + row.height / 2))).toBeLessThanOrEqual(2);
    expect(box.height).toBeGreaterThanOrEqual(44);
  }
  expect(all.x).toBeLessThan(filter.x);
  expect(filter.x + filter.width).toBeLessThanOrEqual(date.x);
  expect(zoomIn.x + zoomIn.width).toBeGreaterThan(size.width * 0.85);
  await expect(head.getByRole('button', { name: /live/i })).toHaveCount(1);
  await expect(scroller.getByText('LIVE', { exact: true })).toHaveCount(0);
  await expect(scroller.getByRole('button', { name: 'Zoom', exact: true })).toHaveCount(0);
}

/**
 * The grid with its timeline on a phone held upright:
 * the cameras on top as a block of two columns, at most 40% of the height under the header and
 * scrolling inside itself, then the one-camera view's standing scale down to the bottom bar: its
 * head row above it, the event pictures right of the bar.
 */
async function expectStandingGrid(
  page: Page,
  size: { width: number; height: number },
  { pictures = true }: { pictures?: boolean } = {},
) {
  const scroller = page.getByRole('region', { name: 'Time' });
  const scale = scroller.getByRole('slider', { name: 'Time on the scale' });
  await expect(scale).toBeVisible();
  await expect(scale).toHaveAttribute('aria-orientation', 'vertical');
  await expect(scroller).not.toHaveAttribute('data-horizontal', '');
  await expect(scroller).toHaveAttribute('data-phone', '');
  // The type chips and the strip give their place to the block: the scale's pictures show the list.
  await expect(page.getByRole('group', { name: /^\w+ types$/ })).toHaveCount(0);
  await expect(page.getByRole('list', { name: /^Recent / })).toHaveCount(0);

  // Nothing over the block but the cameras: "System status" is in the header's "⋯", and the
  // "Cameras N" heading is read out, not shown.
  await expect(page.getByRole('button', { name: 'System status', exact: true })).toHaveCount(0);
  const heading = await page
    .getByRole('heading', { level: 2, name: /^Cameras \d+$/ })
    .boundingBox();
  expect(heading?.height ?? 0).toBeLessThanOrEqual(1);

  const list = page.locator('ul[aria-label="Cameras"]');
  const tiles = list.locator('figure[data-device]');
  await expect(tiles.first()).toBeVisible();
  const grid = await box(page, 'ul[aria-label="Cameras"]');
  const header = await box(page, 'header');
  const nav = await page.getByRole('navigation', { name: 'Main' }).boundingBox();
  if (!nav) throw new Error('no nav');
  // A block of at most 40% of the height under the header, which scrolls inside itself.
  expect(grid.height).toBeLessThanOrEqual(0.4 * (nav.y - (header.y + header.height)) + 1);
  expect(
    await list.evaluate((element) => element.scrollHeight > element.clientHeight + 1),
    'the block scrolls inside itself',
  ).toBe(true);
  // Two columns of small tiles.
  const firstTwo = await tiles.evaluateAll((figures) =>
    figures.slice(0, 2).map((figure) => {
      const rect = figure.getBoundingClientRect();
      return { left: Math.round(rect.left), top: Math.round(rect.top), width: rect.width };
    }),
  );
  expect(firstTwo[0]?.top).toBe(firstTwo[1]?.top);
  expect(firstTwo[0]?.left).toBeLessThan(firstTwo[1]?.left ?? 0);
  expect(firstTwo[0]?.width ?? size.width).toBeLessThan(size.width / 2);

  // Under the block, the scale fills the rest down to the bottom bar, taller than wide.
  const time = await scroller.boundingBox();
  const scaleBox = await scale.boundingBox();
  if (!time || !scaleBox) throw new Error('no boxes');
  expect(time.y).toBeGreaterThanOrEqual(grid.y + grid.height - 1);
  expect(time.y + time.height).toBeLessThanOrEqual(nav.y + 1);
  expect(nav.y - (time.y + time.height)).toBeLessThan(24);
  expect(scaleBox.height).toBeGreaterThan(scaleBox.width);
  expect(Math.round(time.width)).toBe(size.width);

  // One head row above the scale: the chips, the calendar, one Live and the zoom; none in the top
  // bar, nothing over the tape (2026-12-08).
  await expect(page.getByRole('banner').getByRole('button', { name: /Choose a day$/ })).toHaveCount(
    0,
  );
  await expectHeadRow(scroller, scaleBox, size);
  // The Alerts as event cards right of the bar, each naming its camera.
  if (pictures) {
    const thumb = scroller.getByTestId('event-thumb').first();
    await expect(thumb).toBeVisible();
    await expect(thumb.getByTestId('event-card-words')).toBeVisible();
    const bar = await scroller.getByTestId('track').first().boundingBox();
    const picture = await thumb.boundingBox();
    if (!bar || !picture) throw new Error('no bar or picture');
    expect(picture.x).toBeGreaterThan(bar.x + bar.width);
  }
  await expectNoSidewaysScroll(page, 'the grid with its standing scale');
}

for (const size of SIZES) {
  test.describe(`${String(size.width)} x ${String(size.height)}`, () => {
    test.beforeEach(async ({ page }) => {
      await page.setViewportSize(size);
    });

    test('one camera in Playback is the picture, one row of controls and the standing scroller, with no strip', async ({
      page,
    }) => {
      const at = Date.now() - 2 * 3_600_000;
      await page.goto(`./#/live/gate?at=${String(at)}`);
      const scale = page.getByRole('slider', { name: 'Time on the scale' });
      await expect(scale).toHaveAttribute('aria-orientation', 'vertical');
      await expect(scale).toHaveAttribute('aria-valuetext', /^Playback, /);

      // No strip of the other cameras.
      await expect(
        page
          .locator('ul[aria-label="Cameras"] li:not([class*="stageSlot"]) figure[data-device]')
          .first(),
      ).toBeHidden();

      const figure = await box(page, 'figure[data-device="gate"]');
      const picture = await box(page, 'figure[data-device="gate"] [role="group"][aria-label]');
      // No name row: the name is read out only, and it has the focus.
      const name = page.getByRole('heading', { level: 2, name: 'Gate' });
      await expect(name).toBeFocused();
      expect((await name.boundingBox())?.width ?? 0).toBeLessThanOrEqual(1);
      const controls = page.getByRole('toolbar', { name: 'Controls of Gate' });
      const row = await controls.getByRole('button', { name: 'Turn sound on' }).boundingBox();
      const time = await box(page, 'section[aria-label="Time"]');
      const nav = await page.getByRole('navigation', { name: 'Main' }).boundingBox();
      if (!row || !nav) throw new Error('no boxes');

      // Top to bottom: the picture at the full width, the one row of controls, then the scroller
      // down to the bottom bar.
      expect(figure.width).toBe(size.width);
      expect(Math.round(picture.width)).toBe(size.width);
      expect(row.y).toBeGreaterThanOrEqual(picture.y + picture.height - 1);
      // Nothing of the bar is laid on the scroller, over its event pictures.
      await expect(
        page
          .getByRole('region', { name: 'Time' })
          .getByRole('button', { name: /^(Back \d|Forward |Play$|Pause$|Playback speed)/ }),
      ).toHaveCount(0);
      // Full screen is a row of "⋯": nothing over the picture's corner.
      await expect(page.getByRole('button', { name: 'Full screen' })).toHaveCount(0);
      expect(time.y).toBeGreaterThanOrEqual(row.y + row.height - 1);
      expect(time.y + time.height).toBeLessThanOrEqual(nav.y);
      expect(time.height).toBeGreaterThan(200);

      // One fixed row, never scrolling, no slot empty: the speaker, back a step, play/pause,
      // forward a step, the speed and "⋯".
      await expect(controls).not.toHaveAttribute('data-scroll');
      const order = await rowNames(page, 'Gate');
      expect(new Set(order.map((each) => each.middle)).size).toBe(1);
      expect(order.map((each) => each.name)).toEqual([
        'Turn sound on',
        expect.stringMatching(/^Back /),
        'Play',
        expect.stringMatching(/^Forward /),
        'Playback speed, 1×',
        'More controls',
      ]);
      for (const each of order) expect(each.height).toBeGreaterThanOrEqual(44);
      // The picture's zoom button is not shown: a pinch zooms.
      await expect(controls.getByRole('button', { name: 'Zoom', exact: true })).toBeHidden();
      const speakerBox = await controls
        .getByRole('button', { name: 'Turn sound on' })
        .boundingBox();
      expect(speakerBox?.width).toBeGreaterThanOrEqual(44);
      expect(speakerBox?.height).toBeGreaterThanOrEqual(44);

      // The rest is in the sheet of "⋯", Quality first; the event filter is the scale's head row's.
      await controls.getByRole('button', { name: 'More controls' }).tap();
      const more = page.getByRole('dialog', { name: 'Gate' });
      await expect(more.getByRole('menuitem')).toHaveText([
        'Quality',
        'Clip',
        'Add to case',
        'Full screen',
        'Camera settings',
        'Debug',
        'Help',
      ]);
      if (SHOTS) {
        await page.screenshot({ path: `${SHOTS}/one-camera-more-${String(size.width)}.png` });
      }
      await page.keyboard.press('Escape');
      await expect(more).toHaveCount(0);
      await expect(page.getByRole('button', { name: /^Playback speed/ })).toHaveCount(1);
      await expectNoSidewaysScroll(page, 'one camera, the row scrolled to its end');
      if (SHOTS) {
        await page.screenshot({ path: `${SHOTS}/one-camera-row-end-${String(size.width)}.png` });
      }

      // The calendar is in the scale's head row, not in the top bar; the scale runs to the
      // scroller's foot, nothing over it.
      const scroller = page.getByRole('region', { name: 'Time' });
      await expect(
        page.locator('header').getByRole('button', { name: /Choose a day$/ }),
      ).toHaveCount(0);
      const head = scroller.getByRole('toolbar', { name: 'Timeline' });
      const live = head.getByRole('button', { name: 'Back to live' });
      const scaleBox = await scale.boundingBox();
      if (!scaleBox) throw new Error('no scale');
      await expectHeadRow(scroller, scaleBox, size);
      expect(time.y + time.height - (scaleBox.y + scaleBox.height)).toBeLessThan(24);
      // The labels and the track keep to the left: the pictures have the rest.
      expect(scaleBox.x + scaleBox.width).toBeLessThan(size.width / 2);

      await expectNoSidewaysScroll(page, 'one camera, playback');
      if (SHOTS) {
        await page.screenshot({ path: `${SHOTS}/one-camera-${String(size.width)}.png` });
      }

      // Zoom out in the head row is a tap's zoom (a pinch is the other).
      const zoomed = Number(await scale.getAttribute('data-span'));
      await head.getByRole('button', { name: 'Zoom out' }).tap();
      await expect
        .poll(async () => Number(await scale.getAttribute('data-span')))
        .toBeGreaterThan(zoomed);

      // The one Live goes back to live, and is pressed there.
      await live.tap();
      await expect(page).toHaveURL(/#\/live\/gate$/);
      await expect(head.getByRole('button', { name: 'Live' })).toHaveAttribute(
        'aria-pressed',
        'true',
      );
    });

    test('the speed in the row opens on a tap with exactly 1×, 2×, 4× and 8×, and the row never wraps', async ({
      page,
    }) => {
      // The widest steps either way, so the row is at its widest.
      await page.addInitScript(() => {
        window.localStorage.setItem('bullseye.playback.step', '10m');
      });
      await page.goto(`./#/live/gate?at=${String(Date.now() - 2 * 3_600_000)}`);
      const controls = page.getByRole('toolbar', { name: 'Controls of Gate' });
      const speed = controls.getByRole('button', { name: 'Playback speed, 1×' });
      await expect(speed).toBeVisible();
      await expect(speed).toHaveText('1×');

      // The controls of the row (the speaker, the steps, play/pause, the speed and "⋯"): each a
      // 44 px target, all on one line, and the bar itself inside the screen.
      const rowOf = () =>
        controls.evaluate((toolbar) =>
          [...(toolbar.querySelector(':scope > [data-row]')?.children ?? [])]
            .filter(
              (child) =>
                (child as HTMLElement).offsetParent !== null &&
                !child.className.includes('sr-only'),
            )
            .map((child) => child.getBoundingClientRect())
            .map((rect) => ({
              middle: Math.round(rect.top + rect.height / 2),
              height: rect.height,
            })),
        );
      const controlsOfRow = await rowOf();
      expect(controlsOfRow.length).toBe(6);
      for (const each of controlsOfRow) expect(each.height).toBeGreaterThanOrEqual(44);
      expect(new Set(controlsOfRow.map((each) => each.middle)).size).toBe(1);
      const barBox = await controls.boundingBox();
      expect((barBox?.x ?? 0) + (barBox?.width ?? 0)).toBeLessThanOrEqual(size.width);

      // A tap opens the menu (it does not toggle a speed), with the phone's four speeds only.
      await speed.tap();
      const menu = page.getByRole('menu', { name: 'Playback speed' });
      await expect(menu).toBeVisible();
      await expect(menu.getByRole('menuitemradio')).toHaveText(['1×', '2×', '4×', '8×']);
      await expect(menu.getByRole('menuitemradio', { name: '1×', exact: true })).toHaveAttribute(
        'aria-checked',
        'true',
      );
      const menuBox = await menu.boundingBox();
      if (!menuBox) throw new Error('no box');
      expect(menuBox.x).toBeGreaterThanOrEqual(0);
      expect(menuBox.x + menuBox.width).toBeLessThanOrEqual(size.width);
      await menu.getByRole('menuitemradio', { name: '4×', exact: true }).tap();
      await expect(menu).toHaveCount(0);
      await expect(controls.getByRole('button', { name: 'Playback speed, 4×' })).toHaveText('4×');

      // A key may choose a speed the phone does not offer: it shows the nearest, says the real one,
      // and its menu checks none.
      for (let press = 0; press < 3; press += 1) await page.keyboard.press('[');
      const slow = controls.getByRole('button', { name: 'Playback speed, 0.5×' });
      await expect(slow).toHaveText('1×');
      await slow.tap();
      await expect(menu.getByRole('menuitemradio', { checked: true })).toHaveCount(0);
      await menu.getByRole('menuitemradio', { name: '1×', exact: true }).tap();
      await expect(controls.getByRole('button', { name: 'Playback speed, 1×' })).toBeVisible();
      expect(new Set((await rowOf()).map((each) => each.middle)).size).toBe(1);

      // Live's row has no speed (it plays at 1×), no steps and no play/pause.
      await page
        .getByRole('region', { name: 'Time' })
        .getByRole('button', { name: 'Back to live' })
        .tap();
      await expect(page).toHaveURL(/#\/live\/gate$/);
      await expect(page.getByRole('button', { name: /^Back / })).toHaveCount(0);
      await expect(page.getByRole('button', { name: /^Playback speed/ })).toHaveCount(0);
      await expect(page.getByRole('button', { name: /^Forward / })).toHaveCount(0);
      expect(new Set((await rowOf()).map((each) => each.middle)).size).toBe(1);
      await expectNoSidewaysScroll(page, 'one camera, the speed menu');
    });

    test('live, the row is the speaker, Hold to talk, LQ/HQ and "⋯", 44 px targets; Playback has a row of its own', async ({
      page,
    }) => {
      // Gate takes the voice (its ONVIF backchannel) and the mocked user is an administrator.
      await page.goto('./#/live/gate');
      const controls = page.getByRole('toolbar', { name: 'Controls of Gate' });
      const talk = controls.getByRole('button', { name: 'Hold to talk' });
      await expect(talk).toBeVisible();
      await expect(controls.getByRole('button', { name: 'Turn sound on' })).toBeVisible();
      // One fixed row of five, spread over the screen's width: Gate does not move, so no PTZ.
      const order = await rowNames(page, 'Gate');
      expect(new Set(order.map((each) => each.middle)).size).toBe(1);
      expect(order.map((each) => each.name)).toEqual([
        'Turn sound on',
        'Hold to talk',
        expect.stringMatching(/^Picture quality, [HL]Q/),
        'More controls',
      ]);
      // Live has no steps, no play/pause and no speed on a phone: nothing on the playhead either.
      await expect(
        page.getByRole('button', { name: /^(Back |Forward |Play$|Pause$|Playback speed)/ }),
      ).toHaveCount(0);
      for (const each of order) expect(each.width).toBeGreaterThanOrEqual(44);
      // "⋯" holds the step back into the recordings first, then Talk settings.
      await controls.getByRole('button', { name: 'More controls' }).tap();
      const commands = page.getByRole('dialog', { name: 'Gate' }).getByRole('menuitem');
      await expect(commands.first()).toHaveText('Back 10 seconds');
      await expect(commands.nth(1)).toHaveText('Talk settings');
      await page.keyboard.press('Escape');
      const bar = await controls.boundingBox();
      expect((bar?.x ?? 0) + (bar?.width ?? 0)).toBeLessThanOrEqual(size.width);
      const talkBox = await talk.boundingBox();
      expect(talkBox?.width).toBeGreaterThanOrEqual(44);
      expect(talkBox?.height).toBeGreaterThanOrEqual(44);
      await expectNoSidewaysScroll(page, 'one camera, live, with talk');
      if (SHOTS) {
        await page.screenshot({ path: `${SHOTS}/one-camera-talk-${String(size.width)}.png` });
      }
      // In Playback the row is its own, with no empty place: talk and LQ/HQ are not in it.
      await page.goto(`./#/live/gate?at=${String(Date.now() - 3 * 3_600_000)}`);
      await expect(page.locator('figure[data-device="gate"]')).toHaveAttribute(
        'data-mode',
        'playback',
      );
      // The speaker comes once the footage is known to have sound (two hours ago is in a gap).
      await expect(controls.getByRole('button', { name: 'Turn sound on' })).toBeVisible();
      const played = await rowNames(page, 'Gate');
      expect(played.map((each) => each.name)).toEqual([
        'Turn sound on',
        expect.stringMatching(/^Back /),
        expect.stringMatching(/^(Play|Pause)$/),
        expect.stringMatching(/^Forward /),
        expect.stringMatching(/^Playback speed, /),
        'More controls',
      ]);
      for (const each of played) expect(each.width).toBeGreaterThanOrEqual(44);
    });

    test('LQ/HQ in the row opens the Quality sheet, and a tap on Low quality chooses it', async ({
      page,
    }) => {
      await page.goto('./#/live/gate');
      const controls = page.getByRole('toolbar', { name: 'Controls of Gate' });
      await controls.getByRole('button', { name: /^Picture quality, HQ/ }).tap();
      const sheet = page.getByRole('dialog', { name: 'Quality' });
      await expect(sheet.getByRole('menuitemradio', { name: 'High quality' })).toHaveAttribute(
        'aria-checked',
        'true',
      );
      await sheet.getByRole('menuitemradio', { name: 'Low quality' }).tap();
      await expect(sheet).toHaveCount(0);
      await expect(controls.getByRole('button', { name: /^Picture quality, LQ/ })).toBeVisible();
    });

    test('no name is shown; live and not yet live, a small label at the picture’s top left says the state in words', async ({
      page,
    }) => {
      // The mocked gate describes its stream and sends no picture: live, it stays "Connecting…",
      // one of the states that are not plainly live, as "Catching up…" is (a unit test has that one).
      await page.goto('./#/live/gate');
      const figure = page.locator('figure[data-device="gate"]');
      const picture = await box(page, 'figure[data-device="gate"] [role="group"][aria-label]');
      const caption = figure.locator('figcaption');
      await expect(caption).toHaveAttribute('data-words', '');
      // A browser with no H.265 (the CI's Chromium on Linux) says "Cannot play" for the gate's
      // stream instead: also a state in words, laid out the same.
      const words = caption.getByText(/^(Connecting…|Cannot play)$/);
      await expect(words).toBeVisible();
      const name = page.getByRole('heading', { level: 2, name: 'Gate' });
      // The heading has the focus (for a screen reader) but no ring: it is not a control. It is
      // read out, not shown.
      await expect(name).toBeFocused();
      expect(await name.evaluate((node) => getComputedStyle(node).outlineStyle)).toBe('none');
      expect((await name.boundingBox())?.width ?? 0).toBeLessThanOrEqual(1);
      const wordsBox = await words.boundingBox();
      const captionBox = await caption.boundingBox();
      if (!wordsBox || !captionBox) throw new Error('no boxes');
      // In the picture's top left corner, in its top half, inside the screen.
      expect(captionBox.x).toBeGreaterThanOrEqual(picture.x);
      expect(captionBox.y).toBeGreaterThanOrEqual(picture.y);
      expect(captionBox.y + captionBox.height).toBeLessThanOrEqual(picture.y + picture.height / 2);
      expect(captionBox.x + captionBox.width).toBeLessThanOrEqual(size.width);
      expect(wordsBox.width).toBeGreaterThan(10);
      await expectNoSidewaysScroll(page, 'one camera, live, connecting');
      if (SHOTS && size.width === 390) {
        await page.screenshot({ path: `${SHOTS}/live-${String(size.width)}.png` });
      }

      // Playback: nothing over the picture; the timeline has the time.
      await page.goto(`./#/live/gate?at=${String(Date.now() - 2 * 3_600_000)}`);
      await expect(page.getByRole('slider', { name: 'Time on the scale' })).toHaveAttribute(
        'aria-valuetext',
        /^Playback, /,
      );
      await expect(caption).not.toHaveAttribute('data-words');
      expect((await caption.boundingBox())?.width ?? 0).toBeLessThanOrEqual(1);
    });

    test('the coverage bar stands beside the time labels and several pictures show right of it, never overlapping', async ({
      page,
    }) => {
      // Two vehicles at Gate, half an hour apart above the moment: pictures apart (motion has none).
      await page.goto('./#/live/gate');
      // The mocked box's hook is there once the app has started.
      await page.waitForFunction(
        () => typeof (window as unknown as { __cameraSays?: unknown }).__cameraSays === 'function',
      );
      for (const [id, minutesAgo] of [
        ['e2e-apart-1', 105],
        ['e2e-apart-2', 75],
      ] as const) {
        const said = await page.evaluate(
          ({ id, minutesAgo }) =>
            (window as unknown as { __cameraSays: (event: unknown) => boolean }).__cameraSays({
              id,
              source: 'onvif_profile_m',
              kind: 'vehicle',
              cameraId: 'gate',
              severity: 'info',
              start: new Date(Date.now() - minutesAgo * 60_000).toISOString(),
              end: new Date(Date.now() - minutesAgo * 60_000 + 4_000).toISOString(),
              message: 'Gate: vehicle',
            }),
          { id, minutesAgo },
        );
        expect(said).toBe(true);
      }
      await page.goto(`./#/live/gate?at=${String(Date.now() - 2 * 3_600_000)}`);
      const scroller = page.getByRole('region', { name: 'Time' });
      const bar = scroller.getByTestId('track').first();
      await expect(bar).toBeVisible();
      const pictures = scroller.getByTestId('event-thumb');
      await expect(pictures.first()).toBeVisible();

      const time = await scroller.boundingBox();
      const barBox = await bar.boundingBox();
      if (!time || !barBox) throw new Error('no boxes');
      // The bar in the left third of the scroller, right after the labels.
      expect(barBox.x + barBox.width).toBeLessThan(time.x + time.width / 3);
      const labelsEnd = await scroller.evaluate((section) =>
        Math.max(
          ...[...section.querySelectorAll('[class*="scrollerLabel"]:not([class*="Sizer"])')].map(
            (label) => {
              const range = document.createRange();
              range.selectNodeContents(label);
              return range.getBoundingClientRect().right;
            },
          ),
        ),
      );
      expect(barBox.x - labelsEnd).toBeLessThan(32);

      // The playhead's pill lies across the label column: no label's text shows under it.
      const underPill = () =>
        scroller.evaluate((section) => {
          const pill = section.querySelector('[class*="scrollerPlayheadPill"]');
          if (!pill) return null;
          const p = pill.getBoundingClientRect();
          return [...section.querySelectorAll('[class*="scrollerLabel"]:not([class*="Sizer"])')]
            .filter((label) => getComputedStyle(label).color !== 'rgba(0, 0, 0, 0)')
            .map((label) => {
              const range = document.createRange();
              range.selectNodeContents(label);
              return range.getBoundingClientRect();
            })
            .filter(
              (l) => l.left < p.right && l.right > p.left && l.top < p.bottom && l.bottom > p.top,
            ).length;
        });
      // Polled: the scale may still be settling on the moment.
      await expect.poll(underPill).toBe(0);

      // Several event cards at once on the phone's scale.
      await expect.poll(() => pictures.count()).toBeGreaterThanOrEqual(2);
      // Each card is its picture, 16:9 and `--size-phone-card-picture` (128 px) wide, then its
      // words; as high as its picture (a finger's target), right of the bar, inside the screen.
      const boxes = [];
      for (const card of await pictures.all()) {
        const found = await card.boundingBox();
        const still = await card.locator('[class*="pictureCardPicture"]').boundingBox();
        const words = await card.getByTestId('event-card-words').boundingBox();
        if (!found || !still || !words) continue;
        boxes.push(found);
        expect(Math.abs(still.height - (still.width * 9) / 16)).toBeLessThan(2);
        expect(Math.abs(still.width - 128)).toBeLessThan(2);
        expect(Math.abs(found.height - still.height)).toBeLessThan(2);
        expect(found.height).toBeGreaterThanOrEqual(44);
        expect(found.x).toBeGreaterThan(barBox.x + barBox.width);
        expect(found.x + found.width).toBeLessThanOrEqual(size.width);
        // The words beside the picture, whole: the kind, the time and how long.
        expect(words.x).toBeGreaterThanOrEqual(still.x + still.width);
        expect(words.x + words.width).toBeLessThanOrEqual(found.x + found.width + 1);
        await expect(card.getByTestId('event-card-words')).toContainText(/\d:\d\d:\d\d/);
      }
      // At least two pictures apart, so the check below checks something.
      expect(boxes.length).toBeGreaterThanOrEqual(2);
      boxes.sort((a, b) => a.y - b.y);
      for (let index = 1; index < boxes.length; index += 1) {
        const above = boxes[index - 1];
        const below = boxes[index];
        if (!above || !below) continue;
        expect(below.y).toBeGreaterThanOrEqual(above.y + above.height - 1);
      }

      // The ticking time box stays gone from the row (only a screen reader has the time), in Playback and live.
      const controls = page.getByRole('toolbar', { name: 'Controls of Gate' });
      const timeSeen = () =>
        controls.evaluate((toolbar) =>
          [...toolbar.querySelectorAll('[class*="stageTime"], time')].some(
            (each) => each.closest('.sr-only') === null && each.getBoundingClientRect().width > 1,
          ),
        );
      expect(await timeSeen()).toBe(false);
      await scroller.getByRole('button', { name: 'Back to live' }).tap();
      await expect(page).toHaveURL(/#\/live\/gate$/);
      await expect(controls).toBeVisible();
      expect(await timeSeen()).toBe(false);
      await expectNoSidewaysScroll(page, 'one camera, the pictures beside the scale');
    });

    test('the event filter, the last of the head row’s chips, takes a kind’s marks off the scale, and All brings them back', async ({
      page,
    }) => {
      await page.goto(`./#/live/gate?at=${String(Date.now() - 2 * 3_600_000)}`);
      const marks = page.getByTestId('event-mark');
      await expect(marks.first()).toBeVisible();
      const before = await marks.count();
      const head = page.getByRole('toolbar', { name: 'Timeline' });
      // A kind's chip (its glyph, its name read out; not Live) shows that kind alone; All shows
      // every kind again.
      const kind = head
        .locator('button[aria-pressed][aria-label]:not([aria-label="Back to live"])')
        .filter({ visible: true })
        .first();
      await expect(kind).toBeVisible();
      await kind.tap();
      await expect(kind).toHaveAttribute('aria-pressed', 'true');
      await expect(head.getByRole('button', { name: 'All' })).toHaveAttribute(
        'aria-pressed',
        'false',
      );
      await expect
        .poll(
          async () =>
            new Set(
              await marks.evaluateAll((all) => all.map((one) => (one as HTMLElement).dataset.kind)),
            ).size,
        )
        .toBeLessThanOrEqual(1);
      await head.getByRole('button', { name: 'All' }).tap();
      await expect.poll(() => marks.count()).toBe(before);
      await head.getByRole('button', { name: /^Event marks/ }).tap();
      const menu = page.getByRole('dialog', { name: 'Event marks' });
      await expect(menu).toBeVisible();
      // Each source is a group of its own with its own tick (they are never one category): all
      // unticked take every mark off the scale; ticked, they come back.
      const sources = ['Camera alarms', 'Camera analytics', 'Bullseye detections'].map((name) =>
        menu.getByRole('checkbox', { name, exact: true }),
      );
      for (const source of sources) await source.uncheck();
      await expect(menu).toBeVisible();
      await expect(marks).toHaveCount(0);
      for (const source of sources) await source.check();
      await expect.poll(() => marks.count()).toBe(before);
    });

    test('the full screen button shows the picture alone, turns to landscape, and leaves the same way', async ({
      page,
    }) => {
      // A browser with full screen and an orientation lock that refuses, as Chrome on a phone (mocked).
      await page.addInitScript(() => {
        let element: Element | null = null;
        const locks: string[] = [];
        Object.defineProperty(window, '__locks', { value: locks });
        Object.defineProperty(document, 'fullscreenEnabled', {
          get: () => true,
          configurable: true,
        });
        Object.defineProperty(document, 'fullscreenElement', {
          get: () => element,
          configurable: true,
        });
        Element.prototype.requestFullscreen = function (this: Element) {
          // The mock keeps the element asked for, as the browser does.
          // eslint-disable-next-line @typescript-eslint/no-this-alias
          element = this;
          document.dispatchEvent(new Event('fullscreenchange'));
          return Promise.resolve();
        };
        document.exitFullscreen = () => {
          element = null;
          document.dispatchEvent(new Event('fullscreenchange'));
          return Promise.resolve();
        };
        Object.defineProperty(screen.orientation, 'lock', {
          value: (orientation: string) => {
            locks.push(orientation);
            return Promise.reject(new Error('not here'));
          },
          configurable: true,
        });
      });
      await page.goto('./#/live/gate');
      const controls = page.getByRole('toolbar', { name: 'Controls of Gate' });
      const figure = page.locator('figure[data-device="gate"]');
      await tapInMore(page, 'Gate', 'Full screen');
      await expect(figure).toHaveAttribute('data-full', '');
      expect(
        await page.evaluate(() => (window as unknown as { __locks: string[] }).__locks),
      ).toEqual(['landscape']);
      // The picture alone, filling the screen.
      expect(await figure.boundingBox()).toEqual({
        x: 0,
        y: 0,
        width: size.width,
        height: size.height,
      });
      if (SHOTS && size.width === 390) {
        await page.screenshot({ path: `${SHOTS}/full-screen-${String(size.width)}.png` });
      }
      // Turned sideways (a lock that works, or the phone turned): still the picture alone.
      await page.setViewportSize({ width: size.height, height: size.width });
      await expect
        .poll(() => figure.boundingBox())
        .toEqual({ x: 0, y: 0, width: size.height, height: size.width });
      await expect(controls.getByRole('button', { name: 'Leave full screen' })).toBeAttached();
      await page.setViewportSize(size);
      // The same row leaves, its name saying so now.
      await tapInMore(page, 'Gate', 'Leave full screen');
      await expect(figure).not.toHaveAttribute('data-full');
      // The browser's own way out (Escape, Back) leaves as well.
      await tapInMore(page, 'Gate', 'Full screen');
      await expect(figure).toHaveAttribute('data-full', '');
      // A step back from live (←: the phone's live row has no step button) swaps the live bar for
      // Playback's: full screen stays.
      await page.evaluate(() => {
        (document.activeElement as HTMLElement | null)?.blur();
      });
      await page.keyboard.press('ArrowLeft');
      await expect(figure).toHaveAttribute('data-mode', 'playback');
      await expect(figure).toHaveAttribute('data-full', '');
      expect(await page.evaluate(() => document.fullscreenElement?.tagName)).toBe('FIGURE');
      await page.evaluate(() => document.exitFullscreen());
      await expect(figure).not.toHaveAttribute('data-full');
    });

    test.describe("the strip of today's events", () => {
      // The strip opens on the app's own default, Detections (Alerts is no fixed list
      // any more), not the older specs' All events.
      test.use({ feedChoice: null });

      // At noon: just after midnight today has no events yet.
      test.beforeEach(async ({ page }) => {
        const noon = new Date();
        noon.setHours(12, 0, 0, 0);
        await page.clock.install({ time: noon });
      });

      test("the Live grid is the strip of today's detections, the camera count and one column, with no timeline", async ({
        page,
      }) => {
        await page.goto('./#/live');
        const tiles = page.locator('ul[aria-label="Cameras"] figure[data-device]');
        await expect(tiles.first()).toBeVisible();
        const strip = page.getByRole('list', { name: 'Recent detections' });
        await expect(strip.getByRole('button').first()).toBeVisible();
        // Each picture's time is written under it, so the picture has no time chip of its own.
        await expect(strip.locator('[data-still="picture"]').first()).toBeVisible();
        await expect(strip.locator('time').first()).toBeVisible();
        await expect(strip.locator('[data-still-caption]')).toHaveCount(0);
        const label = page.getByRole('heading', { level: 2, name: /^Cameras \d+$/ });
        await expect(label).toHaveText(`Cameras ${String(await tiles.count())}`);

        // The chips and "System status" are in the header's "⋯", not on the page.
        await expect(page.getByRole('group', { name: 'Detection types' })).toHaveCount(0);
        await expect(page.getByRole('button', { name: 'System status', exact: true })).toHaveCount(
          0,
        );
        // Top to bottom: the strip, the label, the cameras.
        const top = async (locator: ReturnType<typeof page.locator>) =>
          (await locator.first().boundingBox())?.y ?? Number.NaN;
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
        if (SHOTS) {
          await page.screenshot({ path: `${SHOTS}/live-option-off-${String(size.width)}.png` });
        }

        // A chip is one type: pressed, the strip shows that type only; pressed again, all of them.
        const all = await strip.getByRole('button').count();
        await page.getByRole('button', { name: 'More Live options' }).tap();
        const sheet = page.getByRole('dialog', { name: 'More Live options' });
        const chips = sheet.getByRole('group', { name: 'Detection types' }).getByRole('button');
        await expect(chips.first()).toBeVisible();
        // Above the sheet's rows.
        expect(await top(chips)).toBeLessThan(
          await top(sheet.getByRole('button', { name: 'System status', exact: true })),
        );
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

      test('a detection tapped in the strip opens its camera at its time', async ({ page }) => {
        await page.goto('./#/live');
        const alert = page
          .getByRole('list', { name: 'Recent detections' })
          .getByRole('button')
          .first();
        await expect(alert).toBeVisible();
        const name = (await alert.getAttribute('aria-label')) ?? '';
        const camera = /^[^,]+, ([^,]+), /.exec(name)?.[1] ?? '';
        expect(camera).not.toBe('');
        // The detection's own start: the camera opens there, less its lead-in.
        const start = Date.parse((await alert.locator('time').getAttribute('datetime')) ?? '');
        await alert.tap();
        await expect(page).toHaveURL(/#\/live\/[\w-]+\?at=\d+$/);
        await expect(page.getByRole('heading', { level: 2, name: camera })).toBeVisible();
        const at = Number(new URL(page.url()).hash.split('at=')[1]);
        expect(at).toBeLessThanOrEqual(start);
        expect(start - at).toBeLessThan(60_000);
        await expect(page.locator(`figure[data-device]`).first()).toBeAttached();
        await expectNoSidewaysScroll(page, 'a camera opened from a detection');
      });
    });

    test('in the grid in Playback the cameras are a block over the bar, and the standing scale has Back to live', async ({
      page,
    }) => {
      await page.goto(`./#/live?at=${String(Date.now() - 3 * 3_600_000)}`);
      const tiles = page.locator('ul[aria-label="Cameras"] figure[data-device]');
      await expect(tiles.first()).toHaveAttribute('data-mode', 'playback');
      const bar = page.getByRole('toolbar', { name: 'Controls of all cameras' });
      await expect(bar).toBeVisible();
      // Playing a recording, the one-camera view's standing scale is under the cameras.
      await expectStandingGrid(page, size, { pictures: false });
      const scroller = page.getByRole('region', { name: 'Time' });
      await expect(scroller.getByRole('button', { name: 'Back to live' })).toBeVisible();
      // A tile's caption is one small row, the dot and the name: no "Playback, time" in sight.
      const playbackCaption = await captionOf(page, 'gate');
      expect(playbackCaption.height).toBeLessThanOrEqual(28);
      expect(playbackCaption.words).toMatch(/^Playback, /);
      expect(playbackCaption.wordsWidth).toBeLessThanOrEqual(1);
      await expect(tiles.first().getByText('No picture', { exact: true })).toBeHidden();
      // The bar between the block (with the deleted cameras' names under its tiles) and the scale, on
      // one row.
      await expect(page.getByRole('region', { name: 'Deleted cameras' })).toBeVisible();
      const grid = await box(page, 'section:has(> ul a[href*="#/live/bakery"])');
      const placed = await bar.boundingBox();
      const time = await scroller.boundingBox();
      if (!placed || !time) throw new Error('no boxes');
      expect(placed.y - (grid.y + grid.height)).toBeLessThanOrEqual(9);
      expect(placed.y - (grid.y + grid.height)).toBeGreaterThanOrEqual(-1);
      expect(placed.y + placed.height).toBeLessThanOrEqual(time.y + 1);
      const middles = await bar.evaluate((toolbar) =>
        [...toolbar.querySelectorAll('button')]
          .filter((button) => button.offsetParent !== null)
          .map((button) => {
            const rect = button.getBoundingClientRect();
            return Math.round(rect.top + rect.height / 2);
          }),
      );
      expect(new Set(middles).size).toBe(1);
      if (SHOTS) {
        await page.screenshot({ path: `${SHOTS}/grid-recordings-${String(size.width)}.png` });
      }

      // The grid's bar has the phone's speeds too: a tap opens 1×, 2×, 4× and 8× only.
      await bar.getByRole('button', { name: 'Playback speed, 1×' }).tap();
      const speeds = page.getByRole('menu', { name: 'Playback speed' });
      await expect(speeds.getByRole('menuitemradio')).toHaveText(['1×', '2×', '4×', '8×']);
      await speeds.getByRole('menuitemradio', { name: '2×', exact: true }).tap();
      await expect(bar.getByRole('button', { name: 'Playback speed, 2×' })).toBeVisible();

      // A tap at a tile's centre opens that camera at the grid's moment.
      await page.locator('ul[aria-label="Cameras"] figure[data-device="gate"]').tap();
      await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
    });

    test('“Grid timeline” stands the grid’s timeline under a block of the cameras, always open', async ({
      page,
    }) => {
      // An Alert at Gate twenty minutes ago, in the scale's first hour: its picture shows.
      await page.goto('./#/devices');
      await page.waitForFunction(
        () => typeof (window as unknown as { __cameraSays?: unknown }).__cameraSays === 'function',
      );
      const said = await page.evaluate(() =>
        (window as unknown as { __cameraSays: (event: unknown) => boolean }).__cameraSays({
          id: 'e2e-grid-recent',
          source: 'onvif_profile_m',
          kind: 'vehicle',
          cameraId: 'gate',
          severity: 'info',
          start: new Date(Date.now() - 20 * 60_000).toISOString(),
          end: new Date(Date.now() - 20 * 60_000 + 4_000).toISOString(),
          message: 'Gate: vehicle',
        }),
      );
      expect(said).toBe(true);
      await page.goto('./#/live');
      const tiles = page.locator('ul[aria-label="Cameras"] figure[data-device]');
      await expect(tiles.first()).toBeVisible();
      const scale = page.getByRole('slider', { name: 'Time on the scale' });
      await expect(scale).toBeHidden();

      // On a phone View options are a row of the Live header's "⋯" menu.
      await page.getByRole('button', { name: 'More Live options' }).tap();
      await page
        .getByRole('dialog', { name: 'More Live options' })
        .getByRole('button', { name: 'View options' })
        .tap();
      const options = page.getByRole('dialog', { name: 'View options' });
      const option = options.getByRole('switch', { name: 'Grid timeline' });
      await expect(option).not.toBeChecked();
      await expect(options.getByRole('switch', { name: 'Camera strip' })).not.toBeChecked();
      await option.tap();
      await expect(option).toBeChecked();
      await options.getByRole('button', { name: 'Close' }).tap();

      // The one-camera view's standing scale under a block of the cameras, with no dialog; its
      // pictures are today's Alerts, from the one reading.
      await expect(page.getByRole('dialog')).toHaveCount(0);
      await expectStandingGrid(page, size);
      if (SHOTS) {
        await page.screenshot({ path: `${SHOTS}/live-option-on-${String(size.width)}.png` });
      }
      // "System status" from the header's "⋯": the cards in a sheet, the scale as it was.
      await page.getByRole('button', { name: 'More Live options' }).tap();
      await page
        .getByRole('dialog', { name: 'More Live options' })
        .getByRole('button', { name: 'System status' })
        .tap();
      const status = page.getByRole('dialog', { name: 'System status' });
      await expect(status.getByRole('region', { name: 'Clock and recorder' })).toBeVisible();
      await status.getByRole('button', { name: 'Close' }).tap();
      await expect(status).toHaveCount(0);
      const scaleAfter = await page
        .getByRole('slider', { name: 'Time on the scale' })
        .boundingBox();
      expect((scaleAfter?.height ?? 0) > (scaleAfter?.width ?? 0)).toBe(true);
      // A tile live but not plainly live says so in words on its one small row.
      const liveCaption = await captionOf(page, 'gate');
      expect(liveCaption.height).toBeLessThanOrEqual(28);
      expect(liveCaption.words).not.toBe('');
      expect(liveCaption.wordsWidth).toBeGreaterThan(10);
      // The same head row as one camera's: one Live, pressed while live, and the event filter.
      const scroller = page.getByRole('region', { name: 'Time' });
      const head = scroller.getByRole('toolbar', { name: 'Timeline' });
      await expect(head.getByRole('button', { name: 'Live' })).toHaveAttribute(
        'aria-pressed',
        'true',
      );
      await expect(scroller.getByRole('button', { name: 'Back to live' })).toHaveCount(0);
      await head.getByRole('button', { name: /^Event marks/ }).tap();
      await expect(page.getByRole('dialog', { name: 'Event marks' })).toBeVisible();
      await page.keyboard.press('Escape');

      // A tap anywhere on a tile opens its camera: here its centre, the picture, not its name.
      await page.locator('ul[aria-label="Cameras"] figure[data-device="gate"]').tap();
      await expect(page).toHaveURL(/#\/live\/gate$/);
      await page.goBack();

      // Kept for this browser.
      await page.reload();
      await expect(scale).toBeVisible();
    });

    test('“Other cameras strip” shows the strip over one camera, and a camera tapped there is shown large at the same moment', async ({
      page,
    }) => {
      await page.addInitScript(() => {
        window.localStorage.setItem('bullseye.liveOtherStrip', '1');
      });
      const at = Date.now() - 2 * 3_600_000;
      await page.goto(`./#/live/gate?at=${String(at)}`);
      const scale = page.getByRole('slider', { name: 'Time on the scale' });
      await expect(scale).toHaveAttribute('aria-valuetext', /^Playback, /);
      await expect(page.getByRole('button', { name: 'Gate, shown large' })).toBeVisible();

      // The strip on top, then the picture.
      const strip = await box(page, 'ul[aria-label="Cameras"]');
      const picture = await box(page, 'figure[data-device="gate"]');
      expect(strip.y + strip.height).toBeLessThanOrEqual(picture.y + 1);
      await expectNoSidewaysScroll(page, 'one camera with the strip');
      if (SHOTS) {
        await page.screenshot({ path: `${SHOTS}/one-camera-strip-${String(size.width)}.png` });
      }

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

    test('a PTZ camera has its PTZ button in the row of five, and its Presets over the picture, outside the row', async ({
      page,
    }) => {
      await page.goto('./#/live/yard');
      const controls = page.getByRole('toolbar', { name: 'Controls of Yard' });
      const ptz = controls.getByRole('button', { name: 'PTZ', exact: true });
      // In the row of five, on the row's line.
      const row = await controls.getByRole('button', { name: 'More controls' }).boundingBox();
      const ptzBox = await ptz.boundingBox();
      if (!row || !ptzBox) throw new Error('no boxes');
      expect(Math.abs(row.y + row.height / 2 - (ptzBox.y + ptzBox.height / 2))).toBeLessThan(4);
      await ptz.tap();
      await expect(page.getByTestId('ptz-overlay')).toBeVisible();
      // Presets stand over the picture above the row, outside it.
      const presets = controls.getByRole('button', { name: 'Presets', exact: true });
      await expect(presets).toBeVisible();
      const presetsBox = await presets.boundingBox();
      expect((presetsBox?.y ?? 0) + (presetsBox?.height ?? 0)).toBeLessThanOrEqual(row.y);
      const inRow = await presets.evaluate(
        (button) =>
          button
            .closest('[role="toolbar"]')
            ?.querySelector(':scope > [data-row]')
            ?.contains(button) ?? false,
      );
      expect(inRow).toBe(false);
      await expectNoSidewaysScroll(page, 'PTZ shown');
      if (SHOTS && size.width === 390) {
        await page.screenshot({ path: `${SHOTS}/one-camera-ptz-${String(size.width)}.png` });
      }
    });

    test('Escape in the help of the row shuts the help, and the view stays', async ({ page }) => {
      await page.goto('./#/live/gate');
      // The bar's own help button, held out of sight: Help in "⋯" presses it.
      const help = page
        .getByRole('toolbar', { name: 'Controls of Gate' })
        .locator('button[aria-label="Keyboard shortcuts"]');
      await tapInMore(page, 'Gate', 'Help');
      await expect(help).toHaveAttribute('aria-expanded', 'true');
      await page.keyboard.press('Escape');
      await expect(help).toHaveAttribute('aria-expanded', 'false');
      await expect(page).toHaveURL(/#\/live\/gate$/);
    });

    test('the help and the stats opened from the row stay inside the screen, and a tap in the help keeps it open', async ({
      page,
    }) => {
      // The owner (2026-10-30): the help ran off the screen's left edge, its text cut.
      const at = Date.now() - 2 * 3_600_000;
      await page.goto(`./#/live/gate?at=${String(at)}`);
      const help = page
        .getByRole('toolbar', { name: 'Controls of Gate' })
        .locator('button[aria-label="Keyboard shortcuts"]');
      await tapInMore(page, 'Gate', 'Help');
      const panel = page.getByRole('dialog', { name: 'Keyboard shortcuts' });
      await expect(panel).toBeVisible();
      const inside = (
        what: string,
        found: { x: number; y: number; width: number; height: number } | null,
        margin = 8,
      ) => {
        if (!found) throw new Error(`no box for ${what}`);
        expect(found.x, `${what}: left edge`).toBeGreaterThanOrEqual(margin);
        expect(found.x + found.width, `${what}: right edge`).toBeLessThanOrEqual(
          size.width - margin,
        );
        expect(found.y, `${what}: top edge`).toBeGreaterThanOrEqual(0);
        expect(found.y + found.height, `${what}: bottom edge`).toBeLessThanOrEqual(size.height);
      };
      inside('the help', await panel.boundingBox());
      // Not squeezed to a sliver: on a phone it takes most of the screen's width.
      expect((await panel.boundingBox())?.width ?? 0).toBeGreaterThan(size.width / 2);
      // Its longest line wraps inside it, nothing cut.
      expect(await panel.evaluate((element) => element.scrollWidth <= element.clientWidth)).toBe(
        true,
      );
      await expectNoSidewaysScroll(page, 'one camera, the help open');

      // A tap in the help is inside it: it stays open.
      await panel.getByRole('heading', { name: 'Keyboard shortcuts' }).tap();
      await expect(help).toHaveAttribute('aria-expanded', 'true');
      if (SHOTS) {
        await page.screenshot({ path: `${SHOTS}/one-camera-help-${String(size.width)}.png` });
      }

      // The stats (Debug): the help shuts on the tap elsewhere. On a phone the stats are a
      // bottom sheet, edge to edge and inside the screen.
      await tapInMore(page, 'Gate', 'Debug');
      await expect(panel).toHaveCount(0);
      const stats = page.getByRole('dialog', { name: 'Debug' });
      await expect(stats).toBeVisible();
      inside('the stats', await stats.boundingBox(), 0);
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

test('on the standing scale a finger only scrolls, the pill brings the playhead back, a tap plays, and two fingers zoom', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  const scale = page.getByRole('slider', { name: 'Time on the scale' });
  await expect(scale).toHaveAttribute('aria-orientation', 'vertical');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const area = await scale.boundingBox();
  if (!area) throw new Error('no scale');
  const x = area.x + area.width * 0.15;
  // Low on the scale, with room above for the finger's way up.
  const start = area.y + area.height - 20;
  const fingers = await fingersOn(page);
  const before = await windowOf(page);

  // Up pulls the past in, again and again, until now is out of view: the picture stays live.
  await fingers.send('touchStart', [{ x, y: start }]);
  for (let step = 1; step <= 10; step++) {
    await fingers.send('touchMove', [{ x, y: start - step * ((area.height - 40) / 10) }]);
    await page.waitForTimeout(12);
  }
  const panned = await windowOf(page);
  expect(panned.span).toBe(before.span);
  expect(panned.top).toBeLessThan(before.top - before.span / 2);
  await fingers.send('touchEnd', []);
  await expect(scale).toHaveAttribute('data-live');
  await expect(page).toHaveURL(/#\/live\/gate$/);
  await expect(page.getByTestId('playhead')).toHaveCount(0);

  // The pill at the edge brings now back to its place.
  const pill = page.getByTestId('playhead-away');
  await expect(pill).toBeVisible();
  await pill.tap();
  await expect(pill).toHaveCount(0);
  await expect
    .poll(async () => Math.abs((await windowOf(page)).top - before.top))
    .toBeLessThan(60_000);

  // A tap plays the time under the finger, and the scale stays where it is.
  const rested = await windowOf(page);
  await page.touchscreen.tap(x, area.y + area.height * 0.6);
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  await expect(scale).toHaveAttribute('aria-valuetext', /^Playback, /);
  expect(Math.abs((await windowOf(page)).top - rested.top)).toBeLessThan(60_000);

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
  // The fingers apart only zoom: it is still the recording.
  await expect(scale).toHaveAttribute('aria-valuetext', /^Playback, /);
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
});

test('one camera on a phone held upright has no zoom button: two fingers on the picture zoom it', async ({
  page,
}) => {
  await page.goto(`./#/live/gate?at=${String(Date.now() - 2 * 3_600_000)}`);
  const region = page.locator('figure[data-device="gate"] [data-zoomable]');
  await expect(region).toBeVisible();
  await expect(
    page
      .getByRole('toolbar', { name: 'Controls of Gate' })
      .getByRole('button', { name: 'Zoom', exact: true }),
  ).toBeHidden();
  const area = await region.boundingBox();
  if (!area) throw new Error('no picture');
  const cx = area.x + area.width / 2;
  const cy = area.y + area.height / 2;
  const apart = (spread: number) => [
    { x: cx - spread, y: cy },
    { x: cx + spread, y: cy },
  ];
  const fingers = await fingersOn(page);
  await fingers.send('touchStart', apart(15));
  for (const spread of [25, 35, 45, 55]) await fingers.send('touchMove', apart(spread));
  await fingers.send('touchEnd', []);
  await expect(region).toHaveAttribute('data-zoomed', '');
});
