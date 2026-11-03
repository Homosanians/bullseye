import type { Locator, Page } from '@playwright/test';
import { expect } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * The event types table (`CheckboxTree` with `nameHeading`) read as the eye reads it: by what is
 * drawn, not by the boxes of the elements. A label squeezed narrower than its words lets them run
 * under the (i) and the fold chevron beside it while its own box still looks tidy (owner,
 * 2026-11-03, a phone screenshot), so words are measured line by line with a range, and a button
 * by its icon (on touch an (i)'s 44 px button reaches over its neighbours by design).
 *
 * The headers are words only, and the columns' help, the Alert list's mark and its reset sit on
 * the title's line at its right (on PR 51's one-line headers: "It cant stay the
 * same, layout shifted"). A name wraps only between words, on two lines at most.
 */

/** The most the centres of two neighbouring box columns may be apart, in pixels. */
export const MOST_COLUMN_GAP_PX = 56;

/** The most lines a name takes; longer ends in an ellipsis, its words in its title. */
const MOST_NAME_LINES = 2;

/** Every way the table is drawn badly, in words; empty when it is fine. */
export function tableFlaws(table: Locator) {
  return table.evaluate(
    (tree, [mostGap, mostLines]) => {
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
      // On its line at its right: what follows a word stands level with it, after its end.
      const besideRight = (what: DOMRect, word: DOMRect[]) => {
        const middle = what.top + what.height / 2;
        const top = Math.min(...word.map((rect) => rect.top));
        const bottom = Math.max(...word.map((rect) => rect.bottom));
        const right = Math.max(...word.map((rect) => rect.right));
        return middle >= top && middle <= bottom && what.left >= right - 1;
      };
      /*
       * Where a name's lines break: each line must end at a space (or a hyphen in the words), never
       * inside a word. Measured a character at a time over the label's text.
       */
      const midWordBreaks = (label: Element, bottom: number) => {
        const chars: { char: string; top: number }[] = [];
        const walker = document.createTreeWalker(label, NodeFilter.SHOW_TEXT);
        for (let node = walker.nextNode(); node; node = walker.nextNode()) {
          const text = node.textContent ?? '';
          for (let at = 0; at < text.length; at += 1) {
            const range = document.createRange();
            range.setStart(node, at);
            range.setEnd(node, at + 1);
            const rect = [...range.getClientRects()].find((box) => box.height > 0);
            if (rect && rect.top < bottom - 1) chars.push({ char: text[at] ?? '', top: rect.top });
          }
        }
        const breaks: string[] = [];
        chars.slice(1).forEach((next, at) => {
          const last = chars[at];
          if (!last || next.top - last.top < 2) return;
          if (!/[\s-]/.test(last.char) && !/\s/.test(next.char)) {
            breaks.push(`${last.char}|${next.char}`);
          }
        });
        return breaks;
      };

      // The header row: the name's header first, then one word a column, with no icon at all.
      const head = tree.firstElementChild;
      const cells = [...(head?.children ?? [])].map((cell) => ({
        name: cell.querySelector('[id$="-label"]')?.textContent.trim() ?? '',
        cell,
        marks: [...cell.querySelectorAll('[id$="-label"]')].flatMap(words),
      }));
      cells.forEach((cell, at) => {
        for (const other of cells.slice(at + 1)) {
          if (cell.marks.some((a) => other.marks.some((b) => meet(a, b)))) {
            flaws.push(`header "${cell.name}" runs into "${other.name}"`);
          }
        }
        if (cell.marks.some(outside)) flaws.push(`header "${cell.name}" reaches past the table`);
        if (lines(cell.marks) > 1) flaws.push(`header "${cell.name}" wraps`);
        if (/\s/.test(cell.name)) flaws.push(`header "${cell.name}" is more than one word`);
        const icons = cell.cell.querySelectorAll('button, svg, [data-setting-mark="shown"]');
        if (icons.length > 0) flaws.push(`header "${cell.name}" has an icon`);
      });

      // The title over the table: its (i), the Alert list's mark and reset on its line, at its right.
      const section = tree.closest('section');
      const title = section?.querySelector('h1, h2, h3, h4');
      const titleHead = title?.parentElement;
      if (title && titleHead) {
        const titleWords = words(title);
        for (const mark of titleHead.querySelectorAll('button, [data-setting-mark="shown"]')) {
          if (title.contains(mark)) continue;
          for (const rect of ink(mark)) {
            if (!besideRight(rect, titleWords)) {
              flaws.push(`${nameOf(mark) || 'the mark'} is not on the title's line at its right`);
            }
          }
        }
      } else {
        flaws.push('the table has no title over it');
      }

      for (const row of tree.querySelectorAll('li > div')) {
        const label = row.querySelector('label[for]');
        if (!label) continue;
        const name = label.textContent.trim();
        // The lines that show: a name too long for two ends in an ellipsis, its words in its title.
        const shown = label.getBoundingClientRect();
        const text = words(label).filter((rect) => rect.top < shown.bottom - 1);
        if (lines(text) === mostLines && !label.getAttribute('title')) {
          const clipped = label.scrollHeight > label.clientHeight + 1;
          if (clipped) flaws.push(`"${name}" is cut short without its words in a title`);
        }
        if (lines(text) > mostLines) flaws.push(`"${name}" takes ${String(lines(text))} lines`);
        if (text.some(outside)) flaws.push(`"${name}" reaches past the table`);
        for (const where of midWordBreaks(label, shown.bottom)) {
          flaws.push(`"${name}" breaks inside a word (${where})`);
        }
        // A group: its fold chevron at the row's start, its (i) on the name's line at its right.
        const fold = row.querySelector('button[aria-expanded]');
        if (fold) {
          const chevron = ink(fold)[0];
          if (chevron && chevron.right > Math.min(...text.map((rect) => rect.left)) + 1) {
            flaws.push(`${nameOf(fold)} is not before "${name}"`);
          }
          for (const tip of row.querySelectorAll('button[aria-label^="More about"]')) {
            if (!ink(tip).every((rect) => besideRight(rect, text))) {
              flaws.push(`${nameOf(tip)} is not on the line of "${name}"`);
            }
          }
        }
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
      // Nothing scrolls sideways for the table: the scroller that holds it is asked (a touch
      // target may reach into the padding around the table; what is drawn is checked above).
      for (let box: Element | null = tree; box; box = box.parentElement) {
        const scrolls =
          box === tree || ['auto', 'scroll'].includes(getComputedStyle(box).overflowX);
        if (scrolls && box.scrollWidth > box.clientWidth + 1) {
          flaws.push(
            box === tree
              ? 'the table scrolls sideways'
              : 'the table makes its panel scroll sideways',
          );
          break;
        }
      }
      return flaws;
    },
    [MOST_COLUMN_GAP_PX, MOST_NAME_LINES] as const,
  );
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
 * Gate's table at its widest: its own Alert and Detect values, so the title carries the Alert
 * list's mark and reset and a row its own reset, saved.
 */
export async function overrideGate(page: Page, table: Locator) {
  await table.getByRole('checkbox', { name: 'Alert Motion', exact: true }).check();
  await table.getByRole('checkbox', { name: 'Detect Tamper', exact: true }).uncheck();
  await gatePanel(page).getByRole('button', { name: 'Save' }).click();
  await expect(
    gatePanel(page)
      .getByRole('region', { name: 'Events' })
      .getByRole('button', { name: /^Use the global value for Alert/ }),
  ).toBeVisible();
}
