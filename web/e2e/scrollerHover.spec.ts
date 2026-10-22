import { expect, test } from './fixtures';

/*
 * The time scroller's track in a real browser on the mocked box (Task 61): what the track says
 * by thickness and shade, the pill that rides a line under the pointer instead of a floating
 * card, and the skeleton drawn while coverage is on its way.
 */

const scale = (page: import('@playwright/test').Page) =>
  page.getByRole('slider', { name: 'Time on the scale' });

test('the pointer shows the time on a line, a rest adds what the track holds, and leaving hides it', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const box = await scale(page).boundingBox();
  if (!box) throw new Error('the scale has no box');

  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 3);
  const pill = page.getByTestId('hover-pill');
  await expect(pill).toBeVisible();
  await expect(page.getByTestId('hover-line')).toBeVisible();
  await expect(pill).toContainText(/\d{1,2}:\d{2}:\d{2} [AP]M/);
  await expect(page.getByRole('tooltip')).toHaveCount(0);
  // At once it says the time only.
  await expect(pill).not.toContainText(/qualit|Nothing recorded|Lost|Loading/);

  // Still, for about 700 ms: what the track holds there.
  await expect(pill).toContainText(/Both qualities|Low quality only|Nothing recorded|Lost|Loading/);

  await page.mouse.move(box.x - 60, box.y + box.height / 3);
  await expect(pill).toHaveCount(0);
});

test('the track is thick where both qualities are recorded and thinner where only low quality is', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const widths = await page.getByTestId('track').evaluateAll((bars) =>
    bars.map((bar) => ({
      shade: (bar as HTMLElement).dataset.shade,
      width: bar.getBoundingClientRect().width,
      opacity: Number(getComputedStyle(bar).opacity),
    })),
  );
  const full = widths.filter((bar) => bar.shade === 'full');
  const low = widths.filter((bar) => bar.shade === 'low');
  expect(full.length + low.length).toBeGreaterThan(0);
  for (const bar of full) expect(bar.width).toBeCloseTo(6, 0);
  for (const bar of low) {
    expect(bar.width).toBeCloseTo(3, 0);
    expect(bar.opacity).toBeCloseTo(0.55, 2);
  }
});

test('while coverage is slow the track is a skeleton, and the real track replaces it', async ({
  page,
}) => {
  await page.goto('./?coverageDelay=2500#/live/gate');
  const skeleton = page.getByTestId('skeleton').first();
  await expect(skeleton).toBeVisible();
  await expect(page.getByTestId('track')).toHaveCount(0);
  // It breathes, and it is not the accent.
  const look = await skeleton.evaluate((element) => {
    const style = getComputedStyle(element);
    return { animation: style.animationName, duration: style.animationDuration };
  });
  expect(look.animation).toMatch(/scroller-breathe/);
  expect(look.duration).toBe('1.2s');

  await expect(page.getByTestId('track').first()).toBeVisible({ timeout: 10_000 });
  await expect(page.getByTestId('skeleton')).toHaveCount(0);
});

test('with reduced motion the skeleton is a dotted line that does not move', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.goto('./?coverageDelay=2500#/live/gate');
  const skeleton = page.getByTestId('skeleton').first();
  await expect(skeleton).toBeVisible();
  const look = await skeleton.evaluate((element) => {
    const style = getComputedStyle(element);
    return { animation: style.animationName, border: style.borderRightStyle };
  });
  expect(look).toEqual({ animation: 'none', border: 'dotted' });
});
