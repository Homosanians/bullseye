import type { Locator } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * Event pictures over the mocked box: the stills of the search results, the preview a timeline
 * mark shows on hover, and the strip of pictures the scroller opens. The mock draws its stills in
 * memory, so no request leaves for a box that is not there.
 */

/** A picture that has loaded: it has a size of its own. */
async function expectLoaded(image: Locator) {
  await expect(image).toBeVisible();
  await expect
    .poll(() => image.evaluate((node) => (node as HTMLImageElement).naturalWidth))
    .toBeGreaterThan(0);
}

test('the search results show the pictures of their events', async ({ page }) => {
  await page.clock.setFixedTime(new Date('2026-10-24T12:00:00Z'));
  await page.goto('./#/search');
  const region = page.getByRole('region', { name: 'Search' });
  const pictures = region.locator('[data-still="picture"] img');
  await expectLoaded(pictures.first());
  await expect(pictures.first()).toHaveAttribute('src', /^blob:/);
  await expect(pictures.first()).toHaveAttribute('alt', / at /);
});

test('hovering a timeline mark shows its picture, and expanding shows the strip', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  const person = page.getByRole('button', { name: /^Person, Camera,/ });
  await expect(person).toBeVisible();

  await person.hover();
  const preview = page.getByRole('tooltip');
  await expect(preview).toBeVisible();
  await expect(preview.getByText('Person')).toBeVisible();
  await expectLoaded(preview.locator('img'));
  await page.mouse.move(0, 0);
  await expect(preview).toHaveCount(0);

  const scale = page.getByRole('slider', { name: 'Time on the scale' });
  const before = await scale.boundingBox();
  await page.getByRole('button', { name: 'Show event pictures' }).click();
  const strip = page.getByRole('group', { name: 'Event pictures' });
  await expect(strip).toBeVisible();
  await expectLoaded(strip.locator('img').first());
  // The strip lies beside the scale and takes nothing of its length.
  const after = await scale.boundingBox();
  expect(after?.height).toBe(before?.height);
  // Remembered by this browser.
  await page.reload();
  await expect(page.getByRole('group', { name: 'Event pictures' })).toBeVisible();
  await page.getByRole('button', { name: 'Hide event pictures' }).click();
  await expect(page.getByRole('group', { name: 'Event pictures' })).toHaveCount(0);
});

test.describe('at 360 px', () => {
  test.use({ viewport: { width: 360, height: 780 } });

  test('the strip under the scale on its side fits without a sideways scroll', async ({
    page,
  }) => {
    await page.goto('./#/live/gate');
    await expect(page.getByRole('slider', { name: 'Time on the scale' })).toHaveAttribute(
      'aria-orientation',
      'horizontal',
    );
    await page.getByRole('button', { name: 'Show event pictures' }).click();
    const strip = page.getByRole('group', { name: 'Event pictures' });
    await expect(strip).toBeVisible();
    await expect(strip.getByTestId('event-thumb').first()).toBeVisible();
    const box = await strip.boundingBox();
    expect(box && box.x).toBeGreaterThanOrEqual(0);
    expect(box && box.x + box.width).toBeLessThanOrEqual(360);
    await expectNoSidewaysScroll(page, 'one camera with the event pictures');
  });
});
