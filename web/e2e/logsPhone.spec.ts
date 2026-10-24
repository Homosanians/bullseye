import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * The logs screen on a phone (project `mobile`): a list that reads well, targets of 44 px at
 * least, no sideways scroll, and the filters in a sheet.
 */

test('the logs read as a list and every control is a 44 px target', async ({ page }) => {
  await page.goto('./#/logs');
  const list = page.getByRole('list', { name: 'Events' });
  await expect(list).toBeVisible();
  await expect(page.getByRole('table')).toHaveCount(0);
  await expectNoSidewaysScroll(page, '#/logs');

  for (const control of [
    page.getByRole('tab', { name: 'Events' }),
    page.getByRole('tab', { name: 'Audit' }),
    page.getByRole('button', { name: /^Filters/ }),
    page.getByRole('searchbox', { name: 'Search the log' }),
  ]) {
    const box = await control.boundingBox();
    expect(box?.height).toBeGreaterThanOrEqual(44);
    expect(box?.width).toBeGreaterThanOrEqual(44);
  }
  // The newest event is first and shows its words, severity and time.
  const first = list.getByRole('listitem').first();
  await expect(first).toContainText('Motion');
  await expect(first.getByRole('img', { name: /Severity/ })).toBeVisible();
  await expect(first).toContainText(/Today at \d\d:\d\d:\d\d/);
});

test('the filters open in a sheet and narrow the list', async ({ page }) => {
  await page.goto('./#/logs');
  const list = page.getByRole('list', { name: 'Events' });
  await expect(list).toBeVisible();
  const all = await list.getByRole('listitem').count();
  expect(all).toBeGreaterThan(1);

  await page.getByRole('button', { name: /^Filters/ }).click();
  const sheet = page.getByRole('dialog', { name: 'Filters' });
  await sheet.getByRole('checkbox', { name: /^Tamper \(/ }).check();
  await sheet.getByRole('button', { name: /^Show 1 row/ }).click();
  await expect(list.getByRole('listitem')).toHaveCount(1);
  await expectNoSidewaysScroll(page, '#/logs filtered');
});

test('the audit tab is a list too', async ({ page }) => {
  await page.goto('./#/logs/audit');
  const list = page.getByRole('list', { name: 'Audit log' });
  await expect(list).toBeVisible();
  await expect(list.getByRole('listitem').first()).toContainText('Ann');
  await expectNoSidewaysScroll(page, '#/logs/audit');
});
