import type { Locator, Page } from '@playwright/test';
import { columnTexts, expect, openDevices, test } from './fixtures';

const NAME = 2;
const ADDRESS = 5;

// The name cell also holds the alert badge of a camera health names: its text is the first line.
async function names(table: Locator): Promise<string[]> {
  return (await columnTexts(table, NAME)).map((text) => text.split(/\s*\n\s*/)[0] ?? text);
}

async function noSidewaysScroll(page: Page) {
  const { scrollWidth, clientWidth } = await page.evaluate(() => {
    const main = document.querySelector('main');
    return { scrollWidth: main?.scrollWidth ?? 0, clientWidth: main?.clientWidth ?? 0 };
  });
  expect(scrollWidth, 'main scrolls sideways').toBeLessThanOrEqual(clientWidth);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
    page.viewportSize()?.width ?? 0,
  );
}

test('the device table renders every column and device', async ({ page }) => {
  const table = await openDevices(page);

  await expect(table.getByRole('columnheader')).toHaveText([
    'State',
    'Type',
    'Name',
    'Status',
    'Model',
    'Address',
    'Last event',
    'Recording mode',
    'Resolution',
  ]);
  // The short header keeps its full words for a screen reader.
  await expect(table.getByRole('columnheader', { name: 'Recording resolution' })).toHaveText(
    'Resolution',
  );
  await expect(table.locator('tbody tr')).toHaveCount(10);

  const gate = table.getByRole('row', { name: /Gate/ });
  await expect(gate.getByRole('cell')).toHaveText([
    '',
    'Camera',
    'Gate',
    'Online',
    'Bullet 4K',
    '192.0.2.21',
    '–',
    'Always',
    '8MP',
  ]);
  // The type icon and the status dot are drawn, not only named.
  await expect(gate.locator('td').nth(1).locator('svg')).toBeVisible();
  await expect(gate.locator('[data-tone="success"]')).toBeVisible();
  const workshop = table.getByRole('row', { name: /Workshop/ });
  await expect(workshop.locator('[data-tone]')).toHaveAttribute('data-tone', 'neutral');
  // The demo's camera that needs its login is marked in its status cell, in words as well.
  await expect(workshop.getByRole('cell').nth(3)).toHaveText('Unreachable, needs its login');
  await expect(
    table
      .getByRole('row', { name: /Cellar/ })
      .getByRole('cell')
      .nth(7),
  ).toHaveText('Never');
});

test('sorting by a header orders the rows and flips on the second click', async ({ page }) => {
  const table = await openDevices(page);
  const nameHeader = table.getByRole('columnheader', { name: 'Name' });
  // Without a chosen column the list is by name, A to Z, and only Name shows its arrow.
  await expect(nameHeader).toHaveAttribute('aria-sort', 'ascending');
  await expect(nameHeader.locator('svg')).toBeVisible();
  await expect(table.getByRole('columnheader', { name: 'Model' }).locator('svg')).toBeHidden();
  expect(await names(table)).toEqual([
    'Cellar',
    'Dune',
    'Gantry',
    'Gate',
    'Hall',
    'Orchard',
    'Porch',
    'Stairs',
    'Workshop',
    'Yard',
  ]);

  // The arrow of another column shows under the pointer.
  await table.getByRole('columnheader', { name: 'Model' }).hover();
  await expect(table.getByRole('columnheader', { name: 'Model' }).locator('svg')).toBeVisible();

  await nameHeader.getByRole('button').click();
  await expect(nameHeader).toHaveAttribute('aria-sort', 'descending');
  expect((await names(table)).slice(0, 3)).toEqual(['Yard', 'Workshop', 'Stairs']);

  // Another column takes over, from the keyboard this time.
  await table.getByRole('columnheader', { name: 'Address' }).getByRole('button').focus();
  await page.keyboard.press('Enter');
  await page.keyboard.press('Enter');
  await expect(table.getByRole('columnheader', { name: 'Address' })).toHaveAttribute(
    'aria-sort',
    'descending',
  );
  await expect(nameHeader).toHaveAttribute('aria-sort', 'none');
  expect((await columnTexts(table, ADDRESS)).slice(0, 2)).toEqual(['192.0.2.30', '192.0.2.29']);
});

test('sorting by recording mode puts the devices that never record last, and flips', async ({
  page,
}) => {
  const table = await openDevices(page);
  const header = table.getByRole('columnheader', { name: 'Recording mode' }).getByRole('button');

  await header.click();
  expect((await names(table)).slice(-2).sort()).toEqual(['Cellar', 'Stairs']);

  await header.click();
  expect((await names(table)).slice(0, 2).sort()).toEqual(['Cellar', 'Stairs']);
});

test('searching filters by name, model and address', async ({ page }) => {
  const table = await openDevices(page);
  const search = page.getByRole('searchbox', { name: 'Search devices' });

  await search.fill('yard');
  expect(await names(table)).toEqual(['Yard']);

  await search.fill('TURRET');
  expect(await names(table)).toEqual(['Cellar', 'Hall']);

  await search.fill('2.30');
  expect(await names(table)).toEqual(['Orchard']);

  await search.fill('no such camera');
  await expect(table.getByText('No cameras match the filters.')).toBeVisible();

  await search.fill('');
  await expect(table.locator('tbody tr')).toHaveCount(10);
});

test('search and sort work together', async ({ page }) => {
  const table = await openDevices(page);

  await page.getByRole('searchbox', { name: 'Search devices' }).fill('bullet');
  await table.getByRole('columnheader', { name: 'Name' }).getByRole('button').click();

  expect(await names(table)).toEqual(['Orchard', 'Gate', 'Gantry', 'Dune']);
});

test('the filters, the sort and the open camera survive a reload', async ({ page }) => {
  // Wide enough for the camera's panel to dock with the filters open (from 1586 px).
  await page.setViewportSize({ width: 1600, height: 900 });
  const table = await openDevices(page);
  const filters = page.getByRole('region', { name: 'Device filters' });

  await filters.getByRole('checkbox', { name: /^Online/ }).check();
  await filters.getByRole('checkbox', { name: /^Bullet 4K/ }).check();
  await table.getByRole('columnheader', { name: 'Name' }).getByRole('button').click();
  await table.getByRole('button', { name: 'Gantry' }).click();
  await expect(page.getByRole('complementary', { name: 'Gantry' })).toBeVisible();
  // One key per value, encoded once: the address reads as what it filters.
  await expect(page).toHaveURL(
    /#\/devices\/gantry\?status=online&model=Bullet\+4K&sort=name&dir=desc$/,
  );

  await page.reload();

  await expect(page.getByRole('complementary', { name: 'Gantry' })).toBeVisible();
  await expect(filters.getByRole('checkbox', { name: /^Online/ })).toBeChecked();
  await expect(filters.getByRole('checkbox', { name: /^Bullet 4K/ })).toBeChecked();
  expect(await names(table)).toEqual(['Orchard', 'Gate', 'Gantry']);
});

test('a row opens the docked panel beside the table, by pointer and keyboard', async ({ page }) => {
  const table = await openDevices(page);
  const hall = table.getByRole('row', { name: /Hall/ });

  // The Model cell, not the name: the whole row is the target.
  await hall.getByRole('cell', { name: 'Turret 2K' }).click();
  const panel = page.getByRole('complementary', { name: 'Hall' });
  await expect(panel).toBeVisible();
  await expect(panel.getByRole('heading', { name: 'Hall' })).toBeFocused();
  await expect(hall.getByRole('button', { name: 'Hall' })).toHaveAttribute('aria-pressed', 'true');

  // The table narrows: it ends before the panel, and no column is squeezed to nothing.
  const tableBox = await table.boundingBox();
  const panelBox = await panel.boundingBox();
  if (!tableBox || !panelBox) throw new Error('the table or the panel is not rendered');
  expect(tableBox.x + tableBox.width).toBeLessThanOrEqual(panelBox.x);
  const nameCell = await hall.getByRole('cell').nth(2).boundingBox();
  expect(nameCell?.width ?? 0).toBeGreaterThanOrEqual(140);
  // Nor does the table scroll sideways in its own box: the docked columns fit at 1440.
  const wrap = await table.evaluate((element) => ({
    scroll: element.parentElement?.scrollWidth ?? 0,
    client: element.parentElement?.clientWidth ?? 0,
  }));
  expect(wrap.scroll).toBeLessThanOrEqual(wrap.client);

  // Escape returns the focus to the row; the arrows move along the rows; Enter opens another.
  await page.keyboard.press('Escape');
  await expect(panel).toHaveCount(0);
  await expect(hall.getByRole('button', { name: 'Hall' })).toBeFocused();
  await page.keyboard.press('ArrowDown');
  await expect(table.getByRole('button', { name: 'Orchard' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('complementary', { name: 'Orchard' })).toBeVisible();

  // Another row swaps the panel's camera while it stays open.
  await table.getByRole('button', { name: 'Yard' }).click();
  await expect(page.getByRole('complementary', { name: 'Yard' })).toBeVisible();
  await expect(page.getByRole('complementary')).toHaveCount(1);

  // The open camera's row again closes it.
  await table.getByRole('button', { name: 'Yard' }).click();
  await expect(page.getByRole('complementary')).toHaveCount(0);
});

test('unsaved camera settings ask before another camera takes the panel', async ({ page }) => {
  const table = await openDevices(page);
  await table.getByRole('button', { name: 'Gate' }).click();
  const panel = page.getByRole('complementary', { name: 'Gate' });
  await panel.getByRole('tab', { name: 'Settings' }).click();
  // A number the camera overrides: its talk volume.
  const days = panel.getByRole('spinbutton', { name: 'Talk volume' });
  await days.fill('12');
  await expect(panel.getByRole('button', { name: 'Save' })).toHaveAccessibleDescription(
    '1 unsaved change',
  );

  await table.getByRole('button', { name: 'Yard' }).click();
  const ask = page.getByRole('dialog', { name: 'Discard changes to Gate?' });
  await expect(ask).toBeVisible();
  await ask.getByRole('button', { name: 'Cancel' }).click();
  await expect(days).toHaveValue('12');

  await panel.getByRole('button', { name: 'Save' }).click();
  await expect(panel.getByRole('button', { name: 'Save' })).toBeDisabled();
  await table.getByRole('button', { name: 'Yard' }).click();
  await expect(page.getByRole('complementary', { name: 'Yard' })).toBeVisible();
});

test('the overview of the camera that needs its login says why and takes a new login', async ({
  page,
}) => {
  const table = await openDevices(page);
  await table.getByRole('button', { name: 'Workshop', exact: true }).click();
  const panel = page.getByRole('complementary', { name: 'Workshop' });

  await expect(panel.getByRole('figure', { name: 'Workshop' })).toBeVisible();
  await expect(panel.getByRole('list', { name: 'Readings' })).toContainText('Unreachable');
  await expect(panel).toContainText('The login of this camera cannot be opened');
  await expect(panel.getByRole('link', { name: 'View recordings' })).toHaveAttribute(
    'href',
    '#/timeline/workshop',
  );

  await panel
    .getByRole('group', { name: 'Actions for Workshop' })
    .getByRole('button', {
      name: 'Replace login',
    })
    .click();
  const dialog = page.getByRole('dialog', { name: 'Replace the login of Workshop' });
  await dialog.getByLabel('Main stream address').fill('rtsp://192.0.2.10/main');
  await dialog.getByLabel('Camera username (optional)').fill('viewer');
  await dialog.getByLabel('Camera password (optional)').fill('made-up-3');
  await dialog.getByRole('button', { name: 'Save login' }).click();

  await expect(dialog).toHaveCount(0);
  await expect(panel).not.toContainText('cannot be opened');
  await expect(
    table
      .getByRole('row', { name: /Workshop/ })
      .getByRole('cell')
      .nth(3),
  ).toHaveText('Unreachable');
});

test('rename and remove from the panel', async ({ page }) => {
  const table = await openDevices(page);
  await table.getByRole('button', { name: 'Porch' }).click();
  const panel = page.getByRole('complementary', { name: 'Porch' });

  await panel.getByRole('button', { name: 'Rename' }).click();
  const rename = page.getByRole('dialog', { name: 'Rename camera' });
  await rename.getByRole('textbox', { name: 'Name' }).fill('Front porch');
  await rename.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('complementary', { name: 'Front porch' })).toBeVisible();
  await expect(table.getByRole('button', { name: 'Front porch' })).toBeVisible();

  await page
    .getByRole('complementary', { name: 'Front porch' })
    .getByRole('button', {
      name: 'Remove camera',
    })
    .click();
  const ask = page.getByRole('dialog', { name: 'Remove Front porch?' });
  await expect(ask).toContainText('Its footage is kept');
  await ask.getByRole('button', { name: 'Remove camera' }).click();

  await expect(page.getByRole('complementary')).toHaveCount(0);
  await expect(table.locator('tbody tr')).toHaveCount(9);
  await expect(page.locator('body')).not.toBeFocused();
});

test('the grid shows the filtered cameras as live pictures, and a name opens the panel', async ({
  page,
}) => {
  await openDevices(page);
  const filters = page.getByRole('region', { name: 'Device filters' });
  await filters.getByRole('checkbox', { name: /^Dome 2K/ }).check();
  // The view switch by keyboard: the arrow moves the choice.
  await filters.getByRole('radio', { name: 'List' }).focus();
  await page.keyboard.press('ArrowRight');
  await expect(filters.getByRole('radio', { name: 'Grid' })).toBeChecked();

  const grid = page.getByRole('list', { name: 'Cameras' });
  await expect(grid.getByRole('figure')).toHaveCount(2);
  await expect(grid.getByRole('link')).toHaveText(['Workshop', 'Yard']);
  await expect(page.getByRole('table')).toHaveCount(0);

  await grid.getByRole('link', { name: 'Yard' }).click();
  const panel = page.getByRole('complementary', { name: 'Yard' });
  await expect(panel).toBeVisible();

  // Only one tile plays Yard: the panel's. The card lets go and says where it is.
  const card = grid.getByRole('figure', { name: 'Yard' });
  await expect(card).toHaveAttribute('data-state', 'held');
  await expect(card).toContainText('Shown in the panel');
  await expect(panel.getByRole('figure', { name: 'Yard' })).not.toHaveAttribute(
    'data-state',
    'held',
  );
  await expect(
    page.locator('figure[aria-labelledby]:not([data-state="held"])', {
      has: page.getByText('Yard', { exact: true }),
    }),
  ).toHaveCount(1);

  await page.keyboard.press('Escape');
  await expect(grid.getByRole('link', { name: 'Yard' })).toBeFocused();
  await expect(card).not.toHaveAttribute('data-state', 'held');
});

test('the filter column folds, and the table takes the room', async ({ page }) => {
  const table = await openDevices(page);
  const before = (await table.boundingBox())?.width ?? 0;

  await page.getByRole('button', { name: 'Hide filters' }).click();

  await expect(page.getByRole('searchbox')).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Show filters' })).toBeFocused();
  expect((await table.boundingBox())?.width ?? 0).toBeGreaterThan(before + 150);
});

test('at 1440 px nothing scrolls sideways, and the panel docks with the filters folded for it', async ({
  page,
}) => {
  // The camera's panel (560 px) docks from 1390 px, where the docked table keeps its 700 px.
  await page.setViewportSize({ width: 1440, height: 800 });
  const table = await openDevices(page);
  const fits = () =>
    table.evaluate((element) => {
      const box = element.parentElement;
      return (box?.scrollWidth ?? 0) <= (box?.clientWidth ?? 0);
    });
  expect(await fits(), 'the table scrolls in its box').toBe(true);
  await noSidewaysScroll(page);

  await table.getByRole('button', { name: 'Gate' }).click();
  const panel = page.getByRole('complementary', { name: 'Gate' });
  await expect(panel).toBeVisible();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Show filters' })).toBeVisible();
  const tableBox = await table.boundingBox();
  const panelBox = await panel.boundingBox();
  if (!tableBox || !panelBox) throw new Error('the table or the panel is not rendered');
  expect(tableBox.x + tableBox.width).toBeLessThanOrEqual(panelBox.x);
  expect(await fits(), 'the docked table scrolls in its box').toBe(true);

  // Closing gives the filters back.
  await page.keyboard.press('Escape');
  await expect(panel).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Hide filters' })).toBeVisible();
  await expect(page.getByRole('searchbox', { name: 'Search devices' })).toBeVisible();
});

test('too narrow for the docked table, a camera opens over the page', async ({ page }) => {
  await page.setViewportSize({ width: 1024, height: 768 });
  const table = await openDevices(page);

  await table.getByRole('button', { name: 'Yard' }).click();
  const dialog = page.getByRole('dialog', { name: 'Yard' });
  await expect(dialog).toBeVisible();
  await expect(page.getByRole('complementary')).toHaveCount(0);
  // The table keeps every column and its width; nothing behind the panel is squeezed.
  await expect(table.getByRole('columnheader')).toHaveCount(9);
  await page.keyboard.press('Escape');
  await expect(table.getByRole('button', { name: 'Yard' })).toBeFocused();
  await noSidewaysScroll(page);
});

test('on a phone the cameras are rows, sort and filter is a sheet, and a camera opens over the page', async ({
  page,
}) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await page.goto('./#/devices');
  const cards = page.getByRole('list', { name: 'Devices' });
  await expect(cards.getByRole('listitem')).toHaveCount(10);
  await expect(page.getByRole('table', { name: 'Devices' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Sort & filter' })).toBeVisible();
  await noSidewaysScroll(page);

  await cards.getByRole('button', { name: 'Gate' }).click();
  const dialog = page.getByRole('dialog', { name: 'Gate' });
  await expect(dialog).toBeVisible();
  await expect(dialog.getByRole('heading', { name: 'Gate' })).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(dialog).toHaveCount(0);
  await expect(cards.getByRole('button', { name: 'Gate' })).toBeFocused();

  await page.getByRole('button', { name: 'Sort & filter' }).click();
  const sheet = page.getByRole('dialog', { name: 'Sort & filter' });
  await sheet.getByRole('checkbox', { name: /^Unreachable/ }).check();
  await sheet.getByRole('button', { name: 'Show 1 camera' }).click();
  expect(await cards.locator('button[data-row-select]').allInnerTexts()).toEqual(['Workshop']);
  await noSidewaysScroll(page);
});

test('cell text can be selected and copied without selecting the row', async ({ page }) => {
  const table = await openDevices(page);
  const address = table.getByRole('row', { name: /Gate/ }).getByRole('cell').nth(5);

  // Nothing lies over the cell: the element under the pointer is the cell itself.
  const box = await address.boundingBox();
  if (!box) throw new Error('the Address cell is not rendered');
  const onTop = await page.evaluate(([x, y]) => document.elementFromPoint(x, y)?.textContent, [
    box.x + box.width / 2,
    box.y + box.height / 2,
  ] as const);
  expect(onTop).toBe('192.0.2.21');

  // Drag across the text, as someone copying the address would.
  await page.mouse.move(box.x + 4, box.y + box.height / 2);
  await page.mouse.down();
  await page.mouse.move(box.x + box.width - 4, box.y + box.height / 2, { steps: 5 });
  await page.mouse.up();

  expect(await page.evaluate(() => window.getSelection()?.toString().trim())).toBe('192.0.2.21');
  await expect(table.locator('button[aria-pressed="true"]')).toHaveCount(0);
});
