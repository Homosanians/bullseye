import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The code of some sections comes only when they are opened. Where it does not come, the section says
 * so in its own place: the rest of Settings, and what is not saved there, stays.
 */

// The browser writes each file that did not come to the console: this test takes them away itself.
test.use({
  allowedErrors: [/Failed to load resource|Failed to fetch dynamically|Unable to preload CSS/],
});

const DAYS = 'Keep events for';

/** Settings with a change that is not saved. */
async function changeDays(page: Page) {
  await page.goto('./#/settings/system');
  await page.getByRole('spinbutton', { name: DAYS }).fill('14');
  await expect(page.getByRole('button', { name: 'Save' })).toBeEnabled();
}

async function expectDaysKept(page: Page) {
  await page
    .getByRole('navigation', { name: 'Settings' })
    .getByRole('link', { name: 'System', exact: true })
    .click();
  await expect(page.getByRole('spinbutton', { name: DAYS })).toHaveValue('14');
  await expect(page.getByRole('button', { name: 'Save' })).toBeEnabled();
}

/** What a part that did not come says; Save's own alert, empty, is another. */
const failureOn = (page: Page) =>
  page
    .getByRole('main')
    .getByRole('alert')
    .filter({ hasText: /could not be loaded|was updated/ });

const openSection = (page: Page, name: string) =>
  page.getByRole('navigation', { name: 'Settings' }).getByRole('link', { name }).click();

for (const part of [
  { what: 'code', file: /\/UsersSection-.*\.js/ },
  // A style sheet that did not come is asked for again too: the section is never drawn without it.
  { what: 'style sheet', file: /\/UsersSection-.*\.css/ },
]) {
  test(`a section whose ${part.what} does not come fails in its own place, and can be tried again`, async ({
    page,
  }) => {
    let away = true;
    await page.route(part.file, (route) => (away ? route.abort() : route.continue()));
    await changeDays(page);
    await openSection(page, 'Users & Access');

    const failure = failureOn(page);
    await expect(failure).toContainText('This part could not be loaded.');
    await expect(page.getByRole('navigation', { name: 'Settings' })).toBeVisible();

    // Still away: it says so again, and can still be tried.
    await failure.getByRole('button', { name: 'Try again' }).click();
    await expect(failure).toContainText('This part could not be loaded.');

    away = false;
    await failure.getByRole('button', { name: 'Try again' }).click();
    const users = page.getByRole('table', { name: 'Users' });
    await expect(users).toBeVisible();
    await expect(page.getByRole('heading', { name: /^Users/, level: 3 })).toBeVisible();
    // Its own style sheet is there: the title and the button share a line.
    await expect(page.getByRole('button', { name: 'Add user' }).locator('..')).toHaveCSS(
      'display',
      'flex',
    );
    await expectDaysKept(page);
  });
}

test('asking again for one part leaves the style sheet of another, still on its way, alone', async ({
  page,
}) => {
  let away = true;
  await page.route(/\/UsersSection-.*\.css/, (route) => (away ? route.abort() : route.continue()));
  const came: (() => void)[] = [];
  await page.route(/\/ApiSection-.*\.css/, async (route) => {
    await new Promise<void>((resolve) => {
      came.push(resolve);
    });
    await route.continue();
  });
  await page.goto('./#/settings/system');
  await openSection(page, 'Users & Access');
  await expect(failureOn(page)).toContainText('This part could not be loaded.');

  await openSection(page, 'API');
  await expect.poll(() => came.length).toBe(1);
  away = false;
  await openSection(page, 'Users & Access');
  await failureOn(page).getByRole('button', { name: 'Try again' }).click();
  await expect(page.getByRole('table', { name: 'Users' })).toBeVisible();

  for (const go of came.splice(0)) go();
  await openSection(page, 'API');
  await expect(page.getByRole('button', { name: 'New token' })).toBeVisible();
  await expect(failureOn(page)).toHaveCount(0);
});

test('the access tokens fail in their own place, with the limits still on the page', async ({
  page,
}) => {
  await page.route(/\/ApiSection-.*\.js/, (route) => route.abort());
  await changeDays(page);
  await openSection(page, 'API');

  await expect(failureOn(page)).toContainText('This part could not be loaded.');
  await expect(page.getByRole('form', { name: 'API' })).toBeVisible();
  await expectDaysKept(page);
});

test('after an update the page is reloaded only when the person says so', async ({ page }) => {
  let updated = false;
  await page.route(/\/UsersSection-.*\.js/, (route) => route.fulfill({ status: 404 }));
  await changeDays(page);
  await page.route(/localhost:\d+\/$/, async (route) => {
    if (!updated) {
      await route.continue();
      return;
    }
    const answer = await route.fetch();
    const html = (await answer.text()).replace(/index-[\w-]+\.js/, 'index-newer.js');
    await route.fulfill({ response: answer, body: html });
  });
  updated = true;
  await openSection(page, 'Users & Access');

  const failure = failureOn(page);
  await expect(failure).toContainText('Bullseye was updated.');
  await expect(failure.getByRole('button', { name: 'Reload' })).toBeVisible();
  await expectDaysKept(page);
});
