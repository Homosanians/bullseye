import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';
import { fontsReady, settledBox } from './boxes';

/*
 * The logs screen with the mocked box, at desktop width: the table, the filter column, the
 * audit tab, and an event arriving over the (mocked) events socket.
 */

test('the events table lists the log and a filter narrows it', async ({ page }) => {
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
  await expect(page.getByRole('region', { name: 'Log filters' })).toBeVisible();
  await expect(table.locator('tbody tr').first()).toContainText('Motion');
  await expect(table.getByText('Ongoing').first()).toBeVisible();
  await expectNoSidewaysScroll(page, '#/logs');

  const rows = await table.locator('tbody tr').count();
  // Every type starts ticked: clear the groups, then tick the one kind.
  for (const name of [/^Camera \(/, /^Camera status \(/, /^Server \(/]) {
    await page.getByRole('checkbox', { name }).uncheck();
  }
  await page.getByRole('checkbox', { name: /^Tamper \(/ }).check();
  await expect(table.locator('tbody tr')).toHaveCount(1);
  await page.getByRole('button', { name: 'Clear filters' }).click();
  await expect(table.locator('tbody tr')).toHaveCount(rows);
});

test('every event type is ticked with no filter, cleared they show nothing, and an older link still filters', async ({
  page,
}) => {
  await page.goto('./#/logs');
  const table = page.getByRole('table', { name: 'Events' });
  await expect(table).toBeVisible();
  const rows = await table.locator('tbody tr').count();
  const tree = page.getByRole('region', { name: 'Log filters' }).getByRole('group', {
    name: 'Event type',
  });
  const camera = tree.getByRole('checkbox', { name: /^Camera \(/ });
  const status = tree.getByRole('checkbox', { name: /^Camera status \(/ });
  const server = tree.getByRole('checkbox', { name: /^Server \(/ });
  await expect(page.getByText('All event types')).toHaveCount(0);
  for (const box of [camera, status, server]) await expect(box).toBeChecked();

  // Some: one group cleared leaves the others.
  await server.uncheck();
  await expect(page).toHaveURL(/#\/logs\?group=camera&group=camera-status$/);
  // None: all cleared is an empty group= and an empty state.
  await camera.uncheck();
  await status.uncheck();
  await expect(page).toHaveURL(/#\/logs\?group=$/);
  await expect(page.getByText(/^No event type chosen/)).toBeVisible();
  // All again is the clean address.
  for (const box of [camera, status, server]) await box.check();
  await expect(page).toHaveURL(/#\/logs$/);
  await expect(table.locator('tbody tr')).toHaveCount(rows);

  await page.goto('./#/logs?group=camera-status');
  await page.reload();
  await expect(status).toBeChecked();
  await expect(server).not.toBeChecked();
});

test('every camera is ticked with no filter, cleared they show nothing, and an older camera link still filters', async ({
  page,
}) => {
  await page.goto('./#/logs');
  const table = page.getByRole('table', { name: 'Events' });
  await expect(table).toBeVisible();
  const rows = await table.locator('tbody tr').count();
  const tree = page.getByRole('region', { name: 'Log filters' }).getByRole('group', {
    name: 'Cameras',
  });
  const all = tree.getByRole('checkbox', { name: /^All cameras \(\d+\)$/ });
  await expect(all).toBeChecked();
  await expect(page.locator('p', { hasText: /^All cameras$/ })).toHaveCount(0);
  await all.uncheck();
  await expect(page).toHaveURL(/#\/logs\?camera=$/);
  await expect(page.getByText(/^No camera chosen/)).toBeVisible();
  await all.check();
  await expect(page).toHaveURL(/#\/logs$/);
  await expect(table.locator('tbody tr')).toHaveCount(rows);

  await page.goto('./#/logs?camera=gate');
  await page.reload();
  await expect(tree.getByRole('checkbox', { name: /^Gate \(/ })).toBeChecked();
  await expect(tree.getByRole('checkbox', { name: /^Yard \(/ })).not.toBeChecked();
  expect(await all.evaluate((box) => (box as HTMLInputElement).indeterminate)).toBe(true);
});

test('the audit tab lists who did what', async ({ page }) => {
  await page.goto('./#/logs');
  await page.getByRole('tab', { name: 'Audit' }).click();
  const table = page.getByRole('table', { name: 'Audit log' });
  await expect(table).toBeVisible();
  await expect(page).toHaveURL(/#\/logs\/audit$/);
  await expect(table.locator('tbody tr').first()).toContainText('Ann');
  await page.getByRole('button', { name: 'Select all actions' }).click();
  await expect(page.getByRole('button', { name: 'Clear actions' })).toBeVisible();
  await page.getByRole('button', { name: 'Clear actions' }).click();

  // The User filter lists one user's actions, by id in the address.
  await page.getByRole('combobox', { name: 'User' }).click();
  await page.getByRole('option', { name: 'Ben' }).click();
  await expect(page).toHaveURL(/#\/logs\/audit\?user=ben$/);
  await expect(table.locator('tbody tr').first()).toContainText('Ben');
  await expect(table.locator('tbody tr', { hasText: 'Ann' })).toHaveCount(0);
});

test('an event that arrives over the socket is put at the top', async ({ page }) => {
  await page.goto('./#/logs');
  const table = page.getByRole('table', { name: 'Events' });
  await expect(table).toBeVisible();
  await fontsReady(page);
  const firstBefore = await settledBox(table.locator('tbody tr').first());

  await page.evaluate(() => {
    (window as unknown as { __emitBoxEvent: (event: unknown) => void }).__emitBoxEvent({
      id: 'live-1',
      source: 'system',
      kind: 'storage_problem',
      cameraId: null,
      severity: 'warning',
      start: new Date().toISOString(),
      end: null,
      message: 'The disk is almost full.',
    });
  });
  await expect(table.locator('tbody tr').first()).toContainText('The disk is almost full.');
  const moved = await settledBox(table.locator('tbody tr').nth(1));
  // The old first row moved down by one row, and the table kept its width.
  expect(moved.y).toBeGreaterThan(firstBefore.y);
  expect(Math.abs(moved.width - firstBefore.width)).toBeLessThanOrEqual(1);
});
