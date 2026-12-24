import { expect, test } from './fixtures';
import type { Page } from '@playwright/test';
import { THUMBS_BOTTOM_MAX_PX } from '../src/breakpoints';

/*
 * The live dashboard's system cards and the one-camera view's frame, in a real
 * browser on the mocked box. The mocked box has no picture (src/video/mockLive.ts): what is
 * checked here is what is drawn, where, and what the keyboard reaches.
 */

/**
 * Neither the document nor the screen area scrolls sideways. The widths are read until they are
 * zero, not once: a window just resized, or a screen just drawn, is laid out a frame or more later
 * on a busy machine. A page that does scroll sideways never gets there and fails.
 */
async function expectNoSidewaysScroll(page: Page) {
  await expect
    .poll(() =>
      page.evaluate(() => {
        const main = document.querySelector('main');
        return {
          page: document.documentElement.scrollWidth - document.documentElement.clientWidth,
          main: main ? main.scrollWidth - main.clientWidth : 0,
        };
      }),
    )
    .toEqual({ page: 0, main: 0 });
}

test('the camera states on the cards add up to the number of cameras, and match the Devices page', async ({
  page,
}) => {
  await page.goto('./');
  const cards = page.getByRole('complementary', { name: 'System status' });
  const heading = cards.getByRole('heading', { name: /^Cameras \d+$/ });
  await expect(heading).toHaveText('Cameras 10');
  const counts = await cards
    .locator('a[data-state]:not([data-state="alerts"])')
    .evaluateAll((links) => links.map((link) => Number(link.firstElementChild?.textContent)));
  expect(counts.reduce((sum, count) => sum + count, 0)).toBe(10);
  // The same word on the cards and in the list.
  await cards.getByRole('link', { name: '1 Connecting' }).click();
  await expect(page).toHaveURL(/#\/devices\?status=connecting$/);
  await expect(page.getByText('Connecting', { exact: true }).first()).toBeVisible();
});

test('the system cards show what the box serves, say it is demo data, and leave out the version it does not serve', async ({
  page,
}) => {
  await page.goto('./');
  const cards = page.getByRole('complementary', { name: 'System status' });
  await expect(cards).toBeVisible();
  await expect(cards.getByText('Demo data')).toBeVisible();
  await expect(
    cards.getByRole('link', { name: /Recordings use 1\.20 TB of the 3\.60 TB space limit/ }),
  ).toHaveAttribute('href', '#/settings/storage');
  // One camera of the mocked box kept a day of footage two weeks ago.
  await expect(cards.getByText('Oldest recording')).toBeVisible();
  await expect(cards.getByText('14d 1h')).toBeVisible();
  await expect(cards.getByRole('link', { name: '8 Online' })).toHaveAttribute(
    'href',
    '#/devices?status=online',
  );
  await expect(cards.getByRole('link', { name: '1 Unreachable' })).toBeVisible();
  // The demo box has one camera whose login cannot be opened (the top bar says so too).
  await expect(cards.getByRole('link', { name: '1 With warnings' })).toHaveAttribute(
    'href',
    '#/devices?alerts=with',
  );
  await expect(cards.getByRole('list', { name: 'By resolution' }).getByRole('listitem')).toHaveText(
    [/8MP\s*×10/],
  );
  // No endpoint serves the software version: no card says one.
  await expect(cards.getByText(/version/i)).toHaveCount(0);

  // A count leads to Devices.
  await cards.getByRole('link', { name: '1 Unreachable' }).click();
  await expect(page).toHaveURL(/#\/devices\?status=unreachable$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Devices');
});

test('the column folds, and stays folded after a reload', async ({ page }) => {
  await page.goto('./');
  const fold = page.getByRole('button', { name: 'Hide system status' });
  await fold.click();
  await expect(page.getByRole('complementary', { name: 'System status' })).toBeHidden();
  await page.reload();
  await expect(page.getByRole('list', { name: 'Cameras', exact: true })).toBeVisible();
  await expect(page.getByRole('complementary', { name: 'System status' })).toBeHidden();
  await page.getByRole('button', { name: 'Show system status' }).click();
  await expect(page.getByRole('complementary', { name: 'System status' })).toBeVisible();
});

test('on a phone the cards open in a sheet from the menu of the header', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 740 });
  await page.goto('./');
  const cards = page.getByRole('complementary', { name: 'System status' });
  await expect(page.getByRole('list', { name: 'Cameras', exact: true })).toBeVisible();
  await expect(cards).toBeHidden();
  // The first row of the header's "⋯": no row of its own over the grid.
  await expect(page.getByRole('button', { name: 'System status' })).toHaveCount(0);
  await page.getByRole('button', { name: 'More Live options' }).click();
  await page.getByRole('button', { name: 'System status' }).click();
  await expect(
    page.getByRole('dialog', { name: 'System status' }).getByRole('complementary'),
  ).toBeVisible();
  await expectNoSidewaysScroll(page);
});

for (const width of [1440, 1280, 375]) {
  test(`nothing scrolls sideways at ${width} px, on the grid and in the one-camera view`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height: 800 });
    await page.goto('./');
    await expect(page.getByRole('list', { name: 'Cameras', exact: true })).toBeVisible();
    await expectNoSidewaysScroll(page);

    await page.goto('./#/live/gate');
    await expect(page.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
    await expectNoSidewaysScroll(page);
    const list = page.getByRole('list', { name: 'Cameras', exact: true });
    if (width === 375) {
      // On a phone held upright the strip of the other cameras is left out
      // unless View options' "Other cameras strip" shows it: with it on, the strip is
      // the one thing that scrolls sideways.
      await expect(page.getByRole('button', { name: 'Show Hall large' })).toBeHidden();
      await page.evaluate(() => {
        window.localStorage.setItem('bullseye.liveOtherStrip', '1');
      });
      await page.reload();
      await expect(page.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
      await expect(page.getByRole('button', { name: 'Show Hall large' })).toBeVisible();
      await expectNoSidewaysScroll(page);
    }
    // On a phone, and at THUMBS_BOTTOM_MAX_PX or less, the thumbnail list itself is a strip under
    // the picture that scrolls sideways, the only sideways scroll; what is around
    // it does not. Read until it is so: the strip is laid out after the heading.
    await expect
      .poll(() =>
        list.evaluate((element) => {
          const around = element.parentElement as HTMLElement;
          return {
            sideways: element.scrollWidth > element.clientWidth,
            overflowX: getComputedStyle(element).overflowX,
            around: around.scrollWidth > around.clientWidth,
          };
        }),
      )
      .toMatchObject(
        width <= THUMBS_BOTTOM_MAX_PX
          ? { sideways: true, overflowX: 'auto', around: false }
          : { sideways: false, around: false },
      );
  });
}

test('a thumbnail shows its camera large on the same tile and video, keeps the address and the focus, and Back goes to the grid', async ({
  page,
}) => {
  await page.goto('./');
  await page.getByRole('button', { name: 'Show Gate large' }).click();
  await expect(page.getByRole('heading', { level: 2, name: 'Gate' })).toBeFocused();
  // Mark Yard's two video elements, to know them again after the switch.
  const yardVideos = page.locator('figure[data-device="yard"] video');
  await expect(yardVideos).toHaveCount(2);
  await yardVideos.evaluateAll((videos) => {
    videos.forEach((video, index) => {
      video.dataset.mark = `yard-${index}`;
    });
  });

  await page.getByRole('button', { name: 'Show Yard large' }).click();

  await expect(page).toHaveURL(/#\/live\/yard$/);
  await expect(page.getByRole('heading', { level: 2, name: 'Yard' })).toBeVisible();
  // The focus stays in the list, on Yard's place, now marked as shown large.
  const focused = page.locator(':focus');
  await expect(focused).toHaveAttribute('data-current', 'yard');
  await expect(focused).toContainText('Shown large');
  // The large picture is Yard's own tile and its own two videos: nothing was made anew.
  expect(
    await page
      .locator('figure[data-device="yard"] video')
      .evaluateAll((videos) => videos.map((video) => video.dataset.mark)),
  ).toEqual(['yard-0', 'yard-1']);
  const large = await page.locator('figure[data-device="yard"]').boundingBox();
  expect(large?.width).toBeGreaterThan(600);

  // The arrow keys go on in the list: Gate is a thumbnail again.
  await page.keyboard.press('ArrowUp');
  await expect(page.getByRole('button', { name: 'Show Gate large' })).toBeFocused();

  await page.goBack();
  await expect(page).toHaveURL(/\/(#\/live)?$/);
  await expect(page.getByRole('heading', { level: 2, name: 'Yard' })).toHaveCount(0);
});

test('the large picture stays on screen while the thumbnail list scrolls away from its place', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1280, height: 600 });
  await page.goto('./#/live/gate');
  await expect(page.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
  const list = page.getByRole('list', { name: 'Cameras', exact: true });
  await list.evaluate((element) => {
    const column = element.parentElement as HTMLElement;
    column.scrollTop = column.scrollHeight;
  });
  await page.waitForTimeout(2500);
  // Not paused as off screen: it is the one-camera view, fixed on the screen.
  await expect(page.locator('figure[data-device="gate"]')).not.toHaveAttribute(
    'data-state',
    'paused',
  );
  await expect(page.locator('figure[data-device="gate"]')).toBeInViewport();
});

test('the control bar and the time scroller work from the keyboard', async ({ page }) => {
  await page.goto('./#/live/gate');
  // The view has settled when its heading holds the focus; keys are pressed only after that.
  await expect(page.getByRole('heading', { level: 2, name: 'Gate' })).toBeFocused();
  const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
  await expect(bar).toBeVisible();
  // The mocked box has no picture: there is nothing to pause, so no Pause is offered.
  await expect(bar.getByRole('button', { name: 'Pause' })).toHaveCount(0);

  const hq = bar.getByRole('radio', { name: 'High quality (main stream)' });
  await hq.focus();
  await expect(hq).toBeFocused();
  await expect(hq).toBeChecked();
  await page.keyboard.press('ArrowLeft');
  await expect(bar.getByRole('radio', { name: 'Low quality (sub stream)' })).toBeChecked();
  // Which stream the picture shows is not checked here: the mocked box sends no frames, so
  // whether the hand-over to sub can happen depends on whether main had described itself yet.
  // The switch itself is covered with frames in liveView.test.tsx.
  await page.keyboard.press('Tab');
  await expect(bar.getByRole('button', { name: 'Full screen' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(bar.getByRole('button', { name: 'Leave full screen' })).toBeVisible();
  await page.keyboard.press('Enter');
  // Out of full screen again before the focus moves: a name alone would also match "Leave full screen".
  await expect(bar.getByRole('button', { name: 'Full screen', exact: true })).toBeVisible();

  const scroller = page.getByRole('region', { name: 'Time' });
  const slider = scroller.getByRole('slider', { name: 'Time on the scale' });
  await slider.focus();
  await expect(slider).toBeFocused();
  await expect(slider).toHaveAttribute('aria-valuetext', /^Live, /);
  await page.keyboard.press('ArrowDown');
  // The past is Playback: the address says so, and the pill is the way back.
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  await expect(slider).toHaveAttribute('aria-valuetext', /^Playback, /);
  await expect(scroller.getByRole('button', { name: 'Back to live' })).toBeVisible();
  await page.keyboard.press('Home');
  await expect(slider).toHaveAttribute('aria-valuetext', /^Live, /);
  await expect(page).toHaveURL(/#\/live\/gate$/);
  await scroller.getByRole('button', { name: 'Zoom in' }).click();
  await scroller.getByRole('button', { name: 'Zoom out' }).click();
  // The mocked box serves the recordings index: the footage is a track on the scale.
  await expect(scroller.getByTestId('track').first()).toBeVisible();

  // A click in the past plays from there and shows its time on the marker.
  const box = await slider.boundingBox();
  await page.mouse.click((box?.x ?? 0) + 40, (box?.y ?? 0) + (box?.height ?? 0) / 2);
  await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  await expect(scroller.getByRole('button', { name: 'Back to live' })).toBeVisible();
  await scroller.getByRole('button', { name: 'Back to live' }).click();
  await expect(scroller.getByRole('button', { name: 'LIVE' })).toHaveAttribute(
    'aria-pressed',
    'true',
  );
});

test('on the grid Tab goes as the screen reads: the cards, the time scroller, then the tiles', async ({
  page,
}) => {
  await page.goto('./');
  const list = page.getByRole('list', { name: 'Cameras', exact: true });
  await expect(list).toBeVisible();
  const fold = page.getByRole('button', { name: 'Hide system status' });
  await fold.focus();
  await expect(fold).toBeFocused();
  const order: string[] = [];
  for (let step = 0; step < 60; step++) {
    await page.keyboard.press('Tab');
    order.push(
      await page.evaluate(() => {
        const element = document.activeElement as HTMLElement;
        const name = element.getAttribute('aria-label') ?? element.innerText.trim();
        // The day button is named by the day shown: "Oct 31, 2026. Choose a day".
        return name.replace(/^.+[.] Choose a day$/, 'Choose a day');
      }),
    );
  }
  const at = (label: string) => order.indexOf(label);
  expect(at('Choose a day')).toBeGreaterThanOrEqual(0);
  expect(at('Time on the scale')).toBeGreaterThan(at('Choose a day'));
  expect(at('Show Gate large')).toBeGreaterThan(at('Time on the scale'));
});

test('Tab goes as the screen reads: the thumbnails, the time scroller, then the picture and its bar', async ({
  page,
}) => {
  await page.goto('./');
  await page.getByRole('button', { name: 'Show Hall large' }).click();
  await expect(page.getByRole('heading', { level: 2, name: 'Hall' })).toBeFocused();
  const list = page.getByRole('list', { name: 'Cameras', exact: true });
  // The list is one stop, at the camera shown large.
  const current = page.getByRole('button', { name: 'Hall, shown large' });
  await current.focus();
  await expect(current).toBeFocused();
  // Each thumbnail is one target: no name link of its own (only the large picture's heading).
  await expect(list.getByRole('link')).toHaveCount(1);
  const order: string[] = [];
  for (let step = 0; step < 16; step++) {
    await page.keyboard.press('Tab');
    order.push(
      await page.evaluate(() => {
        const element = document.activeElement as HTMLElement;
        const name = element.getAttribute('aria-label') ?? element.innerText.trim();
        // The day button is named by the day shown: "Oct 31, 2026. Choose a day".
        return name.replace(/^.+[.] Choose a day$/, 'Choose a day');
      }),
    );
  }
  expect(order).toEqual([
    'Choose a day',
    'Zoom out',
    // The zoom bar between minus and plus is a slider (ce85253e).
    'Zoom level',
    'Zoom in',
    // The panel's tabs (one stop, the selected one), over the scale.
    'Timeline',
    'LIVE',
    // The legend and filter of the camera's event marks, beside LIVE.
    'Event marks',
    'Time on the scale',
    // The picture is a stop of its own (it takes the zoom keys), before its caption.
    'Picture of Hall. Use plus and minus to zoom, arrows to move',
    // The heading's name leads to the camera's recordings.
    'Hall',
    // Live's step back, into the recordings.
    'Back 10 seconds (hold or press Up for steps)',
    'Debug',
    'Keyboard shortcuts',
    'Zoom',
    'High quality (main stream)',
    'Full screen',
  ]);
  // Then out of the view: no thumbnail comes after the bar.
  await page.keyboard.press('Tab');
  await expect(list.locator('[data-open]:focus')).toHaveCount(0);
});

test.describe('in a zone with daylight saving time', () => {
  test.use({ timezoneId: 'America/New_York' });

  test('the scale has 1 AM twice on the day the clocks go back', async ({ page }) => {
    // 2:30 AM EST on 2026-11-01: 1 AM EDT and 1 AM EST are both less than three hours back.
    await page.clock.setFixedTime(new Date('2026-11-01T07:30:00Z'));
    await page.goto('./#/live/gate');
    const scroller = page.getByRole('region', { name: 'Time' });
    await expect(scroller.getByText('Nov 01, 2026')).toBeVisible();
    await scroller.getByRole('button', { name: 'Zoom out' }).click();
    const slider = scroller.getByRole('slider', { name: 'Time on the scale' });
    await expect(slider).toHaveAttribute('aria-valuetext', 'Live, 2:30:00 AM');
    await expect(scroller.getByText('1 AM', { exact: true })).toHaveCount(2);
    await expect(scroller.getByText('2 AM', { exact: true })).toHaveCount(1);
  });
});

test('back on the grid after a thumbnail was picked, the tile with the focus is on screen', async ({
  page,
}) => {
  // A small window on its side: the grid's standing scale takes two fifths of the height above the
  // cameras; 480 high leaves a tile tall enough to open.
  await page.setViewportSize({ width: 520, height: 480 });
  await page.goto('./');
  await page.getByRole('button', { name: 'Show Gate large' }).click();
  await expect(page.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
  const orchard = page.getByRole('button', { name: 'Show Orchard large' });
  await orchard.scrollIntoViewIfNeeded();
  await orchard.click();
  await expect(page).toHaveURL(/#\/live\/orchard$/);

  await page.keyboard.press('Escape');

  await expect(page).toHaveURL(/\/(#\/live)?$/);
  await expect(orchard).toBeFocused();
  await expect(orchard).toBeInViewport();
});
