import { expect, test } from './fixtures';
import { boxOf } from './layout';
import { expectBoxKept, fontsReady, settledBox } from './boxes';
import type { Page } from '@playwright/test';

/** A number of days with a default, on the System page: the event log's days (`logs.event_days`, 90). */
const DAYS = 'Keep events for';
const RESET_DAYS = 'Reset Keep events for to default: 90 days';
const DAYS_ROW = '[data-setting-path="logs.event_days"]';
const DAYS_PAGE = './#/settings/system';
/** A number a camera overrides, on its Recording rows (`audio.talk_volume`, 100 %). */
const VOLUME = 'Talk volume';

/** The settings content scrolls inside `main`: it must not scroll sideways. */
async function expectNoSidewaysScroll(page: Page) {
  const { scrollWidth, clientWidth } = await page.evaluate(() => {
    const main = document.querySelector('main');
    return { scrollWidth: main?.scrollWidth ?? 0, clientWidth: main?.clientWidth ?? 0 };
  });
  expect(scrollWidth, 'main scrolls sideways').toBeLessThanOrEqual(clientWidth);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
    page.viewportSize()?.width ?? 0,
  );
}

test('a number is changed and saved from the save bar', async ({ page }) => {
  await page.goto(DAYS_PAGE);
  const form = page.getByRole('form', { name: 'System' });
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();

  await form.getByRole('spinbutton', { name: DAYS }).fill('14');
  await expect(page.getByRole('button', { name: 'Save' })).toHaveAccessibleDescription(
    '1 unsaved change',
  );
  await page.getByRole('button', { name: 'Save' }).click();

  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();
  await expect(form.locator(DAYS_ROW).getByRole('button', { name: RESET_DAYS })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();
  await page.reload();
  // The mock keeps its state for one page load only; after a reload the default is back.
  await expect(
    page.getByRole('form', { name: 'System' }).getByRole('spinbutton', { name: DAYS }),
  ).toHaveValue('90');
});

test('the system page keeps the event log for a set number of days, saved from the save bar', async ({
  page,
}) => {
  await page.goto('./#/settings/system');
  const form = page.getByRole('form', { name: 'System' });
  await expect(form.getByRole('spinbutton', { name: 'Keep the audit log for' })).toHaveValue('365');
  const events = form.getByRole('spinbutton', { name: 'Keep events for' });
  await expect(events).toHaveValue('90');

  await events.fill('30');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();
  await expect(
    form
      .locator('[data-setting-path="logs.event_days"]')
      .getByRole('button', { name: 'Reset Keep events for to default: 90 days' }),
  ).toBeVisible();
});

test('the longest event is set in minutes on Recording and a camera follows it until it sets its own', async ({
  page,
}) => {
  await page.goto('./#/settings/recording');
  const form = page.getByRole('form', { name: 'Recording' });
  const longest = form.getByRole('spinbutton', { name: 'Longest event' });
  await expect(longest).toHaveValue('10');

  await longest.fill('30');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();
  await expect(
    form
      .locator('[data-setting-path="events.max_duration"]')
      .getByRole('button', { name: 'Reset Longest event to default: 10 min' }),
  ).toBeVisible();

  await page.evaluate(() => {
    window.location.hash = '#/settings/cameras';
  });
  await page.getByRole('table', { name: 'Cameras' }).getByRole('button', { name: 'Gate' }).click();
  const panel = page.getByRole('dialog', { name: 'Gate' });
  await panel.getByRole('tab', { name: 'Settings' }).click();
  const own = panel
    .getByRole('form', { name: 'Gate settings' })
    .getByRole('spinbutton', { name: 'Longest event' });
  await expect(own).toHaveValue('30');
  await expect(own).toHaveAccessibleDescription(/Follows the global setting: 30 min\./);
});

test('the reset appears beside the label when the value changes, takes no room, and goes when used', async ({
  page,
}) => {
  await page.goto(DAYS_PAGE);
  const form = page.getByRole('form', { name: 'System' });
  const row = form.locator(DAYS_ROW);
  const reset = row.getByRole('button', { name: RESET_DAYS });
  await expect(reset).toHaveCount(0);
  await expect(form.getByRole('spinbutton', { name: DAYS })).toBeVisible();
  // Measure only once the fonts are in and the row has stopped moving, or the baseline is a
  // mid-load layout and the comparison below fails under load.
  await fontsReady(page);
  const before = await settledBox(row);
  const labelBefore = await settledBox(row.locator('label'));

  await form.getByRole('spinbutton', { name: DAYS }).fill('14');
  await expect(reset).toBeVisible();
  // Beside the label and its tip, on the label line; the row did not move or grow.
  await expect
    .poll(async () => Math.abs((await boxOf(row)).height - before.height), {
      message: 'row height',
    })
    .toBeLessThanOrEqual(1);
  await expectBoxKept(row.locator('label'), labelBefore, 'label box');
  const tip = await boxOf(row.getByRole('button', { name: 'More about Keep events for' }));
  const mark = await boxOf(reset);
  expect(mark.x).toBeGreaterThanOrEqual(tip.x + tip.width - 1);
  expect(Math.abs(mark.y + mark.height / 2 - (tip.y + tip.height / 2))).toBeLessThan(4);
  // Tab from the info tip reaches it.
  await row.getByRole('button', { name: 'More about Keep events for' }).focus();
  await page.keyboard.press('Tab');
  await expect(reset).toBeFocused();

  await page.keyboard.press('Enter');
  await expect(form.getByRole('spinbutton', { name: DAYS })).toHaveValue('90');
  await expect(reset).toHaveCount(0);
});

test('a refused value is read out at its field and the field has the focus', async ({ page }) => {
  await page.goto(DAYS_PAGE);
  const form = page.getByRole('form', { name: 'System' });

  await form.getByRole('spinbutton', { name: DAYS }).fill('0');
  await page.getByRole('button', { name: 'Save' }).click();

  const field = form.getByRole('spinbutton', { name: DAYS });
  await expect(field).toBeFocused();
  await expect(field).toHaveAccessibleDescription(/Must be between 7 and 3650 days\./);
});

test('the page is used by keyboard alone, and a reset returns the default', async ({ page }) => {
  await page.goto(DAYS_PAGE);
  const form = page.getByRole('form', { name: 'System' });

  await form.getByRole('spinbutton', { name: DAYS }).focus();
  await page.keyboard.press('ControlOrMeta+a');
  await page.keyboard.type('7');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();

  const reset = form.locator(DAYS_ROW).getByRole('button', { name: RESET_DAYS });
  await reset.focus();
  await page.keyboard.press('Enter');
  await expect(form.getByRole('spinbutton', { name: DAYS })).toHaveValue('90');
  await page.getByRole('button', { name: 'Save' }).focus();
  await page.keyboard.press('Enter');

  await expect(form.locator(DAYS_ROW).getByRole('button', { name: RESET_DAYS })).toHaveCount(0);
});

test('on Recording the rows keep a 40 px rhythm, controls sit on their labels, and the bar is in view', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto('./#/settings/recording');
  const form = page.getByRole('form', { name: 'Recording' });
  await expect(form.getByRole('spinbutton', { name: 'Pre-roll' })).toBeVisible();

  const rows = await form.locator('[data-setting-path]').evaluateAll((elements) =>
    elements
      // A row with a visible note under its control (Motion's help) grows by the note.
      .filter((element) => element.querySelector('[id$="-note"]:not(.sr-only)') === null)
      .map((element) => element.getBoundingClientRect().height),
  );
  expect(rows.length).toBeGreaterThan(4);
  for (const height of rows) expect(height).toBeLessThanOrEqual(40);

  // A switch is centred on its label's line.
  const audio = await form.getByRole('switch', { name: 'Record audio' }).boundingBox();
  const label = await form.getByText('Record audio', { exact: true }).first().boundingBox();
  expect(audio && label).toBeTruthy();
  if (audio && label) {
    expect(Math.abs(audio.y + audio.height / 2 - (label.y + label.height / 2))).toBeLessThanOrEqual(
      2,
    );
  }

  await form.getByRole('spinbutton', { name: 'Pre-roll' }).fill('8');
  const save = await page.getByRole('button', { name: 'Save' }).boundingBox();
  expect(save && save.y + save.height <= 900).toBe(true);
});

test('the menu is reached by keyboard and an info tip opens on focus and can be hovered', async ({
  page,
}) => {
  await page.goto('./#/settings/general');
  const menu = page.getByRole('navigation', { name: 'Settings' });
  await menu.getByRole('link', { name: 'Recording' }).focus();
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(/#\/settings\/recording$/);

  const form = page.getByRole('form', { name: 'Recording' });
  const button = form.getByRole('button', { name: 'More about Pre-roll' });
  const tip = page.getByRole('tooltip', { name: /Kept before an event starts/ });
  await button.focus();
  await expect(tip).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(tip).toBeHidden();

  // The pointer moves from the (i) onto the tip: the tip stays.
  await button.blur();
  await button.hover();
  await expect(tip).toBeVisible();
  const box = await tip.boundingBox();
  if (box) await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2, { steps: 5 });
  await page.waitForTimeout(400);
  await expect(tip).toBeVisible();
});

test('leaving the settings with unsaved changes asks first', async ({ page }) => {
  await page.goto(DAYS_PAGE);
  await page
    .getByRole('form', { name: 'System' })
    .getByRole('spinbutton', { name: DAYS })
    .fill('21');

  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Live' }).click();

  const dialog = page.getByRole('dialog', { name: 'Discard unsaved changes?' });
  await expect(dialog).toBeVisible();
  await expect(page).toHaveURL(/#\/settings\/system$/);
  await dialog.getByRole('button', { name: 'Discard changes' }).click();
  await expect(page).toHaveURL(/#\/live$/);
});

test('a camera gets its own talk volume in the docked panel, beside the table, and the focus returns to its row', async ({
  page,
}) => {
  // The camera's panel (560 px) docks from 1506 px, where the page keeps 600 px beside it.
  await page.setViewportSize({ width: 1600, height: 900 });
  await page.goto('./#/settings/cameras');
  const table = page.getByRole('table', { name: 'Cameras' });
  const row = table.getByRole('button', { name: 'Yard' });
  await row.click();

  const panel = page.getByRole('complementary', { name: 'Yard' });
  await expect(panel).toBeVisible();
  // Docked: the table is beside the panel, not under it, and stays usable.
  const tableBox = await table.boundingBox();
  const panelBox = await panel.boundingBox();
  expect(tableBox && panelBox && tableBox.x + tableBox.width <= panelBox.x).toBe(true);
  expect(await table.evaluate((element) => element.closest('[inert]') === null)).toBe(true);

  await panel.getByRole('tab', { name: 'Settings' }).click();
  const form = panel.getByRole('form', { name: 'Yard settings' });
  await expect(form.getByRole('spinbutton', { name: VOLUME })).toHaveAccessibleDescription(
    /Follows the global setting: 100 %\./,
  );
  await form.getByRole('spinbutton', { name: VOLUME }).fill('9');
  await panel.getByRole('button', { name: 'Save' }).click();
  await expect(panel.getByRole('button', { name: 'Save' })).toBeDisabled();
  await expect(form.getByText(/Set for this camera/)).toBeVisible();
  // The save bar's status; a row's save-failure announcer is another, empty, status in the panel.
  const status = panel.getByRole('status').filter({ hasText: /^Saved for this camera at / });
  await expect(status).toHaveCount(1);

  await form.getByRole('spinbutton', { name: VOLUME }).focus();
  await page.keyboard.press('Escape');
  await expect(panel).toBeHidden();
  await expect(row).toBeFocused();
  await expect(page).toHaveURL(/#\/settings\/cameras$/);
});

for (const width of [768, 1024]) {
  test(`at ${String(width)} px a camera opens over the page, which keeps its column and does not scroll sideways`, async ({
    page,
  }) => {
    // Docked beside the menu and the page, the panel left the content 22 px wide at 768 px: one
    // letter a line (2026-11-15). Below 1506 px the camera's panel is modal: it docks only where
    // the page keeps 600 px beside it (`SETTINGS_CAMERA_DOCK_MIN_PX`).
    await page.setViewportSize({ width, height: 900 });
    await page.goto('./#/settings/cameras');
    const content = page.locator('[data-scope="global"]');
    await expect(content).toBeVisible();
    const before = await content.boundingBox();
    await page
      .getByRole('table', { name: 'Cameras' })
      .getByRole('button', { name: 'Yard' })
      .click();

    await expect(page.getByRole('dialog', { name: 'Yard' })).toBeVisible();
    await expect(page.getByRole('complementary', { name: 'Yard' })).toHaveCount(0);
    const after = await content.boundingBox();
    expect(after?.width).toBe(before?.width);
    await expectNoSidewaysScroll(page);
  });
}

test('at phone width the menu is a page of its own, a field sits right of its label, and nothing scrolls sideways', async ({
  page,
}) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await page.goto('./#/settings');
  const menu = page.getByRole('navigation', { name: 'Settings' });
  await expect(menu).toBeVisible();
  await expect(page.getByRole('form', { name: 'General' })).toBeHidden();

  await menu.getByRole('link', { name: 'System', exact: true }).click();
  await expect(menu).toBeHidden();
  const days = page.getByRole('spinbutton', { name: DAYS });
  const label = page.getByText(DAYS, { exact: true });
  const fieldBox = await days.boundingBox();
  const labelBox = await label.boundingBox();
  // Label left, control right: a number field fits beside its label at 375 px.
  expect(fieldBox && labelBox && fieldBox.x >= labelBox.x + labelBox.width).toBe(true);
  expect(
    fieldBox &&
      labelBox &&
      fieldBox.y < labelBox.y + labelBox.height &&
      labelBox.y < fieldBox.y + fieldBox.height,
  ).toBe(true);
  await expectNoSidewaysScroll(page);

  await page.goto('./#/settings/general');
  await expect(page.getByRole('form', { name: 'General' })).toBeVisible();
  await expectNoSidewaysScroll(page);

  await page.getByRole('link', { name: 'All settings' }).click();
  await expect(menu).toBeVisible();
});

test('at phone width a camera is opened from its row, in a panel over the page', async ({
  page,
}) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await page.goto('./#/settings/cameras');
  const cards = page.getByRole('list', { name: 'Cameras' });
  const name = cards.getByRole('button', { name: 'Yard' });
  const box = await name.boundingBox();
  expect(box && box.width >= 40).toBe(true);
  await name.click();

  const panel = page.getByRole('dialog', { name: 'Yard' });
  await expect(panel).toBeVisible();
  await expect(page).toHaveURL(/#\/settings\/cameras\/yard$/);
  await page.keyboard.press('Escape');
  await expect(panel).toBeHidden();
});

test('the theme menu in the top bar turns the page dark, and the choice is remembered', async ({
  page,
}) => {
  await page.goto('./#/preferences');
  const background = () => page.evaluate(() => getComputedStyle(document.body).backgroundColor);
  const light = await background();

  await page.getByRole('button', { name: 'Theme: System' }).click();
  await page.getByRole('menuitemradio', { name: 'Dark' }).click();
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  expect(await background()).not.toBe(light);
  const dark = page.getByRole('radiogroup', { name: 'Theme' }).getByRole('radio', { name: 'Dark' });
  await expect(dark).toBeChecked();
  // Kept with the account, and as this person's copy in this browser for the first paint. (The
  // mocked account starts afresh on a reload, so the copy is what is looked at.)
  await expect
    .poll(() => page.evaluate(() => window.localStorage.getItem('bullseye.theme.user.you')))
    .toBe('dark');
  expect(await page.evaluate(() => window.localStorage.getItem('bullseye.theme.last'))).toBe('you');
});

test('at phone width the network page shows the facts, saves the public address and runs the check without scrolling sideways', async ({
  page,
}) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await page.goto('./#/settings/network');
  const form = page.getByRole('form', { name: 'Network' });
  await expect(form.getByRole('table', { name: 'Network interfaces' })).toContainText('eth0');
  await expectNoSidewaysScroll(page);

  await form.getByRole('textbox', { name: 'Public address' }).fill('https://nvr.example.com');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();

  const check = page.getByRole('button', { name: 'Check connections' });
  const box = await check.boundingBox();
  expect(box && box.height >= 44).toBe(true);
  await check.click();
  const results = page.getByRole('list', { name: 'Connection results' });
  await expect(results).toContainText('Push service: Apple');
  await expect(results).toContainText('Not reachable');
  await expectNoSidewaysScroll(page);
});
