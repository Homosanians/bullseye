import type { Locator } from '@playwright/test';
import { expect, test } from './fixtures';
import { hitArea } from './hitArea';
import { expectNoSidewaysScroll } from './layout';

/*
 * The logs screen on a phone (project `mobile`): a list that reads well, targets of 44 px at
 * least, no sideways scroll, and the filters in a sheet.
 */

// The narrowest phone the app supports.
test.use({ viewport: { width: 375, height: 812 } });

async function expectTouchTarget(locator: Locator, what: string) {
  const box = await locator.boundingBox();
  expect(box?.height, `${what} is too short`).toBeGreaterThanOrEqual(44);
  expect(box?.width, `${what} is too narrow`).toBeGreaterThanOrEqual(44);
}

test('the sheet, "Select all actions" and "Load more" are 44 px targets', async ({ page }) => {
  await page.goto('./?logPage=3#/logs');
  const list = page.getByRole('list', { name: 'Events' });
  await expect(list).toBeVisible();
  const more = page.getByRole('button', { name: 'Load more' });
  await more.scrollIntoViewIfNeeded();
  await expectTouchTarget(more, 'Load more');
  const before = await list.getByRole('listitem').count();
  await more.click();
  await expect.poll(async () => list.getByRole('listitem').count()).toBeGreaterThan(before);

  await page.getByRole('button', { name: /^Filters/ }).click();
  const sheet = page.getByRole('dialog', { name: 'Filters' });
  for (const box of await sheet.getByRole('checkbox').all()) {
    await expectTouchTarget(box.locator('xpath=ancestor::label'), 'a filter checkbox');
  }
  await sheet.getByRole('button', { name: 'Show', exact: false }).click();

  await page.goto('./#/logs/audit');
  await page.getByRole('button', { name: /^Filters/ }).click();
  await expectTouchTarget(
    page
      .getByRole('dialog', { name: 'Filters' })
      .getByRole('button', { name: 'Select all actions' }),
    'Select all actions',
  );
  await expectTouchTarget(
    page.getByRole('dialog', { name: 'Filters' }).getByRole('combobox', { name: 'Who' }),
    'The Who filter',
  );
  await expectNoSidewaysScroll(page, '#/logs/audit sheet');
});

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
    // A tab's pill is drawn inside its target, the track's whole height.
    const reach = await hitArea(control);
    expect(reach.height).toBeGreaterThanOrEqual(44);
    expect(reach.width).toBeGreaterThanOrEqual(44);
  }
  // The newest event is first and shows its words, severity and time.
  const first = list.getByRole('listitem').first();
  await expect(first).toContainText('Motion');
  await expect(first.getByRole('img', { name: /Severity/ })).toBeVisible();
  // The box's clock format (12 or 24 hours) decides the shape; near midnight the row may be yesterday's.
  await expect(first).toContainText(/(Today|Yesterday) at \d{1,2}:\d\d:\d\d( [AP]M)?/);
});

test('the filters open in a sheet and narrow the list', async ({ page }) => {
  await page.goto('./#/logs');
  const list = page.getByRole('list', { name: 'Events' });
  await expect(list).toBeVisible();
  const all = await list.getByRole('listitem').count();
  expect(all).toBeGreaterThan(1);

  await page.getByRole('button', { name: /^Filters/ }).click();
  const sheet = page.getByRole('dialog', { name: 'Filters' });
  // Every type starts ticked: clear the groups, then tick the one kind.
  for (const name of [/^Camera \(/, /^Camera status \(/, /^Server \(/]) {
    await sheet.getByRole('checkbox', { name }).uncheck();
  }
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
