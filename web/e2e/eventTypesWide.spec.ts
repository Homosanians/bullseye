import { expect, test } from './fixtures';
import {
  expectTableFits,
  gatePanel,
  openCameraTable,
  openGlobalTable,
  overrideGate,
} from './eventTypesFit';

/*
 * The event types table with a mouse, wherever it is drawn: the whole page at a desk and on a
 * tablet, and a camera's side panel at a desk. Nothing is drawn over the names, no name wraps
 * more than once, and the box columns stay close.
 */
for (const size of [
  { width: 1280, height: 800 },
  { width: 768, height: 1024 },
] as const) {
  test.describe(`${String(size.width)} px wide`, () => {
    test.use({ viewport: size });

    test('Settings › Events keeps every name readable beside close box columns', async ({
      page,
    }) => {
      const where = `#/settings/events at ${String(size.width)}`;
      await expectTableFits(page, await openGlobalTable(page), where);
    });

    test("a camera's Events group keeps every name readable beside close box columns", async ({
      page,
    }) => {
      const table = await openCameraTable(page);
      await expectTableFits(page, table, `Gate's panel at ${String(size.width)}`);
      await overrideGate(page, table);
      await expectTableFits(
        page,
        table,
        `Gate's panel with its own values at ${String(size.width)}`,
      );
    });
  });
}

test.describe('at a desk', () => {
  test.use({ viewport: { width: 1280, height: 800 } });

  test("the camera's panel measured is the side panel, not the whole page", async ({ page }) => {
    await openCameraTable(page);
    const panel = await gatePanel(page).boundingBox();
    expect(panel?.width ?? 0).toBeLessThanOrEqual(560);
  });
});
