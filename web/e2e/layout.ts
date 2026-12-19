import type { Locator, Page } from '@playwright/test';
import { expect } from './fixtures';

export interface Screen {
  hash: string;
  /** What shows when the screen is there: waited for before it is measured. */
  ready: (page: Page) => Locator;
  /** For a screen that is a dialog: opens it from its area (instead of going to the address). */
  opens?: (page: Page) => Promise<void>;
}

const SETTINGS_SECTIONS: readonly (readonly [string, string])[] = [
  ['general', 'General'],
  ['recording', 'Recording'],
  ['storage', 'Storage & Retention'],
  ['cameras', 'Cameras'],
  ['intelligence', 'Intelligence'],
  ['notifications', 'Notifications'],
  ['users', 'Users & Access'],
  ['network', 'Network'],
  ['system', 'System'],
];

/** Every screen of the app: the areas, the one-camera view, a camera's panel, every section of Settings, Add camera. */
export const SCREENS: readonly Screen[] = [
  { hash: '#/live', ready: (page) => page.getByRole('list', { name: 'Cameras' }) },
  {
    hash: '#/live/gate',
    ready: (page) => page.getByRole('slider', { name: 'Time on the scale' }),
  },
  {
    hash: '#/timeline',
    // On an upright phone the scale is in the grid's Timeline sheet, opened by its button (PR 248).
    ready: (page) =>
      page
        .getByRole('slider', { name: 'Time on the scale' })
        .or(page.getByRole('button', { name: 'Timeline', exact: true }))
        .first(),
  },
  { hash: '#/events', ready: (page) => page.getByRole('region', { name: 'Events' }) },
  {
    hash: '#/events?show=all&range=24h',
    ready: (page) => page.getByRole('region', { name: 'Events' }),
  },
  // A saved filter with its editor, Notify me and Rules; the old Rules tab opens it.
  {
    hash: '#/events/rules/rule-gate',
    ready: (page) =>
      page.getByRole('region', { name: 'Events' }).getByText('Results', { exact: true }).first(),
  },
  {
    hash: '#/cases/shed-break-in',
    ready: (page) => page.getByRole('textbox', { name: 'Case title' }),
  },
  { hash: '#/devices', ready: (page) => page.getByRole('heading', { name: 'Cameras' }) },
  { hash: '#/devices/gate', ready: (page) => page.getByRole('dialog', { name: 'Gate' }) },
  { hash: '#/devices?view=grid', ready: (page) => page.getByRole('list', { name: 'Cameras' }) },
  {
    hash: '#/devices (Add camera)',
    ready: (page) => page.getByRole('dialog', { name: 'Add camera' }),
    opens: async (page) => {
      await page.goto('./#/devices');
      await page.getByRole('button', { name: 'Add camera' }).click();
    },
  },
  { hash: '#/cases', ready: (page) => page.getByRole('heading', { name: 'Cases' }) },
  { hash: '#/logs', ready: (page) => page.getByRole('region', { name: 'Logs' }) },
  {
    hash: '#/logs/audit',
    ready: (page) => page.getByRole('tab', { name: 'Audit', selected: true }),
  },
  {
    hash: '#/system',
    // A table from 600 px, cards under it (patterns/system.md, Per width): either has the cameras.
    ready: (page) => page.getByRole('region', { name: 'Cameras' }).getByText('Front door').first(),
  },
  // The public pages: no sign-in, no frame.
  {
    hash: '#/share/example-token',
    ready: (page) => page.getByRole('region', { name: 'Shared case' }),
  },
  {
    hash: '#/invite/example-token',
    ready: (page) => page.getByRole('region', { name: 'Invitation' }),
  },
  { hash: '#/settings', ready: (page) => page.getByRole('navigation', { name: 'Settings' }) },
  ...SETTINGS_SECTIONS.map(([id, label]): Screen => ({
    hash: `#/settings/${id}`,
    ready: (page) => page.getByRole('heading', { name: label }).first(),
  })),
];

/** Goes to a screen, waits until it shows, and checks it does not scroll sideways. */
export async function expectScreenFits(page: Page, screen: Screen) {
  if (screen.opens) await screen.opens(page);
  else await page.goto(`./${screen.hash}`);
  await expect(screen.ready(page)).toBeVisible();
  await expectNoSidewaysScroll(page, screen.hash);
}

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

/** The box of something that is on the screen; fails the test when it is not. */
export async function boxOf(locator: Locator) {
  const box = await locator.boundingBox();
  if (!box) throw new Error('The element has no box: it is not on the screen.');
  return box;
}

/**
 * A bar's rarer controls behind "⋯" in a tray (StageOverflow: the grid's bar on a phone held
 * upright, a narrow bar): opens it if it is there and shut, so that they can be pressed. One
 * camera's phone row keeps PTZ in the row and the PTZ bar over the picture; its "⋯" opens a sheet
 * of commands, not a tray, and is left shut.
 */
export async function openMoreControls(toolbar: Locator): Promise<void> {
  await expect(toolbar).toBeVisible();
  const more = toolbar.getByRole('button', { name: 'More controls' });
  if (!(await more.isVisible())) return;
  if ((await more.getAttribute('aria-haspopup')) === 'menu') return;
  if ((await more.getAttribute('aria-expanded')) !== 'true') await more.click();
}

/**
 * Presses a control of a bar by its name, wherever the bar keeps it: in the row, in the tray of
 * "⋯", or, on one camera's phone row, as a command of the sheet "⋯" opens.
 */
export async function pressOnBar(toolbar: Locator, name: string): Promise<void> {
  await openMoreControls(toolbar);
  const button = toolbar.getByRole('button', { name, exact: true });
  if (await button.isVisible()) {
    await button.click();
    return;
  }
  await toolbar.getByRole('button', { name: 'More controls' }).click();
  await toolbar.page().getByRole('menuitem', { name, exact: true }).click();
}

/**
 * Presses the bar's PTZ button: in the row on a phone held upright; a tray of
 * "⋯", if any, is opened for it, then shut again.
 */
export async function pressPtz(toolbar: Locator): Promise<void> {
  await openMoreControls(toolbar);
  await toolbar.getByRole('button', { name: 'PTZ', exact: true }).click();
  const more = toolbar.getByRole('button', { name: 'More controls' });
  if (
    (await more.isVisible()) &&
    (await more.getAttribute('aria-haspopup')) !== 'menu' &&
    (await more.getAttribute('aria-expanded')) === 'true'
  ) {
    await more.click();
  }
}

/**
 * The results' title with their count on the Events page ("Results 50+"): there once the first
 * page of results is.
 */
export function resultsTitle(region: Locator): Locator {
  return region.getByText(/^Results [\d,]+\+?$/);
}

/** Presses `button` until it is disabled, as a zoom button is at the last level. */
export async function pressToTheEnd(button: Locator) {
  await expect(async () => {
    if (await button.isEnabled()) await button.click({ timeout: 500 });
    await expect(button).toBeDisabled({ timeout: 100 });
  }).toPass({ intervals: [0] });
}
