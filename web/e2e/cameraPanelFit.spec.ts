import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * A camera's panel, every tab, at a phone's width (a sheet) and a desktop's (a 400 px side panel),
 * in both themes: nothing is wider than the panel, the page does not scroll sideways,
 * the last control of every card keeps the card's padding (--space-4) under it, and the picture
 * of a PTZ camera with no home ends its loading.
 */

const TABS = ['Overview', 'Settings', 'Streams', 'Zones'] as const;

const SIZES = [
  { width: 360, height: 740, touch: true },
  { width: 1280, height: 800, touch: false },
];

function panelOf(page: Page, name: string): Locator {
  return page.getByRole('dialog', { name }).or(page.getByRole('complementary', { name })).first();
}

async function openTab(page: Page, camera: string, name: string, tab: string) {
  await page.goto(`./#/devices/${camera}`);
  const panel = panelOf(page, name);
  await panel.getByRole('tab', { name: tab }).click();
  await expect(panel.getByRole('tab', { name: tab, selected: true })).toBeVisible();
  // Every tab ends its loading: its skeletons give way to the content before it is measured.
  await expect(panel.locator('[data-testid^="skeleton"]')).toHaveCount(0, {
    timeout: 15_000,
  });
  await page.evaluate(() => document.fonts.ready);
  return panel;
}

/** Elements of the panel past its right edge (or the window's), named for the report. */
async function pastThePanel(panel: Locator): Promise<string[]> {
  return panel.evaluate((root) => {
    const edge = Math.min(root.getBoundingClientRect().right, window.innerWidth);
    const scrolls = (element: Element) => {
      for (
        let at: Element | null = element.parentElement;
        at && at !== root;
        at = at.parentElement
      ) {
        const { overflowX } = getComputedStyle(at);
        if (overflowX === 'auto' || overflowX === 'scroll' || overflowX === 'hidden') return true;
      }
      return false;
    };
    const past: string[] = [];
    for (const element of root.querySelectorAll('*')) {
      const box = element.getBoundingClientRect();
      if (box.width === 0 || box.height === 0 || box.right <= edge + 1) continue;
      if (element.closest('.sr-only, [hidden], [aria-hidden="true"]')) continue;
      if (scrolls(element)) continue;
      const text = element.textContent.trim().slice(0, 30);
      past.push(
        `${element.tagName.toLowerCase()} "${text}" right ${String(Math.round(box.right))} > ${String(Math.round(edge))}`,
      );
      if (past.length >= 5) break;
    }
    return past;
  });
}

/** Cards whose last control sits closer than --space-4 to the card's bottom edge. */
async function cramped(panel: Locator): Promise<string[]> {
  return panel.evaluate((root) => {
    // The tokens as the page has them, never the card's own computed padding.
    const token = (name: string) => {
      const probe = document.createElement('div');
      probe.style.height = `var(${name})`;
      document.body.append(probe);
      const px = probe.getBoundingClientRect().height;
      probe.remove();
      return px;
    };
    const cardPadding = token('--space-4');
    // A card's own actions (SettingGroup footer) are a band under a hairline, --space-3 round
    // its row (settings.md, "A card's own actions"): its edge is the band's, not the card's.
    const footerPadding = token('--space-3');
    const out: string[] = [];
    const controls = 'button, input, select, textarea, [role="slider"], [role="switch"], a[href]';
    for (const card of root.querySelectorAll('section')) {
      const style = getComputedStyle(card);
      // A card draws its border; a plain group has none and keeps no padding.
      if (parseFloat(style.borderBottomWidth) === 0) continue;
      const shown = [...card.querySelectorAll(controls)].filter((one) => {
        const box = one.getBoundingClientRect();
        return box.width > 0 && box.height > 0 && !one.closest('[aria-hidden="true"]');
      });
      const last = shown.reduce<Element | null>(
        (low, one) =>
          low === null || one.getBoundingClientRect().bottom > low.getBoundingClientRect().bottom
            ? one
            : low,
        null,
      );
      if (!last) continue;
      const gap = card.getBoundingClientRect().bottom - last.getBoundingClientRect().bottom;
      const padding = last.closest('[class*="groupFooter"]') ? footerPadding : cardPadding;
      if (gap + 0.5 < padding) {
        const title = card.querySelector('h3')?.textContent ?? '';
        out.push(
          `"${title}": "${(last.getAttribute('aria-label') ?? last.textContent).trim().slice(0, 20)}" ${gap.toFixed(1)} px from the bottom, under ${String(padding)}`,
        );
      }
    }
    return out;
  });
}

for (const theme of ['light', 'dark'] as const) {
  for (const size of SIZES) {
    test.describe(`${String(size.width)} px, ${theme}`, () => {
      test.use({
        viewport: { width: size.width, height: size.height },
        hasTouch: size.touch,
        isMobile: size.touch,
      });
      test.beforeEach(async ({ page }) => {
        await page.addInitScript((choice) => {
          window.localStorage.setItem('bullseye.theme', choice);
        }, theme);
      });

      for (const [camera, name] of [
        ['gate', 'Gate'],
        ['yard', 'Yard'],
      ] as const) {
        for (const tab of TABS) {
          test(`${name}'s ${tab} tab fits the panel and its cards keep their padding`, async ({
            page,
          }) => {
            const panel = await openTab(page, camera, name, tab);
            if (tab === 'Zones') {
              await expect(panel.getByRole('button', { name: 'Add zone' })).toBeVisible();
            }
            expect(await pastThePanel(panel)).toEqual([]);
            expect(await cramped(panel)).toEqual([]);
            await expectNoSidewaysScroll(page, `#/devices/${camera} ${tab}`);
            if (tab === 'Zones' && process.env.SHOT_DIR) {
              await page.screenshot({
                path: `${process.env.SHOT_DIR}/zones-${camera}-${String(size.width)}-${theme}.png`,
                fullPage: true,
              });
            }
          });
        }
      }

      test('a PTZ camera with no home ends the picture loading', async ({ page }) => {
        const panel = await openTab(page, 'yard', 'Yard', 'Zones');
        const zones = panel.getByRole('region', { name: 'Zones' });
        await expect(
          zones.getByText('This camera has no home position', { exact: false }),
        ).toBeVisible();
        // The wait says nothing (README rule 24): it ends with the picture or the words why not.
        await expect(
          zones
            .getByRole('img', { name: 'The picture of Yard' })
            .or(
              zones.getByText(
                /^(The picture did not come|Nothing recorded yet|No picture recorded yet|Bullseye is busy|The picture could not be read)/,
              ),
            ),
        ).toBeVisible({ timeout: 20_000 });
      });
    });
  }
}
