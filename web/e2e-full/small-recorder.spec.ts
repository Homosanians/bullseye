import { expect, test, type Locator, type Page } from '@playwright/test';

/*
 * The small recorder through a real browser, against the running box and CameraSim
 * (`bash deploy/e2e.sh <image> --browser`): a camera is adopted in the wizard, its tile shows
 * moving live video, a click on the time scroller plays the recording in the same view, high quality plays the main
 * stream, and the settings save against the real server. Media Source Extensions against the
 * box's own fMP4, the only place where they meet outside a person's browser.
 */

const CAMERA = process.env.BULLSEYE_E2E_CAMERA ?? 'camera:8581';
const ADMIN_USER = process.env.BULLSEYE_E2E_ADMIN_USER ?? 'admin';
const ADMIN_PASSWORD = process.env.BULLSEYE_E2E_ADMIN_PASSWORD ?? 'sim-admin-password';
/** CameraSim's cam1, both streams. */
const FPS = 25;

/**
 * Resolves when the video shows moving pictures `width` wide: over one window of at least 2 s
 * of its own clock, on one media source, it decoded at least 80 % of the frames that stretch
 * holds. A skip over a hole moves the clock without frames, and a new media source starts its
 * count again; neither passes.
 */
async function expectMoving(video: Locator, width: number, label: string) {
  await expect
    .poll(() => video.evaluate((element: HTMLVideoElement) => element.videoWidth), {
      timeout: 30_000,
      message: `${label}: a picture ${width} wide`,
    })
    .toBe(width);
  const sample = () =>
    video.evaluate((element: HTMLVideoElement) => ({
      at: element.currentTime,
      // A plain number: the quality object's members are getters, which do not cross over.
      frames: element.getVideoPlaybackQuality().totalVideoFrames,
      source: element.currentSrc,
    }));
  // Settled first: a player that has just been given another stream may still move to its
  // moment (a seek). Playing is half a second of clock over half a second, give or take.
  await expect
    .poll(
      async () => {
        const before = await sample();
        await new Promise((resolve) => setTimeout(resolve, 500));
        const after = await sample();
        return after.source === before.source && Math.abs(after.at - before.at - 0.5) < 0.3;
      },
      { timeout: 15_000, message: `${label}: playing at its own pace` },
    )
    .toBe(true);
  const start = await sample();
  await expect
    .poll(async () => (await sample()).at - start.at, {
      timeout: 15_000,
      message: `${label}: its clock moves on 2 s`,
    })
    .toBeGreaterThan(2);
  const end = await sample();
  expect(end.source, `${label}: one media source over the window`).toBe(start.source);
  const played = end.at - start.at;
  expect(
    end.frames - start.frames,
    `${label}: frames decoded over ${played.toFixed(2)} s of its clock`,
  ).toBeGreaterThanOrEqual(0.8 * FPS * played);
}

/** The video of a live tile that holds its picture (a tile has two, see LiveTile). */
const frontVideo = (tile: Locator) => tile.locator('video[data-front]');

/** True when the front video shows a picture: decoded, not seeking, and not hidden by the tile. */
const showsPicture = (video: Locator, width: number) =>
  video.evaluate(
    (element: HTMLVideoElement, wide: number) =>
      element.videoWidth === wide &&
      element.readyState >= 2 &&
      !element.seeking &&
      !element.hasAttribute('data-hidden'),
    width,
  );

async function signIn(page: Page) {
  await page.goto('./');
  const form = page.getByRole('form', { name: 'Sign in' });
  await form.getByLabel('Username').fill(ADMIN_USER);
  await form.getByLabel('Password').fill(ADMIN_PASSWORD);
  await form.getByRole('button', { name: 'Sign in' }).click();
  await expect(form).toHaveCount(0);
}

/**
 * How far back the timeline is clicked: in the newest footage, the segment being written (a
 * segment lasts 60 s, and the camera has recorded about half a minute by then).
 */
const PLAY_AGO_MS = 20_000;

/** Room above and below the time scroller's scale, in pixels (TimeScroller.tsx, SCALE_INSET_PX). */
const SCALE_INSET_PX = 12;

/** Clicks the time scroller's scale `agoMs` before now, wherever its view is (it zooms and pans). */
async function clickAgo(scale: Locator, agoMs: number) {
  const box = await scale.boundingBox();
  if (!box) throw new Error('the time scroller has no box');
  const min = Number(await scale.getAttribute('aria-valuemin'));
  const max = Number(await scale.getAttribute('aria-valuemax'));
  const at = Date.now() - agoMs;
  expect(at, 'the moment is in the scale’s view').toBeGreaterThan(min);
  // The top of the scale is now (live), and time runs down it.
  const y = SCALE_INSET_PX + ((max - at) / (max - min)) * (box.height - 2 * SCALE_INSET_PX);
  await scale.click({ position: { x: 40, y } });
}

/** The camera this test added, once the box has it. */
let added: string | null = null;

test.afterEach(async ({ page }) => {
  // It goes again, also when the test failed, and nothing else does: the box may hold others.
  if (added === null) return;
  await page.evaluate((id) => fetch(`api/v1/devices/${id}`, { method: 'DELETE' }), added);
  added = null;
});

test('a camera is added in the browser, shows live, and a click on the time scroller plays the recording', async ({
  page,
  baseURL,
}) => {
  const errors: { text: string; url: string }[] = [];
  const foreign: string[] = [];
  const origin = new URL(baseURL ?? '').origin;
  page.on('pageerror', (error) => errors.push({ text: error.message, url: '' }));
  page.on('console', (message) => {
    if (message.type() !== 'error') return;
    errors.push({ text: message.text(), url: message.location().url });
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

  let addedAt = 0;
  await test.step('the wizard: a camera added by address, through to recording', async () => {
    await signIn(page);
    await page.goto('./#/live');
    await expect(page.getByText('No cameras yet')).toBeVisible();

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
    // The tuning step is skipped: the streams stay as the camera has them.
    await page
      .getByRole('dialog', { name: 'Tune streams' })
      .getByRole('button', { name: 'Skip' })
      .click();

    const testStep = page.getByRole('dialog', { name: 'Test streams' });
    const measured = testStep.getByRole('table', { name: 'Measured streams' });
    await expect(measured.getByRole('row')).toHaveCount(3, { timeout: 40_000 });
    // Over the first second alone: one frame whose own time is 20 ms off already reads as 24 or 26.
    await expect(measured).toContainText(/H\.264, 1280×720, 2[456] fps/);
    // The preview in the wizard is live video already, from the adoption's own preview: the
    // camera is not adopted yet, so it has no live stream.
    await expectMoving(frontVideo(testStep), 640, 'wizard preview');
    expect(sockets.filter((at) => at.includes('/preview/'))).not.toEqual([]);
    expect(sockets.filter((at) => at.includes('/live/'))).toEqual([]);
    addedAt = Date.now();
    await testStep.getByRole('button', { name: 'Start recording' }).click();
    await expect(page.getByRole('table', { name: 'Devices' }).locator('tbody tr')).toHaveCount(1);
    // The box had no camera when the test began, so the one it has is the test's.
    added = await page.evaluate(async () => {
      const listed = (await (await fetch('api/v1/devices')).json()) as { items: { id: string }[] };
      return listed.items[0]?.id ?? null;
    });
    expect(added, 'the box lists the camera that was added').not.toBeNull();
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
        { timeout: 30_000, message: 'the box says the camera is online' },
      )
      .toBe('online');
    console.log(`MEASURED camera online ${Date.now() - addedAt} ms after Start recording`);
  });

  const tile = page.getByRole('list', { name: 'Cameras' }).getByRole('listitem').first();
  await test.step('the live grid: the sub stream, moving', async () => {
    const opened = Date.now();
    await page.goto('./#/live');
    // The first picture shown: decoded at the live moment and no longer hidden (livePlayer.ts),
    // not the metadata, which comes before it.
    await expect
      .poll(() => showsPicture(frontVideo(tile), 640), {
        timeout: 30_000,
        message: 'grid tile: a picture shown',
      })
      .toBe(true);
    console.log(`MEASURED first live frame ${Date.now() - opened} ms after opening the grid`);
    await expectMoving(frontVideo(tile), 640, 'grid tile');
    await expect(tile.getByRole('figure')).toHaveAttribute('data-state', 'playing');
  });

  const scroller = page.getByRole('region', { name: 'Time' });
  const scale = scroller.getByRole('slider', { name: 'Time on the scale' });
  const track = scroller.getByTestId('track');
  const recording = page.locator('video[aria-label^="Recording of"]');
  await test.step('the one-camera view: a click in the past plays the recording', async () => {
    // Let it record half a minute: the first segment is still being written. So only the open
    // segment is listed and probed below; a closed one is served by the same route and is
    // checked by the API e2e (tests/Bullseye.Tests.E2E, whole and by range) and the unit tests,
    // which is why this test no longer waits past a segment's end.
    await page.waitForTimeout(30_000);
    // Every segment the box lists is served, the one being written too (until PR 65 that one
    // answered 404 through the stack).
    const answers = await page.evaluate(async () => {
      const devices = (await (await fetch('api/v1/devices')).json()) as { items: { id: string }[] };
      const id = devices.items[0]?.id ?? '';
      const now = Date.now();
      const from = new Date(now - 600_000).toISOString();
      const to = new Date(now).toISOString();
      const listing = (await (
        await fetch(`api/v1/devices/${id}/segments?stream=sub&from=${from}&to=${to}`)
      ).json()) as { items: { start: string; open: boolean }[] };
      const said: { open: boolean; url: string; status: number }[] = [];
      for (const item of listing.items) {
        const url = new URL(
          `api/v1/devices/${id}/recordings/sub/${Date.parse(item.start)}.mp4`,
          location.href,
        ).href;
        const file = await fetch(url, { headers: { Range: 'bytes=0-7' } });
        said.push({ open: item.open, url, status: file.status });
      }
      return said;
    });
    console.log(
      `SEGMENTS ${answers.map((a) => `${a.open ? 'open' : 'closed'} ${a.url}: ${a.status}`).join('; ')}`,
    );
    expect(
      answers.some((answer) => answer.open),
      'a segment being written is listed',
    ).toBe(true);
    expect(
      answers.filter((answer) => answer.status !== 200 && answer.status !== 206),
      'segments the box lists and does not serve',
    ).toEqual([]);

    // The one-camera view, live: the same view plays the recording.
    await tile.getByRole('button', { name: /^Show .* large$/ }).click();
    await expect(page).toHaveURL(/#\/live\/[^/?]+$/);
    await expect(track).not.toHaveCount(0);
    console.log(
      `MEASURED recording visible on the scroller ${Date.now() - addedAt} ms after the camera was added`,
    );
    // An hour is the scale at first: the last minute is a few pixels. Zoomed in about now, to
    // five minutes, it is well inside.
    await scale.focus();
    for (let step = 0; step < 3; step++) await page.keyboard.press('+');
    // The scale eases into its zoom: a place worked out on the way there is another moment.
    await expect
      .poll(
        async () =>
          Number(await scale.getAttribute('aria-valuemax')) -
          Number(await scale.getAttribute('aria-valuemin')),
        { message: 'the scale has come to five minutes' },
      )
      .toBe(300_000);
    const clicked = Date.now();
    await clickAgo(scale, PLAY_AGO_MS);
    await expect(page).toHaveURL(/#\/live\/[^/?]+\?at=\d+$/);
    // High quality is the default for a camera that has it: the main stream plays.
    await expect
      .poll(() => showsPicture(recording, 1280), {
        timeout: 20_000,
        message: 'playback main: a picture shown',
      })
      .toBe(true);
    console.log(`MEASURED playback started ${Date.now() - clicked} ms after the click`);
    await expectMoving(recording, 1280, 'playback main');
    const stage = page.locator('figure[data-mode="playback"]');
    await expect(stage.getByText(/^Playback, /)).toBeVisible();
    await expect(stage.getByText('Live', { exact: true })).toHaveCount(0);
    await expect(stage).not.toContainText(/could not|failed|no footage|Cannot play/i);
    // The marker goes with the picture, a second of it for a second of the clock.
    const marker = async () => Number(await scale.getAttribute('aria-valuenow'));
    const before = await marker();
    await page.waitForTimeout(2000);
    const moved = (await marker()) - before;
    expect(moved, 'the marker moved with the picture over 2 s').toBeGreaterThan(1500);
    expect(moved).toBeLessThan(3500);
  });

  await test.step('low quality plays the sub stream from the moment on screen', async () => {
    // The segmented control's radio is drawn under its label: the label is what a user clicks.
    await page.getByText('LQ', { exact: true }).click();
    await expect(page.getByRole('radio', { name: 'Low quality (sub stream)' })).toBeChecked();
    await expectMoving(recording, 640, 'playback sub');
  });

  await test.step('back to live: the live picture takes over', async () => {
    await scroller.getByRole('button', { name: 'Back to live' }).click();
    await expect(page).toHaveURL(/#\/live\/[^/?]+$/);
    const live = page.locator('figure[data-mode="live"]');
    await expect
      .poll(() => showsPicture(frontVideo(live), 640), {
        timeout: 30_000,
        message: 'live again: a picture shown',
      })
      .toBe(true);
    await expect(live.getByText('Live', { exact: true })).toBeVisible();
    await expect(live.getByText(/^Playback/)).toHaveCount(0);
  });

  await test.step('the Recordings item of the rail opens Playback', async () => {
    await page
      .getByRole('navigation', { name: 'Main' })
      .getByRole('link', { name: 'Recordings' })
      .click();
    await expect(page).toHaveURL(/#\/live\/[^/?]+\?at=\d+$/);
    await expect(page.locator('figure[data-mode="playback"]')).toBeVisible();
  });

  await test.step('the settings save against the real server and survive a reload', async () => {
    await page.goto('./#/settings/storage/retention');
    const form = page.getByRole('form', { name: 'Retention' });
    const days = () => form.getByRole('spinbutton', { name: 'Age limit in days' });
    await form.getByRole('switch', { name: 'Never keep footage longer than' }).click();
    await days().fill('14');
    // Save says it is done by its own state: nothing is left to save.
    const save = page.getByRole('button', { name: 'Save' });
    await save.click();
    await expect(save).toBeDisabled();
    await page.reload();
    await expect(days()).toHaveValue('14');
    await expect(page.getByRole('button', { name: /^System health/ })).toBeVisible();
  });

  expect(
    errors.map((error) => (error.url === '' ? error.text : `${error.text} (${error.url})`)),
    'errors in the page',
  ).toEqual([]);
  expect(foreign, 'requests to another origin').toEqual([]);
});
