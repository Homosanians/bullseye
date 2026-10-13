import { columnTexts, expect, openDevices, test } from './fixtures';

const NAME = 2;
const ADDRESS = 5;

test('the device table renders every column and device', async ({ page }) => {
  const table = await openDevices(page);

  await expect(table.getByRole('columnheader')).toHaveText([
    'State',
    'Type',
    'Name',
    'Status',
    'Model',
    'Address',
    'Link quality',
    'Last event',
    'Recording mode',
  ]);
  await expect(table.locator('tbody tr')).toHaveCount(10);

  const gate = table.getByRole('row', { name: /Gate/ });
  await expect(gate.getByRole('cell')).toHaveText([
    '',
    'Camera',
    'Gate',
    'Online',
    'Bullet 4K',
    '192.168.1.21',
    '–',
    'None',
    'Always',
  ]);
  // The type icon and the status dot are drawn, not only named.
  await expect(gate.locator('td').nth(1).locator('svg')).toBeVisible();
  await expect(gate.locator('[data-tone="success"]')).toBeVisible();
  await expect(table.getByRole('row', { name: /Workshop/ }).locator('[data-tone]')).toHaveAttribute(
    'data-tone',
    'danger',
  );
  await expect(
    table
      .getByRole('row', { name: /Cellar/ })
      .getByRole('cell')
      .nth(7),
  ).toHaveText('None');
});

test('sorting by a header orders the rows and flips on the second click', async ({ page }) => {
  const table = await openDevices(page);
  const nameHeader = table.getByRole('columnheader', { name: 'Name' });
  expect((await columnTexts(table, NAME))[0]).toBe('Gate');
  await expect(nameHeader).toHaveAttribute('aria-sort', 'none');

  await nameHeader.getByRole('button').click();
  await expect(nameHeader).toHaveAttribute('aria-sort', 'ascending');
  expect(await columnTexts(table, NAME)).toEqual([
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

  await nameHeader.getByRole('button').click();
  await expect(nameHeader).toHaveAttribute('aria-sort', 'descending');
  expect((await columnTexts(table, NAME)).slice(0, 3)).toEqual(['Yard', 'Workshop', 'Stairs']);

  // Another column takes over, from the keyboard this time.
  await table.getByRole('columnheader', { name: 'Address' }).getByRole('button').focus();
  await page.keyboard.press('Enter');
  await page.keyboard.press('Enter');
  await expect(table.getByRole('columnheader', { name: 'Address' })).toHaveAttribute(
    'aria-sort',
    'descending',
  );
  await expect(nameHeader).toHaveAttribute('aria-sort', 'none');
  expect((await columnTexts(table, ADDRESS)).slice(0, 2)).toEqual(['192.168.1.30', '192.168.1.29']);
});

test('sorting by recording mode puts the devices that never record last, and flips', async ({
  page,
}) => {
  const table = await openDevices(page);
  const header = table.getByRole('columnheader', { name: 'Recording mode' }).getByRole('button');

  await header.click();
  expect((await columnTexts(table, NAME)).slice(-2).sort()).toEqual(['Cellar', 'Stairs']);

  await header.click();
  expect((await columnTexts(table, NAME)).slice(0, 2).sort()).toEqual(['Cellar', 'Stairs']);
});

test('searching filters by name, model and address', async ({ page }) => {
  const table = await openDevices(page);
  const search = page.getByRole('searchbox', { name: 'Search devices' });

  await search.fill('yard');
  expect(await columnTexts(table, NAME)).toEqual(['Yard']);

  await search.fill('TURRET');
  expect(await columnTexts(table, NAME)).toEqual(['Hall', 'Cellar']);

  await search.fill('1.30');
  expect(await columnTexts(table, NAME)).toEqual(['Orchard']);

  await search.fill('no such camera');
  await expect(table.getByRole('cell', { name: 'No devices match the search.' })).toBeVisible();

  await search.fill('');
  await expect(table.locator('tbody tr')).toHaveCount(10);
});

test('search and sort work together', async ({ page }) => {
  const table = await openDevices(page);

  await page.getByRole('searchbox', { name: 'Search devices' }).fill('bullet');
  await table.getByRole('columnheader', { name: 'Name' }).getByRole('button').click();

  expect(await columnTexts(table, NAME)).toEqual(['Dune', 'Gantry', 'Gate', 'Orchard']);
});

test('a row is selected by a click anywhere on it, and by the keyboard', async ({ page }) => {
  const table = await openDevices(page);
  const hall = table.getByRole('row', { name: /Hall/ });
  const yard = table.getByRole('row', { name: /Yard/ });
  const selectedFill = await page.evaluate(() => {
    const probe = document.createElement('span');
    probe.style.color = 'var(--color-surface-selected)';
    document.body.append(probe);
    const colour = getComputedStyle(probe).color;
    probe.remove();
    return colour;
  });

  const pressed = table.locator('button[aria-pressed="true"]');

  // The Model cell, not the name: the whole row is the target.
  await hall.getByRole('cell', { name: 'Turret 2K' }).click();
  await expect(hall.getByRole('button', { name: 'Hall' })).toHaveAttribute('aria-pressed', 'true');
  await expect(hall.getByRole('cell').nth(4)).toHaveCSS('background-color', selectedFill);
  await expect(pressed).toHaveCount(1);

  await yard.getByRole('button', { name: 'Yard' }).focus();
  await page.keyboard.press('Space');
  await expect(pressed).toHaveText(['Yard']);

  await page.keyboard.press('ArrowDown');
  await expect(hall.getByRole('button', { name: 'Hall' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(pressed).toHaveText(['Hall']);

  // Selecting the selected row again clears the selection.
  await page.keyboard.press('Enter');
  await expect(pressed).toHaveCount(0);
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
  expect(onTop).toBe('192.168.1.21');

  // Drag across the text, as someone copying the address would.
  await page.mouse.move(box.x + 4, box.y + box.height / 2);
  await page.mouse.down();
  await page.mouse.move(box.x + box.width - 4, box.y + box.height / 2, { steps: 5 });
  await page.mouse.up();

  expect(await page.evaluate(() => window.getSelection()?.toString().trim())).toBe('192.168.1.21');
  await expect(table.locator('button[aria-pressed="true"]')).toHaveCount(0);
});
