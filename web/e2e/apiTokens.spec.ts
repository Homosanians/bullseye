import type { Locator, Page } from '@playwright/test';
import { fontsReady } from './boxes';
import { expect, test } from './fixtures';

/*
 * Settings › API in the built app with the mocked server, on a desktop and on a phone: a token is made, its key copied, the token
 * replaced and revoked. The mock keeps its tokens for one page load.
 */

/** A finger's target (layout.md). */
const TARGET = 44;

async function openApi(page: Page, query = '') {
  await page.goto(`./${query}#/settings/api`);
  await expect(page.getByRole('button', { name: 'New token' })).toBeVisible();
  await fontsReady(page);
}

/** Neither the page nor what stands over it is wider than the window. */
async function expectNoSidewaysScroll(page: Page) {
  const wide = await page.evaluate(() =>
    [document.documentElement, ...document.querySelectorAll('main, [role="dialog"], aside')]
      .filter((element) => element.scrollWidth > element.clientWidth + 1)
      .map((element) => element.tagName),
  );
  expect(wide, 'scrolls sideways').toEqual([]);
}

/** Every button of the dialog that ends it, tall enough for a finger where there is one. */
async function expectReach(page: Page, dialog: Locator, names: string[]) {
  if (!(await page.evaluate(() => window.matchMedia('(pointer: coarse)').matches))) return;
  for (const name of names) {
    const box = await dialog.getByRole('button', { name, exact: true }).boundingBox();
    expect(box?.height ?? 0, `${name} is a finger's target`).toBeGreaterThanOrEqual(TARGET);
  }
}

/** A token's panel: beside the list on a wide screen, over it on a narrow one. */
const panelOf = (page: Page, name: string) =>
  page
    .getByRole('complementary', { name, exact: true })
    .or(page.getByRole('dialog', { name, exact: true }));

const table = (page: Page) => page.getByRole('table', { name: 'Access tokens' });

test('a token is made, copied, used, replaced and revoked', async ({ page, context }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  await openApi(page, '?tokenUsed=3000');
  await expect(page.getByText('No token yet')).toBeVisible();
  await expectNoSidewaysScroll(page);

  // Made: it reads, and sees pictures.
  await page.getByRole('button', { name: 'New token' }).click();
  const form = page.getByRole('dialog', { name: 'New token' });
  await expect(form.getByRole('checkbox', { name: 'Read cameras and events' })).toBeChecked();
  await expect(form.getByRole('button', { name: 'Create' })).toBeDisabled();
  await form.getByRole('textbox', { name: 'Name' }).fill('Porch light');
  await form.getByText('Images', { exact: true }).click();
  await expect(form.getByRole('checkbox', { name: 'Images' })).toBeChecked();
  await expectNoSidewaysScroll(page);
  await expectReach(page, form, ['Cancel', 'Create']);
  await form.getByRole('button', { name: 'Create' }).click();

  // Its key, whole and copied; then the program calls.
  const key = page.getByRole('dialog', { name: 'Token for Porch light' });
  await expect(key.getByText('Waiting for its first use')).toBeVisible();
  await expectNoSidewaysScroll(page);
  await expectReach(page, key, ['Done']);
  const shown = (await key.locator('code').first().textContent()) ?? '';
  await key.getByRole('button', { name: 'Copy token' }).click();
  // Compared here, so that a failure prints no key.
  expect((await page.evaluate(() => navigator.clipboard.readText())) === shown).toBe(true);
  expect(shown.length).toBe(53);
  await expect(key.getByRole('list', { name: 'First use' })).toContainText('It works');
  await key.getByRole('button', { name: 'Done' }).click();
  expect((await page.content()).includes(shown)).toBe(false);
  expect(page.url().includes(shown)).toBe(false);

  // Replaced: the program that has the old key keeps it for a day.
  await table(page)
    .getByRole('button', { name: /^Porch light/ })
    .click();
  await panelOf(page, 'Porch light').getByRole('button', { name: 'Replace' }).click();
  const replace = page.getByRole('dialog', { name: 'Replace Porch light' });
  await expect(replace.getByRole('checkbox', { name: 'Images' })).toBeChecked();
  await expect(replace.getByRole('radio', { name: 'In 24 hours' })).toBeChecked();
  await expectNoSidewaysScroll(page);
  await replace.getByRole('button', { name: 'Replace' }).click();
  await key.getByRole('button', { name: 'Copy token' }).click();
  await key.getByRole('button', { name: 'Done' }).click();
  await expect(table(page).getByText('Porch light (old)')).toBeVisible();
  await expect(table(page).getByText('Expires in 1 day')).toBeVisible();

  // Revoked: asked first, and the other one stays.
  await table(page)
    .getByRole('button', { name: /^Porch light \(old\)/ })
    .click();
  await panelOf(page, 'Porch light (old)').getByRole('button', { name: 'Revoke' }).click();
  const ask = page.getByRole('dialog', { name: 'Revoke Porch light (old)?' });
  await expect(ask).toContainText('cut off within 5 seconds');
  await ask.getByRole('button', { name: 'Revoke' }).click();
  await expect(table(page).getByText('Porch light (old)')).toBeHidden();
  await expect(table(page).getByText('Porch light', { exact: true })).toBeVisible();
});

test('a token says why its program was refused, and its panel fits', async ({ page }) => {
  await openApi(page, '?tokens=demo');
  await expectNoSidewaysScroll(page);
  await table(page)
    .getByRole('button', { name: /^Gate opener/ })
    .click();
  const panel = panelOf(page, 'Gate opener');
  await expect(panel.getByText('See the mode, yesterday')).toBeVisible();
  await expectNoSidewaysScroll(page);

  await panel.getByRole('link', { name: 'Activity' }).click();
  await expect(
    page.getByText('Gate opener was refused GET api/integration/v1/mode: it may not see the mode.'),
  ).toBeVisible();
  await expect(page.getByText('switched the mode to Away')).toBeHidden();
});

test("a program's link fills the form in, makes nothing, and is used once", async ({ page }) => {
  await page.goto('./#/settings/api?new=1&name=Porch%20light&rights=read,switch_mode,none_such');
  const form = page.getByRole('dialog', { name: 'New token' });
  await expect(form.getByRole('textbox', { name: 'Name' })).toHaveValue('Porch light');
  await expect(form.getByRole('checkbox', { name: 'Switch the mode' })).toBeChecked();
  await expect(form.getByRole('checkbox', { name: 'Images' })).not.toBeChecked();
  await form.getByRole('button', { name: 'Cancel' }).click();
  await expect(page.getByText('No token yet')).toBeVisible();
  await expect(page).toHaveURL(/#\/settings\/api$/);

  await page.reload();
  await expect(page.getByRole('button', { name: 'New token' })).toBeVisible();
  await expect(form).toBeHidden();
});

test('a key nobody copied is kept through a double-click, Escape, Done and Back', async ({
  page,
}) => {
  await page.goto('./#/settings/users');
  await expect(page.getByRole('button', { name: 'Add user' })).toBeVisible();
  await openApi(page);
  await page.getByRole('button', { name: 'New token' }).click();
  const form = page.getByRole('dialog', { name: 'New token' });
  await form.getByRole('textbox', { name: 'Name' }).fill('Porch light');
  // The second half lands where the button was, on the new dialog or beside it.
  await form.getByRole('button', { name: 'Create' }).dblclick();
  const key = page.getByRole('dialog', { name: 'Token for Porch light' });
  await expect(key).toBeVisible();
  await expect(page.getByRole('dialog')).toHaveCount(1);

  const question = page.getByRole('dialog', { name: 'Close without copying the token?' });
  await page.keyboard.press('Escape');
  await expect(question.getByRole('button', { name: 'Keep open' })).toBeFocused();
  await expectNoSidewaysScroll(page);
  await expectReach(page, question, ['Keep open', 'Close without it']);
  await page.keyboard.press('Enter');
  await expect(question).toBeHidden();
  await key.getByRole('button', { name: 'Done' }).click();
  await question.getByRole('button', { name: 'Keep open' }).click();

  await page.goBack();
  const leaving = page.getByRole('dialog', { name: 'Leave without the token?' });
  await leaving.getByRole('button', { name: 'Stay' }).click();
  await expect(page).toHaveURL(/#\/settings\/api$/);
  await expect(key).toBeVisible();

  await key.getByRole('button', { name: 'Done' }).click();
  await question.getByRole('button', { name: 'Close without it' }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(table(page).getByText('Porch light')).toBeVisible();
});

test('a program that is refused is said in the dialog that waits for it', async ({ page }) => {
  await openApi(page, '?tokenRefused=1000');
  await page.getByRole('button', { name: 'New token' }).click();
  const form = page.getByRole('dialog', { name: 'New token' });
  await form.getByRole('textbox', { name: 'Name' }).fill('Porch light');
  await form.getByRole('button', { name: 'Create' }).click();
  const key = page.getByRole('dialog', { name: 'Token for Porch light' });
  await expect(key.getByText('See the mode, today', { exact: true })).toBeVisible();
  await expect(key.getByText('Waiting for its first use')).toBeHidden();
  await expectNoSidewaysScroll(page);
});

test('a double-tap on Done does not answer the question it opens', async ({ page, isMobile }) => {
  await openApi(page);
  await page.getByRole('button', { name: 'New token' }).click();
  const form = page.getByRole('dialog', { name: 'New token' });
  await form.getByRole('textbox', { name: 'Name' }).fill('Porch light');
  await form.getByRole('button', { name: 'Create' }).click();
  const key = page.getByRole('dialog', { name: 'Token for Porch light' });
  const done = await key.getByRole('button', { name: 'Done' }).boundingBox();
  if (done === null) throw new Error('Done is not drawn');
  // On a phone the button that gives the key up rises where the right half of Done was.
  const at = { x: done.x + done.width * 0.75, y: done.y + done.height / 2 };
  if (isMobile) {
    await page.touchscreen.tap(at.x, at.y);
    await page.touchscreen.tap(at.x, at.y);
  } else await page.mouse.dblclick(at.x, at.y);

  await expect(
    page.getByRole('dialog', { name: 'Close without copying the token?' }),
  ).toBeVisible();
  await expect(key).toBeVisible();
});

test('an administrator who is disabled stops their tokens, and both screens say so', async ({
  page,
}) => {
  await page.goto('./?tokens=team#/settings/users');
  await page.getByRole('button', { name: /^Cleo/ }).click();
  await page.getByRole('radio', { name: 'View only' }).click({ force: true });
  await page.getByRole('button', { name: 'Save' }).click();
  const lower = page.getByRole('dialog', { name: 'Take administrator rights from Cleo?' });
  await expect(lower).toContainText('Door panel, Hall display, Night report and 2 more');
  await expectNoSidewaysScroll(page);
  await lower.getByRole('button', { name: 'Cancel' }).click();
  await expect(lower).toBeHidden();

  // The level chosen is taken back: disabling keeps what is not saved, and leaving would ask about it.
  await page.getByRole('button', { name: 'Cancel' }).click();
  await page.getByRole('button', { name: /^Cleo/ }).click();
  await page.getByRole('button', { name: 'Disable' }).click();
  const ask = page.getByRole('dialog', { name: 'Disable', exact: true });
  await expect(ask).toContainText('5 access tokens they made stop working until then');
  await ask.getByRole('button', { name: 'Disable' }).click();
  await expect(ask).toBeHidden();

  // The mock keeps its state for one page load, so the address changes without one.
  await page.evaluate(() => {
    window.location.hash = '#/settings/api';
  });
  await expect(table(page).getByText('Stopped')).toHaveCount(5);
  await table(page)
    .getByRole('button', { name: /^Door panel/ })
    .click();
  const panel = panelOf(page, 'Door panel');
  await expect(panel).toContainText('is refused while Cleo is disabled');
  await expectNoSidewaysScroll(page);
  await panel.getByRole('link', { name: 'Users & Access' }).click();
  await expect(page).toHaveURL(/#\/settings\/users$/);
});
