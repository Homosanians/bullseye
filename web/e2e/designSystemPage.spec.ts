import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
// Not the app: the page is opened from the folder, as a person does, so the app's fixture is not used.
import { expect, test } from '@playwright/test';
import { findTextFlaws } from './textFlaws';

const PAGE = pathToFileURL(resolve(import.meta.dirname, '../../design-system/index.html')).href;

for (const width of [360, 768, 1280]) {
  test.describe(`${String(width)} px`, () => {
    test.use({ viewport: { width, height: 900 }, hasTouch: width < 1024 });

    test('the design-system page opens from its folder, whole and inside its window', async ({
      page,
    }) => {
      const errors: string[] = [];
      page.on('pageerror', (error) => errors.push(error.message));
      await page.goto(PAGE);
      // A specimen that throws as it mounts takes every other one with it: an empty page.
      await expect(page.locator('[data-verdict="do"]').first()).toBeVisible({ timeout: 20_000 });
      await page.evaluate(() => document.fonts.ready);
      expect(errors).toEqual([]);
      expect(
        (await findTextFlaws(page)).map((f) => `${f.check}: ${f.where} -- ${f.detail}`),
      ).toEqual([]);
    });
  });
}
