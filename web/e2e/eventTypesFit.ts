import type { Locator, Page } from '@playwright/test';
import { expect } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * The event types table (`CheckboxTree` with `nameHeading`) read as the eye reads it: by what is
 * drawn, not by the boxes of the elements. A label squeezed narrower than its words lets them run
 * under the (i) and the fold chevron beside it while its own box still looks tidy (owner,
 * 2026-11-03, a phone screenshot), so words are measured line by line with a range, and a button
 * by its icon (on touch an (i)'s 44 px button reaches over its neighbours by design).
 */

/** The most the centres of two neighbouring box columns may be apart, in pixels. */
export const MOST_COLUMN_GAP_PX = 56;

/** Every way the table is drawn badly, in words; empty when it is fine. */
export function tableFlaws(table: Locator) {
  return table.evaluate((tree, mostGap) => {
    const flaws: string[] = [];
    const words = (element: Element) => {
      const range = document.createRange();
      range.selectNodeContents(element);
      return [...range.getClientRects()].filter((rect) => rect.width > 0 && rect.height > 0);
    };
    // What a control draws: an icon's ink, a link's words, a checkbox's box.
    const ink = (control: Element) => {
      const icon = control.querySelector('svg');
      if (icon) return [icon.getBoundingClientRect()];
      if (control.tagName === 'A') return words(control);
      return [control.getBoundingClientRect()];
    };
    const meet = (a: DOMRect, b: DOMRect) =>
      Math.min(a.right, b.right) - Math.max(a.left, b.left) > 1 &&
      Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 1;
    const lines = (rects: DOMRect[]) => {
      const tops: number[] = [];
      for (const rect of [...rects].sort((a, b) => a.top - b.top)) {
        if (!tops.some((top) => Math.abs(top - rect.top) < rect.height / 2)) tops.push(rect.top);
      }
      return tops.length;
    };
    const nameOf = (element: Element) =>
      element.getAttribute('aria-label') ?? element.textContent.trim();
    const edge = tree.getBoundingClientRect();
    const outside = (rect: DOMRect) => rect.left < edge.left - 1 || rect.right > edge.right + 1;

    // The header row: no header's words or (i) runs into another column's, or past the table.
    const head = tree.firstElementChild;
    const cells = [...(head?.children ?? [])].map((cell) => ({
      name: cell.querySelector('[id$="-label"]')?.textContent.trim() ?? '',
      marks: [
        ...[...cell.querySelectorAll('[id$="-label"]')].flatMap(words),
        ...[...cell.querySelectorAll('button')].flatMap(ink),
      ],
    }));
    cells.forEach((cell, at) => {
      for (const other of cells.slice(at + 1)) {
        if (cell.marks.some((a) => other.marks.some((b) => meet(a, b)))) {
          flaws.push(`header "${cell.name}" runs into "${other.name}"`);
        }
      }
      if (cell.marks.some(outside)) flaws.push(`header "${cell.name}" reaches past the table`);
    });

    for (const row of tree.querySelectorAll('li > div')) {
      const label = row.querySelector('label[for]');
      if (!label) continue;
      const name = label.textContent.trim();
      // The lines that show: a name too long for two ends in an ellipsis, its words in its title.
      const shown = label.getBoundingClientRect();
      const text = words(label).filter((rect) => rect.top < shown.bottom - 1);
      if (lines(text) === 2 && !label.getAttribute('title')) {
        const clipped = label.scrollHeight > label.clientHeight + 1;
        if (clipped) flaws.push(`"${name}" is cut short without its words in a title`);
      }
      if (lines(text) > 2) flaws.push(`"${name}" takes ${String(lines(text))} lines`);
      if (text.some(outside)) flaws.push(`"${name}" reaches past the table`);
      // Every control of the row: the (i), the fold chevron, the boxes and "By zone".
      const controls = [...row.querySelectorAll('button, input, a')]
        .filter((control) => !label.contains(control))
        .map((control) => ({ name: nameOf(control), ink: ink(control) }))
        .filter((control) => control.ink.some((rect) => rect.width > 0));
      controls.forEach((control, at) => {
        if (control.ink.some((a) => text.some((b) => meet(a, b)))) {
          flaws.push(`${control.name} is drawn over "${name}"`);
        }
        for (const other of controls.slice(at + 1)) {
          if (control.ink.some((a) => other.ink.some((b) => meet(a, b)))) {
            flaws.push(`${control.name} is drawn over ${other.name}`);
          }
        }
        if (control.ink.some(outside)) flaws.push(`${control.name} reaches past the table`);
      });
      // The boxes' columns, close together at the right.
      const centres = [...row.querySelectorAll('input[type="checkbox"], a')]
        .map((box) => box.getBoundingClientRect())
        .map((box) => box.left + box.width / 2)
        .sort((a, b) => a - b);
      centres.slice(1).forEach((centre, at) => {
        const gap = centre - (centres[at] ?? centre);
        if (gap > mostGap) {
          flaws.push(`"${name}": two box columns ${String(Math.round(gap))} px apart`);
        }
      });
    }
    if (tree.scrollWidth > tree.clientWidth + 1) flaws.push('the table scrolls sideways');
    return flaws;
  }, MOST_COLUMN_GAP_PX);
}

/** The table fits its room: nothing drawn over anything, short lines, close columns, no sideways scroll. */
export async function expectTableFits(page: Page, table: Locator, where: string) {
  await expect(table.getByRole('checkbox', { name: 'Detect Motion', exact: true })).toBeVisible();
  await page.evaluate(() => document.fonts.ready);
  if (process.env.SHOT_DIR) {
    const file = where.replace(/[^A-Za-z0-9]+/g, '-');
    await table.screenshot({ path: `${process.env.SHOT_DIR}/event-types-${file}.png` });
  }
  expect(await tableFlaws(table), where).toEqual([]);
  await expectNoSidewaysScroll(page, where);
}

/** Settings › Events' table. */
export async function openGlobalTable(page: Page) {
  await page.goto('./#/settings/events');
  return page.getByRole('group', { name: 'Event types' });
}

/** Gate's panel: a side panel at a desk, a dialog on a phone. */
export function gatePanel(page: Page) {
  return page
    .getByRole('dialog', { name: 'Gate' })
    .or(page.getByRole('complementary', { name: 'Gate' }));
}

/** The Events group of Gate's panel. */
export async function openCameraTable(page: Page) {
  await page.goto('./#/settings/cameras/gate/settings');
  return gatePanel(page).getByRole('region', { name: 'Events' }).getByRole('group', {
    name: 'Event types',
  });
}

/**
 * Gate's table at its widest: its own Alert and Detect values, so the Alert header carries its
 * mark and reset and a row its own reset, saved.
 */
export async function overrideGate(page: Page, table: Locator) {
  await table.getByRole('checkbox', { name: 'Alert Motion', exact: true }).check();
  await table.getByRole('checkbox', { name: 'Detect Tamper', exact: true }).uncheck();
  await gatePanel(page).getByRole('button', { name: 'Save' }).click();
  await expect(
    table.getByRole('button', { name: /^Use the global value for Alert/ }),
  ).toBeVisible();
}
