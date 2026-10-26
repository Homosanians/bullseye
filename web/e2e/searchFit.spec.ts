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
      const region = page.getByRole('region', { name: 'Search' });
      await expect(region.getByText(/^[\d,]+\+? results?$/)).toBeVisible();
      await expectFits(page, region, 'the header and the results');

      if (size.phone) {
        await page.getByRole('button', { name: /^Filters/ }).click();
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
