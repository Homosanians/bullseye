import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The click-to-move calibration, in a real browser on the mocked box: from the camera's PTZ settings to its large picture in Live,
 * each turn measured by hand (the mocked box has no picture to measure from, so each turn falls back to two clicks on one thing),
 * and the result. The mocked Yard's widest picture spans 41% of its pan range and 27% of its tilt range; never calibrated, the box
 * turns it by the built-in shares (0.25 and 0.15), so a thing marked at the middle lands at these points.
 */
const PAN_LANDING = { x: 0.5 - (0.25 * 0.25) / 0.41, y: 0.5 };
const TILT_LANDING = { x: 0.5, y: 0.5 + (0.25 * 0.15) / 0.27 };

const sent = (page: Page) =>
  page.evaluate(() => (window as unknown as { __ptzLog: string[] }).__ptzLog);

/** A click of the picture at a point of it (0 to 1 from its top left). */
async function clickAt(picture: Locator, at: { x: number; y: number }) {
  const box = await picture.boundingBox();
  if (!box) throw new Error('the picture has no box');
  await picture.click({ position: { x: box.width * at.x, y: box.height * at.y } });
}

/** Turns the camera for one axis by hand: the picture can't be read, so a click on something (the middle here), then the turn. */
async function turnByHand(page: Page, guide: Locator, picture: Locator) {
  await guide.getByRole('button', { name: 'Turn the camera' }).click();
  await expect(guide).toContainText(
    'Couldn’t measure it from the picture: the picture can’t be read.',
  );
  await expect(guide).toContainText('Click something easy to recognise.');
  await clickAt(picture, { x: 0.5, y: 0.5 });
  await expect(page.getByTestId('ptz-calibration-mark')).toBeVisible();
  await guide.getByRole('button', { name: 'Turn the camera' }).click();
  await expect(guide).toContainText('Click the same thing again.');
}

test('Calibrate click to move, from the camera’s PTZ settings to the result in Live', async ({
  page,
}) => {
  await page.goto('./#/settings/cameras');
  await page.getByRole('table', { name: 'Cameras' }).getByRole('button', { name: 'Yard' }).click();
  const camera = page.getByRole('complementary', { name: 'Yard' });
  await camera.getByRole('tab', { name: 'Settings' }).click();
  await camera.getByRole('button', { name: 'Calibrate click to move…' }).click();

  const guide = page.getByRole('complementary', { name: 'Calibrate click to move' });
  await expect(guide).toContainText(
    'Bullseye turns the camera and measures the turn from the picture.',
  );
  await expect(page).toHaveURL(/#\/live\/yard$/);
  const picture = page.getByRole('group', { name: /^Picture of Yard/ });

  await turnByHand(page, guide, picture);
  await clickAt(picture, PAN_LANDING);

  await expect(guide).toContainText('2 of 2: up and down');
  await turnByHand(page, guide, picture);
  await clickAt(picture, TILT_LANDING);

  await expect(guide).toContainText(
    'The picture spans 41% of the pan range and 27% of the tilt range.',
  );
  await guide.getByRole('button', { name: 'Done' }).click();
  await expect(guide).toHaveCount(0);
  await expect(page.getByTestId('ptz-calibration-mark')).toHaveCount(0);

  const log = await sent(page);
  const calls = log.filter((line) => line.includes('calibration/'));
  expect(calls.map((line) => line.split(' ').slice(0, 2).join(' '))).toEqual([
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
    // 0.41, give or take the pixel the click landed on.
    /^0\.4[01]\d?$/,
  );
});
