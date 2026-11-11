import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * Task 63 in a real browser, on the mocked box: the View options on the live page, and what
 * they do to the tiles. The mocked box has no picture (src/video/mockLive.ts), so no tile is
 * ever "Live": every tile is in a state besides Live, which the labels setting must always
 * show. That a live tile hides its name until pointed at is tested in liveDisplay.test.tsx,
 * where a tile can be made live.
 */

async function openOptions(page: Page) {
  // In the top bar; on a phone, a row of the Live header's "⋯" menu (Task 5a).
  const button = page.getByRole('button', { name: 'View options' });
  const more = page.getByRole('button', { name: 'More Live options' });
  await expect(button.or(more).first()).toBeVisible();
  if (await more.isVisible()) {
    await more.click();
    await page
      .getByRole('dialog', { name: 'More Live options' })
      .getByRole('button', { name: 'View options' })
      .click();
  } else {
    await button.click();
  }
  const dialog = page.getByRole('dialog', { name: 'View options' });
  await expect(dialog).toBeVisible();
  return dialog;
}

/** Whether the element is seen: not clipped away the way a screen-reader-only text is. */
const seen = (locator: Locator) =>
  locator.evaluate((element) => {
    const box = element.getBoundingClientRect();
    return box.width > 2 && box.height > 2 && getComputedStyle(element).opacity !== '0';
  });

test('Labels set to On hover from the live page: a state besides Live still shows, with the name', async ({
  page,
}) => {
  await page.goto('./#/live');
  const yard = page.getByRole('list', { name: 'Cameras' }).getByRole('figure', { name: 'Yard' });
  await expect(yard).toContainText('Waiting for camera');

  const dialog = await openOptions(page);
  await dialog.getByRole('radio', { name: 'On hover' }).check({ force: true });
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toHaveCount(0);

  // Waiting for the camera is not Live: the caption stays, name and state.
  const caption = yard.locator('figcaption');
  await expect(caption).toHaveAttribute('data-labels', 'hover');
  await expect(caption).toHaveAttribute('data-visible', '');
  expect(await seen(caption)).toBe(true);
  expect(await seen(caption.getByText('Yard').locator('..'))).toBe(true);
  expect(await seen(caption.getByText('Waiting for camera'))).toBe(true);
});

test('Labels set to Off: a state shows as a badge without the name until the tile is pointed at', async ({
  page,
}) => {
  await page.goto('./#/live');
  const yard = page.getByRole('list', { name: 'Cameras' }).getByRole('figure', { name: 'Yard' });
  await expect(yard).toContainText('Waiting for camera');

  const dialog = await openOptions(page);
  await dialog
    .getByRole('group', { name: 'For everyone' })
    .getByRole('radio', { name: 'Off' })
    .check({ force: true });
  await page.keyboard.press('Escape');

  const caption = yard.locator('figcaption');
  await expect(caption).toHaveAttribute('data-badge', '');
  expect(await seen(caption.getByText('Waiting for camera'))).toBe(true);
  // The name is still in the page, for a screen reader, and not seen.
  await expect(yard).toHaveAccessibleName('Yard');
  expect(await seen(caption.getByText('Yard').locator('..'))).toBe(false);

  await yard.hover();
  await expect(caption).not.toHaveAttribute('data-badge');
  expect(await seen(caption.getByText('Yard').locator('..'))).toBe(true);

  // The caption fades (150 ms) and never moves the picture.
  const transition = await caption.evaluate((element) => getComputedStyle(element).transition);
  expect(transition).toContain('0.15s');
});

test('the options and Settings show the same value', async ({ page }) => {
  await page.goto('./#/live');
  const dialog = await openOptions(page);
  await dialog.getByRole('radio', { name: 'On hover' }).check({ force: true });
  await dialog.getByRole('radio', { name: 'Fill (crop)' }).check({ force: true });
  await dialog.getByRole('switch', { name: 'Dim the picture while catching up' }).click();
  await page.keyboard.press('Escape');

  await page.goto('./#/settings/general');
  const form = page.getByRole('form', { name: 'General' });
  await expect(
    form.getByRole('radiogroup', { name: 'Labels' }).getByRole('radio', { name: 'On hover' }),
  ).toBeChecked();
  await expect(
    form.getByRole('radiogroup', { name: 'Picture' }).getByRole('radio', { name: 'Fill (crop)' }),
  ).toBeChecked();
  await expect(
    form.getByRole('switch', { name: 'Dim the picture while catching up' }),
  ).toHaveAttribute('aria-checked', 'true');
});

test('a picture keeps its brightness by default, and dims when dimming is turned on', async ({
  page,
}) => {
  await page.goto('./#/live');
  const yard = page.getByRole('list', { name: 'Cameras' }).getByRole('figure', { name: 'Yard' });
  const filter = () =>
    yard
      .locator('video')
      .first()
      .evaluate((video) => getComputedStyle(video).filter);
  await expect(yard).toContainText('Waiting for camera');
  expect(await filter()).toBe('none');

  const dialog = await openOptions(page);
  await dialog.getByRole('switch', { name: 'Dim the picture while catching up' }).click();
  await page.keyboard.press('Escape');

  await expect.poll(filter).toContain('brightness(0.35)');
  await expect(yard).toContainText('Waiting for camera');
});

test('the picture fit sets object-fit on every layer, in the grid and in the large view', async ({
  page,
}) => {
  await page.goto('./#/live');
  const objectFits = (tile: Locator) =>
    tile
      .locator('video, canvas')
      .evaluateAll((layers) => layers.map((layer) => getComputedStyle(layer).objectFit));
  const gate = page.getByRole('list', { name: 'Cameras' }).getByRole('figure', { name: 'Gate' });
  await expect(gate.locator('video')).toHaveCount(2);
  // Fit by default: the whole picture.
  expect(new Set(await objectFits(gate))).toEqual(new Set(['contain']));

  const dialog = await openOptions(page);
  await dialog.getByRole('radio', { name: 'Fill (crop)' }).check({ force: true });
  await expect.poll(async () => [...new Set(await objectFits(gate))]).toEqual(['cover']);
  await dialog.getByRole('radio', { name: 'Fit (bars)' }).check({ force: true });
  await expect.poll(async () => [...new Set(await objectFits(gate))]).toEqual(['contain']);
  await dialog.getByRole('radio', { name: 'Stretch' }).check({ force: true });
  await expect.poll(async () => [...new Set(await objectFits(gate))]).toEqual(['fill']);
  await page.keyboard.press('Escape');

  // The large view: two live videos, the recorded one and both held-frame canvases.
  await page.goto('./#/live/gate');
  const stage = page.locator('figure[data-device="gate"]');
  await expect(stage.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
  const layers = await stage.locator('video, canvas').count();
  expect(layers).toBeGreaterThanOrEqual(4);
  await expect.poll(async () => [...new Set(await objectFits(stage))]).toEqual(['fill']);
});

test('a camera’s own fit beats the global one', async ({ page }) => {
  await page.goto('./#/devices/gate');
  const dialog = page.getByRole('complementary', { name: 'Gate' });
  await dialog.getByRole('tab', { name: 'Settings' }).click();
  await dialog
    .getByRole('radiogroup', { name: 'Picture' })
    .getByRole('radio', { name: 'Fill (crop)' })
    .check({ force: true });
  await dialog.getByRole('button', { name: 'Save' }).click();

  await page.goto('./#/live');
  const gate = page.getByRole('list', { name: 'Cameras' }).getByRole('figure', { name: 'Gate' });
  const yard = page.getByRole('list', { name: 'Cameras' }).getByRole('figure', { name: 'Yard' });
  await expect(gate).toHaveAttribute('data-fit', 'cover');
  // Yard keeps the global default, Fit.
  await expect(yard).toHaveAttribute('data-fit', 'contain');
});

/**
 * The settings stack's rhythm: the gaps between one
 * setting and the next in each group, and the gap between the two groups, in px.
 */
async function rhythm(dialog: Locator) {
  return dialog.evaluate((panel) => {
    const groups = [...panel.querySelectorAll('section[role="group"]')];
    const inside = groups.map((group) => {
      const settings = [...group.querySelectorAll('[data-setting]')].map((element) =>
        element.getBoundingClientRect(),
      );
      return settings.slice(1).map((box, index) => box.top - (settings[index]?.bottom ?? 0));
    });
    // From the first group's last setting to the second group's heading.
    const heading = groups[1]?.querySelector('h3');
    const lastOfFirst = [...(groups[0]?.querySelectorAll('[data-setting]') ?? [])].at(-1);
    const between =
      heading && lastOfFirst
        ? heading.getBoundingClientRect().top - lastOfFirst.getBoundingClientRect().bottom
        : 0;
    return { inside, between, groups: groups.length };
  });
}

/** One gap between every two settings, and a clearly larger one between the groups. */
async function expectOneRhythm(dialog: Locator) {
  const { inside, between, groups } = await rhythm(dialog);
  expect(groups).toBe(2);
  const gaps = inside.flat();
  expect(gaps.length).toBeGreaterThanOrEqual(3);
  for (const gap of gaps)
    expect(Math.abs(gap - (gaps[0] ?? 0)), JSON.stringify(inside)).toBeLessThan(0.5);
  expect(between).toBeGreaterThan((gaps[0] ?? 0) * 2);
}

test('every setting sits one gap from the next, the groups apart under their headings, and long help is an (i)', async ({
  page,
}) => {
  await page.goto('./#/live');
  const dialog = await openOptions(page);
  await expectOneRhythm(dialog);
  // A switch line is as high as a control, as the other settings' controls are.
  const line = await dialog
    .getByRole('switch', { name: 'Seamless tiles' })
    .locator('..')
    .boundingBox();
  expect(line?.height).toBeGreaterThanOrEqual(31.5);
  // The headings are the section titles, bold, apart from the regular labels.
  const weight = await dialog
    .getByRole('heading', { name: 'For everyone' })
    .evaluate((heading) => getComputedStyle(heading).fontWeight);
  expect(Number(weight)).toBeGreaterThanOrEqual(700);
  expect(await dialog.evaluate((panel) => panel.scrollWidth <= panel.clientWidth)).toBe(true);

  // The cost of keeping sub streams is in its (i), not a paragraph under the switch.
  // The open tip is drawn at the page's top level, outside the options.
  const tip = page.getByRole('tooltip').filter({ hasText: 'Costs one low-quality stream' });
  await expect(tip).toBeHidden();
  const info = dialog.getByRole('button', {
    name: 'More about Keep sub streams of all cameras open',
  });
  await info.focus();
  await expect(tip).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(tip).toBeHidden();
  // Escape closed the tip, not the options.
  await expect(dialog).toBeVisible();
});

/** The columns the grid draws: the tracks of its computed template. */
const drawnColumns = (page: Page) =>
  page
    .getByRole('list', { name: 'Cameras' })
    .evaluate((grid) => getComputedStyle(grid).gridTemplateColumns.split(' ').length);

/** Picks a number under Columns and closes the options. */
async function chooseColumns(page: Page, name: string) {
  const dialog = await openOptions(page);
  await dialog.getByRole('radio', { name }).check({ force: true });
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toHaveCount(0);
}

test('a choice of 2 columns draws the grid in 2 columns on a desktop', async ({ page }) => {
  await page.goto('./#/live');
  await expect(page.getByRole('list', { name: 'Cameras' }).getByRole('figure')).not.toHaveCount(0);
  await chooseColumns(page, '2 columns');
  await expect.poll(() => drawnColumns(page)).toBe(2);
  await page.reload();
  await expect.poll(() => drawnColumns(page)).toBe(2);
});

test.describe('a phone, 375 px wide', () => {
  test.use({ viewport: { width: 375, height: 812 }, hasTouch: true, isMobile: true });

  test('a choice of 2 columns draws the grid in 2 columns, without a sideways scroll', async ({
    page,
  }) => {
    await page.goto('./#/live');
    await expect(page.getByRole('list', { name: 'Cameras' }).getByRole('figure')).not.toHaveCount(
      0,
    );
    expect(await drawnColumns(page)).toBe(1);
    await chooseColumns(page, '2 columns');
    await expect.poll(() => drawnColumns(page)).toBe(2);
    expect(
      await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
    ).toBe(true);
  });
});

test.describe('the sheet on a phone, 375 px wide', () => {
  test.use({ viewport: { width: 375, height: 812 }, hasTouch: true, isMobile: true });

  test('the sheet keeps the one rhythm, without a sideways scroll', async ({ page }) => {
    await page.goto('./#/live');
    const sheet = await openOptions(page);
    await expectOneRhythm(sheet);
    expect(await sheet.evaluate((panel) => panel.scrollWidth <= panel.clientWidth)).toBe(true);
    expect(
      await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
    ).toBe(true);
  });
});

test.describe('a phone held sideways, 844 x 390 with touch', () => {
  test.use({ viewport: { width: 844, height: 390 }, hasTouch: true, isMobile: true });

  test('the Columns choices are finger-high, in a panel that does not scroll the page sideways', async ({
    page,
  }) => {
    await page.goto('./#/live');
    const dialog = await openOptions(page);
    const columns = dialog.getByRole('radiogroup', { name: 'Columns' });
    const choices = columns.getByRole('radio');
    await expect(choices).toHaveCount(7);
    for (let index = 0; index < 7; index += 1) {
      // The label around the hidden radio is the target.
      const target = choices.nth(index).locator('xpath=ancestor::label[1]');
      await target.scrollIntoViewIfNeeded();
      const box = await target.boundingBox();
      expect(box?.height ?? 0).toBeGreaterThanOrEqual(44);
      expect(box?.width ?? 0).toBeGreaterThanOrEqual(44);
    }
    // Auto reads the sideways phone's 2, and a choice is kept by the browser.
    await expect(columns.getByRole('radio', { name: 'Auto (2)' })).toBeChecked();
    await columns.getByText('3 columns').tap();
    await expect(columns.getByRole('radio', { name: '3 columns' })).toBeChecked();
    expect(await page.evaluate(() => window.localStorage.getItem('bullseye.liveColumns'))).toBe(
      '3',
    );
    expect(
      await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
    ).toBe(true);
  });
});

test('other cameras on the bottom: a strip under the picture that scrolls sideways, with the arrow keys', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  await expect(page.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
  const list = page.getByRole('list', { name: 'Cameras' });
  // On the left by default.
  expect(await list.evaluate((element) => getComputedStyle(element).flexDirection)).toBe('column');

  const dialog = await openOptions(page);
  await expect(dialog.getByRole('radio', { name: 'Left' })).toBeChecked();
  await dialog.getByRole('radio', { name: 'Bottom' }).check({ force: true });
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toHaveCount(0);

  await expect
    .poll(() => list.evaluate((element) => getComputedStyle(element).flexDirection))
    .toBe('row');
  const strip = await list.boundingBox();
  const stage = await page.locator('figure[data-device="gate"]').boundingBox();
  if (!strip || !stage) throw new Error('no boxes');
  expect(strip.y).toBeGreaterThanOrEqual(stage.y + stage.height);
  expect(await list.evaluate((element) => getComputedStyle(element).overflowX)).toBe('auto');

  // The list is one stop: Right moves along the strip.
  const current = list.locator('[data-current]');
  await current.focus();
  await page.keyboard.press('ArrowRight');
  await expect(current).not.toBeFocused();
  expect(await list.evaluate((element) => element.contains(document.activeElement))).toBe(true);

  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
  expect(await page.evaluate(() => window.localStorage.getItem('bullseye.liveThumbs'))).toBe(
    'bottom',
  );
});

test.describe('a phone, 360 px wide, with the other cameras on the bottom', () => {
  test.use({ viewport: { width: 360, height: 740 }, hasTouch: true, isMobile: true });

  test('the stacked view keeps its strip and the page does not scroll sideways', async ({
    page,
  }) => {
    await page.addInitScript(() => {
      window.localStorage.setItem('bullseye.liveThumbs', 'bottom');
    });
    await page.goto('./#/live/gate');
    await expect(page.getByRole('heading', { level: 2, name: 'Gate' })).toBeVisible();
    const dialog = await openOptions(page);
    // Stacked, they are a strip anyway: the choice is not offered.
    await expect(dialog.getByRole('radiogroup', { name: 'Other cameras' })).toHaveCount(0);
    expect(
      await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
    ).toBe(true);
  });
});

test('the popover traps the focus and Escape gives it back to the button', async ({ page }) => {
  await page.goto('./#/live');
  const button = page.getByRole('button', { name: 'View options' });
  await expect(button).toHaveAttribute('aria-expanded', 'false');
  const dialog = await openOptions(page);
  await expect(button).toHaveAttribute('aria-expanded', 'true');

  for (let step = 0; step < 14; step += 1) {
    await page.keyboard.press('Tab');
    expect(await dialog.evaluate((element) => element.contains(document.activeElement))).toBe(true);
  }
  // An (i) with the focus shows its tip, and Escape closes the tip first (InfoTip): from a switch
  // the first Escape closes the options.
  await dialog.getByRole('switch', { name: 'Seamless tiles' }).focus();
  await page.keyboard.press('Escape');
  await expect(button).toBeFocused();
});
