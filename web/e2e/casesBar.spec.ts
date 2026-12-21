import type { Locator } from '@playwright/test';
import { expect, test } from './fixtures';
import { fontsReady, settledBoxes } from './boxes';
import { expectNoSidewaysScroll, pressOnBar } from './layout';

/*
 * The Playback bar with "Add to case" on the smallest phone, 360 x 740 (a touch screen): every
 * button is at least 44 px, no two touch, and the bar stays inside the screen. Runs in the desktop
 * project with a phone's size set here, so that it is not run twice.
 */

/** The boxes of every control found. */
const boxesOf = (controls: Locator) =>
  controls.evaluateAll((all) =>
    all.map((each) => {
      const box = each.getBoundingClientRect();
      return [box.x, box.y, box.width, box.height];
    }),
  );

/** Every box is a finger's target inside a 360 px screen, and no two overlap. */
function expectApart(boxes: number[][]) {
  for (const [x = 0, y = 0, width = 0, height = 0] of boxes) {
    expect(width, `width of the button at ${x.toString()},${y.toString()}`).toBeGreaterThanOrEqual(
      44,
    );
    expect(height).toBeGreaterThanOrEqual(44);
    expect(x).toBeGreaterThanOrEqual(0);
    expect(x + width).toBeLessThanOrEqual(360);
  }
  for (const [index, a] of boxes.entries()) {
    for (const b of boxes.slice(index + 1)) {
      const [ax = 0, ay = 0, aw = 0, ah = 0] = a;
      const [bx = 0, by = 0, bw = 0, bh = 0] = b;
      const apart =
        ax + aw <= bx + 0.5 || bx + bw <= ax + 0.5 || ay + ah <= by + 0.5 || by + bh <= ay + 0.5;
      expect(
        apart,
        `buttons at ${ax.toString()},${ay.toString()} and ${bx.toString()},${by.toString()} overlap`,
      ).toBe(true);
    }
  }
}

test.use({ viewport: { width: 360, height: 740 }, hasTouch: true, isMobile: true });

test('at 360 px every button of the Playback bar is 44 px and none overlaps another', async ({
  page,
}) => {
  await page.goto(`./#/live/gate?at=${Date.now() - 3 * 3_600_000}`);
  const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
  await expect(bar.getByRole('button', { name: 'More controls' })).toBeVisible();
  await fontsReady(page);

  // The speaker, the two steps, play, the speed and "⋯".
  const row = await settledBoxes(() => boxesOf(bar.getByRole('button')));
  expect(row.length).toBe(6);
  expectApart(row);
  await expectNoSidewaysScroll(page, 'the Playback bar at 360 px');

  // The rarer ones are rows of the sheet "⋯" opens: measured the same way.
  await bar.getByRole('button', { name: 'More controls' }).click();
  const commands = page.getByRole('dialog', { name: 'Gate' }).getByRole('menuitem');
  await expect(commands.filter({ hasText: 'Add to case' })).toBeVisible();
  await expect(commands.filter({ hasText: 'Debug' })).toBeVisible();
  expectApart(await settledBoxes(() => boxesOf(commands)));
  await expectNoSidewaysScroll(page, 'the sheet of the Playback bar at 360 px');
});

for (const width of [360, 390]) {
  test(`at ${width.toString()} px the bar does not move or wrap when the stats sheet opens`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height: 740 });
    await page.goto(`./#/live/gate?at=${Date.now() - 3 * 3_600_000}`);
    const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
    await expect(bar.getByRole('button', { name: 'More controls' })).toBeVisible();
    await fontsReady(page);
    const measure = () => settledBoxes(() => boxesOf(bar.getByRole('button')));
    const before = await measure();
    for (const [x = 0, , w = 0] of before) expect(x + w).toBeLessThanOrEqual(width);
    // The bar is one row (phoneLayout.spec.ts); Debug is a command of its "⋯".

    await pressOnBar(bar, 'Debug');
    await expect(page.getByRole('dialog', { name: 'Debug' })).toBeVisible();
    await page
      .getByRole('dialog', { name: 'Debug' })
      .getByRole('button', { name: 'Close' })
      .click();
    await expect(page.getByRole('dialog', { name: 'Debug' })).toBeHidden();
    expect(await measure()).toEqual(before);
    await expectNoSidewaysScroll(page, 'the Playback bar with Stats');
  });
}
