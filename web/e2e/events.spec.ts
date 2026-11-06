import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * The Events page over the mocked box (the events page plan): Search and the feed as one page,
 * three columns on a wide screen, two at a mid width, one on a phone; old addresses land on the
 * same results; the selected result plays at once; a search kept is a view on the left.
 */

const NOW = new Date('2026-10-24T12:00:00Z');

async function open(page: Page, address: string) {
  await page.clock.setFixedTime(NOW);
  await page.goto(address);
  const region = page.getByRole('region', { name: 'Events' });
  await expect(region.getByText(/^[\d,]+\+? results?$/)).toBeVisible();
  return region;
}

const LAYOUTS = [
  { width: 360, layout: 'narrow' },
  { width: 768, layout: 'mid' },
  { width: 1280, layout: 'wide' },
  { width: 1600, layout: 'wide' },
] as const;

for (const { width, layout } of LAYOUTS) {
  test.describe(`at ${String(width)} px`, () => {
    test.use({ viewport: { width, height: 900 }, hasTouch: width < 600, isMobile: width < 600 });

    test('an old search link opens the same results, laid out for the width', async ({ page }) => {
      const region = await open(page, './#/search?tab=events&range=7d&camera=gate');
      await expect(page).toHaveURL(/#\/events\?show=all&range=7d&camera=gate$/);
      await expect(region.locator('[data-layout]')).toHaveAttribute('data-layout', layout);
      await expect(region.getByRole('button', { name: 'Remove Gate' })).toBeVisible();
      await expectNoSidewaysScroll(page, `#/events at ${String(width)} px`);

      const rows = region.locator('section[aria-label] > ul > li');
      if (layout === 'narrow') {
        // A phone: the results, the filter sheet, and a result opens the player's sheet.
        await expect(page.getByRole('complementary', { name: 'Player' })).toHaveCount(0);
        await page.getByRole('button', { name: /^Filters/ }).click();
        await expect(page.getByRole('dialog', { name: 'Filters' })).toBeVisible();
        await page.getByRole('button', { name: /^Show / }).click();
        await rows.first().getByRole('button').first().click();
        await expect(page.getByRole('dialog', { name: 'Gate' })).toBeVisible();
        await expectNoSidewaysScroll(page, `#/events with the player at ${String(width)} px`);
        return;
      }
      // Wider: the first result is selected and plays at once, its details under it.
      const pane = page.getByRole('complementary', { name: 'Player' });
      await expect(pane.getByRole('region', { name: 'Gate' })).toBeVisible();
      await expect(rows.first()).toHaveAttribute('aria-current', 'true');
      await expect(pane.getByText('When')).toBeVisible();
      await expect(pane.getByRole('toolbar', { name: 'Player' })).toBeVisible();
      // In the results Down moves the selection and the focus with it; the player follows.
      await rows.first().getByRole('button').first().focus();
      await page.keyboard.press('ArrowDown');
      await expect(rows.nth(1)).toHaveAttribute('aria-current', 'true');
      await expect(rows.nth(1).getByRole('button').first()).toBeFocused();
      await page.keyboard.press('ArrowUp');
      await expect(rows.first()).toHaveAttribute('aria-current', 'true');
      if (layout === 'wide') {
        await expect(region.getByRole('navigation', { name: 'Lists' })).toBeVisible();
        // The page fills the width: the player's column reaches the right edge.
        const box = await pane.boundingBox();
        if (!box) throw new Error('the player has no box');
        expect(box.x + box.width).toBeGreaterThan(width - 4);
        expect(box.width).toBeGreaterThanOrEqual(400);
      }
    });
  });
}

test.describe('on a wide screen', () => {
  // No list chosen before on this browser: the Alerts page opened on Alerts.
  test.use({ viewport: { width: 1600, height: 1000 }, feedChoice: null });

  test('an old alerts link opens the alerts, and the owner search plays at once and is kept as a view, on the left and on Live', async ({
    page,
  }) => {
    const region = await open(page, './#/alerts');
    await expect(page).toHaveURL(/#\/events\?show=alerts$/);
    const lists = region.getByRole('navigation', { name: 'Lists' });
    await expect(lists.getByRole('button', { name: 'Alerts' })).toHaveAttribute(
      'aria-current',
      'true',
    );

    // The owner's walk, on the mock (it has no Dune footage: Gate stands in): a search on All
    // events for Gate, Person, yesterday.
    await lists.getByRole('button', { name: 'All events' }).click();
    await page.getByRole('combobox', { name: 'Time' }).click();
    await page.getByRole('option', { name: 'Yesterday' }).click();
    const filters = region.getByRole('region', { name: 'Event filters' });
    await filters.getByRole('checkbox', { name: 'All cameras' }).click();
    await filters.getByRole('checkbox', { name: 'Gate', exact: true }).click();
    await filters.getByRole('checkbox', { name: 'Camera alarms', exact: true }).click();
    await filters.getByRole('checkbox', { name: 'Vehicle, Camera analytics' }).click();
    await expect(page).toHaveURL(/#\/events\?show=all&range=yesterday&camera=gate&/);
    // All events cannot hold a view yet: Save is there, off, and says why.
    await region.getByRole('button', { name: 'View' }).click();
    await expect(page.getByRole('menuitem', { name: 'Save as view' })).toHaveAttribute(
      'aria-disabled',
      'true',
    );
    await page.keyboard.press('Escape');
    // Detections keeps the search; its first result plays at once.
    await lists.getByRole('button', { name: 'Detections' }).click();
    await expect(page).toHaveURL(/#\/events\?show=detections&range=yesterday&camera=gate&/);
    await expect(page).toHaveURL(/type=onvif_profile_m\.person/);
    const rows = region.locator('section[aria-label] > ul > li');
    await expect(rows.first()).toHaveAttribute('aria-current', 'true');
    const pane = page.getByRole('complementary', { name: 'Player' });
    await expect(pane.getByRole('region', { name: 'Gate' })).toBeVisible();
    await expect(pane.getByText('Person').first()).toBeVisible();

    // "Save as view" keeps it as a list of its own (a filter after F5), current on the left.
    await region.getByRole('button', { name: 'View' }).click();
    await page.getByRole('menuitem', { name: 'Save as view' }).click();
    const dialog = page.getByRole('dialog', { name: 'Save as view' });
    await dialog.getByRole('textbox', { name: 'Name' }).fill('Gate people');
    await dialog.getByRole('button', { name: 'Save' }).click();
    await expect(lists.getByRole('button', { name: 'Gate people' })).toHaveAttribute(
      'aria-current',
      'true',
    );
    // A view keeps no time: the time stays a condition over it.
    await expect(page).toHaveURL(/#\/events\?view=[^&]+&range=yesterday$/);

    // It is a feed tab on Live too: the Feed picker beside the camera's timeline offers it.
    await page.goto('./#/live/gate');
    const time = page.getByRole('region', { name: 'Time' });
    await time.getByRole('tab', { name: 'Feed' }).click();
    await expect(
      time.getByRole('combobox', { name: 'Show' }).or(time.getByRole('group', { name: 'Show' })),
    ).toBeVisible();
    await time.getByRole('combobox', { name: 'Show' }).click();
    await expect(page.getByRole('option', { name: 'Gate people' })).toBeVisible();
  });
});

test.describe('for a user who may watch live only', () => {
  test.use({ viewport: { width: 1280, height: 900 } });

  test('the alerts open with no player: the details and the way to live', async ({ page }) => {
    const asked: string[] = [];
    page.on('request', (request) => {
      asked.push(new URL(request.url()).pathname);
    });
    const region = await open(page, './?as=live#/events?show=alerts');
    const pane = page.getByRole('complementary', { name: 'Player' });
    await expect(pane.getByText('Live view only for this camera.')).toBeVisible();
    await expect(pane.getByRole('link', { name: 'Go to live' })).toBeVisible();
    await expect(pane.getByText('When')).toBeVisible();
    await expect(pane.locator('video')).toHaveCount(0);
    await expect(region.locator('section[aria-label] > ul > li').first()).toHaveAttribute(
      'aria-current',
      'true',
    );
    expect(asked.filter((path) => /coverage|\/clip|\/play/.test(path))).toEqual([]);
  });
});
