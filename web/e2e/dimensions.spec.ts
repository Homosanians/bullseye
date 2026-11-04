import type { Locator, Page } from '@playwright/test';
import { expect, openDevices, test } from './fixtures';

/*
 * Measures the rendered app in the browser and compares it with the design tokens.
 * The expected numbers are read from the page's own custom properties, which a unit
 * test keeps identical to design-system/tokens.css; the two literals below pin
 * the headline values so that a wrong token cannot agree with itself.
 */

async function token(page: Page, name: string): Promise<number> {
  const value = await page.evaluate(
    (property) => getComputedStyle(document.documentElement).getPropertyValue(property),
    name,
  );
  expect(value, `token ${name}`).toMatch(/^\s*\d+(\.\d+)?px\s*$/);
  return Number.parseFloat(value);
}

async function rect(locator: Locator) {
  const box = await locator.boundingBox();
  if (!box) throw new Error('element is not rendered');
  return box;
}

async function px(locator: Locator, property: string): Promise<number> {
  return Number.parseFloat(
    await locator.evaluate(
      (element, name) => getComputedStyle(element).getPropertyValue(name),
      property,
    ),
  );
}

async function ready(page: Page) {
  await page.evaluate(() => document.fonts.ready);
}

test('the bundled font is the one that renders', async ({ page }) => {
  await openDevices(page);
  await ready(page);

  const fonts = await page.evaluate(() => ({
    regular: document.fonts.check('400 14px Lato'),
    bold: document.fonts.check('700 14px Lato'),
    loaded: [...document.fonts].filter((face) => face.status === 'loaded').map((f) => f.family),
    family: getComputedStyle(document.body).fontFamily,
    size: getComputedStyle(document.body).fontSize,
    lineHeight: getComputedStyle(document.body).lineHeight,
  }));

  expect(fonts.regular).toBe(true);
  expect(fonts.bold).toBe(true);
  expect(fonts.loaded.map((family) => family.replaceAll(/['"]/g, ''))).toContain('Lato');
  expect(fonts.family).toMatch(/^"?Lato"?,/);
  expect(fonts.size).toBe(`${await token(page, '--font-size-md')}px`);
  expect(fonts.lineHeight).toBe(`${await token(page, '--line-height-md')}px`);
});

test('shell: the Cases item sits one rail pitch below Devices', async ({ page }) => {
  await openDevices(page);
  const rail = page.getByRole('navigation', { name: 'Main' });

  const devices = await rect(rail.getByRole('link', { name: 'Devices' }));
  const cases = await rect(rail.getByRole('link', { name: 'Cases' }));

  expect(cases.y - devices.y).toBe(await token(page, '--size-rail-item'));
  // The main items end above the footer's.
  const settings = await rect(rail.getByRole('link', { name: 'Settings' }));
  expect(cases.y + cases.height).toBeLessThanOrEqual(settings.y);
});

test('shell: rail width and top bar height equal the tokens', async ({ page }) => {
  await openDevices(page);
  await ready(page);
  const railToken = await token(page, '--size-rail');
  const topbarToken = await token(page, '--size-topbar');
  expect(railToken).toBe(50);
  expect(topbarToken).toBe(50);

  const rail = await rect(page.getByRole('navigation', { name: 'Main' }));
  const topbar = await rect(page.getByRole('banner'));
  const viewport = page.viewportSize();

  expect(rail.width).toBe(railToken);
  expect(topbar.height).toBe(topbarToken);
  expect(topbar.width).toBe(viewport?.width);
  expect(rail.y).toBe(topbarToken);
  expect(rail.height).toBe((viewport?.height ?? 0) - topbarToken);

  // Rail items: 44 px pitch, 24 px icons, the first one 12 px below the bar.
  const links = page.getByRole('navigation', { name: 'Main' }).getByRole('link');
  const first = await rect(links.nth(0));
  const second = await rect(links.nth(1));
  expect(second.y - first.y).toBe(await token(page, '--size-rail-item'));
  expect(first.y - rail.y).toBe(await token(page, '--space-3'));
  const icon = await rect(links.nth(0).locator('svg'));
  expect(icon.width).toBe(await token(page, '--size-icon-rail'));
  expect(icon.height).toBe(await token(page, '--size-icon-rail'));

  // The page content starts 16 px from the rail and from the bar: the filter column's heading
  // row, and the search under it at the same left edge.
  const filters = page.getByRole('region', { name: 'Device filters' });
  const heading = await rect(filters.getByRole('heading', { name: 'Filters' }).locator('..'));
  const search = await rect(page.getByRole('searchbox').locator('..'));
  expect(heading.x - railToken).toBe(await token(page, '--space-4'));
  expect(heading.y - topbarToken).toBe(await token(page, '--space-4'));
  expect(search.x - railToken).toBe(await token(page, '--space-4'));
});

test('table: header and every row are one row token high', async ({ page }) => {
  const table = await openDevices(page);
  await ready(page);
  const rowToken = await token(page, '--size-row');
  expect(rowToken).toBe(32);

  const tops = await table
    .locator('tr')
    .evaluateAll((rows) => rows.map((row) => row.getBoundingClientRect().top));
  expect(tops).toHaveLength(11);
  const pitches = tops.slice(1).map((top, index) => top - (tops[index] ?? 0));
  // The first pitch is the header's height; the rest are body rows.
  expect(pitches).toEqual(Array.from({ length: 10 }, () => rowToken));

  // Status dot: the token's diameter, its centre 14 px from the table edge.
  const dot = await rect(table.locator('tbody tr').first().locator('[data-tone]'));
  const edge = (await rect(table)).x;
  expect(dot.width).toBe(await token(page, '--size-dot'));
  expect(dot.height).toBe(await token(page, '--size-dot'));
  expect(dot.x + dot.width / 2 - edge).toBe(14);

  // Type glyph: a 20 px icon. Cell text: 14 px, 8 px from the cell's edge.
  const glyph = await rect(table.locator('tbody tr').first().locator('td').nth(1).locator('svg'));
  expect(glyph.width).toBe(await token(page, '--size-icon'));
  const cell = table.locator('tbody tr').first().locator('td').nth(4);
  expect(await px(cell, 'font-size')).toBe(await token(page, '--font-size-table'));
  expect(await px(cell, 'padding-left')).toBe(await token(page, '--space-2'));

  // The toolbar (the Cameras heading and Add camera) is 16 px above the table; the search moved
  // into the filter column (Task 43).
  const toolbar = await rect(page.getByRole('button', { name: 'Add camera' }));
  expect((tops[0] ?? 0) - (toolbar.y + toolbar.height)).toBe(await token(page, '--space-4'));
});

test('controls are one control token high and cards have the control radius', async ({ page }) => {
  await page.goto('./#/gallery');
  await ready(page);
  const control = await token(page, '--size-control');
  const radius = await token(page, '--radius-control');
  expect(control).toBe(32);
  expect(radius).toBe(4);

  const heights = {
    primaryButton: page.getByRole('button', { name: 'Create' }),
    disabledButton: page.getByRole('button', { name: 'Proceed' }),
    secondaryButton: page.getByRole('button', { name: 'Open modal' }),
    searchField: page.getByRole('searchbox').locator('..'),
    textInput: page.getByLabel('Name', { exact: true }).locator('..'),
    outlineInput: page.getByLabel('Address').locator('..'),
    select: page.getByLabel('Tag').locator('..'),
    filledSelect: page.getByLabel('Site').locator('..'),
    segmentedOutline: page.getByRole('radiogroup', { name: 'Range' }),
    segmentedTrack: page.getByRole('radiogroup', { name: 'Schedule' }),
    chipField: page.getByRole('button', { name: 'Remove Ada' }).locator('../..'),
  };
  for (const [name, locator] of Object.entries(heights)) {
    expect((await rect(locator)).height, name).toBe(control);
    expect(await px(locator, 'border-top-left-radius'), `${name} radius`).toBe(radius);
  }

  // Cards: 4 px radius on every corner, a 1 px border, 16 px from the outer edge to the content.
  const card = page.getByRole('region', { name: 'Buttons' });
  for (const corner of ['top-left', 'top-right', 'bottom-left', 'bottom-right']) {
    expect(await px(card, `border-${corner}-radius`), corner).toBe(radius);
  }
  expect(await px(card, 'border-top-width')).toBe(await token(page, '--border-width'));
  const cardBox = await rect(card);
  const heading = await rect(card.getByRole('heading'));
  const icon = await rect(card.locator('header svg'));
  expect(icon.x - cardBox.x).toBe(await token(page, '--space-4'));
  expect(icon.y - cardBox.y).toBe(await token(page, '--space-4'));
  expect(heading.height).toBe(await token(page, '--line-height-md'));
  // Cards sit 8 px apart.
  const next = await rect(page.getByRole('region', { name: 'Fields' }));
  expect(next.x - (cardBox.x + cardBox.width)).toBe(await token(page, '--space-2'));

  // The other measured sizes.
  const sizes: [string, Locator, 'width' | 'height', string][] = [
    ['selected pill', page.getByText('Always', { exact: true }), 'height', '--size-control-sm'],
    ['tile', page.getByRole('tab', { name: 'Person' }), 'height', '--size-tile'],
    ['checkbox', page.getByRole('checkbox', { name: 'Person' }), 'width', '--size-check'],
    ['checkbox', page.getByRole('checkbox', { name: 'Person' }), 'height', '--size-check'],
    ['radio', page.getByRole('radio', { name: 'All' }), 'width', '--size-check'],
    ['badge', page.getByText('Labs'), 'height', '--size-badge'],
    ['subtle badge', page.getByText('New', { exact: true }), 'height', '--size-badge-sm'],
    [
      'chip',
      page.getByRole('button', { name: 'Remove Ada' }).locator('..'),
      'height',
      '--size-chip',
    ],
    ['status dot', page.getByRole('img', { name: 'Online' }), 'width', '--size-dot'],
    ['slider thumb', page.getByRole('slider'), 'height', '--size-slider-thumb'],
    [
      'breadcrumb',
      page.getByRole('navigation', { name: 'Breadcrumb' }),
      'height',
      '--line-height-md',
    ],
  ];
  for (const [name, locator, side, tokenName] of sizes) {
    expect((await rect(locator))[side], `${name} ${side}`).toBe(await token(page, tokenName));
  }

  // Tiles are 8 px apart; the toast's measured literals.
  const person = await rect(page.getByRole('tab', { name: 'Person' }));
  const vehicle = await rect(page.getByRole('tab', { name: 'Vehicle' }));
  expect(vehicle.x - (person.x + person.width)).toBe(await token(page, '--space-2'));
  const toast = await rect(page.getByText('1 clip exported').locator('../..'));
  expect(toast.width).toBe(360);
  expect(toast.height).toBe(40 + 44);
});

test('users: the table rows are one row token high, and the add panel measures the tokens', async ({
  page,
}) => {
  await page.goto('./#/settings/users');
  const table = page.getByRole('table', { name: 'Users' });
  await expect(table.getByRole('button', { name: /^Ann/ })).toBeVisible();
  await ready(page);
  const rowToken = await token(page, '--size-row');
  const control = await token(page, '--size-control');

  const tops = await table
    .locator('tr')
    .evaluateAll((rows) => rows.map((row) => row.getBoundingClientRect().top));
  expect(tops).toHaveLength(4);
  const pitches = tops.slice(1).map((top, index) => top - (tops[index] ?? 0));
  expect(pitches).toEqual([rowToken, rowToken, rowToken]);

  await page.getByRole('button', { name: 'Add user' }).click();
  const form = page.getByRole('form', { name: 'New user' });
  await expect(form).toBeVisible();
  await ready(page);
  const measured = {
    nameField: form.getByLabel('Name').locator('..'),
    levelChoice: form.getByRole('radiogroup', { name: 'Level' }),
    scopeChoice: form.getByRole('radiogroup', { name: /^Cameras they may watch/ }),
    firstSignInChoice: form.getByRole('radiogroup', { name: 'First sign-in' }),
    save: page.getByRole('complementary').getByRole('button', { name: 'Add and invite' }),
    cancel: page.getByRole('complementary').getByRole('button', { name: 'Cancel' }),
  };
  for (const [name, locator] of Object.entries(measured)) {
    expect((await rect(locator)).height, name).toBe(control);
  }
  // The permission boxes are the checkbox token wide.
  await form.getByRole('radio', { name: 'Custom' }).check({ force: true });
  expect((await rect(form.getByRole('checkbox', { name: 'Live', exact: true }))).width).toBe(
    await token(page, '--size-check'),
  );
});

test('modal: width, padding, radius and button row equal the tokens', async ({ page }) => {
  await openDevices(page);
  await ready(page);
  await page.getByRole('button', { name: 'Add camera' }).click();
  await page.getByRole('dialog').getByRole('button', { name: /Barn/ }).click();
  const dialog = page.getByRole('dialog', { name: 'New camera found' });
  await expect(dialog).toBeVisible();

  const control = await token(page, '--size-control');
  const padding = await token(page, '--space-5');
  const box = await rect(dialog);
  expect(box.width).toBe(await token(page, '--size-modal'));
  expect(box.width).toBe(340);
  expect(await px(dialog, 'border-top-left-radius')).toBe(await token(page, '--radius-control'));
  expect(await px(dialog, 'padding-top')).toBe(padding);

  const username = await rect(dialog.getByLabel('Username').locator('..'));
  const password = await rect(dialog.getByLabel('Password').locator('..'));
  const usernameLabel = await rect(dialog.getByText('Username'));
  expect(username.height).toBe(control);
  expect(password.height).toBe(control);
  expect(username.x - box.x).toBe(padding);
  expect(username.width).toBe(box.width - 2 * padding);
  expect(username.y - (usernameLabel.y + usernameLabel.height)).toBe(
    await token(page, '--space-1-5'),
  );
  expect(await px(dialog.getByText('Username'), 'font-size')).toBe(
    await token(page, '--font-size-sm'),
  );

  // Two equal buttons, 8 px apart, 20 px under the last field and 20 px above the edge.
  const cancel = await rect(dialog.getByRole('button', { name: 'Cancel' }));
  const proceed = await rect(dialog.getByRole('button', { name: 'Proceed' }));
  expect(cancel.height).toBe(control);
  expect(proceed.height).toBe(control);
  expect(cancel.width).toBe(proceed.width);
  expect(proceed.x - (cancel.x + cancel.width)).toBe(await token(page, '--space-2'));
  expect(cancel.y - (password.y + password.height)).toBe(padding);
  expect(box.y + box.height - (cancel.y + cancel.height)).toBe(padding);
  expect(box.x + box.width - (proceed.x + proceed.width)).toBe(padding);
});

test('notifications: a channel toggle is one rail item square, the pair side by side', async ({
  page,
}) => {
  await page.goto('./#/settings/notifications');
  await expect(page.getByRole('heading', { name: 'What to notify' })).toBeVisible();
  await ready(page);
  const item = await token(page, '--size-rail-item');
  expect(item).toBe(44);

  const bell = await rect(page.getByRole('button', { name: 'Push for Camera offline' }));
  const envelope = await rect(page.getByRole('button', { name: 'E-mail for Camera offline' }));
  expect([bell.width, bell.height]).toEqual([item, item]);
  expect([envelope.width, envelope.height]).toEqual([item, item]);
  expect(envelope.x - (bell.x + bell.width)).toBe(await token(page, '--space-1'));
  expect(envelope.y).toBe(bell.y);
});
