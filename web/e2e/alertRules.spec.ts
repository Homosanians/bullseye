import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The Alerts page's Rules tab and the rule editor, over the mocked box, at a phone's,
 * a tablet's and a laptop's widths.
 */

const noSidewaysScroll = (page: Page) =>
  page.evaluate(() => {
    const main = document.querySelector('main');
    return (
      document.documentElement.scrollWidth <= window.innerWidth &&
      (main === null || main.scrollWidth <= main.clientWidth)
    );
  });

for (const { width, height, phone } of [
  { width: 360, height: 780, phone: true },
  { width: 390, height: 844, phone: true },
  { width: 768, height: 1024, phone: false },
  { width: 1280, height: 800, phone: false },
]) {
  test.describe(`${String(width)} px wide`, () => {
    test.use({ viewport: { width, height }, hasTouch: phone, isMobile: phone });

    test('the rule editor fits without sideways scroll and saves a rule after its preview', async ({
      page,
    }) => {
      await page.goto('./#/alerts');
      await expect(page).toHaveURL(/#\/events\?show=/);
      await expect(page.getByRole('region', { name: 'Events' })).toBeVisible();
      await page.getByRole('tab', { name: 'Rules' }).click();
      const list = page.getByRole('list', { name: 'Alert rules' });
      await expect(list.getByTestId('rule-row').first()).toBeVisible();
      expect(await noSidewaysScroll(page)).toBe(true);

      await page.getByRole('button', { name: 'New rule' }).click();
      const editor = page.getByRole('form', { name: 'New alert rule' });
      await expect(editor).toBeVisible();
      await expect(page.getByTestId('rule-preview')).toContainText('This rule would have matched');
      // A segmented choice is its label; the radio inside it is read out, not drawn.
      await editor
        .locator('label')
        .filter({ hasText: /^Stays$/ })
        .click();
      await expect(editor.getByRole('spinbutton', { name: 'For at least' })).toHaveValue('30');
      await editor
        .locator('label')
        .filter({ hasText: /^Custom$/ })
        .first()
        .click();
      await expect(editor.getByRole('grid', { name: 'Hours of the week' })).toBeVisible();
      expect(await noSidewaysScroll(page)).toBe(true);

      await editor.getByRole('textbox', { name: 'Name' }).fill('Front door people');
      await editor.getByRole('button', { name: 'Save' }).click();
      await expect(page).toHaveURL(/#\/events\/rules$/);
      await expect(list.getByRole('link', { name: 'Front door people' })).toBeVisible();
    });
  });
}
