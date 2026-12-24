import { appendFileSync } from 'node:fs';
import { expect, test, type Browser, type Page } from '@playwright/test';

/*
 * People, events, cases and sharing through a real browser, against the running box and CameraSim
 * (`bash deploy/e2e.sh <image> --browser`):
 *   - a case shared by link opens in a browser with no account and plays its clip; a device past
 *     the link's limit is refused, and a revoked link stops opening on the device that had it;
 *   - camera events from CameraSim's event camera 1 are marks on the one-camera view and rows of
 *     the Logs screen (the API half of that check is tests/Bullseye.Tests.E2E/AccessAndNoticesTests.cs).
 * The cameras and the case the tests make are removed again after each, so that the specs after
 * this one (small-recorder expects no camera) find the box as they expect. The share token is a
 * secret of the run: it is written to BULLSEYE_E2E_MARKERS, and deploy/e2e.sh checks that no line of
 * the box's log holds it.
 */

const CAMERA = process.env.BULLSEYE_E2E_CAMERA ?? 'camera:8581';
/** CameraSim's event camera 1 as the box reaches it, and its published port on this machine. */
const EVENT_CAMERA = process.env.BULLSEYE_E2E_EVENT_CAMERA_1 ?? 'camera:8460';
const EVENT_CONTROL = `http://${process.env.BULLSEYE_E2E_CAMERASIM_HOST ?? '127.0.0.1'}:${process.env.BULLSEYE_E2E_EVENTS_PUBLISH ?? '8607'}`;
const ADMIN_USER = process.env.BULLSEYE_E2E_ADMIN_USER ?? 'admin';
const ADMIN_PASSWORD = process.env.BULLSEYE_E2E_ADMIN_PASSWORD ?? 'sim-admin-password';
const PIN = process.env.BULLSEYE_E2E_CERT_SPKI;

const NOT_VALID = 'This link has expired or was withdrawn.';
const VIEWERS_FULL = 'This link has already been opened on as many devices as it allows.';

/** What the tests made, to remove again: cameras and cases. */
const madeCameras: string[] = [];
const madeCases: string[] = [];

interface Answer {
  status: number;
  body: unknown;
}

/** A call to the box's API from the page, which trusts the box's certificate and holds the session. */
function api(page: Page, method: string, path: string, body?: unknown): Promise<Answer> {
  return page.evaluate(
    async ({ method, path, body }) => {
      const answer = await fetch(`api/v1/${path}`, {
        method,
        headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
        body: body === undefined ? undefined : JSON.stringify(body),
      });
      const text = await answer.text();
      let parsed: unknown = text;
      try {
        parsed = text === '' ? null : JSON.parse(text);
      } catch {
        // Not JSON: kept as text.
      }
      return { status: answer.status, body: parsed };
    },
    { method, path, body },
  );
}

/** The answer's body, when the box answered `status`; otherwise the test fails with what it said. */
async function expectAnswer<T>(answer: Promise<Answer>, status: number, what: string): Promise<T> {
  const got = await answer;
  expect(got.status, `${what}: ${JSON.stringify(got.body)}`).toBe(status);
  return got.body as T;
}

async function signIn(page: Page) {
  await page.goto('./');
  const form = page.getByRole('form', { name: 'Sign in' });
  await form.getByLabel('Username').fill(ADMIN_USER);
  await form.getByLabel('Password').fill(ADMIN_PASSWORD);
  await form.getByRole('button', { name: 'Sign in' }).click();
  await expect(form).toHaveCount(0);
}

/** Adopts a camera through the API with CameraSim's login, under a name of the test's own; its id. */
async function adopt(page: Page, address: string, name: string): Promise<string> {
  const found = await expectAnswer<{ id: string }>(
    api(page, 'POST', 'discovery/probe', { address }),
    200,
    `probe ${address}`,
  );
  const adoption = await expectAnswer<{ id: string }>(
    api(page, 'POST', 'adoptions', {
      cameraId: found.id,
      username: 'viewer',
      password: 'sim-password',
    }),
    201,
    'adoption',
  );
  const tested = await expectAnswer<{ passed: boolean }>(
    api(page, 'POST', `adoptions/${adoption.id}/test`),
    200,
    'stream test',
  );
  expect(tested.passed, 'the stream test passed').toBe(true);
  const device = await expectAnswer<{ id: string }>(
    api(page, 'POST', `adoptions/${adoption.id}/confirm`, { name }),
    201,
    'start recording',
  );
  madeCameras.push(device.id);
  return device.id;
}

/** A context of its own: another device, with no session and no viewer cookie. */
function newDevice(browser: Browser, baseURL: string | undefined) {
  return browser.newContext({ baseURL, ignoreHTTPSErrors: !PIN });
}

/** Resolves when the page's clip video has drawn frames: decoded pictures, with its clock moving. */
async function expectFramesDrawn(page: Page) {
  const video = page.locator('video[aria-label^="Recording of"]');
  await expect
    .poll(
      () =>
        video.evaluate(
          (element: HTMLVideoElement) =>
            element.videoWidth > 0 &&
            element.getVideoPlaybackQuality().totalVideoFrames > 5 &&
            element.currentTime > 0,
        ),
      { timeout: 30_000, message: 'the shared clip draws frames' },
    )
    .toBe(true);
}

test.afterEach(async ({ page }) => {
  // What this test made goes again, also when it failed.
  const cases = madeCases.splice(0);
  const cameras = madeCameras.splice(0);
  if (cases.length + cameras.length === 0) return;
  await page.evaluate(
    async ({ cases, cameras }) => {
      for (const id of cases) await fetch(`api/v1/cases/${id}`, { method: 'DELETE' });
      for (const id of cameras) await fetch(`api/v1/devices/${id}`, { method: 'DELETE' });
    },
    { cases, cameras },
  );
});

test('a case shared by link opens in a browser and stops when revoked', async ({
  page,
  browser,
  baseURL,
}) => {
  await signIn(page);
  const id = await adopt(page, CAMERA, 'Walk shared');

  // Twelve seconds of footage to put in the clip.
  let from = 0;
  await expect
    .poll(
      async () => {
        const now = new Date();
        const coverage = await expectAnswer<{
          streams: { role?: string; ranges: { start: string; end: string }[] }[];
        }>(
          api(
            page,
            'GET',
            `devices/${id}/coverage?from=${encodeURIComponent(new Date(now.getTime() - 300_000).toISOString())}&to=${encodeURIComponent(now.toISOString())}`,
          ),
          200,
          'coverage',
        );
        const range = coverage.streams[0]?.ranges[0];
        if (range === undefined) return 0;
        from = Date.parse(range.start);
        return Date.parse(range.end) - from;
      },
      { timeout: 90_000, message: 'the camera has recorded 15 s' },
    )
    .toBeGreaterThan(15_000);

  const made = await expectAnswer<{ id: string }>(
    api(page, 'POST', 'cases', { title: 'Walk shared' }),
    201,
    'new case',
  );
  madeCases.push(made.id);
  await expectAnswer(
    api(page, 'POST', `cases/${made.id}/clips`, {
      cameraId: id,
      stream: 'main',
      start: new Date(from + 1_000).toISOString(),
      end: new Date(from + 13_000).toISOString(),
      note: 'e2e',
    }),
    201,
    'clip',
  );
  const shared = await expectAnswer<{ share: { id: string }; link: string }>(
    api(page, 'POST', `cases/${made.id}/shares`, { expiresIn: '1d', maxViewers: 1 }),
    201,
    'share link',
  );
  const link = shared.link;
  const token = link.slice(link.lastIndexOf('/') + 1);
  if (process.env.BULLSEYE_E2E_MARKERS) {
    appendFileSync(process.env.BULLSEYE_E2E_MARKERS, `share-token=${token}\n`);
  }

  const first = await newDevice(browser, baseURL);
  const third = await newDevice(browser, baseURL);
  const viewer = await first.newPage();
  try {
    await test.step('a device with no account opens the link: the clip plays', async () => {
      await viewer.goto(link);
      await expect(viewer.getByRole('heading', { name: 'Walk shared' })).toBeVisible({
        timeout: 30_000,
      });
      await viewer.getByRole('button', { name: 'Play', exact: true }).click();
      await expectFramesDrawn(viewer);
    });

    await test.step('a second device is past the link’s one device', async () => {
      const other = await third.newPage();
      await other.goto(link);
      await expect(other.getByText(VIEWERS_FULL)).toBeVisible({ timeout: 30_000 });
    });

    await test.step('revoked, the link no longer opens on the device that had it', async () => {
      // The page takes the token out of the address once read, so a reload alone would show the
      // refusal whatever the link's state: the link is opened again from a blank page instead.
      // Before the revoke it still opens there (the device is the one the link counted)...
      await viewer.goto('about:blank');
      await viewer.goto(link);
      await expect(viewer.getByRole('heading', { name: 'Walk shared' })).toBeVisible({
        timeout: 30_000,
      });
      await expectAnswer(
        api(page, 'DELETE', `cases/${made.id}/shares/${shared.share.id}`),
        204,
        'revoke',
      );
      // ...and after it, it does not.
      await viewer.goto('about:blank');
      await viewer.goto(link);
      await expect(viewer.getByText(NOT_VALID)).toBeVisible({ timeout: 30_000 });
    });
  } finally {
    await first.close();
    await third.close();
  }
});

test('a camera event from the simulator is a mark on the one-camera view and a row of Logs', async ({
  page,
  request,
}) => {
  await signIn(page);
  const id = await adopt(page, EVENT_CAMERA, 'Walk events');
  await expect
    .poll(
      async () =>
        (
          await expectAnswer<{ path: string; state: string }>(
            api(page, 'GET', `devices/${id}/events`),
            200,
            'event path',
          )
        ).state,
      { timeout: 60_000, message: 'the camera’s events arrive' },
    )
    .toBe('receiving');

  const raise = async (event: string) => {
    const answer = await request.post(`${EVENT_CONTROL}/camerasim/events/raise`, {
      data: { event },
    });
    expect(answer.status(), `CameraSim raises ${event}`).toBe(204);
  };
  await raise('motion-start');
  await page.waitForTimeout(1_500);
  await raise('motion-stop');
  await page.waitForTimeout(1_500);
  await raise('person');
  await expect
    .poll(
      async () => {
        const listed = await expectAnswer<{ items: { kind: string; end: string | null }[] }>(
          api(page, 'GET', `events?camera=${encodeURIComponent(id)}&limit=100`),
          200,
          'events',
        );
        return listed.items
          .filter((item) => item.kind === 'person' || (item.kind === 'motion' && item.end !== null))
          .map((item) => item.kind)
          .sort();
      },
      { timeout: 30_000, message: 'the motion (ended) and the person are in the log' },
    )
    .toEqual(['motion', 'person']);

  await test.step('the one-camera view: two marks with two different glyphs', async () => {
    await page.goto(`./#/live/${encodeURIComponent(id)}`);
    // The marks follow the Feed's list, Detections until another is picked: the camera's plain
    // motion found no object, so it is under All.
    const time = page.getByRole('region', { name: 'Time' });
    await time.getByRole('tab', { name: 'Feed' }).click();
    await time
      .getByRole('radiogroup', { name: 'Show' })
      .locator('label', { hasText: 'All' })
      .click();
    await time.getByRole('tab', { name: 'Timeline' }).click();
    const motion = page.getByRole('button', { name: /^Motion, Camera,/ });
    const person = page.getByRole('button', { name: /^Person, Camera,/ });
    const folded = page.getByRole('button', { name: /^2 events: (Motion, Person|Person, Motion)/ });
    await expect(motion.or(person).or(folded).first()).toBeVisible({ timeout: 30_000 });
    if ((await folded.count()) > 0) {
      // Three seconds apart, at the scale's own zoom the two can fold into one pill: it then holds
      // one glyph a source, so Profile T's and Profile M's are still told apart.
      await expect(folded.getByTestId('event-mark-icon').locator('svg')).toHaveCount(2);
    } else {
      await expect(motion).toHaveCount(1);
      await expect(person).toHaveCount(1);
      const glyph = (mark: typeof motion) =>
        mark
          .locator('svg')
          .first()
          .evaluate(
            (svg) =>
              `${svg.getAttribute('data-shape') ?? ''}/${svg.getAttribute('data-fill') ?? ''}`,
          );
      expect(await glyph(motion)).not.toBe(await glyph(person));
    }
  });

  await test.step('Logs: the person of Profile M of this camera is one row', async () => {
    // By kind: the address's source=onvif_profile_m stands for the whole Camera group (Profile T
    // too, logsAddress.ts), which would list the motion as well.
    await page.goto(`./#/logs?kind=onvif_profile_m.person&camera=${encodeURIComponent(id)}`);
    const table = page.getByRole('table', { name: 'Events' });
    await expect(table.locator('tbody tr')).toHaveCount(1, { timeout: 30_000 });
  });
});
