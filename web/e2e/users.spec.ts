import type { Locator, Page } from '@playwright/test';
import { fontsReady, settledBox } from './boxes';
import { expect, test } from './fixtures';
import { hitArea } from './hitArea';

/*
 * Settings › Users & Access in the built app with the mocked box. The mock keeps its state for one
 * page load, so "another browser" here is the same page opening the invite address without a
 * reload: the invite is in the box's memory, the page is a visitor's.
 */

const TARGET = 44;
/** A tick's row is a list row on touch, the whole row the target (layout.md). */
const TICK_ROW = 36;

async function openUsers(page: Page) {
  await page.goto('./#/settings/users');
  await expect(
    page.getByRole('table', { name: 'Users' }).or(page.getByRole('list', { name: 'Users' })),
  ).toBeVisible();
  await expect(page.getByRole('button', { name: /^Ann/ })).toBeVisible();
}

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

test('an admin adds a View only user with an invite, who opens the link, sets a password and lands on Live', async ({
  page,
}) => {
  await openUsers(page);
  await page.getByRole('button', { name: 'Add user' }).click();
  const form = page.getByRole('form', { name: 'New user' });
  await form.getByRole('textbox', { name: 'Name' }).fill('Cleo');
  await expect(form.getByRole('radio', { name: 'View only' })).toBeChecked();
  await page.getByRole('button', { name: 'Add and invite' }).click();

  const dialog = page.getByRole('dialog', { name: 'Invite link' });
  const link = await dialog.getByRole('textbox', { name: 'Invite link' }).inputValue();
  expect(link).toContain('/#/invite/');
  await dialog.getByRole('button', { name: 'Done' }).click();
  await expect(page.getByRole('table', { name: 'Users' }).getByText('Invited')).toBeVisible();

  // The visitor: the same page, at the invite address, with no reload (the mock lives in the page).
  await page.evaluate(
    (hash) => {
      window.location.hash = hash;
    },
    link.slice(link.indexOf('#')),
  );
  await expect(page.getByText('Welcome, Cleo. Choose a password for Bullseye.')).toBeVisible();
  // The token is out of the address bar once it is read.
  await expect.poll(() => page.url()).not.toContain('invite-token');
  expect(new URL(page.url()).hash).toBe('#/invite');
  await page.getByLabel('Password', { exact: true }).fill('a-made-up-secret-1');
  await page.getByLabel('Password again').fill('a-made-up-secret-1');
  await page.getByRole('button', { name: 'Set password' }).click();

  await expect(page).toHaveURL(/#\/live$/);
  await expect(page.getByRole('button', { name: /Signed in as Cleo/ })).toBeVisible();
});

test('after Disable with a choice that is not saved, the focus is on Enable in the same panel', async ({
  page,
}) => {
  await openUsers(page);
  await page.getByRole('button', { name: /^Ann/ }).click();
  const form = page.getByRole('form', { name: 'User Ann' });
  await form.getByText('Live only', { exact: true }).click();
  await form.getByRole('button', { name: 'Disable' }).click();
  await page
    .getByRole('dialog', { name: 'Disable' })
    .getByRole('button', { name: 'Disable' })
    .click();
  await expect(form.getByRole('button', { name: 'Enable' })).toBeFocused();
  await expect(form.getByRole('radio', { name: 'Live only' })).toBeChecked();
});

test('custom permissions: playback download ticks playback and live, and clearing live clears them all', async ({
  page,
}) => {
  await openUsers(page);
  await page.getByRole('button', { name: /^Ben/ }).click();
  const form = page.getByRole('form', { name: 'User Ben' });
  await form.getByRole('radio', { name: 'Custom' }).check({ force: true });
  const tree = form.getByRole('group', { name: 'Permissions' });
  await tree.getByRole('checkbox', { name: 'Playback download' }).check();
  await expect(tree.getByRole('checkbox', { name: 'Playback', exact: true })).toBeChecked();
  await expect(tree.getByRole('checkbox', { name: 'Live', exact: true })).toBeChecked();
  await tree.getByRole('checkbox', { name: 'Live', exact: true }).uncheck();
  await expect(tree.getByRole('checkbox', { name: 'Playback download' })).not.toBeChecked();
  await expect(tree.getByRole('button', { name: 'More about Delete footage' })).toBeVisible();
  await expectRowsOneHeight(tree);
});

/**
 * Every row of the permission tree is one tick row high: what a permission waits for is behind
 * its (i), never a line beside it. Any row added later is measured too.
 */
async function expectRowsOneHeight(tree: Locator) {
  const heights = await tree.getByRole('checkbox').evaluateAll((boxes) =>
    boxes.map((box) => {
      const row = box.closest('li')?.firstElementChild;
      return Math.round(row?.getBoundingClientRect().height ?? 0);
    }),
  );
  expect(heights.length).toBeGreaterThan(5);
  expect(new Set(heights).size, `row heights ${heights.join(', ')}`).toBe(1);
}

/** The links of a person's panel sit on one line. */
async function expectOneRow(actions: Locator, count: number) {
  const tops = await actions
    .getByRole('button')
    .evaluateAll((links) => links.map((link) => Math.round(link.getBoundingClientRect().top)));
  expect(tops).toHaveLength(count);
  const widths = await actions.evaluate((row) => [
    Math.round(row.getBoundingClientRect().width),
    ...Array.from(row.children).map((item) => Math.round(item.getBoundingClientRect().width)),
  ]);
  expect(new Set(tops).size, `link tops ${tops.join(', ')}; widths ${widths.join(', ')}`).toBe(1);
}

test.describe('at 1280 px', () => {
  test.use({ viewport: { width: 1280, height: 800 } });

  test("a person's four actions sit on one row of the docked panel, for an active and an invited user", async ({
    page,
  }) => {
    await openUsers(page);
    await fontsReady(page);
    await page.getByRole('button', { name: /^Ann/ }).click();
    const ann = page.getByRole('complementary', { name: 'Ann' });
    await expect(ann.getByRole('button', { name: 'Send reset link' })).toBeVisible();
    await expectOneRow(ann.getByRole('group', { name: 'Actions' }), 4);
    await ann.getByRole('button', { name: 'Close' }).first().click();

    await page.getByRole('button', { name: 'Add user' }).click();
    await page
      .getByRole('form', { name: 'New user' })
      .getByRole('textbox', { name: 'Name' })
      .fill('Cleo');
    await page.getByRole('button', { name: 'Add and invite' }).click();
    await page
      .getByRole('dialog', { name: 'Invite link' })
      .getByRole('button', { name: 'Done' })
      .click();
    await page.getByRole('button', { name: /^Cleo/ }).click();
    const cleo = page.getByRole('complementary', { name: 'Cleo' });
    await expect(cleo.getByRole('button', { name: 'Resend invite' })).toBeVisible();
    await expectOneRow(cleo.getByRole('group', { name: 'Actions' }), 4);
  });

  test('the invite dialog copies in its button: a check and "Copied", then Copy, at one width', async ({
    page,
    context,
  }) => {
    await context.grantPermissions(['clipboard-read', 'clipboard-write']);
    await openUsers(page);
    await page.getByRole('button', { name: 'Add user' }).click();
    await page
      .getByRole('form', { name: 'New user' })
      .getByRole('textbox', { name: 'Name' })
      .fill('Cleo');
    await page.getByRole('button', { name: 'Add and invite' }).click();
    const dialog = page.getByRole('dialog', { name: 'Invite link' });
    // The name in the sentence is a chip, and the text starts under the title, not against it.
    await expect(dialog.getByRole('button', { name: 'Cleo', exact: true })).toHaveAttribute(
      'data-name-chip',
      '',
    );
    const title = await dialog.getByRole('heading').boundingBox();
    const intro = await dialog.locator('p').first().boundingBox();
    expect((intro?.y ?? 0) - ((title?.y ?? 0) + (title?.height ?? 0))).toBeGreaterThanOrEqual(15);

    const copy = dialog.getByRole('button', { name: 'Copy invite link' });
    const tick = copy.locator('svg');
    const before = await copy.boundingBox();
    await expect(tick).toBeHidden();
    await copy.click();
    await expect(tick).toBeVisible();
    expect(await copy.boundingBox()).toEqual(before);
    expect(await page.evaluate(() => navigator.clipboard.readText())).toContain('/#/invite/');
    await expect(tick).toBeHidden({ timeout: 4000 });
  });
});

test.describe('at 360 px', () => {
  test.use({ viewport: { width: 360, height: 760 }, hasTouch: true });

  test("a person's panel, its permissions and the invite dialog do not scroll sideways", async ({
    page,
  }) => {
    await page.goto('./#/settings/users');
    await page.getByRole('button', { name: /^Ann/ }).click();
    const panel = page.getByRole('dialog', { name: 'Ann' });
    await panel.getByRole('radio', { name: 'Custom' }).check({ force: true });
    const tree = panel.getByRole('group', { name: 'Permissions' });
    await expectRowsOneHeight(tree);
    await expectNoSidewaysScroll(page);
    await panel.getByRole('button', { name: 'Send reset link' }).click();
    await page
      .getByRole('dialog', { name: 'Send an invite to reset the password' })
      .getByRole('button', { name: 'Send invite' })
      .click();
    const invite = page.getByRole('dialog', { name: 'Invite link' });
    await expect(invite).toBeVisible();
    const box = await invite.boundingBox();
    expect((box?.x ?? 0) + (box?.width ?? 0)).toBeLessThanOrEqual(360);
    expect(
      await invite.evaluate((node) => node.scrollWidth - node.clientWidth),
    ).toBeLessThanOrEqual(0);
    await expectNoSidewaysScroll(page);
  });
});

test("the last admin's panel explains why it cannot be demoted", async ({ page }) => {
  await openUsers(page);
  await page.getByRole('button', { name: /^Admin/ }).click();
  const form = page.getByRole('form', { name: 'User Admin' });
  await form.getByRole('radio', { name: 'View only' }).check({ force: true });
  await page.getByRole('button', { name: 'Save' }).click();
  await page
    .getByRole('dialog', { name: 'Take administrator rights from Admin?' })
    .getByRole('button', { name: 'Save' })
    .click();
  await expect(page.getByText('There must be at least one active admin.')).toBeVisible();
});

test('the docked panel leaves the table readable beside it', async ({ page }) => {
  await openUsers(page);
  await fontsReady(page);
  const table = page.getByRole('table', { name: 'Users' });
  const before = await settledBox(table);
  await page.getByRole('button', { name: /^Ann/ }).click();
  const panel = page.getByRole('complementary', { name: 'Ann' });
  await expect(panel).toBeVisible();
  const after = await settledBox(table);
  const side = await settledBox(panel);
  expect(after.x + after.width, 'the table ends where the panel begins').toBeLessThanOrEqual(
    side.x + 1,
  );
  expect(after.width).toBeLessThan(before.width);
});

test.describe('in a narrow window with a mouse', () => {
  test.use({ viewport: { width: 375, height: 812 } });

  test('the list that adds a camera stays inside its field, its words whole', async ({ page }) => {
    await page.goto('./#/settings/users');
    await page.getByRole('button', { name: /^Ben/ }).click();
    const list = page.getByRole('group', { name: 'Cameras they may watch' }).getByRole('combobox');
    await expect(list).toBeVisible();
    await fontsReady(page);
    const field = await settledBox(list.locator('xpath=..'));
    const button = await settledBox(list);
    expect(button.y + button.height).toBeLessThanOrEqual(field.y + field.height + 0.5);
  });
});

test.describe('on a phone', () => {
  test.use({ viewport: { width: 375, height: 812 }, hasTouch: true });

  /** Every target is as tall as a finger. */
  async function expectTall(targets: Locator, what: string, least = TARGET) {
    const count = await targets.count();
    expect(count, `${what}: nothing to measure`).toBeGreaterThan(0);
    for (let at = 0; at < count; at++) {
      const box = await targets.nth(at).boundingBox();
      expect(box?.height ?? 0, `${what} #${at.toString()} is too short`).toBeGreaterThanOrEqual(
        least - 1,
      );
    }
  }

  test('the list is cards, the add form fits and its targets are as tall as a finger', async ({
    page,
  }) => {
    await page.goto('./#/settings/users');
    await expect(page.getByRole('list', { name: 'Users' })).toBeVisible();
    await expect(page.getByRole('table', { name: 'Users' })).toHaveCount(0);
    await fontsReady(page);
    await expectNoSidewaysScroll(page);
    await expectTall(page.getByRole('list', { name: 'Users' }).getByRole('button'), 'a user card');
    await expectTall(page.getByRole('button', { name: 'Add user' }), 'Add user');

    await page.getByRole('button', { name: 'Add user' }).click();
    const form = page.getByRole('form', { name: 'New user' });
    await expect(form).toBeVisible();
    await expectNoSidewaysScroll(page);
    await expectTall(form.locator('label:has(input[type="radio"])'), 'a choice');
    await expectTall(form.getByRole('textbox'), 'a field');
    await form.getByRole('radio', { name: 'Custom' }).check({ force: true });
    await expectTall(form.locator('label:has(input[type="checkbox"])'), 'a permission', TICK_ROW);
    // The cameras they may watch: the add list and a chip's remove button.
    const scope = form.getByRole('group', { name: 'Cameras they may watch' });
    await scope.getByRole('radio', { name: 'Only' }).check({ force: true });
    await expectTall(scope.getByRole('combobox'), 'the add-camera list');
    await scope.getByRole('combobox').click();
    await page.getByRole('option').nth(1).click();
    // Drawn smaller than its target, which is what a finger finds of it.
    const remove = await hitArea(scope.getByRole('button', { name: /^Remove / }));
    expect(remove.height, 'a chip remove button is too short').toBeGreaterThanOrEqual(TARGET);
    expect(remove.width, 'a chip remove button is too narrow').toBeGreaterThanOrEqual(TARGET);
    // The choices stack: none runs off the side.
    for (const group of await form.getByRole('radiogroup').all()) {
      const box = await group.boundingBox();
      expect((box?.x ?? 0) + (box?.width ?? 0), 'a choice overflows').toBeLessThanOrEqual(375);
    }
    await expectNoSidewaysScroll(page);
    await expectTall(
      page.getByRole('dialog', { name: 'Add user' }).getByRole('button', { name: 'Close' }),
      'Close',
    );
    const dialog = page.getByRole('dialog', { name: 'Add user' });
    await expectTall(dialog.getByRole('button', { name: 'Cancel' }), 'Cancel');
    await expectTall(dialog.getByRole('button', { name: 'Add and invite' }), 'Save');
    const box = await dialog.boundingBox();
    expect(box?.width ?? 0).toBeLessThanOrEqual(375);
    await expectNoSidewaysScroll(page);
  });

  test("a person's actions are tall enough, and the invite link fits the screen", async ({
    page,
  }) => {
    await page.goto('./#/settings/users');
    await page.getByRole('button', { name: /^Ann/ }).click();
    const dialog = page.getByRole('dialog', { name: 'Ann' });
    // Drawn as high as their words; what a finger finds of them is higher.
    const actions = dialog.getByRole('group', { name: 'Actions' }).getByRole('button');
    await expect(actions.first()).toBeVisible();
    for (const action of await actions.all()) {
      const reach = await hitArea(action);
      expect(reach.height, 'an action is too short').toBeGreaterThanOrEqual(TARGET);
    }
    await dialog.getByRole('button', { name: 'Send reset link' }).click();
    await page
      .getByRole('dialog', { name: 'Send an invite to reset the password' })
      .getByRole('button', { name: 'Send invite' })
      .click();
    const invite = page.getByRole('dialog', { name: 'Invite link' });
    await expect(invite).toBeVisible();
    const box = await invite.boundingBox();
    expect((box?.x ?? 0) + (box?.width ?? 0)).toBeLessThanOrEqual(375);
    // A name chip in the sentence is not measured: it keeps the line's height, its target is taller.
    await expectTall(invite.locator('button:not([data-name-chip])'), 'an invite button');
  });

  test('the invite page fits a phone', async ({ page }) => {
    await page.goto('./#/invite/not-a-token');
    await expect(page.getByText(/expired or was already used/)).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      375,
    );
  });
});
