import type { Page } from '@playwright/test';
import { fontsReady, settledBox } from './boxes';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll, openMoreControls } from './layout';

/*
 * Camera events on the mocked box (Task 39): the marks on the one-camera view's scroller with
 * their legend and filter, the Events tab of the Logs screen with its source and kind filters in
 * the address, the two camera-event groups of the notification matrix, and the camera panel's
 * line on how events arrive. The mock's Gate has a person, a tamper, a vehicle and motion.
 */

/** Says an audio alarm of Gate, thirty minutes ago, over the mocked events socket. */
async function sayAudioAlarm(page: Page) {
  await page.evaluate(() => {
    (window as unknown as { __emitBoxEvent: (event: unknown) => void }).__emitBoxEvent({
      id: 'e2e-audio',
      source: 'onvif_profile_t',
      kind: 'audio_alarm',
      cameraId: 'gate',
      severity: 'warning',
      start: new Date(Date.now() - 30 * 60_000).toISOString(),
      end: null,
      message: 'Gate: audio alarm',
    });
  });
}

test('the scroller of Gate shows a person and a tamper mark, and the legend hides a kind', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  const person = page.getByRole('button', { name: /^Person, Camera,/ });
  const tamper = page.getByRole('button', { name: /^Tamper, Camera,/ });
  await expect(person).toBeVisible();
  await expect(tamper).toBeVisible();
  await fontsReady(page);

  // The source reads without colour: filled for the camera's analytics, outlined for its alarms.
  await expect(person.locator('[data-kind-icon]')).toHaveAttribute('data-fill', 'filled');
  await expect(tamper.locator('[data-kind-icon]')).toHaveAttribute('data-fill', 'outlined');

  // A mark says what it is; an event with no end is happening now.
  await tamper.click();
  const dialog = page.getByRole('dialog', { name: 'Camera event' });
  await expect(dialog.getByText('Ongoing')).toBeVisible();
  await expect(dialog.getByText('Tamper')).toBeVisible();
  await dialog.getByRole('button', { name: 'Play from here' }).click();
  await expect(dialog).toHaveCount(0);

  // The legend's Camera group, saying how its two sources are drawn; hide Person and its
  // mark goes, the alarms stay.
  await page.getByRole('button', { name: 'Event marks' }).click();
  const legend = page
    .getByRole('dialog', { name: 'Event marks' })
    .getByRole('group', { name: 'Camera' });
  await expect(legend.getByText('Filled: analytics')).toBeVisible();
  await legend.getByRole('checkbox', { name: 'Person', exact: true }).uncheck();
  await expect(page.getByRole('button', { name: /^Person, Camera,/ })).toHaveCount(0);
  await expect(page.getByRole('button', { name: /^Tamper, Camera,/ })).toBeVisible();
  // The button says that something is hidden, in a number.
  await expect(page.getByRole('button', { name: 'Event marks, 1 hidden' })).toBeVisible();
  await legend.getByRole('checkbox', { name: 'Person', exact: true }).check();
  await expect(page.getByRole('button', { name: /^Person, Camera,/ })).toBeVisible();
});

test('Play from here plays each event from the box lead-in, three seconds before it, wherever its popover opens', async ({
  page,
}) => {
  // A press on the popover's button reached the scale behind it through the portal, and played
  // the time under the button: a quarter of an hour early for a popover below its mark.
  const atOf = () => Number(new URL(page.url()).hash.split('at=')[1]);
  for (const name of [/^Motion, Camera,/, /^Person, Camera,/, /^Tamper,/]) {
    await page.goto('./#/live/gate');
    const mark = page.getByRole('button', { name });
    await mark.click();
    const dialog = page.getByRole('dialog', { name: 'Camera event' });
    const start = Date.parse((await dialog.locator('time').getAttribute('datetime')) ?? '');
    await dialog.getByRole('button', { name: 'Play from here' }).click();
    await expect(dialog).toHaveCount(0);
    await expect.poll(atOf).toBe(start - 3_000);
  }
});

test('an event said over the events socket adds a mark without a reload', async ({ page }) => {
  await page.goto('./#/live/gate');
  await expect(page.getByRole('button', { name: /^Person, Camera,/ })).toBeVisible();
  await expect(page.getByRole('button', { name: /^Audio alarm,/ })).toHaveCount(0);
  await sayAudioAlarm(page);
  await expect(page.getByRole('button', { name: /^Audio alarm, Camera,/ })).toBeVisible();
});

test('the marks keep their 44 px targets and the page does not scroll sideways at 360 px', async ({
  page,
}) => {
  await page.setViewportSize({ width: 360, height: 780 });
  await page.goto('./#/live/gate');
  // On a phone held upright the scale stands in the rest of the height (9ed3b11f): at its first
  // zoom the mock's three marks are apart, each its own 44 px target.
  const marks = page.getByTestId('event-mark');
  await expect(marks).toHaveCount(3);
  await fontsReady(page);
  const targets = async () => {
    for (const one of await marks.all()) {
      const box = await settledBox(one);
      expect(box.width).toBeGreaterThanOrEqual(43.5);
      expect(box.height).toBeGreaterThanOrEqual(43.5);
    }
  };
  await targets();
  await expectNoSidewaysScroll(page, '#/live/gate');

  // Zoomed out to the coarsest level, the marks crowd and fold into one with a count, which keeps
  // its 44 px target.
  const time = page.getByRole('region', { name: 'Time' });
  await time.getByRole('button', { name: 'Zoom', exact: true }).click();
  await time.getByRole('slider', { name: 'Zoom level' }).focus();
  await page.keyboard.press('Home');
  // (A day on the scale also brings in older events of the mock, folded on their own.)
  await expect(
    page.getByRole('button', { name: /^\d+ events: Motion, Person, Tamper/ }),
  ).toBeVisible();
  await targets();
  await expectNoSidewaysScroll(page, '#/live/gate, zoomed out');

  // The legend is a sheet on the phone, inside the screen; its button is in the bar's "More
  // controls" (9ed3b11f).
  await openMoreControls(page.getByRole('toolbar', { name: 'Controls of Gate' }));
  await page.getByRole('button', { name: 'Event marks' }).click();
  const sheet = page.getByRole('dialog', { name: 'Event marks' });
  await expect(sheet).toBeVisible();
  const sheetBox = await settledBox(sheet);
  expect(sheetBox.x).toBeGreaterThanOrEqual(0);
  expect(sheetBox.x + sheetBox.width).toBeLessThanOrEqual(360.5);
});

test('the Events tab filters by group and kind, in the address', async ({ page }) => {
  await page.goto('./#/logs');
  const table = page.getByRole('table', { name: 'Events' });
  await expect(table).toBeVisible();
  await expect(table.getByRole('columnheader')).toHaveText([
    'Type',
    'Source',
    'Kind',
    'Description',
    'Severity',
    'Date and time',
  ]);
  const all = await table.locator('tbody tr').count();

  // The Event type tree of Search: the camera's status reports are a group of their own. Ticked is
  // shown, so with no filter every group is ticked, and the others are cleared to keep status alone.
  const tree = page.getByRole('group', { name: 'Event type' });
  const status = tree.getByRole('checkbox', { name: /^Camera status \(/ });
  await expect(status).toBeChecked();
  for (const other of await tree.getByRole('checkbox', { name: /^(Camera|Server) \(/ }).all()) {
    await other.uncheck();
  }
  await expect(page).toHaveURL(/#\/logs\?group=camera-status$/);
  await expect(table.locator('tbody tr')).toHaveCount(4);
  for (const row of await table.locator('tbody tr').all()) {
    await expect(row.getByRole('cell', { name: 'Camera status', exact: true })).toBeVisible();
  }

  // Cleared, then one kind of it.
  await status.uncheck();
  await expect(table.getByText(/^No event type chosen/)).toBeVisible();
  // A group that is ticked opens, so with no filter Camera status is already open here.
  const restart = tree.getByRole('checkbox', { name: /^Restart \(/ });
  await expect(restart).toBeVisible();
  await restart.check();
  await expect(table.locator('tbody tr')).toHaveCount(1);
  await expect(page).toHaveURL(
    /#\/logs\?kind=onvif_profile_t\.vendor\.Monitoring%2FOperatingTime%2FLastReboot$/,
  );

  await page.getByRole('button', { name: 'Clear filters' }).click();
  await expect(table.locator('tbody tr')).toHaveCount(all);
});

test('plain motion is off in the matrix until it is turned on, under Camera alarms', async ({
  page,
}) => {
  await page.goto('./#/settings/notifications');
  await expect(page.getByRole('heading', { name: 'Camera alarms', exact: true })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Server', exact: true })).toBeVisible();
  // Motion is not an alert by default, and its row says so; its buttons carry that note.
  const motion = page.getByRole('button', { name: 'E-mail for Motion' });
  await expect(motion).toHaveAccessibleDescription(/^Not an alert/);
  await expect(motion).toHaveAttribute('aria-pressed', 'false');
  // No mail server yet: the envelope is greyed, so one is set up, and the matrix is opened again.
  await expect(motion).toBeDisabled();
  await page.getByRole('textbox', { name: 'Mail host' }).fill('mail.example.net');
  await page.getByRole('textbox', { name: 'User name' }).fill('box');
  await page.getByLabel('Password', { exact: true }).fill('made-up-password-1');
  await page.getByRole('textbox', { name: 'Mail from address' }).fill('box@example.net');
  await page.getByRole('button', { name: 'Save' }).last().click();
  await expect(page.getByText('Password is set')).toBeVisible();

  await page.goto('./#/settings/time');
  await page.goto('./#/settings/notifications');
  const again = page.getByRole('button', { name: 'E-mail for Motion' });
  await expect(again).toBeEnabled();
  await again.click();
  await expect(again).toHaveAttribute('aria-pressed', 'true');
  await page.getByRole('button', { name: 'Save' }).first().click();
  await expect(page.getByRole('button', { name: 'Saved' })).toBeVisible();
});

test('the camera panel says how events reach the box', async ({ page }) => {
  await page.goto('./#/devices/gate');
  await expect(
    page.getByRole('region', { name: 'Events' }).getByText('Receiving by PullPoint'),
  ).toBeVisible();
  await page.goto('./#/devices/yard');
  await expect(
    page.getByRole('region', { name: 'Events' }).getByText('Receiving by notification'),
  ).toBeVisible();
  await page.goto('./#/devices/hall');
  await expect(
    page.getByRole('region', { name: 'Events' }).getByText('This camera sends no events'),
  ).toBeVisible();
});
