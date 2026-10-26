import { expectBoxKept, fontsReady, settledBox } from './boxes';
import { expect, test } from './fixtures';
import { SCREENS } from './layout';

/*
 * The top bar's start and end slots are empty on every screen that does not fill them: the bar is
 * the box it always was, the window wide and the token's 50 px high, at the top.
 */
const TOPBAR_HEIGHT = 50;

for (const viewport of [
  { width: 1440, height: 900 },
  { width: 390, height: 844 },
  { width: 360, height: 800 },
] as const) {
  test.describe(`at ${viewport.width} px`, () => {
    test.use({ viewport });

    test('the top bar is the same box on every screen', async ({ page }) => {
      for (const screen of SCREENS) {
        if (screen.opens) await screen.opens(page);
        else await page.goto(`./${screen.hash}`);
        // A camera's panel is a side panel on a wide window, not a dialog.
        await expect(screen.ready(page).or(page.getByRole('complementary')).first()).toBeVisible();
        const bar = page.getByRole('banner');
        // The public pages have no frame, so no bar.
        if ((await bar.count()) === 0) continue;
        await fontsReady(page);
        await settledBox(bar);
        await expectBoxKept(
          bar,
          { x: 0, y: 0, width: viewport.width, height: TOPBAR_HEIGHT },
          `${screen.hash} top bar`,
        );
      }
    });
  });
}
