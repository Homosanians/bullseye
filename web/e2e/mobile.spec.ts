import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import {
  SCREENS,
  boxOf,
  expectNoSidewaysScroll,
  expectScreenFits,
  openMoreControls,
  pressPtz,
} from './layout';
import { expectBoxKept, expectBoxesKept, fontsReady, settledBox, settledBoxes } from './boxes';

/*
 * The phone: 390 x 844, a touch screen (playwright.config.ts, project `mobile`). The navigation
 * is the bottom bar, the dialogs are full-screen sheets, the one-camera view is stacked with the
 * time scroller standing under the picture, and no screen scrolls sideways.
 */

const bar = (page: Page) => page.getByRole('navigation', { name: 'Main' });

test('the bottom bar is at the bottom, clear of the content, and every target is 48 px', async ({
  page,
}) => {
  await page.goto('./#/live');
  await expect(page.getByRole('list', { name: 'Cameras' })).toBeVisible();

  const nav = await bar(page).boundingBox();
  const main = await page.locator('main').boundingBox();
  const view = page.viewportSize();
  if (!nav || !main || !view) throw new Error('no boxes');
  expect(Math.round(nav.y + nav.height)).toBe(view.height);
  // The screen area ends where the bar starts: nothing is under it.
  expect(Math.round(main.y + main.height)).toBeLessThanOrEqual(Math.round(nav.y));
  for (const target of await bar(page).getByRole('link').all()) {
    const box = await target.boundingBox();
    expect(box?.width).toBeGreaterThanOrEqual(48);
    expect(box?.height).toBeGreaterThanOrEqual(48);
  }
  // The rail is not drawn, and the bar's names are visible text.
  await expect(bar(page).getByText('Recordings')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Theme: / })).toHaveCount(0);
});

test('every item of the bottom bar goes where it says, and More holds the rest', async ({
  page,
}) => {
  await page.goto('./#/live');
  await expect(page.getByRole('list', { name: 'Cameras' })).toBeVisible();

  // Events is second; Devices took the place Search left.
  await bar(page).getByRole('link', { name: 'Events' }).click();
  // The list chosen last on this browser (the fixtures' All events).
  await expect(page).toHaveURL(/#\/events\?show=\w+$/);
  await expect(bar(page).getByRole('link', { name: 'Events' })).toHaveAttribute(
    'aria-current',
    'page',
  );
  await expect(page.getByRole('region', { name: 'Events' })).toBeVisible();
  await expect(page.getByRole('banner')).toContainText('Events');

  await bar(page).getByRole('link', { name: 'Recordings' }).click();
  await expect(page).toHaveURL(/#\/live\?at=\d+$/);
  // The grid in Playback: on a phone held upright its bar has Back to live.
  await expect(page.getByRole('toolbar', { name: 'Controls of all cameras' })).toBeVisible();
  // The bar shows Recordings, not Live, while the view plays a recording.
  await expect(bar(page).getByRole('link', { name: 'Recordings' })).toHaveAttribute(
    'aria-current',
    'page',
  );
  await expect(bar(page).getByRole('link', { name: 'Live' })).not.toHaveAttribute(
    'aria-current',
    'page',
  );

  await bar(page).getByRole('link', { name: 'Devices' }).click();
  await expect(page).toHaveURL(/#\/devices$/);
  await expect(bar(page).getByRole('link', { name: 'Devices' })).toHaveAttribute(
    'aria-current',
    'page',
  );

  await bar(page).getByRole('link', { name: 'Live' }).click();
  await expect(page).toHaveURL(/#\/live$/);
  await expect(bar(page).getByRole('link', { name: 'Live' })).toHaveAttribute(
    'aria-current',
    'page',
  );

  for (const area of ['Cases', 'Settings', 'Logs', 'System']) {
    await bar(page).getByRole('button', { name: 'More' }).tap();
    const sheet = page.getByRole('dialog', { name: 'More' });
    await expect(sheet.getByRole('link')).toHaveText(['Cases', 'Settings', 'Logs', 'System']);
    // The sheet covers the bar while it is open.
    const covered = await page.evaluate(() => {
      const nav = document.querySelector('nav')?.getBoundingClientRect();
      const top = nav && document.elementFromPoint(nav.x + 10, nav.y + nav.height / 2);
      return top?.closest('[data-testid="sheet-scrim"]') != null;
    });
    expect(covered).toBe(true);
    await sheet.getByRole('link', { name: area }).tap();
    await expect(page).toHaveURL(new RegExp(`#/${area.toLowerCase()}$`));
    await expect(sheet).toHaveCount(0);
    await expect(bar(page).getByRole('button', { name: 'More' })).toHaveAttribute(
      'data-active',
      '',
    );
  }
});

test('More has the account: the theme, and Sign out', async ({ page }) => {
  await page.goto('./#/live');
  await bar(page).getByRole('button', { name: 'More' }).tap();
  const sheet = page.getByRole('dialog', { name: 'More' });

  await expect(sheet.getByText('Signed in as Admin')).toBeVisible();
  const before = await page.evaluate(() => document.documentElement.dataset.theme ?? '');
  // The theme is a menu of System, Light and Dark: open it, then pick the one not in force.
  await sheet.getByRole('button', { name: /^Theme: / }).tap();
  await page.getByRole('menuitemradio', { name: before === 'dark' ? 'Light' : 'Dark' }).tap();
  await expect
    .poll(() => page.evaluate(() => document.documentElement.dataset.theme ?? ''))
    .not.toBe(before);
  await sheet.getByRole('button', { name: 'Sign out' }).tap();
  await expect(page.getByRole('form', { name: 'Sign in' })).toBeVisible();
  await expectNoSidewaysScroll(page, 'sign-in');
  const field = await page
    .getByRole('form', { name: 'Sign in' })
    .getByLabel('Username')
    .boundingBox();
  // Full-width inputs: the form takes the screen less its two 16 px gutters.
  expect(field?.width).toBeGreaterThan(300);
});

test('no screen scrolls sideways', async ({ page }) => {
  for (const screen of SCREENS) {
    await expectScreenFits(page, screen);
  }
});

test('the forced password change fits the phone, with fields and buttons of 44 px or more', async ({
  page,
}) => {
  await page.goto('./?mustChange=1#/devices');
  await expect(page.getByRole('heading', { level: 1, name: 'Change your password' })).toBeVisible();

  await expectNoSidewaysScroll(page, 'forced password change');
  const targets = [
    ...(await page.getByRole('textbox').all()),
    ...(await page.locator('input[type="password"]').all()),
    page.getByRole('button', { name: 'Change password' }),
    page.getByRole('button', { name: 'Sign out' }),
  ];
  for (const target of targets) {
    expect((await boxOf(target)).height).toBeGreaterThanOrEqual(44);
  }
});

test('Change password is in the More sheet, a 44 px target that opens the dialog', async ({
  page,
}) => {
  await page.goto('./#/live');
  await page.getByRole('button', { name: 'More', exact: true }).tap();
  const row = page.getByRole('dialog', { name: 'More' }).getByRole('button', {
    name: 'Change password',
  });

  expect((await boxOf(row)).height).toBeGreaterThanOrEqual(44);
  await row.tap();
  await expect(page.getByRole('dialog', { name: 'Change password' })).toBeVisible();
  await expectNoSidewaysScroll(page, 'change password dialog');
});

test('the live grid is one column on a phone', async ({ page }) => {
  await page.goto('./#/live');
  const tiles = page.getByRole('list', { name: 'Cameras' }).locator('figure');
  await expect(tiles.first()).toBeVisible();
  const first = await tiles.nth(0).boundingBox();
  const second = await tiles.nth(1).boundingBox();
  expect(first && second && Math.abs(first.x - second.x)).toBeLessThan(2);
  expect(first?.width).toBeGreaterThan(340);
  // The system cards are in the header's "⋯": no row of their own.
  await expect(page.getByRole('button', { name: /System status/ })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'More Live options' })).toBeVisible();
});

test('the Devices list is one row a camera, and Sort & filter is a sheet', async ({ page }) => {
  await page.goto('./#/devices');
  const cards = page.getByRole('list', { name: 'Devices' });
  await expect(cards.getByRole('listitem')).toHaveCount(10);
  await expect(cards.getByRole('listitem').nth(1)).toContainText('Dune');
  await expect(cards.getByRole('listitem').nth(1)).toContainText('Online');
  await expect(page.getByRole('table', { name: 'Devices' })).toHaveCount(0);

  await page.getByRole('button', { name: 'Sort & filter' }).tap();
  const sheet = page.getByRole('dialog', { name: 'Sort & filter' });
  await sheet.getByRole('checkbox', { name: /^Unreachable/ }).check();
  await sheet.getByRole('button', { name: 'Show 1 camera' }).tap();
  await expect(cards.getByRole('listitem')).toHaveCount(1);
  await expect(page.getByRole('button', { name: /Sort & filter/ })).toContainText('1');

  await cards.getByRole('button', { name: 'Workshop', exact: true }).tap();
  await expect(page).toHaveURL(/#\/devices\/workshop/);
  await expect(page.getByRole('dialog')).toBeVisible();
});

test('the cameras of Settings are the same rows', async ({ page }) => {
  await page.goto('./#/settings/cameras');
  const cards = page.getByRole('list', { name: 'Cameras' });
  await expect(cards.getByRole('listitem').first()).toBeVisible();
  await expect(page.getByRole('table', { name: 'Cameras' })).toHaveCount(0);
  await expectNoSidewaysScroll(page, 'Settings, cameras');
  await cards.getByRole('button', { name: 'Yard' }).tap();
  await expect(page.getByRole('dialog', { name: 'Yard' })).toBeVisible();
});

test('Add camera is a full-screen sheet with its action at the bottom', async ({ page }) => {
  await page.goto('./#/devices');
  await page.getByRole('button', { name: 'Add camera' }).tap();

  const dialog = page.getByRole('dialog', { name: 'Add camera' });
  await expect(dialog).toBeVisible();
  const box = await dialog.boundingBox();
  const view = page.viewportSize();
  expect(box?.x).toBe(0);
  expect(box?.width).toBe(view?.width);
  expect(box?.height).toBe(view?.height);
  const cancel = await dialog.getByRole('button', { name: 'Cancel' }).boundingBox();
  expect(cancel && cancel.y + cancel.height).toBeGreaterThan((view?.height ?? 0) - 40);
  await expectNoSidewaysScroll(page, 'Add camera');
  // A found camera is a tick box and its row on one line.
  const tick = await dialog.getByRole('checkbox', { name: 'Select Barn' }).boundingBox();
  const row = await dialog.getByRole('button', { name: /Barn/ }).boundingBox();
  expect(tick && row && Math.abs(tick.y + tick.height / 2 - (row.y + row.height / 2))).toBeLessThan(
    8,
  );

  // The field that takes the focus is in view, not under the keyboard.
  const address = dialog.getByLabel('Add by address');
  await address.tap();
  await expect(address).toBeInViewport();

  await dialog.getByRole('button', { name: 'Cancel' }).tap();
  await expect(dialog).toHaveCount(0);
});

test('the one-camera view is stacked: the picture and its rows, the scroller standing in the rest, no strip', async ({
  page,
}) => {
  await page.goto('./#/live');
  await page
    .getByRole('list', { name: 'Cameras' })
    .locator('figure[data-device="gate"] a')
    .first()
    .tap();
  await expect(page).toHaveURL(/#\/live\/gate/);

  const picture = await page.locator('figure[data-device="gate"]').boundingBox();
  const scroller = page.getByRole('region', { name: 'Time' });
  const scale = page.getByRole('slider', { name: 'Time on the scale' });
  await expect(scale).toHaveAttribute('aria-orientation', 'vertical');
  const time = await scroller.boundingBox();
  const view = page.viewportSize();
  if (!picture || !time || !view) throw new Error('no boxes');
  // No strip: the picture at the full width on top, then the scroller full width.
  await expect(page.getByRole('button', { name: 'Gate, shown large' })).toBeHidden();
  expect(picture.width).toBe(view.width);
  expect(time.y).toBeGreaterThanOrEqual(picture.y + picture.height - 1);
  expect(time.width).toBeGreaterThan(view.width - 24);
  const controls = page.getByRole('toolbar', { name: /^Controls of/ });
  const bars = await controls.boundingBox();
  expect(bars && bars.y + bars.height).toBeLessThanOrEqual(picture.y + picture.height + 1);
  await expectNoSidewaysScroll(page, 'one camera, live');

  // Tap on the scale: later is up, so a tap under the middle is in the past. On the side of the
  // labels, away from the marks of the camera's events (a tap on a mark opens the mark).
  const box = await scale.boundingBox();
  if (!box) throw new Error('no scale box');
  await page.touchscreen.tap(box.x + box.width * 0.15, box.y + box.height * 0.6);
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  const picked = Number(new URL(page.url()).hash.split('at=')[1]);
  expect(picked).toBeLessThan(Date.now());
  await expect(scale).toHaveAttribute('aria-valuetext', /^Playback, /);
  await expectNoSidewaysScroll(page, 'one camera, playback');

  // Drag to scrub: the marker follows the finger, and the picture seeks on release.
  await page.mouse.move(box.x + box.width * 0.15, box.y + box.height * 0.6);
  await page.mouse.down();
  await page.mouse.move(box.x + box.width * 0.15, box.y + box.height * 0.8, { steps: 4 });
  const scrubbed = Number(await scale.getAttribute('aria-valuenow'));
  expect(scrubbed).toBeLessThan(picked);
  await page.mouse.up();
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  const landed = Number(new URL(page.url()).hash.split('at=')[1]);
  expect(Math.abs(landed - scrubbed)).toBeLessThan(2000);

  await scroller.getByRole('button', { name: 'Back to live' }).tap();
  await expect(page).toHaveURL(/#\/live\/gate$/);
});

for (const size of [
  { width: 390, height: 844 },
  { width: 360, height: 800 },
]) {
  test(`on a ${String(size.width)} px phone a gap shows a 44 px chip in the free column, its words whole, and the scale does not move when it comes`, async ({
    page,
  }) => {
    await page.setViewportSize(size);
    await page.goto(`./#/live/gate?at=${Date.now() - 3 * 3_600_000}`);
    const scroller = page.getByRole('region', { name: 'Time' });
    const scale = scroller.getByRole('slider', { name: 'Time on the scale' });
    await expect(page.getByTestId('track').first()).toBeVisible();
    await expect(scroller.getByTestId('gap-chip')).toHaveCount(0);
    const before = await scale.boundingBox();

    await page.evaluate(
      (at) => {
        window.location.hash = `#/live/gate?at=${at}`;
      },
      Date.now() - 2 * 3_600_000 + 5 * 60_000,
    );
    const chip = scroller.getByTestId('gap-chip');
    await expect(chip).toBeVisible();
    await expect(chip).toHaveText(/^next /);
    expect(await scale.boundingBox()).toEqual(before);
    const chipBox = await chip.boundingBox();
    if (!before || !chipBox) throw new Error('no box');
    expect(chipBox.height).toBeGreaterThanOrEqual(44);
    // "next" over the time, no taller than a target and a half, a target wide, its words whole.
    expect(chipBox.height).toBeLessThan(2 * 44);
    expect(chipBox.width).toBeGreaterThanOrEqual(44);
    // Right of the bar, in the pictures' column: never over a time label.
    const track = await page.getByTestId('track').first().boundingBox();
    if (!track) throw new Error('no box');
    expect(chipBox.x).toBeGreaterThan(track.x + track.width);
    // In the free column at the right edge: it covers no picture.    for (const picture of await scroller.getByTestId('event-thumb').all()) {      const shown = await picture.boundingBox();      if (!shown) continue;      const apart =        chipBox.x >= shown.x + shown.width - 1 ||        chipBox.x + chipBox.width <= shown.x + 1 ||        chipBox.y >= shown.y + shown.height - 1 ||        chipBox.y + chipBox.height <= shown.y + 1;      expect(apart, JSON.stringify({ chipBox, shown })).toBe(true);    }    // Under LIVE, never over it.    const liveBox = await scroller.getByText('LIVE', { exact: true }).boundingBox();    if (liveBox) expect(chipBox.y).toBeGreaterThanOrEqual(liveBox.y + liveBox.height - 1);
    expect(await chip.evaluate((node) => node.scrollWidth <= node.clientWidth + 1)).toBe(true);
    // On the scale, and inside the screen.
    expect(chipBox.y).toBeGreaterThanOrEqual(before.y - 1);
    expect(chipBox.y + chipBox.height).toBeLessThanOrEqual(before.y + before.height + 1);
    expect(chipBox.x).toBeGreaterThanOrEqual(0);
    expect(chipBox.x + chipBox.width).toBeLessThanOrEqual(size.width);
    await expectNoSidewaysScroll(page, 'a gap on the phone');
    if (process.env.PHONE_SHOTS && size.width === 390) {
      await page.screenshot({ path: `${process.env.PHONE_SHOTS}/gap-390.png` });
    }
    // The round button back to now is 44 px as well.
    const now = await scroller.getByRole('button', { name: 'Back to live' }).boundingBox();
    expect(now && Math.min(now.width, now.height)).toBeGreaterThanOrEqual(44);
    // Clamped to the standing scale, and clear of the playhead's pill.
    const pill = await page.getByTestId('playhead').locator('span').boundingBox();
    if (pill) {
      const apart =
        chipBox.x + chipBox.width <= pill.x + 1 ||
        chipBox.x >= pill.x + pill.width - 1 ||
        chipBox.y + chipBox.height <= pill.y + 1 ||
        chipBox.y >= pill.y + pill.height - 1;
      expect(apart, JSON.stringify({ chipBox, pill })).toBe(true);
    }
    // The round button lies over the scale's bottom right (the scale runs to
    // the foot), in the free column, under the chip and clear of it.
    const slot = await scroller.getByRole('button', { name: 'Back to live' }).boundingBox();
    if (!slot) throw new Error('no box');
    expect(slot.y + slot.height).toBeLessThanOrEqual(before.y + before.height + 1);
    expect(slot.y + slot.height).toBeGreaterThan(before.y + before.height - 2 * 44);
    expect(slot.x).toBeGreaterThan(track.x + track.width);
    expect(slot.y).toBeGreaterThanOrEqual(chipBox.y + chipBox.height - 1);

    await chip.tap();
    await expect(scroller.getByTestId('gap-chip')).toHaveCount(0);
  });
}

test('a settings section opens as its own screen with a back arrow', async ({ page }) => {
  await page.goto('./#/settings');
  const menu = page.getByRole('navigation', { name: 'Settings' });
  await expect(menu).toBeVisible();
  await expect(page.getByRole('searchbox', { name: /Search settings/ })).toBeVisible();

  await menu.getByRole('link', { name: 'Recording' }).tap();
  await expect(menu).toBeHidden();
  await expect(page.getByRole('heading', { name: 'Recording' })).toBeVisible();
  await expectNoSidewaysScroll(page, 'a settings section');
  // Label left, control right: Pre-roll's value sits beside its label. A duration
  // on a phone is a "label … value" row: the value opens a sheet with the field.
  const preRoll = page.locator('[data-setting-path="events.pre_roll"]');
  const label = await boxOf(preRoll.getByText('Pre-roll', { exact: true }));
  const value = await boxOf(preRoll.locator('[data-setting-summary]'));
  const labelMiddle = label.y + label.height / 2;
  expect(value.x).toBeGreaterThanOrEqual(label.x + label.width);
  expect(labelMiddle).toBeGreaterThan(value.y);
  expect(labelMiddle).toBeLessThan(value.y + value.height);

  await page.getByRole('link', { name: 'All settings' }).tap();
  await expect(menu).toBeVisible();
});

test('the reset of a setting stays on the label line, takes no height, and is a 44 px touch target', async ({
  page,
}) => {
  await page.goto('./#/settings/recording');
  const row = page.locator('[data-setting-path="events.pre_roll"]');
  await expect(row).toBeVisible();
  await fontsReady(page);
  const before = await settledBox(row);

  // A duration on a phone is set in its sheet; the reset stays on the row.
  await row.locator('[data-setting-summary]').tap();
  const sheet = page.getByRole('dialog', { name: 'Pre-roll' });
  await sheet.getByRole('spinbutton', { name: 'Pre-roll' }).fill('8');
  await sheet.getByRole('button', { name: 'Done' }).tap();
  await expect(sheet).toHaveCount(0);
  const reset = row.getByRole('button', { name: /^Reset Pre-roll to default: / });
  await expect(reset).toBeVisible();
  await expectBoxKept(row, before, 'row box');

  const label = await boxOf(row.getByText('Pre-roll', { exact: true }));
  const mark = await boxOf(reset);
  // On the label line, not under the control.
  expect(Math.abs(mark.y + mark.height / 2 - (label.y + label.height / 2))).toBeLessThan(8);
  const hit = await reset.evaluate((button) => {
    const box = button.getBoundingClientRect();
    const cx = box.x + box.width / 2;
    const cy = box.y + box.height / 2;
    return [-21, 21].every((dx) =>
      [-21, 21].every((dy) => document.elementFromPoint(cx + dx, cy + dy) === button),
    );
  });
  expect(hit, 'the 44 px square around the mark hits the button').toBe(true);

  await reset.tap();
  await expect(reset).toHaveCount(0);
});

test('a phone held sideways: the picture fills the screen, the controls fade and a touch brings them back', async ({
  page,
}) => {
  await page.setViewportSize({ width: 844, height: 390 });
  await page.goto('./#/live/gate');
  const picture = await page.locator('figure[data-device="gate"]').boundingBox();
  if (!picture) throw new Error('no picture');
  // Picture first: it takes the screen area to the right of the rail, under the top bar.
  expect(picture.height).toBeGreaterThan(300);
  expect(picture.width).toBeGreaterThan(700);
  await expectNoSidewaysScroll(page, 'landscape, one camera');

  // The grid of a phone held sideways has two to a row.
  await page.goto('./#/live');
  const tiles = page.getByRole('list', { name: 'Cameras' }).locator('figure');
  await expect(tiles.first()).toBeVisible();
  const tops = await tiles.evaluateAll((all) =>
    all.slice(0, 6).map((tile) => Math.round(tile.getBoundingClientRect().y)),
  );
  expect(tops.filter((top) => top === tops[0])).toHaveLength(2);
  await page.goto('./#/live/gate');

  const controls = page.getByRole('toolbar', { name: /^Controls of/ });
  await expect(controls).toBeVisible();
  await expect(controls).toHaveCSS('opacity', '0', { timeout: 8000 });
  await page.touchscreen.tap(picture.x + 200, picture.y + 100);
  await expect(controls).toHaveCSS('opacity', '1');
});

test.describe('on the smallest phone, 360 x 740', () => {
  test.use({ viewport: { width: 360, height: 740 } });

  test('no screen scrolls sideways', async ({ page }) => {
    for (const screen of SCREENS) {
      await expectScreenFits(page, screen);
    }
  });

  test('the Playback bar, with its menus’ buttons and the question mark, stays inside the picture', async ({
    page,
  }) => {
    await page.goto(`./#/live/gate?at=${Date.now() - 3 * 3_600_000}`);
    const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
    await expect(bar).toBeVisible();
    // Measured once the picture and the bar have stopped moving: a first read can be mid-load.
    await fontsReady(page);
    const picture = await settledBox(page.locator('figure[data-device="gate"]'));
    await settledBox(bar);
    // The phone bar is one row that scrolls sideways (2026-11-20): a control past its right edge is
    // brought into view by the row, then it must lie inside the picture.
    for (const button of await bar.getByRole('button').all()) {
      await button.evaluate((element) => {
        element.scrollIntoView({ block: 'nearest', inline: 'nearest' });
      });
      const box = await button.boundingBox();
      if (!box || box.width === 0) continue;
      expect(box.x).toBeGreaterThanOrEqual(picture.x);
      expect(box.x + box.width).toBeLessThanOrEqual(picture.x + picture.width + 0.5);
      expect(box.y + box.height).toBeLessThanOrEqual(picture.y + picture.height + 0.5);
    }
    await expectNoSidewaysScroll(page, 'playback bar at 360 px');
  });
});

test('on a touch screen every button, link and field on the main screens is at least 44 px', async ({
  page,
}) => {
  const screens: [string, () => ReturnType<typeof page.getByRole>][] = [
    ['#/live', () => page.getByRole('list', { name: 'Cameras' })],
    ['#/devices', () => page.getByRole('heading', { name: 'Cameras' })],
    ['#/settings/recording', () => page.getByRole('heading', { name: 'Recording' }).first()],
    ['#/live/gate', () => page.getByRole('slider', { name: 'Time on the scale' })],
  ];
  for (const [hash, ready] of screens) {
    await page.goto(`./${hash}`);
    await expect(ready()).toBeVisible();
    const small = await page.evaluate(() => {
      const found: string[] = [];
      // A row of a tick or a radio is a list row, 36 px on touch, the whole row the target
      // (layout.md); every other target is 44.
      const tickRow = parseFloat(
        getComputedStyle(document.documentElement).getPropertyValue('--size-list-row'),
      );
      const targets = document.querySelectorAll(
        'button, a[href], input:not([type="hidden"]), select, [role="slider"]',
      );
      for (const element of targets) {
        const box = element.getBoundingClientRect();
        if (box.width === 0 || box.height === 0) continue;
        if (element.closest('.sr-only, [hidden], [inert]')) continue;
        if (getComputedStyle(element).visibility === 'hidden') continue;
        // Out of the tab order and drawn at nothing: the day picker the calendar button opens.
        if (element.getAttribute('tabindex') === '-1' && box.width < 8) continue;
        // A tick box or a switch is reached through its label, which is the target.
        const target =
          element.closest('label') ??
          (element.hasAttribute('data-row-select') ? element.closest('li') : null) ??
          element;
        const reach = target.getBoundingClientRect();
        // Text links that sit in a sentence are as tall as their line: not a control.
        if (element instanceof HTMLAnchorElement && !element.closest('nav, li, button')) continue;
        // A grid tile's name on a phone is one line of its label: the whole
        // tile is the target that opens the camera.
        if (element instanceof HTMLAnchorElement && element.closest('figcaption')) continue;
        // A drawn box or dot (a segmented control's radio is a hidden 1 px input: 44 px).
        const tick =
          element instanceof HTMLInputElement &&
          (element.type === 'checkbox' || element.type === 'radio') &&
          target.tagName === 'LABEL' &&
          box.width > 4;
        const least = tick ? tickRow - 0.5 : 43.5;
        if (reach.height < least || (reach.width < 43.5 && element.textContent === '')) {
          found.push(
            `${element.tagName.toLowerCase()} "${(element.getAttribute('aria-label') ?? element.textContent).trim().slice(0, 30)}" ${Math.round(reach.width)}x${Math.round(reach.height)}`,
          );
        }
      }
      return found;
    });
    expect(small, `${hash}: targets under 44 px`).toEqual([]);
  }
});

test('the View options open as a sheet, with a 48 px button and no sideways scroll', async ({
  page,
}) => {
  await page.goto('./#/live');
  // On a phone View options are a row of the Live header's "⋯" menu.
  const button = page.getByRole('button', { name: 'More Live options' });
  await expect(button).toBeVisible();
  expect((await button.boundingBox())?.width).toBeGreaterThanOrEqual(44);
  await button.tap();
  await page
    .getByRole('dialog', { name: 'More Live options' })
    .getByRole('button', { name: 'View options' })
    .tap();

  const sheet = page.getByRole('dialog', { name: 'View options' });
  await expect(sheet).toBeVisible();
  const box = await sheet.boundingBox();
  // A sheet from the bottom edge, as wide as the screen.
  expect(box?.x).toBe(0);
  expect(box?.width).toBe(390);
  await expectNoSidewaysScroll(page, 'live, View options');
  expect(await sheet.evaluate((element) => element.scrollWidth <= element.clientWidth)).toBe(true);

  await sheet
    .getByRole('group', { name: 'For everyone' })
    .getByRole('radio', { name: 'Off' })
    .check({ force: true });
  await sheet.getByRole('button', { name: 'Close' }).tap();
  await expect(sheet).toHaveCount(0);
});

test('in Playback a long press on a step or the speed opens its menu above, and a tap on a row picks', async ({
  page,
}) => {
  await page.goto(`./#/live/gate?at=${Date.now() - 3 * 3_600_000}`);
  const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
  await expect(bar).toBeVisible();
  const view = page.viewportSize();
  if (!view) throw new Error('no viewport');
  const longPress = async (locator: ReturnType<typeof bar.getByRole>) => {
    const touch = { pointerType: 'touch', isPrimary: true, bubbles: true };
    await locator.dispatchEvent('pointerdown', touch);
    await expect(page.getByRole('menu')).toBeVisible();
    await locator.dispatchEvent('pointerup', touch);
  };

  // The steps and the speed stand in the capsule on the scroller's playhead line.
  const capsule = page.getByRole('group', { name: 'Playback controls' });
  const back = capsule.getByRole('button', { name: 'Back 10 seconds' });
  await longPress(back);
  const menu = page.getByRole('menu', { name: 'Back step' });
  await expect(menu).toBeVisible();
  const menuBox = await menu.boundingBox();
  const backBox = await back.boundingBox();
  if (!menuBox || !backBox) throw new Error('no boxes');
  // Above the button if the list fits there, else below it; never off the screen.
  expect(
    menuBox.y + menuBox.height <= backBox.y + 1 || menuBox.y >= backBox.y + backBox.height - 1,
  ).toBe(true);
  expect(menuBox.y).toBeGreaterThanOrEqual(0);
  expect(menuBox.y + menuBox.height).toBeLessThanOrEqual(view.height);
  expect(menuBox.x).toBeGreaterThanOrEqual(0);
  expect(menuBox.x + menuBox.width).toBeLessThanOrEqual(view.width);
  // The rows are finger-sized.
  for (const row of await menu.getByRole('menuitemradio').all()) {
    expect((await row.boundingBox())?.height).toBeGreaterThanOrEqual(36);
  }
  await expectNoSidewaysScroll(page, 'playback, step menu open');
  // The long press pressed nothing.
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  const before = Number(new URL(page.url()).hash.split('at=')[1]);

  await menu.getByRole('menuitemradio', { name: '30 s' }).tap();
  await expect(menu).toHaveCount(0);
  await expect(capsule.getByRole('button', { name: 'Back 30 seconds' })).toBeVisible();
  await expect
    .poll(() => Number(new URL(page.url()).hash.split('at=')[1]))
    .toBeLessThan(before - 20_000);

  // The speed is on the playhead on a phone held upright, and a tap opens its menu.
  const speed = capsule.getByRole('button', { name: 'Playback speed, 1×' });
  await speed.tap();
  const speeds = page.getByRole('menu', { name: 'Playback speed' });
  await expect(speeds).toBeVisible();
  const speedsBox = await speeds.boundingBox();
  if (!speedsBox) throw new Error('no box');
  expect(speedsBox.x + speedsBox.width).toBeLessThanOrEqual(view.width);
  await speeds.getByRole('menuitemradio', { name: '8×', exact: true }).tap();
  await expect(capsule.getByRole('button', { name: 'Playback speed, 8×' })).toBeVisible();
});

test('the grid in Playback is a block of two columns over its standing scale, and the tiles out of view are paused', async ({
  page,
}) => {
  await page.goto(`./#/live?at=${Date.now() - 3 * 3_600_000}`);
  const tiles = page.locator('ul[aria-label="Cameras"] figure[data-device]');
  await expect(tiles.first()).toHaveAttribute('data-mode', 'playback');
  const scroller = page.getByRole('region', { name: 'Time' });
  // Playing a recording, the grid's timeline stands under the cameras, as one camera's does.
  await expect(scroller).toBeVisible();
  await expect(scroller).not.toHaveAttribute('data-horizontal', '');
  await expect(page.getByRole('toolbar', { name: 'Controls of all cameras' })).toBeAttached();

  // Two columns of tiles as wide as each other.
  const boxes = await tiles.evaluateAll((figures) =>
    figures.slice(0, 4).map((figure) => {
      const box = figure.getBoundingClientRect();
      return { left: Math.round(box.left), width: Math.round(box.width) };
    }),
  );
  expect(new Set(boxes.map((box) => box.left)).size).toBe(2);
  expect(new Set(boxes.map((box) => box.width)).size).toBe(1);

  // The first is in the block's view and plays; the last is far down it and is paused.
  await expect(tiles.first()).not.toHaveAttribute('data-state', 'paused');
  await expect(tiles.last()).toHaveAttribute('data-state', 'paused');

  // Scrolled into view it plays again, in step with the others.
  await tiles.last().scrollIntoViewIfNeeded();
  await expect(tiles.last()).not.toHaveAttribute('data-state', 'paused');
  await expect(tiles.last()).toContainText(/Playback, /);
  await expectNoSidewaysScroll(page, 'the grid in Playback');
});

test('on a phone nothing in the Playback bar moves when a step is tapped or a label changes', async ({
  page,
}) => {
  await page.goto(`./#/live/gate?at=${Date.now() - 3 * 3_600_000}`);
  const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
  await expect(bar).toBeVisible();
  // The bar's row, and the capsule of steps, play/pause and speed on the playhead line.
  const capsule = page.getByRole('group', { name: 'Playback controls' });
  const boxesOf = (root: typeof bar) =>
    root.locator('> *, > * > button, > * > [role="radiogroup"]').evaluateAll((items) =>
      items.map((item) => {
        const { x, y, width, height } = item.getBoundingClientRect();
        return [x, y, width, height].map((value) => Math.round(value * 100) / 100);
      }),
    );
  const boxes = async () => [...(await boxesOf(bar)), ...(await boxesOf(capsule))];
  await fontsReady(page);
  const before = await settledBoxes(boxes);
  expect(before.length).toBeGreaterThan(5);

  const back = capsule.getByRole('button', { name: /^Back \d+/ });
  const forward = capsule.getByRole('button', { name: /^Forward \d+/ });
  const speed = capsule.getByRole('button', { name: /^Playback speed/ });
  for (let tap = 0; tap < 3; tap++) await back.tap();
  for (let tap = 0; tap < 3; tap++) await forward.tap();
  // A tap steps and opens no menu.
  await expect(page.getByRole('menu')).toHaveCount(0);
  await expectBoxesKept(boxes, before);

  // The longest labels, set by a long press and a tap on a row.
  const longPress = async (locator: typeof back) => {
    const touch = { pointerType: 'touch', isPrimary: true, bubbles: true };
    await locator.dispatchEvent('pointerdown', touch);
    await expect(page.getByRole('menu')).toBeVisible();
    await locator.dispatchEvent('pointerup', touch);
  };
  await longPress(forward);
  await page
    .getByRole('menu', { name: 'Forward step' })
    .getByRole('menuitemradio', { name: '10 min' })
    .tap();
  await expect(forward).toHaveText('+10m');
  await expectBoxesKept(boxes, before);
  // The speed is on the playhead on a phone held upright, and a tap opens its menu of four.
  for (const label of ['8×', '2×']) {
    await speed.tap();
    await page
      .getByRole('menu', { name: 'Playback speed' })
      .getByRole('menuitemradio', { name: label })
      .tap();
    await expect(speed).toHaveText(label);
    await expectBoxesKept(boxes, before);
  }
});

for (const size of [
  { width: 375, height: 667 },
  { width: 390, height: 844 },
]) {
  test(`on a ${String(size.width)}x${String(size.height)} phone every row of the step and speed menus is on the screen and can be tapped`, async ({
    page,
  }) => {
    await page.setViewportSize(size);
    await page.goto(`./#/live/gate?at=${Date.now() - 3 * 3_600_000}`);
    const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
    await expect(bar).toBeVisible();
    const touch = { pointerType: 'touch', isPrimary: true, bubbles: true };
    // On the scroller's playhead line, in the capsule.
    const capsule = page.getByRole('group', { name: 'Playback controls' });
    for (const [button, menuName] of [
      [capsule.getByRole('button', { name: /^Playback speed/ }), 'Playback speed'],
      [capsule.getByRole('button', { name: /^Back \d+/ }), 'Back step'],
      [capsule.getByRole('button', { name: /^Forward \d+/ }), 'Forward step'],
    ] as const) {
      await button.dispatchEvent('pointerdown', touch);
      await expect(page.getByRole('menu')).toBeVisible();
      await button.dispatchEvent('pointerup', touch);
      const menu = page.getByRole('menu', { name: menuName });
      await expect(menu).toBeVisible();
      const rows = await menu.getByRole('menuitemradio').all();
      for (const row of rows) {
        await row.scrollIntoViewIfNeeded();
        const box = await row.boundingBox();
        if (!box) throw new Error('no box');
        expect(box.y).toBeGreaterThanOrEqual(0);
        expect(box.y + box.height).toBeLessThanOrEqual(size.height);
        expect(box.x + box.width).toBeLessThanOrEqual(size.width);
      }
      await menu.getByRole('menuitemradio').first().tap();
      await expect(menu).toHaveCount(0);
    }
  });
}

test.describe('a phone held sideways', () => {
  test.use({ viewport: { width: 844, height: 390 } });

  test('the speed menu opens above the scroller and a tap on 2× picks it', async ({ page }) => {
    await page.goto(`./#/live/gate?at=${Date.now() - 3 * 3_600_000}`);
    const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
    await expect(bar).toBeVisible();
    const touch = { pointerType: 'touch', isPrimary: true, bubbles: true };
    const speed = bar.getByRole('button', { name: 'Playback speed, 1×' });
    await speed.dispatchEvent('pointerdown', touch);
    await expect(page.getByRole('menu')).toBeVisible();
    await speed.dispatchEvent('pointerup', touch);
    const menu = page.getByRole('menu', { name: 'Playback speed' });
    await expect(menu).toBeVisible();

    // The row is the top thing at its own centre: nothing (the scroller) is drawn over it.
    const two = menu.getByRole('menuitemradio', { name: '2×', exact: true });
    const covered = await two.evaluate((row) => {
      const box = row.getBoundingClientRect();
      const top = document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2);
      return !row.contains(top);
    });
    expect(covered).toBe(false);

    await two.tap();
    await expect(bar.getByRole('button', { name: 'Playback speed, 2×' })).toBeVisible();
  });
});

test('PTZ on a phone: a 96 px pad (the stage is short), the presets in a sheet, nothing scrolls sideways, and the controls fade until a tap', async ({
  page,
}) => {
  await page.goto('./#/live/yard');
  await pressPtz(page.getByRole('toolbar', { name: 'Controls of Yard' }));
  const pad = page.getByRole('application', { name: 'PTZ pad' });
  await expect(pad).toBeVisible();
  const box = await pad.boundingBox();
  const view = page.viewportSize();
  if (!box || !view) throw new Error('no boxes');
  expect(Math.round(box.width)).toBe(96);
  expect(box.x).toBeGreaterThanOrEqual(0);
  expect(box.x + box.width).toBeLessThanOrEqual(view.width);
  await expectNoSidewaysScroll(page, 'one camera, PTZ shown');

  // The presets are a sheet behind their button, not docked over the picture.
  await expect(page.getByTestId('ptz-panel')).toHaveCount(0);
  // On a phone held upright Presets is in the tray of "⋯", beside the PTZ button's row.
  await openMoreControls(page.getByRole('toolbar', { name: 'Controls of Yard' }));
  await page.getByRole('button', { name: 'Presets', exact: true }).tap();
  // A tap is a tap: the sheet opens and no hover menu does.
  await expect(page.getByRole('menu', { name: 'Presets' })).toHaveCount(0);
  const sheet = page.getByRole('dialog', { name: 'Presets' });
  await expect(sheet.getByRole('list', { name: 'Presets' })).toBeVisible();
  await expectNoSidewaysScroll(page, 'PTZ presets sheet');
  await sheet.getByRole('button', { name: 'Close' }).tap();
  await expect(sheet).toHaveCount(0);

  // Five seconds without use: the controls go, and a tap on what is left brings them back.
  await expect(pad).toHaveCount(0, { timeout: 9000 });
  await page.getByRole('button', { name: 'Wake the PTZ controls' }).tap();
  await expect(pad).toBeVisible();
});

for (const [name, width, height, text] of [
  ['portrait 360 x 740', 360, 740, null],
  ['phone landscape 844 x 390', 844, 390, null],
  ['portrait 390 x 844 with large text', 390, 844, '24px'],
] as const) {
  test(`the PTZ overlay never covers the camera name: ${name}`, async ({ page }) => {
    await page.setViewportSize({ width, height });
    await page.goto('./#/live/yard');
    if (text) await page.evaluate((size) => (document.documentElement.style.fontSize = size), text);
    await pressPtz(page.getByRole('toolbar', { name: 'Controls of Yard' }));
    const overlay = page.getByTestId('ptz-overlay');
    await expect(overlay).toBeVisible();
    const heading = await page.getByRole('heading', { level: 2, name: 'Yard' }).boundingBox();
    const box = await overlay.boundingBox();
    if (!heading || !box) throw new Error('no boxes');
    // Under the name on the picture. An upright phone shows no name: the
    // heading is read out only, a 1 px box, and there is nothing to cover.
    if (heading.width > 1) {
      const apart = box.y >= heading.y + heading.height || box.y + box.height <= heading.y + 1;
      expect(apart, JSON.stringify({ box, heading })).toBe(true);
    }
    await expectNoSidewaysScroll(page, `PTZ overlay, ${name}`);
  });
}

test("Live in the bottom bar returns from one camera to the grid, with the grid's scroll kept", async ({
  page,
}) => {
  await page.goto('./?cameras=32#/live');
  const tiles = page.getByRole('list', { name: 'Cameras' }).getByRole('figure');
  await expect(tiles).toHaveCount(32);
  await tiles.nth(20).scrollIntoViewIfNeeded();
  const main = page.locator('main');
  const grid = page.getByRole('list', { name: 'Cameras' }).locator('..');
  // Whichever box scrolls on a phone, the sum of both is where the grid is.
  const position = () =>
    Promise.all([
      main.evaluate((element) => element.scrollTop),
      grid.evaluate((element) => element.scrollTop),
    ]).then(([screen, box]) => screen + box);
  const before = await position();
  expect(before).toBeGreaterThan(0);

  const name = (await tiles.nth(20).getAttribute('data-device')) ?? '';
  await tiles
    .nth(20)
    .getByRole('button', { name: /^Show .* large$/ })
    .click();
  await expect(page).toHaveURL(new RegExp(`#/live/${name}$`));
  await expect(page.getByRole('button', { name: 'Back to all cameras' })).toHaveCount(0);

  await bar(page).getByRole('link', { name: 'Live' }).tap();
  await expect(page).toHaveURL(/#\/live$/);
  await expect.poll(position).toBe(before);
});

test('with the option on, a tile scrolled out of view on a phone keeps its sub stream', async ({
  page,
}) => {
  await page.addInitScript(() => {
    window.localStorage.setItem('bullseye.keepSubOpen', '1');
  });
  await page.goto('./?cameras=32#/live');
  const tiles = page.getByRole('list', { name: 'Cameras' }).getByRole('figure');
  await expect(tiles).toHaveCount(32);
  const open = () =>
    page.evaluate(() => {
      const read = (
        window as unknown as { __mockLiveSockets: () => { url: string; closed: boolean }[] }
      ).__mockLiveSockets;
      return read().filter((socket) => socket.url.includes('/gate/live/sub') && !socket.closed)
        .length;
    });
  await expect.poll(open).toBe(1);

  await tiles.last().scrollIntoViewIfNeeded();
  await page.waitForTimeout(3500);
  expect(await open()).toBe(1);

  await tiles.first().scrollIntoViewIfNeeded();
  await page.waitForTimeout(500);
  expect(await open()).toBe(1);
  await expect(page.locator('figure[data-device="gate"]')).not.toContainText('Catching up');
});
