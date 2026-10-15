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
  // A plain number: the quality object's members are getters, which do not cross over.
  const frames = await video.evaluate(
    (element: HTMLVideoElement) => element.getVideoPlaybackQuality().totalVideoFrames,
  );
  expect(frames).toBeGreaterThan(20);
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

/** How far back the timeline is clicked: in the first segment, which has closed by then. */
const PLAY_AGO_MS = 50_000;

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
  // Every refused request is named in the output as it happens: the failure that follows one
  // (a recording that does not play) is then explained.
  page.on('response', async (response) => {
    if (response.status() < 400) return;
    const said = await response.text().catch(() => '');
    console.log(
      `REFUSED ${response.status()} ${response.request().method()} ${response.url()} ${said.slice(0, 300)}`,
    );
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
  // The box calls a camera online once its streams run. A tile of a camera it has as offline
  // asks for the stream only every 30 s, so the grid is opened once the box says online.
  await expect
    .poll(
      // From the page, which trusts the box's certificate; the test's own client does not.
      () =>
        page.evaluate(async () => {
          const answer = await fetch('api/v1/devices');
          const body = (await answer.json()) as { items?: { status?: string }[] };
          return body.items?.[0]?.status;
        }),
      { timeout: 30_000 },
    )
    .toBe('online');
  console.log(`MEASURED camera online ${Date.now() - addedAt} ms after Start recording`);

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

  // Let it record past the first segment's end (60 s), then play back by clicking the timeline.
  await page.waitForTimeout(75_000);
  // What the box answers for each segment of the sub stream, the one being written included.
  const answers = await page.evaluate(async () => {
    const devices = (await (await fetch('api/v1/devices')).json()) as { items: { id: string }[] };
    const id = devices.items[0]?.id ?? '';
    const now = Date.now();
    const from = new Date(now - 600_000).toISOString();
    const to = new Date(now).toISOString();
    const listing = (await (
      await fetch(`api/v1/devices/${id}/segments?stream=sub&from=${from}&to=${to}`)
    ).json()) as { items: { start: string; open: boolean }[] };
    const said: string[] = [];
    for (const item of listing.items) {
      const file = await fetch(
        `api/v1/devices/${id}/recordings/sub/${Date.parse(item.start)}.mp4`,
        {
          headers: { Range: 'bytes=0-7' },
        },
      );
      said.push(`${item.open ? 'open' : 'closed'} ${item.start}: ${file.status}`);
    }
    return said;
  });
  console.log(`SEGMENTS ${answers.join('; ')}`);
  // Every segment listed is served, the one being written too (a click on recent footage plays
  // it). Soft, so that the rest of the run still says what works.
  expect
    .soft(
      answers.filter((answer) => !/: 20[06]$/.test(answer)),
      'segments the box lists and does not serve',
    )
    .toEqual([]);
  await tile.getByRole('link').click();
  const bar = page.getByRole('slider', { name: /^Recordings of / });
  await expect(bar.getByTestId('coverage')).not.toHaveCount(0);
  console.log(
    `MEASURED recording visible on the timeline ${Date.now() - addedAt} ms after the camera was added`,
  );
  // A day is the bar's width at first: the last minute is its last pixel or two, under the edge of
  // the page. Zoomed in about now, to under three minutes, it is well inside.
  await bar.focus();
  for (let step = 0; step < 9; step++) await page.keyboard.press('+');
  // Inside the first segment, which is closed by now.
  const recording = page.locator('video[aria-label^="Recording of"]');
  const clicked = Date.now();
  await clickAgo(bar, PLAY_AGO_MS);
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
  await clickAgo(bar, PLAY_AGO_MS);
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
