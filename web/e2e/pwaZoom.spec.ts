import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { SCREENS, expectNoSidewaysScroll, expectScreenFits } from './layout';

/*
 * The installed app on a phone does not zoom or slide by accident: every text
 * field is 16 px or more on a touch screen (iOS zooms into a smaller one and stays zoomed), the
 * frame takes no double-tap zoom, and no screen, tab of a screen or focused field pans sideways at
 * the three common phone widths. Project `mobile` (playwright.config.ts): a touch screen.
 */

const FIELDS =
  'input:not([type="checkbox"], [type="radio"], [type="range"], [type="file"], [type="hidden"], [type="button"], [type="submit"], [type="color"]), textarea, select, [contenteditable="true"]';

/** The type size of every text field that shows, with where it is. */
async function fieldSizes(page: Page): Promise<{ field: string; px: number }[]> {
  return page.evaluate((selector) => {
    return [...document.querySelectorAll<HTMLElement>(selector)]
      .filter((field) => field.getClientRects().length > 0)
      .map((field) => ({
        field: `${field.tagName.toLowerCase()}[${field.getAttribute('name') ?? field.getAttribute('aria-label') ?? field.id}]`,
        px: parseFloat(getComputedStyle(field).fontSize),
      }));
  }, FIELDS);
}

async function expectFieldsBigEnough(page: Page, where: string) {
  const small = (await fieldSizes(page)).filter((field) => field.px < 16);
  expect(small, `${where}: text fields under 16 px (iOS zooms into them)`).toEqual([]);
}

for (const width of [360, 390, 430]) {
  test.describe(`at ${String(width)} px`, () => {
    test.use({ viewport: { width, height: 800 } });

    test('no screen or tab pans sideways, and every text field is 16 px or more', async ({
      page,
    }) => {
      test.setTimeout(240_000);
      for (const screen of SCREENS) {
        await expectScreenFits(page, screen);
        await expectFieldsBigEnough(page, screen.hash);

        // The parts of a section (Storage & Retention, Intelligence) are pages too.
        const tabs = page.getByRole('main').getByRole('tab');
        for (let i = 0; i < (await tabs.count()); i++) {
          const tab = tabs.nth(i);
          if (!(await tab.isVisible())) continue;
          const name = (await tab.textContent()) ?? String(i);
          await tab.click();
          await expectNoSidewaysScroll(page, `${screen.hash} › ${name}`);
          await expectFieldsBigEnough(page, `${screen.hash} › ${name}`);
        }

        // A focused field (the keyboard up) leaves the page where it was.
        const field = page.locator(FIELDS).filter({ visible: true }).first();
        if ((await field.count()) > 0 && (await field.isEditable())) {
          await field.focus();
          await expectNoSidewaysScroll(page, `${screen.hash}, a field focused`);
          await field.blur();
        }
      }
    });
  });
}

test('the frame takes no double-tap zoom', async ({ page }) => {
  await page.goto('./#/settings/network');
  await expect(page.getByRole('heading', { name: 'Network' }).first()).toBeVisible();

  const touchAction = await page.evaluate(
    () => getComputedStyle(document.getElementById('root') ?? document.body).touchAction,
  );
  expect(touchAction).toBe('manipulation');
});

test.describe('on a desktop', () => {
  test.use({ viewport: { width: 1280, height: 800 }, isMobile: false, hasTouch: false });

  test('a text field keeps the body size, 14 px', async ({ page }) => {
    await page.goto('./#/settings/network');
    await expect(page.getByRole('heading', { name: 'Network' }).first()).toBeVisible();

    const sizes = await fieldSizes(page);
    expect(sizes.length).toBeGreaterThan(0);
    expect(sizes.filter((field) => field.px !== 14)).toEqual([]);
  });
});
