import { expect, test } from './fixtures';
import { fontsReady, settledBoxes } from './boxes';
import { expectNoSidewaysScroll, openMoreControls } from './layout';

/*
 * The Playback bar with "Add to case" on the smallest phone, 360 x 740 (a touch screen): every
 * button is at least 44 px, no two touch, and the bar stays inside the screen. Runs in the desktop
 * project with a phone's size set here, so that it is not run twice.
 */

test.use({ viewport: { width: 360, height: 740 }, hasTouch: true, isMobile: true });

test('at 360 px every button of the Playback bar is 44 px and none overlaps another', async ({
  page,
}) => {
  await page.goto(`./#/live/gate?at=${Date.now() - 3 * 3_600_000}`);
  const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
  // On a phone held upright the rarer ones are behind "⋯": all of them are measured, the tray open.
  await openMoreControls(bar);
  await expect(bar.getByRole('button', { name: 'Add to case' })).toBeVisible();
  await expect(bar.getByRole('button', { name: 'Debug' })).toBeVisible();
  await fontsReady(page);

  const boxes = await settledBoxes(() =>
    bar.getByRole('button').evaluateAll((all) =>
      all.map((each) => {
        const box = each.getBoundingClientRect();
        return [box.x, box.y, box.width, box.height];
      }),
    ),
  );
  expect(boxes.length).toBeGreaterThanOrEqual(8);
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
  await expectNoSidewaysScroll(page, 'the Playback bar at 360 px');
});

for (const width of [360, 390]) {
  test(`at ${width.toString()} px the bar does not move or wrap when the stats sheet opens`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height: 740 });
    await page.goto(`./#/live/gate?at=${Date.now() - 3 * 3_600_000}`);
    const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
    await openMoreControls(bar);
    await expect(bar.getByRole('button', { name: 'Debug' })).toBeVisible();
    await fontsReady(page);
    const measure = () =>
      settledBoxes(() =>
        bar.getByRole('button').evaluateAll((all) =>
          all.map((each) => {
            const box = each.getBoundingClientRect();
            return [box.x, box.y, box.width, box.height];
          }),
        ),
      );
    const before = await measure();
    for (const [x = 0, , w = 0] of before) expect(x + w).toBeLessThanOrEqual(width);
    // The bar itself is one row (phoneLayout.spec.ts); the tray of "⋯" is over the picture.

    await bar.getByRole('button', { name: 'Debug' }).click();
    await expect(page.getByRole('dialog', { name: 'Debug' })).toBeVisible();
    await page
      .getByRole('dialog', { name: 'Debug' })
      .getByRole('button', { name: 'Close' })
      .click();
    await expect(page.getByRole('dialog', { name: 'Debug' })).toBeHidden();
    // The sheet took the focus, which shut the tray: it is opened again to measure the same buttons.
    await openMoreControls(bar);
    expect(await measure()).toEqual(before);
    await expectNoSidewaysScroll(page, 'the Playback bar with Stats');
  });
}
