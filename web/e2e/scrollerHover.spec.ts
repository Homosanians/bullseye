import { expect, test } from './fixtures';
import { fontsReady, settledBox } from './boxes';

/*
 * The time scroller's track in a real browser on the mocked box (Task 61): what the track says
 * by thickness and shade, the pill that rides a line under the pointer instead of a floating
 * card, and the skeleton drawn while coverage is on its way.
 */

const scale = (page: import('@playwright/test').Page) =>
  page.getByRole('slider', { name: 'Time on the scale' });

test('the pointer shows the time on a line, a long rest adds nothing, and leaving hides it', async ({
  page,
}) => {
  // The page's clock is driven, so a long rest is a rest however slow the machine.
  await page.clock.install();
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  await fontsReady(page);
  const box = await settledBox(scale(page));

  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 3);
  const pill = page.getByTestId('hover-pill');
  await expect(pill).toBeVisible();
  await expect(page.getByTestId('hover-line')).toBeVisible();
  await expect(pill).toContainText(/\d{1,2}:\d{2}:\d{2} [AP]M/);
  await expect(page.getByRole('tooltip')).toHaveCount(0);

  // Left still for long, the pill says the time alone, with no tooltip: the track's thickness and
  // shade already say what it holds there.
  await page.clock.runFor(2000);
  await expect(pill).toHaveText(/^\d{1,2}:\d{2}:\d{2} [AP]M$/);
  await expect(pill).not.toHaveAttribute('title');

  await page.mouse.move(box.x - 60, box.y + box.height / 3);
  await expect(pill).toHaveCount(0);
});

test('the track is thick where both qualities are recorded and thinner where only low quality is', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  await expect(page.getByTestId('track').first()).toBeVisible();
  await fontsReady(page);
  // The bars fade in over 150 ms, so an opacity read at once can be mid-fade: wait until every
  // bar is as thick and as strong as its shade says, however slow the machine.
  await expect
    .poll(async () => {
      const bars = await page.getByTestId('track').evaluateAll((all) =>
        all.map((bar) => ({
          shade: (bar as HTMLElement).dataset.shade,
          width: bar.getBoundingClientRect().width,
          opacity: Number(getComputedStyle(bar).opacity),
        })),
      );
      const full = bars.filter((bar) => bar.shade === 'full');
      const low = bars.filter((bar) => bar.shade === 'low');
      return (
        full.length + low.length > 0 &&
        full.every((bar) => Math.abs(bar.width - 6) < 0.5) &&
        low.every((bar) => Math.abs(bar.width - 3) < 0.5 && Math.abs(bar.opacity - 0.55) < 0.005)
      );
    })
    .toBe(true);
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
    const token = getComputedStyle(document.documentElement)
      .getPropertyValue('--motion-skeleton')
      .trim();
    return { animation: style.animationName, duration: style.animationDuration, token };
  });
  expect(look.animation).toMatch(/scroller-breathe/);
  // One skeleton sweep, the token's (patterns/feedback.md): never a number of its own.
  expect(look.token).not.toBe('');
  expect(look.duration).toBe(look.token);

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
