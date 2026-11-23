import { expect, test } from './fixtures';
import { fontsReady } from './boxes';
import { expectNoSidewaysScroll } from './layout';

/*
 * The System page with the mocked box, at a phone, a tablet and two desktop widths, in both
 * themes: nothing scrolls sideways outside a table's own box, the Codecs table fits its card from
 * 768 px, and a camera opens onto its flow paths (a row's chevron; on a phone, its card).
 */

const WIDTHS = [
  { width: 360, height: 740, touch: true },
  { width: 768, height: 1024, touch: true },
  { width: 1280, height: 800, touch: false },
  { width: 1920, height: 1080, touch: false },
];

for (const theme of ['light', 'dark'] as const) {
  for (const size of WIDTHS) {
    test.describe(`${String(size.width)} px, ${theme}`, () => {
      test.use({
        viewport: { width: size.width, height: size.height },
        hasTouch: size.touch,
        isMobile: size.touch,
      });

      test('the System page fits and a camera opens onto its flow paths', async ({ page }) => {
        await page.addInitScript((choice) => {
          window.localStorage.setItem('bullseye.theme', choice);
        }, theme);
        await page.goto('./#/system');
        const cameras = page.getByRole('region', { name: 'Cameras' });
        await expect(cameras).toBeVisible({ timeout: 20_000 });
        await expect(page.getByRole('table', { name: 'Codecs' })).toBeVisible();
        await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
        await fontsReady(page);

        await expectNoSidewaysScroll(page, `#/system at ${String(size.width)} px`);
        const page_ = await page.evaluate(() => {
          const scroller = document.scrollingElement ?? document.documentElement;
          return { scroll: scroller.scrollWidth, client: scroller.clientWidth };
        });
        expect(page_.scroll, 'the page scrolls sideways').toBeLessThanOrEqual(page_.client);

        if (size.width >= 768) {
          const box = await page.getByRole('table', { name: 'Codecs' }).evaluate((table) => ({
            scroll: table.parentElement?.scrollWidth ?? Infinity,
            client: table.parentElement?.clientWidth ?? 0,
          }));
          expect(box.scroll, 'the Codecs table scrolls in its card').toBeLessThanOrEqual(
            box.client,
          );
        }

        if (size.width === 1280) {
          // Every cell on one line and whole: "Not measured yet" (Side gate, Back garden) included.
          const clipped = await page
            .getByRole('table', { name: 'Cameras' })
            .evaluate((table) =>
              [...table.querySelectorAll('th, td')]
                .filter((cell) => cell.scrollWidth > cell.clientWidth)
                .map((cell) => cell.textContent),
            );
          expect(clipped, 'cells cut off in the Cameras table').toEqual([]);
          await expect(
            page.getByRole('table', { name: 'Cameras' }).getByText('Not measured yet').first(),
          ).toBeVisible();
        }

        if (size.width < 600) {
          const yard = cameras.getByRole('button', { name: /Yard/ });
          await expect(yard).toHaveAttribute('aria-expanded', 'false');
          await yard.click();
          await expect(yard).toHaveAttribute('aria-expanded', 'true');
          await expect(page.getByRole('list', { name: 'Recording path' })).toBeVisible();
        } else {
          await page.getByRole('button', { name: 'Show details for Yard' }).click();
          await expect(page.getByRole('list', { name: 'Recording path' })).toBeVisible();
        }
        await expect(page.getByRole('list', { name: 'Detection path' })).toBeVisible();
        await expectNoSidewaysScroll(page, `#/system at ${String(size.width)} px, a camera open`);
      });
    });
  }
}

test('a user who is not an administrator sees only the Codecs table on the System page', async ({
  page,
}) => {
  // ?as=live signs the mocked box in as a live-only user (codecs for everyone).
  await page.goto('./?as=live#/live');
  const rail = page.getByRole('navigation', { name: 'Main' });
  await rail.getByRole('link', { name: 'System' }).click();
  await expect(page.getByRole('table', { name: 'Codecs' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Server' })).toHaveCount(0);
  await expect(page.getByRole('list', { name: 'Detection path' })).toHaveCount(0);
});
