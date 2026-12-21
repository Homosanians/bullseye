import type { Locator } from '@playwright/test';
import { expect, test } from './fixtures';
import { fontsReady, settledBox } from './boxes';

/** The automatic retention: a bar split between high and low quality, with a handle. */

/** "Storage per camera" under the storage bar, opened when closed, and its table. */
async function openPerCamera(form: Locator): Promise<Locator> {
  const toggle = form.getByRole('button', { name: 'Storage per camera' });
  if ((await toggle.getAttribute('aria-expanded')) !== 'true') await toggle.click();
  return form.getByRole('table', { name: 'Storage per camera' });
}

/** "Space split" under the grid, opened when closed: the split, the slider and the event share are in it. */
async function openSpaceSplit(form: Locator): Promise<void> {
  const toggle = form.getByRole('button', { name: 'Space split', exact: true });
  if ((await toggle.getAttribute('aria-expanded')) !== 'true') await toggle.click();
}

/**
 * Picks an event cell's rule: in the cell itself where the grid has the room, else in its editor, a
 * sheet with Done.
 */
async function setEventRule(
  page: import('@playwright/test').Page,
  form: Locator,
  quality: 'high' | 'low',
  rule: 'Max allocated' | 'Up to' | 'Same as continuous',
) {
  const name = `Events, ${quality} quality`;
  const inline = form.getByRole('radiogroup', { name });
  const cell = form.getByRole('button', { name: new RegExp(`^${name}`) });
  await expect(inline.or(cell)).toBeVisible();
  if (await inline.isVisible()) {
    await inline.getByText(rule, { exact: true }).click();
    return;
  }
  await cell.click();
  const editor = page.getByRole('dialog', { name: `Events, ${quality} quality` });
  await editor.getByRole('radiogroup', { name: 'Rule' }).getByText(rule, { exact: true }).click();
  const done = editor.getByRole('button', { name: 'Done' });
  if (await done.isVisible()) await done.click();
  else await page.keyboard.press('Escape');
  await expect(editor).toBeHidden();
}

/** Neither the page nor its main area scrolls sideways. */
async function noSidewaysScroll(page: import('@playwright/test').Page, width: number) {
  const { scrollWidth, clientWidth } = await page.evaluate(() => {
    const main = document.querySelector('main');
    return { scrollWidth: main?.scrollWidth ?? 0, clientWidth: main?.clientWidth ?? 0 };
  });
  expect(scrollWidth, 'main scrolls sideways').toBeLessThanOrEqual(clientWidth);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
    width,
  );
}

for (const width of [375, 1280]) {
  test(`the storage per camera section is collapsed, opens, remembers, and only its table scrolls sideways at ${width} px`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height: 800 });
    await page.goto('./#/settings/storage/retention');
    const form = page.getByRole('form', { name: 'Retention' });
    const toggle = form.getByRole('button', { name: 'Storage per camera' });
    await expect(toggle).toHaveAttribute('aria-expanded', 'false');
    await expect(form.getByRole('table', { name: 'Storage per camera' })).toHaveCount(0);

    const table = await openPerCamera(form);
    await expect(table.getByRole('cell', { name: /^Gate/ })).toBeVisible();
    // Deleted cameras come last.
    await expect(table.getByRole('row').last()).toContainText('deleted');
    await noSidewaysScroll(page, width);
    if (width >= 1280) {
      const inner = await table.evaluate((element) => {
        const box = element.closest('[class*="scroll"]') ?? element.parentElement;
        return box ? box.scrollWidth - box.clientWidth : 0;
      });
      expect(inner, 'the table scrolls inside itself').toBeLessThanOrEqual(1);
    }

    await page.reload();
    await expect(form.getByRole('button', { name: 'Storage per camera' })).toHaveAttribute(
      'aria-expanded',
      'true',
    );
  });
}

test('the legend gives each group and camera its name and size only', async ({ page }) => {
  await page.goto('./#/settings/storage/retention');
  const form = page.getByRole('form', { name: 'Retention' });
  await expect(form.getByText(/^High quality: \S+ \S+$/)).toBeVisible();
  await form.getByText('By camera', { exact: true }).click();
  await expect(form.getByText(/^Gate: \S+ \S+$/)).toBeVisible();
  // (The Space split's summary, under the grid, says its events' share in percent.)
  await expect(form.getByText(/events \d[\d.]* [KMGT]B/)).toHaveCount(0);
});

for (const width of [375, 1280]) {
  test(`with 120 cameras the bar's popover stays inside the screen and its last line opens the section at ${width} px`, async ({
    page,
  }) => {
    const height = 800;
    await page.setViewportSize({ width, height });
    await page.goto('./?cameras=120#/settings/storage/retention');
    const form = page.getByRole('form', { name: 'Retention' });
    await form.getByText('By camera', { exact: true }).click();
    const bar = form.getByRole('button', { name: /^Recordings volume:/ });
    await bar.scrollIntoViewIfNeeded();
    await bar.hover();

    const more = page.getByRole('button', { name: /^and \d+ more: see Storage per camera$/ });
    await expect(more).toBeVisible();
    const popover = page.locator('[data-popover]');
    const box = await settledBox(popover);
    expect(box.height, 'the popover is taller than the screen').toBeLessThanOrEqual(height);
    expect(box.y).toBeGreaterThanOrEqual(0);
    expect(box.y + box.height).toBeLessThanOrEqual(height);
    expect(box.x).toBeGreaterThanOrEqual(0);
    expect(box.x + box.width).toBeLessThanOrEqual(width);
    // Its table fits it: nothing scrolls inside the popover sideways.
    expect(await popover.evaluate((element) => element.scrollWidth - element.clientWidth)).toBe(0);

    await more.click();
    const toggle = form.getByRole('button', { name: 'Storage per camera' });
    await expect(toggle).toHaveAttribute('aria-expanded', 'true');
    await expect(form.getByRole('table', { name: 'Storage per camera' })).toBeVisible();
    await expect(form.getByRole('searchbox', { name: 'Filter cameras' })).toBeVisible();
    await noSidewaysScroll(page, width);
  });
}

test('the handle is moved by keyboard in steps of five, Home and End, and its words follow', async ({
  page,
}) => {
  await page.goto('./#/settings/storage/retention');
  const form = page.getByRole('form', { name: 'Retention' });
  await openSpaceSplit(form);
  const handle = form.getByRole('slider', { name: 'HQ share' });
  await expect(handle).toHaveAttribute('aria-valuenow', '30');
  await expect(form.getByText('HQ keeps 30% of time')).toBeVisible();

  const estimate = form.getByRole('img', { name: /^Kept footage over time/ });
  const before = (await estimate.getAttribute('aria-label')) ?? '';
  expect(before).not.toBe('');

  await handle.focus();
  await page.keyboard.press('ArrowRight');
  await page.keyboard.press('ArrowRight');
  await expect(handle).toHaveAttribute('aria-valuenow', '40');
  await expect(handle).toHaveAttribute('aria-valuetext', '40% high quality');
  await expect(form.getByText('HQ keeps 40% of time')).toBeVisible();
  // What is kept, over the form, is worked out again for it.
  await expect(estimate).not.toHaveAttribute('aria-label', before);

  await page.keyboard.press('Home');
  await expect(handle).toHaveAttribute('aria-valuenow', '10');
  await page.keyboard.press('End');
  await expect(handle).toHaveAttribute('aria-valuenow', '90');
  await expect(page.getByRole('button', { name: 'Save' })).toHaveAccessibleDescription(
    '1 unsaved change',
  );
});

for (const width of [1280, 768, 375]) {
  test(`dragging the handle sets the share, and Save keeps it, at ${width} px`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height: 800 });
    await page.goto('./#/settings/storage/retention');
    const form = page.getByRole('form', { name: 'Retention' });
    await openSpaceSplit(form);
    const handle = form.getByRole('slider', { name: 'HQ share' });
    await handle.scrollIntoViewIfNeeded();
    const bar = handle.locator('..');
    // Measured once the fonts are in and the page has stopped moving: the mouse is aimed at these.
    await fontsReady(page);
    const box = await settledBox(bar);
    const grip = await settledBox(handle);
    // The bar is horizontal at every width, its words under it.
    expect(box.width).toBeGreaterThan(box.height * 3);
    const at = (share: number) => ({
      x: box.x + (box.width * share) / 100,
      y: box.y + box.height / 2,
    });
    const words = await settledBox(form.getByText('HQ keeps 30% of time'));
    expect(words.y).toBeGreaterThan(box.y + box.height - 1);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width,
    );

    const from = { x: grip.x + grip.width / 2, y: grip.y + grip.height / 2 };
    await page.mouse.move(from.x, from.y);
    await page.mouse.down();
    await page.mouse.move(at(50).x, at(50).y, { steps: 5 });
    await expect(handle).toHaveAttribute('aria-valuenow', '50');
    await page.mouse.move(at(97).x, at(97).y, { steps: 5 });
    await expect(handle).toHaveAttribute('aria-valuenow', '90');
    await page.mouse.move(at(60).x, at(60).y, { steps: 5 });
    await page.mouse.up();
    await expect(handle).toHaveAttribute('aria-valuenow', '60');

    await page.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();
    await expect(handle).toHaveAttribute('aria-valuenow', '60');
  });
}

test('the storage bar is coloured by quality or by camera', async ({ page }) => {
  await page.goto('./#/settings/storage/retention');
  const form = page.getByRole('form', { name: 'Retention' });
  const bar = form.getByRole('button', { name: /^Recordings volume:/ });
  await expect(bar).toHaveAccessibleName(/High quality .*Low quality /);

  await form.getByText('By camera', { exact: true }).click();

  await expect(bar).toHaveAccessibleName(/Gate .*High quality .*low quality /);
});

test('the same history with a split by time shows equal days in every row', async ({ page }) => {
  await page.goto('./#/settings/storage/retention');
  const form = page.getByRole('form', { name: 'Retention' });
  await openSpaceSplit(form);
  const split = form.getByRole('radiogroup', { name: 'HQ split' });
  await split.getByText('By space', { exact: true }).click();
  await form.getByText('Same space', { exact: true }).click();

  await form.getByText('Same days', { exact: true }).click();
  await split.getByText('By time', { exact: true }).click();

  await expect(form.getByText('HQ keeps 30% of time')).toBeVisible();
  const table = await openPerCamera(form);
  await expect(table.getByRole('cell', { name: /^Gate/ })).toBeVisible();
  const rows = table.getByRole('row');
  const count = await rows.count();
  const lows = new Set<string>();
  for (let index = 1; index < count; index++) {
    const cells = rows.nth(index).getByRole('cell');
    // A deleted camera's footage records nothing more: it has no days to share.
    if ((await cells.nth(0).innerText()).includes('deleted')) continue;
    // The days after the size: the sizes differ, the days do not.
    lows.add((await cells.nth(2).innerText()).split(', ')[1] ?? '');
  }
  expect(count).toBeGreaterThan(2);
  expect(lows.size).toBe(1);
});

test('choosing Fixed days takes the split away and shows the days in the grid, and Save keeps the choice', async ({
  page,
}) => {
  await page.goto('./#/settings/storage/retention');
  const form = page.getByRole('form', { name: 'Retention' });
  const grid = form.getByRole('group', { name: 'Kept footage' });
  await expect(grid.getByRole('radiogroup', { name: 'Preset' })).toBeVisible();

  await form
    .getByRole('radiogroup', { name: 'Keep footage' })
    .getByText('By time', { exact: true })
    .click();

  await expect(form.getByRole('slider')).toHaveCount(0);
  await expect(grid.getByRole('radiogroup', { name: 'Preset' })).toHaveCount(0);
  const days = grid.getByRole('spinbutton', { name: 'Continuous, low quality, up to' });
  await expect(days).toBeEnabled();
  await expect(days).toHaveValue('30');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();
});

for (const width of [375, 1280]) {
  test(`the retention page does not scroll sideways at ${width} px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await page.goto('./#/settings/storage/retention');
    await openSpaceSplit(page.getByRole('form', { name: 'Retention' }));
    await expect(page.getByRole('slider', { name: 'HQ share' })).toBeVisible();
    await expect(await openPerCamera(page.getByRole('form', { name: 'Retention' }))).toBeVisible();

    const { scrollWidth, clientWidth } = await page.evaluate(() => {
      const main = document.querySelector('main');
      return { scrollWidth: main?.scrollWidth ?? 0, clientWidth: main?.clientWidth ?? 0 };
    });

    expect(scrollWidth, 'main scrolls sideways').toBeLessThanOrEqual(clientWidth);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width,
    );
  });
}

for (const width of [375, 1280]) {
  test(`event footage shows in the storage bar and the history table, and nothing scrolls sideways at ${width} px`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height: 800 });
    await page.goto('./#/settings/storage/retention');
    const form = page.getByRole('form', { name: 'Retention' });
    // Events keep as much as their share holds from the start: one rule is changed and put back.
    await setEventRule(page, form, 'low', 'Same as continuous');
    await page.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();
    await setEventRule(page, form, 'low', 'Max allocated');
    await page.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();

    const bar = form.getByRole('button', { name: /^Recordings volume:/ });
    await expect(bar).toHaveAccessibleName(/High quality events .*Low quality events /);
    await form.getByText('By camera', { exact: true }).click();
    await expect(bar).toHaveAccessibleName(/Gate .*Events: HQ .*, LQ .*\)/);
    const table = await openPerCamera(form);
    await expect(table.getByRole('columnheader', { name: /^Events HQ/ })).toBeVisible();

    const { scrollWidth, clientWidth } = await page.evaluate(() => {
      const main = document.querySelector('main');
      return { scrollWidth: main?.scrollWidth ?? 0, clientWidth: main?.clientWidth ?? 0 };
    });
    expect(scrollWidth, 'main scrolls sideways').toBeLessThanOrEqual(clientWidth);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width,
    );
    if (width >= 1280) {
      // At a laptop's width the table fits whole: it does not even scroll inside itself.
      const inner = await table.evaluate((element) => {
        const box = element.closest('[class*="scroll"]') ?? element.parentElement;
        return box ? box.scrollWidth - box.clientWidth : 0;
      });
      expect(inner, 'the history table scrolls inside itself').toBeLessThanOrEqual(1);
    }
  });
}

for (const width of [360, 1280]) {
  test(`the grid and an event cell's editor do not scroll sideways at ${width} px, on the page and in a camera's panel`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height: 800 });
    await page.goto('./#/settings/storage/retention');
    const form = page.getByRole('form', { name: 'Retention' });
    await expect(form.getByRole('group', { name: 'Kept footage' })).toBeVisible();
    await setEventRule(page, form, 'high', 'Up to');
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width,
    );
    await page.getByRole('button', { name: 'Discard' }).click();

    await page.goto('./#/settings/cameras');
    await page
      .getByRole(width < 768 ? 'list' : 'table', { name: 'Cameras' })
      .getByRole('button', { name: 'Gate' })
      .click();
    const panel = page
      .getByRole('complementary', { name: 'Gate' })
      .or(page.getByRole('dialog', { name: 'Gate' }));
    await panel.getByRole('tab', { name: 'Settings' }).click();
    const own = panel.getByRole('form', { name: 'Gate settings' });
    await expect(own.getByRole('group', { name: 'Kept footage' })).toBeVisible();
    await setEventRule(page, own, 'low', 'Up to');
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width,
    );
  });
}
