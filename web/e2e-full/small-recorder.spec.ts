import { expect, test, type Locator, type Page } from '@playwright/test';

/*
 * The small recorder through a real browser, against the running box and CameraSim
 * (`bash deploy/e2e.sh <image> --browser`): a camera is adopted in the wizard, its tile shows
 * moving live video, a click on the timeline plays the recording, high quality plays the main
 * stream, and the settings save against the real server. Media Source Extensions against the
 * box's own fMP4, the only place where they meet outside a person's browser.
 */

const CAMERA = process.env.BULLSEYE_E2E_CAMERA ?? 'camera:8581';
const ADMIN_USER = process.env.BULLSEYE_E2E_ADMIN_USER ?? 'admin';
const ADMIN_PASSWORD = process.env.BULLSEYE_E2E_ADMIN_PASSWORD ?? 'sim-admin-password';

/** Resolves when the video has decoded frames of `width` and its clock moves: moving pictures. */
async function expectMoving(video: Locator, width: number) {
  await expect
    .poll(() => video.evaluate((element: HTMLVideoElement) => element.videoWidth), {
      timeout: 30_000,
    })
    .toBe(width);
  const before = await video.evaluate((element: HTMLVideoElement) => element.currentTime);
  await expect
    .poll(() => video.evaluate((element: HTMLVideoElement) => element.currentTime), {
      timeout: 15_000,
    })
    .toBeGreaterThan(before + 1);
  const quality = await video.evaluate((element: HTMLVideoElement) =>
    element.getVideoPlaybackQuality(),
  );
  expect(quality.totalVideoFrames).toBeGreaterThan(20);
}

/** The video of a live tile that holds its picture (a tile has two, see LiveTile). */
const frontVideo = (tile: Locator) => tile.locator('video[data-front]');

async function signIn(page: Page) {
  await page.goto('./');
  const form = page.getByRole('form', { name: 'Sign in' });
  await form.getByLabel('Username').fill(ADMIN_USER);
  await form.getByLabel('Password').fill(ADMIN_PASSWORD);
  await form.getByRole('button', { name: 'Sign in' }).click();
  await expect(form).toHaveCount(0);
}

/** Clicks the timeline bar `agoMs` before now, wherever its view is (it zooms and pans). */
async function clickAgo(bar: Locator, agoMs: number) {
  const box = await bar.boundingBox();
  if (!box) throw new Error('the timeline bar has no box');
  const min = Number(await bar.getAttribute('aria-valuemin'));
  const max = Number(await bar.getAttribute('aria-valuemax'));
  const at = Date.now() - agoMs;
  expect(at, 'the moment is in the bar’s view').toBeGreaterThan(min);
  const x = Math.min(box.width - 1, (box.width * (at - min)) / (max - min));
  await bar.click({ position: { x, y: box.height / 2 } });
}

test('a camera is added in the browser, shows live, and a click on the timeline plays the recording', async ({
  page,
  baseURL,
}) => {
  const errors: string[] = [];
  const foreign: string[] = [];
  const origin = new URL(baseURL ?? '').origin;
  page.on('pageerror', (error) => errors.push(error.message));
  page.on('console', (message) => {
    if (message.type() === 'error') errors.push(message.text());
  });
  const sockets: string[] = [];
  page.on('websocket', (socket) => sockets.push(new URL(socket.url()).pathname));
  page.on('request', (request) => {
    const url = new URL(request.url());
    if (
      !['data:', 'blob:'].includes(url.protocol) &&
      url.origin !== origin &&
      url.origin !== origin.replace(/^http/, 'ws')
    ) {
      foreign.push(request.url());
    }
  });

  await signIn(page);
  await page.goto('./#/live');
  await expect(page.getByText('No camera is added yet.')).toBeVisible();

  // The wizard, by address, through to recording.
  await page.goto('./#/devices');
  await page.getByRole('button', { name: 'Add camera' }).first().click();
  const find = page.getByRole('dialog', { name: 'Add camera' });
  await find.getByLabel('Add by address').fill(CAMERA);
  await find.getByRole('button', { name: 'Find' }).click();
  const login = page.getByRole('dialog', { name: 'New camera found' });
  await login.getByLabel('Username').fill('viewer');
  await login.getByLabel('Password', { exact: true }).fill('sim-password');
  await login.getByRole('button', { name: 'Proceed' }).click();
  await page
    .getByRole('dialog', { name: 'Assign streams' })
    .getByRole('button', { name: 'Continue' })
    .click();

  const testStep = page.getByRole('dialog', { name: 'Test streams' });
  const measured = testStep.getByRole('table', { name: 'Measured streams' });
  await expect(measured.getByRole('row')).toHaveCount(3, { timeout: 40_000 });
  await expect(measured).toContainText('H.264, 1280×720, 25 fps');
  // The preview in the wizard is live video already, from the adoption's own preview: the
  // camera is not adopted yet, so it has no live stream.
  await expectMoving(frontVideo(testStep), 640);
  expect(sockets.filter((at) => at.includes('/preview/'))).not.toEqual([]);
  expect(sockets.filter((at) => at.includes('/live/'))).toEqual([]);
  const addedAt = Date.now();
  await testStep.getByRole('button', { name: 'Start recording' }).click();
  await expect(page.getByRole('table', { name: 'Devices' }).locator('tbody tr')).toHaveCount(1);

  // The live grid: the sub stream, moving.
  const opened = Date.now();
  await page.goto('./#/live');
  const tile = page.getByRole('list', { name: 'Cameras' }).getByRole('listitem').first();
  await expect
    .poll(() => frontVideo(tile).evaluate((element: HTMLVideoElement) => element.videoWidth), {
      timeout: 30_000,
    })
    .toBe(640);
  console.log(`MEASURED first live frame ${Date.now() - opened} ms after opening the grid`);
  await expectMoving(frontVideo(tile), 640);
  await expect(tile.getByRole('figure')).toHaveAttribute('data-state', 'playing');

  // Let it record, then play back from twenty seconds ago by a click on the timeline.
  await page.waitForTimeout(30_000);
  await tile.getByRole('link').click();
  const bar = page.getByRole('slider', { name: /^Recordings of / });
  await expect(bar.getByTestId('coverage')).not.toHaveCount(0);
  console.log(
    `MEASURED recording visible on the timeline ${Date.now() - addedAt} ms after the camera was added`,
  );
  const recording = page.locator('video[aria-label^="Recording of"]');
  const clicked = Date.now();
  await clickAgo(bar, 20_000);
  await expect
    .poll(() => recording.evaluate((element: HTMLVideoElement) => element.videoWidth), {
      timeout: 20_000,
    })
    .toBe(640);
  console.log(`MEASURED playback started ${Date.now() - clicked} ms after the click`);
  await expectMoving(recording, 640);
  await expect(page.getByRole('status', { name: 'Playback' })).not.toContainText(
    /could not|failed|no footage/i,
  );

  // High quality plays the main stream.
  await page.getByRole('radio', { name: 'High quality' }).check({ force: true });
  await clickAgo(bar, 20_000);
  await expectMoving(recording, 1280);

  // The settings save against the real server and survive a reload.
  await page.goto('./#/settings/storage/retention');
  const days = () =>
    page.getByRole('form', { name: 'Retention' }).getByRole('spinbutton', { name: 'Total days' });
  await days().fill('14');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText('Settings saved')).toBeVisible();
  await page.reload();
  await expect(days()).toHaveValue('14');
  await expect(page.getByRole('button', { name: /^System health/ })).toBeVisible();

  expect(errors, 'errors in the page').toEqual([]);
  expect(foreign, 'requests to another origin').toEqual([]);
});
