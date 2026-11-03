import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { findFlaws } from './flaws';
import { SCREENS, openMoreControls, type Screen } from './layout';

/*
 * The flaw sweep: every screen, at five widths, in both themes, looked over for overlapping
 * text, clipped text, boxes past their parents, escapes from the box they are positioned
 * against, and toolbars whose items do not share a centre (flaws.ts, findFlaws). A new flaw
 * fails here. An intended overlay is marked `data-overlay` in the source, or listed with its
 * reason in SWEEP_ALLOW (flaws.ts); a check is never loosened.
 */

const WIDTHS = [
  { width: 360, height: 740, touch: true },
  { width: 390, height: 844, touch: true },
  { width: 768, height: 1024, touch: true },
  { width: 1440, height: 900, touch: false },
  { width: 1920, height: 1080, touch: false },
];

const THREE_HOURS_AGO = Date.now() - 3 * 3_600_000;
const GRID_BAR = 'Controls of all cameras';

/** The screens that show the Live grid's time scale, with its event marks. */
const GRID_SCALE = new Set([
  '#/live',
  '#/timeline',
  '#/live (Playback)',
  '#/live (Playback, paused)',
  '#/live (View options)',
]);

/** A tab of a camera's panel, open and loaded. */
function panelTab(camera: string, name: string, tab: string): Screen {
  const panel = (page: Page) =>
    page.getByRole('dialog', { name }).or(page.getByRole('complementary', { name })).first();
  return {
    hash: `#/devices/${camera} (${tab})`,
    ready: (page) => panel(page).getByRole('tab', { name: tab, selected: true }),
    opens: async (page) => {
      await page.goto(`./#/devices/${camera}`);
      await panel(page).getByRole('tab', { name: tab }).click();
      await expect(panel(page).locator('[data-testid^="skeleton"]')).toHaveCount(0, {
        timeout: 15_000,
      });
    },
  };
}

/** Playback bars, playing and paused: states that are not a screen of their own in SCREENS. */
const EXTRA: readonly Screen[] = [
  {
    hash: '#/live/gate (Playback)',
    ready: (page) => page.getByRole('toolbar', { name: 'Controls of Gate' }),
    opens: async (page) => {
      await page.goto(`./#/live/gate?at=${String(THREE_HOURS_AGO)}`);
    },
  },
  {
    hash: '#/live (Playback)',
    ready: (page) => page.getByRole('toolbar', { name: GRID_BAR }),
    opens: async (page) => {
      await page.goto(`./#/live?at=${String(THREE_HOURS_AGO)}`);
    },
  },
  {
    // The mocked box has no picture for the one-camera view to pause; the grid's bar can.
    hash: '#/live (Playback, paused)',
    ready: (page) => page.getByText('Paused', { exact: true }),
    opens: async (page) => {
      await page.goto(`./#/live?at=${String(THREE_HOURS_AGO)}`);
      await page
        .getByRole('toolbar', { name: GRID_BAR })
        .getByRole('button', { name: 'Pause' })
        .click();
    },
  },
  // One open menu for each family of them: the bar's menu above its button, and the View options.
  {
    hash: '#/live/gate (Playback, speed menu)',
    ready: (page) => page.getByRole('menu', { name: 'Playback speed' }),
    opens: async (page) => {
      await page.goto(`./#/live/gate?at=${String(THREE_HOURS_AGO)}`);
      // The menu is placed when it opens: the fonts are in and the bar has its final rows first.
      await page.waitForLoadState('networkidle');
      await page.evaluate(() => document.fonts.ready);
      await page.getByRole('button', { name: /^Playback speed/ }).focus();
      await page.keyboard.press('ArrowUp');
    },
  },
  {
    // A clip range on the time scale and its commit bar ("Add to case" begins one at any width).
    hash: '#/live/gate (Playback, clip range)',
    ready: (page) => page.getByRole('group', { name: 'Clip' }),
    opens: async (page) => {
      await page.goto(`./#/live/gate?at=${String(THREE_HOURS_AGO)}`);
      // On an upright phone "Add to case" is behind the bar's "More controls" (PR 248).
      const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
      await openMoreControls(bar);
      await bar.getByRole('button', { name: 'Add to case' }).click();
      await expect(page.getByRole('group', { name: 'Clip' })).toBeVisible();
      // The tray stays open after the press; Escape shuts it and keeps the clip.
      const more = bar.getByRole('button', { name: 'More controls' });
      if ((await more.count()) > 0 && (await more.getAttribute('aria-expanded')) === 'true') {
        await page.keyboard.press('Escape');
        await expect(more).toHaveAttribute('aria-expanded', 'false');
      }
    },
  },
  // A camera's panel, each tab past the first (in SCREENS), and a PTZ camera's Zones: a dialog on
  // a narrow screen and a side panel on a wide one.
  ...(['Settings', 'Streams', 'Zones'] as const).map((tab) => panelTab('gate', 'Gate', tab)),
  panelTab('yard', 'Yard', 'Zones'),
  {
    hash: '#/live (View options)',
    ready: (page) => page.getByRole('dialog', { name: 'View options' }),
    opens: async (page) => {
      await page.goto('./#/live');
      // In the top bar; on a phone, a row of the Live header's "More Live options" menu (PR 244).
      const button = page.getByRole('button', { name: 'View options' });
      const more = page.getByRole('button', { name: 'More Live options' });
      await expect(button.or(more).first()).toBeVisible();
      if (await more.isVisible()) {
        await more.click();
        await page
          .getByRole('dialog', { name: 'More Live options' })
          .getByRole('button', { name: 'View options' })
          .click();
      } else {
        await button.click();
      }
    },
  },
];

for (const theme of ['light', 'dark'] as const) {
  for (const size of WIDTHS) {
    test.describe(`${String(size.width)} px, ${theme}`, () => {
      test.use({
        viewport: { width: size.width, height: size.height },
        hasTouch: size.touch,
        isMobile: size.touch,
      });

      for (const screen of [...SCREENS, ...EXTRA]) {
        test(`${screen.hash} has no overlapping, clipped or misaligned parts`, async ({ page }) => {
          await page.addInitScript((choice) => {
            window.localStorage.setItem('bullseye.theme', choice);
          }, theme);
          if (screen.opens) await screen.opens(page);
          else await page.goto(`./${screen.hash}`);
          // A camera's panel is a dialog on a narrow screen and a side panel on a wide one.
          const ready =
            screen.hash === '#/devices/gate'
              ? screen
                  .ready(page)
                  .or(page.getByRole('region', { name: 'Events' }))
                  .first()
              : screen.ready(page);
          await expect(ready).toBeVisible({ timeout: 20_000 });
          // The grid's scale (in view from 600 px) marks every camera's alerts, with a fold of
          // them at its end (PR 253): measured once the marks are in, never before.
          if (size.width >= 600 && GRID_SCALE.has(screen.hash)) {
            await expect(page.locator('[data-event-mark][data-count]').first()).toBeAttached();
          }
          await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
          // Let the entrance transitions end before the boxes are measured.
          await page.evaluate(() => document.fonts.ready);
          await page.evaluate(() =>
            Promise.all(
              document
                .getAnimations()
                .filter((animation) => animation.effect?.getTiming().iterations !== Infinity)
                .map((animation) => animation.finished.catch(() => undefined)),
            ),
          );

          const flaws = (await findFlaws(page)).map(
            (flaw) => `${flaw.check}: ${flaw.where} -- ${flaw.detail}`,
          );
          expect(flaws).toEqual([]);
        });
      }
    });
  }
}
