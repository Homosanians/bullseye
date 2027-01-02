import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The click-to-move calibration, in a real browser on the mocked box: from the camera's PTZ settings to its large picture in Live,
 * the clicks (manual only for now), each turn measured by two clicks on one
 * thing, the result, and Calibrate again. The mocked Yard's widest picture spans 41% of its pan
 * range and 27% of its tilt range; never calibrated, the box turns it by the built-in shares (0.25 and 0.15), so a thing marked at
 * the middle lands at these points (a point at the middle counts as the right half and the lower one, so pan turns right and tilt
 * down). Calibrated, it turns by the stored shares, so the second run's points lie a quarter of the
 * picture away.
 */
const PAN_LANDING = { x: 0.5 - (0.25 * 0.25) / 0.41, y: 0.5 };
const TILT_LANDING = { x: 0.5, y: 0.5 - (0.25 * 0.15) / 0.27 };
const PAN_LANDING_CALIBRATED = { x: 0.25, y: 0.5 };
const TILT_LANDING_CALIBRATED = { x: 0.5, y: 0.25 };

const sent = (page: Page) =>
  page.evaluate(() => (window as unknown as { __ptzLog: string[] }).__ptzLog);

/** A click of the picture at a point of it (0 to 1 from its top left). */
async function clickAt(picture: Locator, at: { x: number; y: number }) {
  const box = await picture.boundingBox();
  if (!box) throw new Error('the picture has no box');
  await picture.click({ position: { x: box.width * at.x, y: box.height * at.y } });
}

/**
 * One axis by hand: a click on something (the middle here), the turn, a click on it where it landed, and the fine measurement
 * skipped.
 */
async function axisByHand(
  page: Page,
  guide: Locator,
  picture: Locator,
  landing: { x: number; y: number },
) {
  await expect(guide).toContainText('Click something easy to recognise in the picture.');
  await expect(guide.getByRole('button', { name: 'Turn the camera' })).toHaveAttribute(
    'title',
    'Click a point in the picture first',
  );
  await clickAt(picture, { x: 0.5, y: 0.5 });
  await expect(page.getByTestId('ptz-calibration-mark')).toBeVisible();
  // The turn goes toward the half the point is in, and its label says which way.
  await guide.getByRole('button', { name: /^Turn the camera (right|down)$/ }).click();
  await expect(guide).toContainText('Click the same thing again.');
  await clickAt(picture, landing);
  // Manual only: no offer to refine automatically, so nothing to skip.
}

const callsOf = (log: string[]) =>
  log
    .filter((line) => line.includes('calibration/'))
    .map((line) => line.split(' ').slice(0, 2).join(' '));

test('Calibrate click to move, from the camera’s PTZ settings to the result in Live, and again', async ({
  page,
}) => {
  await page.goto('./#/settings/cameras');
  await page.getByRole('table', { name: 'Cameras' }).getByRole('button', { name: 'Yard' }).click();
  const camera = page.getByRole('dialog', { name: 'Yard' });
  await camera.getByRole('tab', { name: 'Settings' }).click();
  await camera.getByRole('button', { name: 'Calibrate click to move…' }).click();

  const guide = page.getByRole('complementary', { name: 'Calibrate click to move' });
  // Manual only: no choice of method; the guide opens on the clicks.
  await expect(page).toHaveURL(/#\/live\/yard$/);
  // The session starts on open, as By hand did.
  await expect.poll(async () => callsOf(await sent(page))).toEqual(['POST calibration/start']);
  const picture = page.getByRole('group', { name: /^Picture of Yard/ });

  await axisByHand(page, guide, picture, PAN_LANDING);
  await expect(guide).toContainText('2 of 2: up and down');
  await axisByHand(page, guide, picture, TILT_LANDING);
  await expect(guide).toContainText(
    'The picture spans 41% of the pan range and 27% of the tilt range.',
  );

  // Calibrate again: the camera goes back, the clicks start again in the same guide, and a second run stores again.
  await guide.getByRole('button', { name: 'Calibrate again' }).click();
  // Manual only: no choice of method; the guide opens on the clicks.
  await axisByHand(page, guide, picture, PAN_LANDING_CALIBRATED);
  await expect(guide).toContainText('2 of 2: up and down');
  await axisByHand(page, guide, picture, TILT_LANDING_CALIBRATED);
  // Give or take the pixel each click landed on.
  await expect(guide).toContainText(
    /The picture spans 4[01]% of the pan range and 2[678]% of the tilt range\./,
  );
  await guide.getByRole('button', { name: 'Done' }).click();
  await expect(guide).toHaveCount(0);
  await expect(page.getByTestId('ptz-calibration-mark')).toHaveCount(0);

  const log = await sent(page);
  expect(callsOf(log)).toEqual([
    'POST calibration/start',
    'POST calibration/step',
    'POST calibration/point',
    'POST calibration/step',
    'POST calibration/point',
    'POST calibration/end',
    'POST calibration/start',
    'POST calibration/step',
    'POST calibration/point',
    'POST calibration/step',
    'POST calibration/point',
    'POST calibration/end',
  ]);
  // No click of the picture moved the camera.
  expect(log.some((line) => line.startsWith('POST center'))).toBe(false);

  // The camera's settings show what was measured.
  await page.goto('./#/settings/cameras');
  await page.getByRole('table', { name: 'Cameras' }).getByRole('button', { name: 'Yard' }).click();
  await camera.getByRole('tab', { name: 'Settings' }).click();
  await expect(camera.getByRole('spinbutton', { name: 'Picture width, share of pan' })).toHaveValue(
    // 0.41, give or take the pixels the clicks landed on.
    /^0\.4[01]\d?$/,
  );
});

test('while a turn is sent a second Enter does not press Cancel, and a refused one gives its button the focus again', async ({
  page,
}) => {
  const run = (name: '__holdSaves' | '__mockDown', on: boolean) =>
    page.evaluate(
      ([of, value]) => {
        (window as unknown as Record<string, (on: boolean) => void>)[of]?.(value);
      },
      [name, on] as const,
    );
  await page.goto('./#/settings/cameras');
  await page.getByRole('table', { name: 'Cameras' }).getByRole('button', { name: 'Yard' }).click();
  const camera = page.getByRole('dialog', { name: 'Yard' });
  await camera.getByRole('tab', { name: 'Settings' }).click();
  await camera.getByRole('button', { name: 'Calibrate click to move…' }).click();
  const guide = page.getByRole('complementary', { name: 'Calibrate click to move' });
  await expect.poll(async () => callsOf(await sent(page))).toEqual(['POST calibration/start']);
  await expect(guide).toContainText('Click something easy to recognise in the picture.');
  await page.mouse.click(700, 420);

  const turn = guide.getByRole('button', { name: /^Turn the camera (left|right)$/ });
  await expect(turn).toBeEnabled();
  await run('__holdSaves', true);
  await turn.focus();
  await page.keyboard.press('Enter');
  // It waits, shows so, and keeps the focus.
  await expect(turn).toHaveAttribute('aria-busy', 'true');
  await expect(turn).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(guide).toBeVisible();

  await run('__mockDown', true);
  await run('__holdSaves', false);
  await expect(turn).not.toHaveAttribute('aria-busy');
  await expect(turn).toBeFocused();
  await run('__mockDown', false);
});
