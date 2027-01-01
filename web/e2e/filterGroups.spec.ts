import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * One grouping for every filter list: Live's Feed picker and the Events
 * page's left column draw System, Mine and Shared, a hairline between groups and each but System
 * under its name; the feed has no filter sheet of its own; an empty feed names its filter and offers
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
    await expect(nav.getByRole('heading', { level: 3 })).toHaveText(['Mine', 'Shared']);
    const rowsOf = (at: number) =>
      nav
        .getByRole('list')
        .nth(at)
        .getByRole('listitem')
        .evaluateAll((items) => items.map((item) => item.querySelector('button')?.title));
    expect(await rowsOf(0)).toEqual(['All events', 'Detections']);
    expect(await rowsOf(1)).toEqual(['Dune']);
    await expectNoSidewaysScroll(page, '#/events');
    await shoot(page, 'events-column-1280-dark');

    await goTo(page, '#/live/orchard');
    const time = page.getByRole('region', { name: 'Time' });
    await time.getByRole('tab', { name: 'Feed' }).click();
    await expect(time.getByRole('button', { name: /^Filter/ })).toHaveCount(0);
    // The panel's picker is the phone's: All | Detections, then the menu.
    await expect(time.getByRole('radiogroup', { name: 'Show' }).locator('label')).toHaveText([
      'All',
      'Detections',
    ]);
    await time.getByRole('button', { name: /^Saved filter/ }).click();
    const menu = page.getByRole('menu', { name: 'Saved filters' });
    await expect(menu.getByRole('menuitemradio').nth(1)).toHaveText('Dune');
    // None, then Mine (Dune), then Shared: a hairline before each group.
    expect(await groupNames(page)).toEqual(['Mine', 'Shared']);
    await shoot(page, 'live-feed-picker-1280-dark');

    // "Gate" keeps to the gate camera: it is not offered on another one.
    await expect(menu.getByRole('menuitemradio', { name: 'Gate', exact: true })).toHaveCount(0);
    // A filter that covers this camera, with no events on it yet.
    await menu.getByRole('menuitemradio', { name: 'Camera alarms', exact: true }).click();
    const empty = time.getByTestId('empty-state');
    await expect(empty).toContainText('Nothing from Camera alarms yet');
    await expect(empty).not.toContainText(/Loading|·|›/);
    await shoot(page, 'live-feed-empty-1280-dark');
    await empty.getByRole('button', { name: 'Show all events' }).click();
    await expect(
      time.getByRole('radiogroup', { name: 'Show' }).getByRole('radio', { name: 'All' }),
    ).toBeChecked();
    // The choice goes along to a camera that has events.
    await goTo(page, '#/live/yard');
    await time.getByRole('tab', { name: 'Feed' }).click();
    await expect(time.getByTestId('feed-row').first()).toBeVisible();
  });
});

/** The names of the saved filters' groups, each on the hairline over it; a command's hairline has none. */
const groupNames = (page: Page) =>
  page
    .getByRole('menu', { name: 'Saved filters' })
    .getByRole('separator')
    .evaluateAll((lines) =>
      lines.map((line) => line.getAttribute('aria-label')).filter((name) => name !== null),
    );

test.describe('a phone 375 px wide', () => {
  test.use({ viewport: { width: 375, height: 812 }, hasTouch: true, isMobile: true });

  test("the Events picker and Live's picker keep the groups apart", async ({ page }) => {
    await page.goto('./#/events?show=detections');
    const segments = page.getByRole('radiogroup', { name: 'Show' });
    await expect(segments.locator('label')).toHaveText(['All', 'Detections']);
    // The saved filters' menu: None, then Shared (the public filters), a hairline before each.
    await page.getByRole('button', { name: /^Saved filter/ }).click();
    const menu = page.getByRole('menu', { name: 'Saved filters' });
    await expect(menu).toBeVisible();
    expect(await groupNames(page)).toEqual(['Shared']);
    // The Events page's commands, New filter and its conditions, are the menu's last rows, apart: one filter control.
    await expect(menu.getByRole('menuitem').last()).toHaveText(/^Edit conditions/);
    await expectNoSidewaysScroll(page, '#/events');
    await shoot(page, 'events-picker-375-dark');
    // The menu is a sheet over its button here.
    await page.keyboard.press('Escape');
    await expect(menu).toHaveCount(0);

    await goTo(page, '#/live');
    await expect(page.getByRole('radiogroup', { name: 'Show' })).toBeVisible();
    await page.getByRole('button', { name: /^Saved filter/ }).click();
    await expect(page.getByRole('menu', { name: 'Saved filters' })).toBeVisible();
    expect(await groupNames(page)).toEqual(['Shared']);
    await shoot(page, 'live-feed-picker-375-dark');
    await page.getByRole('menuitemradio', { name: 'Gate', exact: true }).click();
    await expect(page.getByRole('button', { name: /^Saved filter/ })).toHaveText('Gate');
    await expectNoSidewaysScroll(page, '#/live');
    await shoot(page, 'live-feed-gate-375-dark');
  });
});
