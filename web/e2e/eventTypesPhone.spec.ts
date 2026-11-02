import { expect, test } from './fixtures';
import { expectTableFits, openCameraTable, openGlobalTable, overrideGate } from './eventTypesFit';

/*
 * The event types table on a phone (project `mobile`: touch, so every target grows), as the owner
 * saw it on his iPhone (2026-11-03: "there should be more space for text and narrower spacings
 * between checkboxes"): the names take the room and wrap at most once, the (i) and the fold
 * chevron sit beside the words and never on them, and the Detect, Keep footage and Alert boxes
 * stand close together at the right.
 */
for (const width of [375, 360]) {
  test.describe(`${String(width)} px wide`, () => {
    test.use({ viewport: { width, height: 812 } });

    test.beforeEach(async ({ page }) => {
      await page.goto('./');
      // Measured with the touch sizes the owner's phone draws, not a narrow desktop window.
      expect(await page.evaluate(() => matchMedia('(pointer: coarse)').matches)).toBe(true);
    });

    test('Settings › Events keeps every name readable beside close box columns', async ({
      page,
    }) => {
      const where = `#/settings/events at ${String(width)}`;
      await expectTableFits(page, await openGlobalTable(page), where);
    });

    test("a camera's Events group keeps every name readable beside close box columns", async ({
      page,
    }) => {
      const table = await openCameraTable(page);
      await expectTableFits(page, table, `Gate's panel at ${String(width)}`);
      // With its own values the Alert header and a row carry a reset too.
      await overrideGate(page, table);
      await expectTableFits(page, table, `Gate's panel with its own values at ${String(width)}`);
    });
  });
}
