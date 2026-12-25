import type { Locator, Page } from '@playwright/test';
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

/** Opens a tab and waits until it is the one shown: on a slow machine the tab before stays drawn for a moment. */
async function openTab(tab: Locator) {
  await tab.click();
  await expect(tab).toHaveAttribute('aria-selected', 'true');
}

/**
 * Focuses the first text field that shows and can be typed in; false when there is none. Found and
 * focused in one step, so that a field the page takes away in between is never waited for.
 */
async function focusFirstField(page: Page): Promise<boolean> {
  return page.evaluate((selector) => {
    const field = [...document.querySelectorAll<HTMLElement>(selector)].find(
      (each) => each.getClientRects().length > 0,
    );
    if (!field || field.matches(':disabled, [readonly], [aria-readonly="true"]')) return false;
    field.focus();
    return true;
  }, FIELDS);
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
          await openTab(tab);
          await expectNoSidewaysScroll(page, `${screen.hash} › ${name}`);
          await expectFieldsBigEnough(page, `${screen.hash} › ${name}`);
        }

        // A focused field (the keyboard up) leaves the page where it was.
        if (await focusFirstField(page)) {
          await expectNoSidewaysScroll(page, `${screen.hash}, a field focused`);
          await page.evaluate(() => {
            if (document.activeElement instanceof HTMLElement) document.activeElement.blur();
          });
        }
      }
    });
  });
}

/**
 * The installed app's own rules, in force in this tab: Chromium cannot emulate display-mode, so
 * the rules of the app's `@media (display-mode: standalone)` blocks are lifted out and added again
 * without their condition. What is tested is the app's own standalone CSS, not a copy.
 */
async function asInstalled(page: Page) {
  const lifted = await page.evaluate(() => {
    const texts: string[] = [];
    for (const sheet of document.styleSheets) {
      for (const rule of sheet.cssRules) {
        if (rule instanceof CSSMediaRule && rule.conditionText === '(display-mode: standalone)') {
          for (const inner of rule.cssRules) texts.push(inner.cssText);
        }
      }
    }
    const style = document.createElement('style');
    style.textContent = texts.join('\n');
    document.head.append(style);
    return texts.length;
  });
  expect(lifted).toBeGreaterThan(0);
}

/** Two fingers moving apart over a point, as CDP touches (the page's own pinch, if any). */
async function pinchAt(page: Page, x: number, y: number) {
  const cdp = await page.context().newCDPSession(page);
  const fingers = (spread: number) => [
    { x: x - spread, y, id: 1 },
    { x: x + spread, y, id: 2 },
  ];
  await cdp.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: fingers(20) });
  for (const spread of [40, 60, 80, 100, 120]) {
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: fingers(spread) });
  }
  await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
  // A double tap at the same point.
  for (let tap = 0; tap < 2; tap++) {
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x, y }] });
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
  }
  await cdp.detach();
}

const pageScale = (page: Page) => page.evaluate(() => window.visualViewport?.scale ?? 1);

test('the page takes no double-tap zoom, on the frame and on what is drawn on body', async ({
  page,
}) => {
  await page.goto('./#/settings/network');
  await expect(page.getByRole('heading', { name: 'Network' }).first()).toBeVisible();

  const touchAction = await page.evaluate(
    () => getComputedStyle(document.documentElement).touchAction,
  );
  expect(touchAction).toBe('manipulation');
});

test('in the installed app a pinch or a double tap on an open dialog or sheet does not zoom the page', async ({
  page,
}) => {
  // A dialog (Add camera: a full-screen sheet on a phone, drawn on body).
  await page.goto('./#/devices');
  await page.getByRole('button', { name: 'Add camera' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add camera' });
  await expect(dialog).toBeVisible();
  await asInstalled(page);
  const inDialog = await dialog.boundingBox();
  if (!inDialog) throw new Error('no dialog');
  await pinchAt(page, inDialog.x + inDialog.width / 2, inDialog.y + inDialog.height / 2);
  expect(await pageScale(page), 'the dialog zoomed the page').toBe(1);

  // A bottom sheet (More, from the bottom bar).
  await page.goto('./#/live');
  await page.getByRole('navigation', { name: 'Main' }).getByRole('button', { name: 'More' }).tap();
  const sheet = page.getByRole('dialog', { name: 'More' });
  await expect(sheet).toBeVisible();
  await asInstalled(page);
  const inSheet = await sheet.boundingBox();
  if (!inSheet) throw new Error('no sheet');
  await pinchAt(page, inSheet.x + inSheet.width / 2, inSheet.y + inSheet.height / 2);
  expect(await pageScale(page), 'the sheet zoomed the page').toBe(1);
});

test.describe('on a tablet, 768 px with a touch screen', () => {
  test.use({ viewport: { width: 768, height: 1024 } });

  test('the 16 px fields leave every screen and tab inside the window', async ({ page }) => {
    test.setTimeout(240_000);
    for (const screen of SCREENS) {
      await expectScreenFits(page, screen);
      await expectFieldsBigEnough(page, screen.hash);
      const tabs = page.getByRole('main').getByRole('tab');
      for (let i = 0; i < (await tabs.count()); i++) {
        const tab = tabs.nth(i);
        if (!(await tab.isVisible())) continue;
        await openTab(tab);
        await expectNoSidewaysScroll(page, `${screen.hash} › ${(await tab.textContent()) ?? ''}`);
      }
    }
  });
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

  test('the event preview’s still zooms by itself: Ctrl+wheel over it scales the still, not the page', async ({
    page,
  }) => {
    await page.goto('./#/live/gate');
    const person = page.getByRole('button', { name: /^Person, Camera,/ });
    await expect(person).toBeVisible();
    await person.hover();
    const preview = page.getByRole('tooltip');
    await expect(preview.locator('img')).toBeVisible();
    const zoom = preview.locator('[data-zoomable]');
    await expect(zoom).toHaveCount(1);

    const box = await zoom.boundingBox();
    if (!box) throw new Error('no still');
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
    await page.keyboard.down('Control');
    await page.mouse.wheel(0, -300);
    await page.keyboard.up('Control');
    await expect
      .poll(() => zoom.locator('> span').evaluate((element) => element.style.transform))
      .toMatch(/scale\(/);
    await expect(zoom).toHaveAttribute('data-zoomed', '');
    expect(await zoom.evaluate((element) => getComputedStyle(element).touchAction)).toBe('none');
  });
});
