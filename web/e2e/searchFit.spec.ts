import type { Locator, Page } from '@playwright/test';
import { fontsReady } from './boxes';
import { expect, test } from './fixtures';
import { findFlaws } from './flaws';
import { expectNoSidewaysScroll } from './layout';

/*
 * Nothing on the Search screen runs past its box, on a phone and on a desktop: the header row
 * (Time, Filters, the view switch, the custom range words and Change), the filters (the sheet on
 * a phone, the column on a desktop: the camera search, the camera list, the event types, Clear),
 * the custom range dialog, and the results as rows and as cards. A camera with the longest name
 * the box allows is in the list and in every result.
 */

const NOW = new Date('2026-10-24T12:00:00Z');
const LONG_NAME = 'Loading bay north entrance gate camera with a very long name 01';

async function renameGate(page: Page) {
  await page.goto('./#/devices');
  await page.getByRole('button', { name: 'Gate', exact: true }).first().click();
  await page.getByRole('button', { name: 'Rename' }).click();
  const dialog = page.getByRole('dialog', { name: 'Rename camera' });
  await dialog.getByRole('textbox', { name: 'Name' }).fill(LONG_NAME);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('heading', { name: LONG_NAME })).toBeVisible();
}

/** Every control that shows inside `scope` keeps its box inside its parent's and the window. */
async function expectControlsInside(scope: Locator, where: string) {
  const out = await scope.evaluate((root) => {
    const width = window.innerWidth;
    const found: string[] = [];
    const controls = root.querySelectorAll(
      'button, input, select, textarea, [role="combobox"], [role="radio"], a[href]',
    );
    for (const control of controls) {
      const box = control.getBoundingClientRect();
      if (box.width === 0 || box.height === 0) continue;
      const style = getComputedStyle(control);
      if (style.visibility === 'hidden' || control.closest('.sr-only, [hidden]')) continue;
      // A row that scrolls sideways on purpose (a phone's chips) holds controls past
      // its edge: they are scrolled to, not cut off.
      let scrolled = false;
      for (let up = control.parentElement; up && up !== root.parentElement; up = up.parentElement) {
        const overflow = getComputedStyle(up).overflowX;
        if ((overflow === 'auto' || overflow === 'scroll') && up.scrollWidth > up.clientWidth + 1) {
          scrolled = true;
          break;
        }
      }
      if (scrolled) continue;
      // An input drawn as a custom box (a checkbox, a radio) is measured by its label.
      const measured =
        control instanceof HTMLInputElement && style.appearance === 'none'
          ? (control.closest('label') ?? control)
          : control;
      const rect = measured.getBoundingClientRect();
      // The margin box: a touch target drawn past its layout box by a negative margin is intended.
      const margins = getComputedStyle(measured);
      const own = {
        left: rect.left - parseFloat(margins.marginLeft),
        right: rect.right + parseFloat(margins.marginRight),
      };
      const parent = measured.parentElement;
      if (!parent) continue;
      const holder = parent.getBoundingClientRect();
      const name = `${control.tagName.toLowerCase()} "${(control.getAttribute('aria-label') ?? control.textContent).trim().slice(0, 30)}"`;
      if (rect.right > width + 1 || rect.left < -1) found.push(`${name} leaves the window`);
      if (own.right > holder.right + 1 || own.left < holder.left - 1) {
        found.push(
          `${name} leaves its parent by ${String(Math.round(own.right - holder.right))} px`,
        );
      }
    }
    return found;
  });
  expect(out, where).toEqual([]);
}

async function expectFits(page: Page, scope: Locator, where: string) {
  // The boxes at rest: a result under the pointer (left there by the last click, as after
  // renameGate) grows its picture over its neighbours on purpose (87d76eb1), and that is no flaw.
  await page.mouse.move(0, 0);
  await page.evaluate(() =>
    Promise.all(
      document
        .getAnimations()
        .filter((animation) => animation.effect?.getTiming().iterations !== Infinity)
        .map((animation) => animation.finished.catch(() => undefined)),
    ),
  );
  await fontsReady(page);
  await expectControlsInside(scope, where);
  await expectNoSidewaysScroll(page, where);
  expect(await findFlaws(page), where).toEqual([]);
}

for (const size of [
  { width: 360, height: 740, phone: true },
  { width: 1280, height: 800, phone: false },
]) {
  test.describe(`at ${String(size.width)} px`, () => {
    test.use({ viewport: { width: size.width, height: size.height }, hasTouch: size.phone });

    test('the header, the filters, the custom range and the results stay inside their boxes', async ({
      page,
    }) => {
      await page.clock.setFixedTime(NOW);
      await renameGate(page);

      await page.goto('./#/search?tab=events&range=24h&camera=gate');
      const region = page.getByRole('region', { name: 'Events' });
      await expect(region.getByText(/^[\d,]+\+? results?$/)).toBeVisible();
      await expectFits(page, region, 'the header and the results');

      if (size.phone) {
        // One filter control on a phone: the conditions are the saved filters' menu's last row.
        await page.getByRole('button', { name: /^Saved filter/ }).click();
        await page.getByRole('menuitem', { name: /^Edit conditions/ }).click();
        const sheet = page.getByRole('dialog', { name: 'Filters' });
        await expect(sheet.getByRole('checkbox', { name: LONG_NAME })).toBeVisible();
        await expectFits(page, sheet, 'the filters sheet');
        await sheet.getByRole('button', { name: 'Close' }).click();
      } else {
        const column = region.getByRole('region', { name: 'Event filters' });
        await expect(column.getByRole('checkbox', { name: LONG_NAME })).toBeVisible();
        await expectFits(page, column, 'the filter column');
        // The other view of the results: rows.
        // The radio is visually hidden inside its segment: the segment is what a person clicks.
        const list = region.getByRole('radio', { name: 'List', exact: true });
        await region
          .locator('label', { has: page.getByRole('radio', { name: 'List', exact: true }) })
          .click();
        await expect(list).toBeChecked();
        await expectFits(page, region, 'the results as rows');
      }

      // A custom range: its words and Change in the header, then the dialog.
      await page.goto(
        `./#/search?tab=events&range=custom&from=${String(NOW.getTime() - 26 * 3_600_000)}&to=${String(NOW.getTime())}&camera=gate`,
      );
      await expect(region.getByRole('button', { name: 'Change' })).toBeVisible();
      await expectFits(page, region, 'the custom range words');
      await region.getByRole('button', { name: 'Change' }).click();
      const dialog = page.getByRole('dialog', { name: 'Custom time' });
      await expect(dialog.getByRole('button', { name: 'Apply' })).toBeVisible();
      await expectFits(page, dialog, 'the custom range dialog');
    });
  });
}

/** The box of a result's picture and of the list's visible box, and whether the list scrolls sideways. */
async function measureGrowth(picture: Locator) {
  return picture.evaluate((node) => {
    let list = node.parentElement;
    while (list && !/auto|scroll/.test(getComputedStyle(list).overflowY)) list = list.parentElement;
    if (!list) throw new Error('no scrolling list');
    const box = node.getBoundingClientRect();
    const room = list.getBoundingClientRect();
    return {
      width: box.width,
      inside:
        box.left >= room.left + list.clientLeft - 1 &&
        box.top >= room.top + list.clientTop - 1 &&
        box.right <= room.left + list.clientLeft + list.clientWidth + 1 &&
        box.bottom <= room.top + list.clientTop + list.clientHeight + 1,
      sideways: list.scrollWidth - list.clientWidth,
      height: list.scrollHeight,
    };
  });
}

/** Hovers a picture: it grows, stays inside the list's visible box and makes nothing scroll. */
async function expectGrowsInside(page: Page, picture: Locator, where: string) {
  const before = await measureGrowth(picture);
  await picture.hover();
  await expect
    .poll(async () => (await measureGrowth(picture)).width, { message: `${where} grows` })
    .toBeGreaterThan(before.width * 1.1);
  // Once the transition has ended: two reads in a row agree.
  let grown = await measureGrowth(picture);
  await expect
    .poll(async () => {
      const next = await measureGrowth(picture);
      const steady = Math.abs(next.width - grown.width) < 0.5;
      grown = next;
      return steady;
    })
    .toBe(true);
  expect(grown.inside, `${where} stays inside the list`).toBe(true);
  expect(grown.sideways, `${where} makes the list scroll sideways`).toBeLessThanOrEqual(0);
  expect(grown.height, `${where} makes the list longer`).toBe(before.height);
  await expectNoSidewaysScroll(page, where);
  await page.mouse.move(0, 0);
  await expect.poll(async () => (await measureGrowth(picture)).width).toBeCloseTo(before.width, 0);
}

test.describe('at 1280 px with a mouse', () => {
  test.use({ viewport: { width: 1280, height: 800 } });

  test('a result picture under the pointer grows and stays inside the list', async ({ page }) => {
    await page.clock.setFixedTime(NOW);
    await page.goto('./#/search');
    const region = page.getByRole('region', { name: 'Events' });
    const cards = region.locator('section[aria-label] > ul > li');
    await expect(cards.locator('[data-still="picture"] img').first()).toBeVisible();

    // The last card of the first row: at the right edge of the list.
    const edge = await cards.evaluateAll((items) => {
      const firstTop = Math.round(items[0]?.getBoundingClientRect().top ?? 0);
      let last = 0;
      items.forEach((item, at) => {
        if (Math.round(item.getBoundingClientRect().top) === firstTop) last = at;
      });
      return last;
    });
    expect(edge, 'the grid has more than one column').toBeGreaterThan(0);
    const card = cards.nth(edge);
    await expect(card.locator('[data-still="picture"] img')).toBeVisible();
    await expectGrowsInside(page, card.locator('[class*="cardPicture"]'), 'the edge card');

    // The rows of the list.
    await region
      .locator('label', { has: page.getByRole('radio', { name: 'List', exact: true }) })
      .click();
    const row = region.locator('li[data-event-id] [data-still="picture"]').first();
    await expect(row.locator('img')).toBeVisible();
    await expectGrowsInside(page, row, 'the first row');
  });
});
