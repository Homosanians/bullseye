import type { Page } from '@playwright/test';
import { expect } from './fixtures';

/** Every screen of the app, by address: the areas, the one-camera view, a camera's panel. */
export const SCREENS = [
  '#/live',
  '#/live/gate',
  '#/timeline',
  '#/search',
  '#/rules',
  '#/devices',
  '#/devices/gate',
  '#/devices?view=grid',
  '#/settings',
  '#/settings/recording',
  '#/settings/cameras',
  '#/logs',
];

/**
 * The page does not scroll sideways, and nothing is clipped at the right edge: no element that
 * shows reaches past the window unless it sits in a box that scrolls sideways by itself (a data
 * table, the thumbnail strip) or is itself out of sight.
 */
export async function expectNoSidewaysScroll(page: Page, where: string) {
  const report = await page.evaluate(() => {
    const width = window.innerWidth;
    const main = document.querySelector('main');
    const scrolls = (element: Element | null) => {
      for (let at = element; at && at !== document.body; at = at.parentElement) {
        const { overflowX } = getComputedStyle(at);
        if ((overflowX === 'auto' || overflowX === 'scroll') && at !== main) return true;
      }
      return false;
    };
    const past: string[] = [];
    for (const element of document.body.querySelectorAll('*')) {
      const box = element.getBoundingClientRect();
      if (box.width === 0 || box.height === 0 || box.right <= width + 1) continue;
      const style = getComputedStyle(element);
      if (style.visibility === 'hidden' || style.display === 'none') continue;
      if (element.closest('.sr-only, [hidden], svg, [aria-hidden="true"]')) continue;
      if (scrolls(element)) continue;
      past.push(
        `${element.tagName.toLowerCase()}.${(element.getAttribute('class') ?? '').slice(0, 40)}`,
      );
      if (past.length >= 5) break;
    }
    return {
      document: document.documentElement.scrollWidth,
      main: main ? main.scrollWidth - main.clientWidth : 0,
      width,
      past,
    };
  });
  expect(report.document, `${where}: the page is wider than the window`).toBeLessThanOrEqual(
    report.width,
  );
  expect(report.main, `${where}: the screen area scrolls sideways`).toBeLessThanOrEqual(0);
  expect(report.past, `${where}: elements past the right edge`).toEqual([]);
}
