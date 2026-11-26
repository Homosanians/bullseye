import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * One grouping for every filter list: Live's Feed picker and the Events
 * page's left column draw System, Mine and Shared, a hairline between groups (and a small label in
 * a drop-down); the feed has no filter sheet of its own; an empty feed names its filter and offers
 * all events. SHOTS_DIR (a local run's choice) keeps dark pictures for a review.
 */

test.use({ colorScheme: 'dark' });

const shots = process.env.SHOTS_DIR;

async function shoot(page: Page, name: string) {
  if (shots) await page.screenshot({ path: `${shots}/${name}.png` });
}

/** Makes "Dune", a private filter of mine, as a copy of Detections on the Events page. */
async function makeDune(page: Page) {
  await page.goto('./#/events?show=detections');
  const nav = page.getByRole('navigation', { name: 'Filters' });
  const pencil = nav.getByRole('button', { name: 'Edit Detections' });
  await pencil.focus();
  await pencil.click();
  const editor = page.getByRole('region', { name: 'Detections: conditions' });
  await editor.getByRole('button', { name: 'Save as copy' }).click();
  const dialog = page.getByRole('dialog', { name: 'Save as copy' });
  await dialog.getByRole('textbox', { name: 'Name' }).fill('Dune');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toHaveCount(0);
  await expect(nav.getByRole('button', { name: /^Dune/ })).toBeVisible();
}

/** Goes elsewhere in the app without a reload (the mocked box keeps what was made). */
async function goTo(page: Page, hash: string) {
  await page.evaluate((to) => {
    window.location.hash = to;
  }, hash);
}

test.describe('at 1280 px', () => {
  test.use({ viewport: { width: 1280, height: 800 } });

  test("the Events column and Live's feed draw the groups; an empty feed offers all events", async ({
    page,
  }) => {
    await makeDune(page);
    const nav = page.getByRole('navigation', { name: 'Filters' });
    // System, Mine, Shared: two hairlines, no stray one.
    await expect(nav.getByRole('separator')).toHaveCount(2);
    const groupNames = (at: number) =>
      nav
        .getByRole('list')
        .nth(at)
        .getByRole('listitem')
        .evaluateAll((items) => items.map((item) => item.querySelector('button')?.title));
    expect(await groupNames(0)).toEqual(['All events', 'Detections']);
    expect(await groupNames(1)).toEqual(['Dune']);
    await expectNoSidewaysScroll(page, '#/events');
    await shoot(page, 'events-column-1280-dark');

    await goTo(page, '#/live/yard');
    const time = page.getByRole('region', { name: 'Time' });
    await time.getByRole('tab', { name: 'Feed' }).click();
    await expect(time.getByRole('button', { name: /^Filter/ })).toHaveCount(0);
    await time.getByRole('combobox', { name: 'Show' }).click();
    const listbox = page.getByRole('listbox');
    const groups = listbox.getByRole('group');
    await expect(groups).toHaveCount(3);
    expect(
      await groups.evaluateAll((all) => all.map((one) => one.getAttribute('aria-label'))),
    ).toEqual([null, 'Mine', 'Shared']);
    await expect(groups.nth(0).getByRole('option')).toHaveText(['All events', 'Detections']);
    await expect(groups.nth(1).getByRole('option')).toHaveText(['Dune']);
    await shoot(page, 'live-feed-picker-1280-dark');

    // "Gate" keeps to the gate camera: nothing on the yard's.
    await listbox.getByRole('option', { name: 'Gate', exact: true }).click();
    const empty = time.getByTestId('empty-state');
    await expect(empty).toContainText('Nothing from Gate yet');
    await expect(empty).not.toContainText(/Loading|·|›/);
    await shoot(page, 'live-feed-empty-1280-dark');
    await empty.getByRole('button', { name: 'Show all events' }).click();
    await expect(time.getByRole('combobox', { name: 'Show' })).toHaveText(/All events/);
    await expect(time.getByTestId('feed-row').first()).toBeVisible();
  });
});

test.describe('a phone 375 px wide', () => {
  test.use({ viewport: { width: 375, height: 812 }, hasTouch: true, isMobile: true });

  test("the Events picker and Live's picker keep the groups apart", async ({ page }) => {
    await page.goto('./#/events?show=detections');
    const segments = page.getByRole('radiogroup', { name: 'Show' });
    await expect(segments.locator('label')).toHaveText(['All', 'Detections']);
    // The saved filters' menu: None, then Shared (the public filters), a hairline before each.
    await page.getByRole('button', { name: /^Saved filter/ }).click();
    const menu = page.getByRole('menu', { name: 'Saved filters' });
    await expect(menu.getByRole('separator')).toHaveCount(1);
    await expectNoSidewaysScroll(page, '#/events');
    await shoot(page, 'events-picker-375-dark');
    await page.getByRole('button', { name: /^Saved filter/ }).click();

    await goTo(page, '#/live');
    await expect(page.getByRole('radiogroup', { name: 'Show' })).toBeVisible();
    await page.getByRole('button', { name: /^Saved filter/ }).click();
    await expect(
      page.getByRole('menu', { name: 'Saved filters' }).getByRole('separator'),
    ).toHaveCount(1);
    await shoot(page, 'live-feed-picker-375-dark');
    await page.getByRole('menuitemradio', { name: 'Gate', exact: true }).click();
    await expect(page.getByRole('button', { name: /^Saved filter/ })).toHaveText('Gate');
    await expectNoSidewaysScroll(page, '#/live');
    await shoot(page, 'live-feed-gate-375-dark');
  });
});
