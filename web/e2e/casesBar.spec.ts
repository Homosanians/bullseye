import { expect, test } from './fixtures';
import { fontsReady, settledBoxes } from './boxes';
import { expectNoSidewaysScroll } from './layout';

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
  await expect(bar.getByRole('button', { name: 'Add to case' })).toBeVisible();
  await fontsReady(page);

  const boxes = await settledBoxes(() =>
    bar.getByRole('button').evaluateAll((all) =>
      all.map((each) => {
        const box = each.getBoundingClientRect();
        return [box.x, box.y, box.width, box.height];
      }),
    ),
  );
  expect(boxes.length).toBeGreaterThanOrEqual(7);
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
