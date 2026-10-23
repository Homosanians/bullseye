import { expect, test, type Page } from '@playwright/test';

/*
 * The grid in Playback through a real browser, against the running box and two CameraSim
 * cameras (`bash deploy/e2e.sh <image> --browser`, with BULLSEYE_E2E_CAMERA_2 set): every tile
 * plays its camera's recording from one picked time on the grid's shared clock, and with the
 * grid paused the two pictures are within half a second of each other. Each tile writes the
 * wall-clock time of its picture to `data-picture-ms`, which is what is compared.
 *
 * Not run in the mocked e2e: the mocked box has no files to play (e2e/gridPlayback.spec.ts).
 * The second camera defaults to CameraSim's 8583 (H.264, a login); H.265 cameras are left out
 * because the bundled Chromium of CI has no H.265.
 */

const CAMERA_1 = process.env.BULLSEYE_E2E_CAMERA ?? 'camera:8581';
const CAMERA_2 = process.env.BULLSEYE_E2E_CAMERA_2 ?? 'camera:8583';
const ADMIN_USER = process.env.BULLSEYE_E2E_ADMIN_USER ?? 'admin';
const ADMIN_PASSWORD = process.env.BULLSEYE_E2E_ADMIN_PASSWORD ?? 'sim-admin-password';
/** How far back the grid is played from: in the segment being written, as the one-camera test does. */
const PLAY_AGO_MS = 20_000;
/** The most two tiles' pictures may differ with the grid paused. */
const SYNC_MS = 500;

async function signIn(page: Page) {
  await page.goto('./');
  const form = page.getByRole('form', { name: 'Sign in' });
  await form.getByLabel('Username').fill(ADMIN_USER);
  await form.getByLabel('Password').fill(ADMIN_PASSWORD);
  await form.getByRole('button', { name: 'Sign in' }).click();
  await expect(form).toHaveCount(0);
}

/** Adds a camera by address through the wizard, to the point of recording. */
async function addCamera(page: Page, address: string) {
  await page.goto('./#/devices');
  const rows = page.getByRole('table', { name: 'Devices' }).locator('tbody tr');
  const before = await rows.count();
  await page.getByRole('button', { name: 'Add camera' }).first().click();
  const find = page.getByRole('dialog', { name: 'Add camera' });
  await find.getByLabel('Add by address').fill(address);
  await find.getByRole('button', { name: 'Find' }).click();
  const login = page.getByRole('dialog', { name: 'New camera found' });
  await login.getByLabel('Username').fill('viewer');
  await login.getByLabel('Password', { exact: true }).fill('sim-password');
  await login.getByRole('button', { name: 'Proceed' }).click();
  await page
    .getByRole('dialog', { name: 'Assign streams' })
    .getByRole('button', { name: 'Continue' })
    .click();
  await page
    .getByRole('dialog', { name: 'Tune streams' })
    .getByRole('button', { name: 'Skip' })
    .click();
  const testStep = page.getByRole('dialog', { name: 'Test streams' });
  await testStep.getByRole('button', { name: 'Start recording' }).click({ timeout: 60_000 });
  await expect(rows).toHaveCount(before + 1);
}

test('the grid plays two cameras from a past time on one clock: the pictures are within half a second', async ({
  page,
}) => {
  await signIn(page);
  await addCamera(page, CAMERA_1);
  await addCamera(page, CAMERA_2);
  // Both cameras online (a tile of an offline camera asks only every 30 s), then footage to play.
  await expect
    .poll(
      () =>
        page.evaluate(async () => {
          const answer = await fetch('api/v1/devices');
          const body = (await answer.json()) as { items?: { status?: string }[] };
          return (body.items ?? []).map((device) => device.status).join(',');
        }),
      { timeout: 60_000, message: 'the box says both cameras are online' },
    )
    .toMatch(/^(online,)+online$/);
  await page.waitForTimeout(30_000);

  await page.goto(`./#/live?at=${Date.now() - PLAY_AGO_MS}`);
  const tiles = page.locator('ul[aria-label="Cameras"] figure[data-device]');
  // The two just added, and any camera an earlier test left on the box.
  expect(await tiles.count()).toBeGreaterThanOrEqual(2);
  for (const tile of await tiles.all()) {
    await expect(tile).toHaveAttribute('data-mode', 'playback');
    await expect(tile).toHaveAttribute('data-state', 'playing', { timeout: 60_000 });
    await expect(tile.locator('video[aria-label^="Recording of"]')).toBeVisible();
  }
  const bar = page.getByRole('toolbar', { name: 'Controls of all cameras' });

  // Let them run, then hold the clock: a paused grid has both pictures still, and the times are
  // read together in one call.
  await page.waitForTimeout(5000);
  await bar.getByRole('button', { name: 'Pause' }).click();
  await expect(bar.getByRole('button', { name: 'Play', exact: true })).toBeVisible();
  await page.waitForTimeout(1500);

  const read = () =>
    tiles.evaluateAll((figures) =>
      figures.map((figure) => Number((figure as HTMLElement).dataset.pictureMs)),
    );
  const spread = (times: number[]) => Math.max(...times) - Math.min(...times);
  const times = await read();
  for (const time of times) expect(Number.isFinite(time), 'a tile has a picture time').toBe(true);
  console.log(`GRID SYNC pictures ${times.join(', ')} differ by ${String(spread(times))} ms`);
  expect(spread(times), 'the pictures of the tiles').toBeLessThan(SYNC_MS);
  // They are where the grid was played from, give or take what ran.
  expect(Math.min(...times)).toBeGreaterThan(Date.now() - PLAY_AGO_MS - 60_000);

  // Playing again runs them on together.
  await bar.getByRole('button', { name: 'Play', exact: true }).click();
  await page.waitForTimeout(3000);
  await bar.getByRole('button', { name: 'Pause' }).click();
  await page.waitForTimeout(1500);
  const later = await read();
  expect(Math.min(...later)).toBeGreaterThan(Math.min(...times));
  expect(spread(later)).toBeLessThan(SYNC_MS);
});
