import { expect, test, type Locator, type Page } from '@playwright/test';

/*
 * The grid in Playback through a real browser, against the running box and two CameraSim
 * cameras (`bash deploy/e2e.sh <image> --browser`): every tile plays its camera's recording from
 * one picked time on the grid's shared clock, and with the grid paused the two pictures are
 * within half a second of each other. Each tile writes the wall-clock time of its picture to
 * `data-picture-ms`, which is what is compared.
 *
 * Not run in the mocked e2e: the mocked box has no files to play (e2e/gridPlayback.spec.ts).
 * The cameras are CameraSim's 8581 (main and sub, H.264) and 8583 (one H.264 profile, "secure":
 * the same ONVIF login, `viewer` / `sim-password`; with one stream the wizard has no roles to
 * assign). H.265 cameras are left out: the bundled Chromium of CI has no H.265. The cameras the
 * test adds are removed again after it, so that the specs after it find the box as they expect.
 */

const CAMERA_1 = process.env.BULLSEYE_E2E_CAMERA ?? 'camera:8581';
const CAMERA_2 = process.env.BULLSEYE_E2E_CAMERA_2 ?? 'camera:8583';
const ADMIN_USER = process.env.BULLSEYE_E2E_ADMIN_USER ?? 'admin';
const ADMIN_PASSWORD = process.env.BULLSEYE_E2E_ADMIN_PASSWORD ?? 'sim-admin-password';
/** How far back the grid is played from: in the segment being written, as the one-camera test does. */
const PLAY_AGO_MS = 20_000;
/** The most two tiles' pictures may differ with the grid paused. */
const SYNC_MS = 500;

/** The ids of the cameras this test added, to remove them again. */
const added: string[] = [];

async function signIn(page: Page) {
  await page.goto('./');
  const form = page.getByRole('form', { name: 'Sign in' });
  await form.getByLabel('Username').fill(ADMIN_USER);
  await form.getByLabel('Password').fill(ADMIN_PASSWORD);
  await form.getByRole('button', { name: 'Sign in' }).click();
  await expect(form).toHaveCount(0);
}

/** The ids and statuses of the box's cameras, read from the page (which trusts the box's certificate). */
function devices(page: Page): Promise<{ id: string; status: string }[]> {
  return page.evaluate(async () => {
    const answer = await fetch('api/v1/devices');
    const body = (await answer.json()) as { items?: { id: string; status: string }[] };
    return body.items ?? [];
  });
}

/** Adds a camera by address through the wizard, to the point of recording; returns its id. */
async function addCamera(page: Page, address: string): Promise<string> {
  const before = new Set((await devices(page)).map((device) => device.id));
  await page.goto('./#/devices');
  await page.getByRole('button', { name: 'Add camera' }).first().click();
  const find = page.getByRole('dialog', { name: 'Add camera' });
  await find.getByLabel('Add by address').fill(address);
  await find.getByRole('button', { name: 'Find' }).click();
  const login = page.getByRole('dialog', { name: 'New camera found' });
  await login.getByLabel('Username').fill('viewer');
  await login.getByLabel('Password', { exact: true }).fill('sim-password');
  await login.getByRole('button', { name: 'Proceed' }).click();
  // The steps after the login depend on the camera: a camera with one stream has no roles to
  // assign. Each is taken as it comes, until the test step is there, and is left only once it has
  // gone: it stays on screen while the box saves it, and must not be taken twice.
  const roles = page.getByRole('dialog', { name: 'Assign streams' });
  const tune = page.getByRole('dialog', { name: 'Tune streams' });
  const test = page.getByRole('dialog', { name: 'Test streams' });
  for (let step = 0; step < 3; step += 1) {
    await expect(roles.or(tune).or(test)).toBeVisible({ timeout: 60_000 });
    if (await test.isVisible()) break;
    const current = (await roles.isVisible()) ? roles : tune;
    await current.getByRole('button', { name: current === roles ? 'Continue' : 'Skip' }).click();
    await expect(current).toBeHidden({ timeout: 60_000 });
  }
  await test.getByRole('button', { name: 'Start recording' }).click({ timeout: 60_000 });
  let id = '';
  await expect
    .poll(
      async () => {
        id = (await devices(page)).find((device) => !before.has(device.id))?.id ?? '';
        return id;
      },
      { timeout: 30_000, message: 'the camera is on the box' },
    )
    .not.toBe('');
  added.push(id);
  return id;
}

/** The picture time of each tile, written by the tile as the picture moves; NaN while it has none. */
const pictureTimes = (tiles: Locator) =>
  tiles.evaluateAll((figures) =>
    figures.map((figure) => Number((figure as HTMLElement).dataset.pictureMs)),
  );

test.afterEach(async ({ page }) => {
  // The cameras this test added go again, also when it failed.
  const ids = added.splice(0);
  if (ids.length === 0) return;
  await page.evaluate(
    (gone) => Promise.all(gone.map((id) => fetch(`api/v1/devices/${id}`, { method: 'DELETE' }))),
    ids,
  );
});

test('the grid plays two cameras from a past time on one clock: the pictures are within half a second', async ({
  page,
}) => {
  await signIn(page);
  const first = await addCamera(page, CAMERA_1);
  const second = await addCamera(page, CAMERA_2);
  const mine = [first, second];
  // Both online (a tile of an offline camera asks only every 30 s).
  await expect
    .poll(
      async () =>
        (await devices(page))
          .filter((device) => mine.includes(device.id))
          .map((device) => device.status),
      { timeout: 60_000, message: 'the box says both cameras are online' },
    )
    .toEqual(['online', 'online']);
  // Footage to play: the segment being written holds the last seconds, so the grid is opened
  // 20 s back once the cameras have recorded for longer than that.
  await expect
    .poll(
      () =>
        page.evaluate(async (ids) => {
          const to = new Date().toISOString();
          const from = new Date(Date.now() - 600_000).toISOString();
          const longest: number[] = [];
          for (const id of ids) {
            const answer = await fetch(`api/v1/devices/${id}/coverage?from=${from}&to=${to}`);
            const body = (await answer.json()) as {
              streams?: { ranges: { start: string; end: string }[] }[];
            };
            const lengths = (body.streams ?? []).flatMap((stream) =>
              stream.ranges.map((range) => Date.parse(range.end) - Date.parse(range.start)),
            );
            longest.push(Math.max(0, ...lengths));
          }
          return Math.min(...longest);
        }, mine),
      { timeout: 90_000, intervals: [1000], message: 'both cameras have recorded 30 s' },
    )
    .toBeGreaterThan(30_000);

  await page.goto(`./#/live?at=${Date.now() - PLAY_AGO_MS}`);
  const tiles = page.locator(
    mine.map((id) => `ul[aria-label="Cameras"] figure[data-device="${id}"]`).join(', '),
  );
  await expect(tiles).toHaveCount(2);
  for (const tile of await tiles.all()) {
    await expect(tile).toHaveAttribute('data-mode', 'playback');
    await expect(tile).toHaveAttribute('data-state', 'playing', { timeout: 60_000 });
    await expect(tile.locator('video[aria-label^="Recording of"]')).toBeVisible();
  }
  const bar = page.getByRole('toolbar', { name: 'Controls of all cameras' });

  // Running, the pictures move: the times of both tiles go on.
  const running = await pictureTimes(tiles);
  await expect
    .poll(async () => Math.min(...(await pictureTimes(tiles))), { timeout: 20_000 })
    .toBeGreaterThan(Math.max(...running));

  // Paused, the pictures settle: the times stop changing, and are then compared.
  await bar.getByRole('button', { name: 'Pause' }).click();
  await expect(bar.getByRole('button', { name: 'Play', exact: true })).toBeVisible();
  let last: number[] = [];
  await expect
    .poll(
      async () => {
        const now = await pictureTimes(tiles);
        const settled = now.length === last.length && now.every((time, at) => time === last[at]);
        last = now;
        return settled;
      },
      { timeout: 20_000, intervals: [500], message: 'the pictures settle' },
    )
    .toBe(true);
  for (const time of last) expect(Number.isFinite(time), 'a tile has a picture time').toBe(true);
  const spread = Math.max(...last) - Math.min(...last);
  console.log(`GRID SYNC pictures ${last.join(', ')} differ by ${String(spread)} ms`);
  expect(spread, 'the pictures of the two tiles').toBeLessThan(SYNC_MS);
  expect(Math.min(...last)).toBeGreaterThan(Date.now() - PLAY_AGO_MS - 120_000);

  // Playing again runs both on, and they stop within half a second of each other again.
  const paused = Math.min(...last);
  await bar.getByRole('button', { name: 'Play', exact: true }).click();
  await expect
    .poll(async () => Math.min(...(await pictureTimes(tiles))), { timeout: 20_000 })
    .toBeGreaterThan(paused);
  await bar.getByRole('button', { name: 'Pause' }).click();
  await expect(bar.getByRole('button', { name: 'Play', exact: true })).toBeVisible();
  await expect
    .poll(
      async () => {
        const now = await pictureTimes(tiles);
        const settled = now.length === last.length && now.every((time, at) => time === last[at]);
        last = now;
        return settled;
      },
      { timeout: 20_000, intervals: [500], message: 'the pictures settle again' },
    )
    .toBe(true);
  expect(Math.max(...last) - Math.min(...last)).toBeLessThan(SYNC_MS);
});
