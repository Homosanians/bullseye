import { expect, test, type Page } from '@playwright/test';

/*
 * The one-camera view's picture stays inside its stage, with a real camera whose main
 * (16:9, 2560 x 1440) and sub (4:3, 640 x 480) differ in shape (CameraSim's `wide`, port 8447),
 * through the real box and the real players. At each window size it goes through Live, a
 * quality switch each way, a pause, Playback, and back to live, and after each step measures,
 * in the browser, that every drawn picture layer lies inside the stage's picture box and that
 * nothing makes the page wider than the window.
 */

const CAMERA = process.env.BULLSEYE_E2E_WIDE_CAMERA ?? 'camera:8447';
const ADMIN_USER = process.env.BULLSEYE_E2E_ADMIN_USER ?? 'admin';
const ADMIN_PASSWORD = process.env.BULLSEYE_E2E_ADMIN_PASSWORD ?? 'sim-admin-password';

async function signIn(page: Page) {
  await page.goto('./');
  const form = page.getByRole('form', { name: 'Sign in' });
  await form.getByLabel('Username').fill(ADMIN_USER);
  await form.getByLabel('Password').fill(ADMIN_PASSWORD);
  await form.getByRole('button', { name: 'Sign in' }).click();
  await expect(form).toHaveCount(0);
}

async function addCamera(page: Page) {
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
  await page
    .getByRole('dialog', { name: 'Tune streams' })
    .getByRole('button', { name: 'Skip' })
    .click();
  const testStep = page.getByRole('dialog', { name: 'Test streams' });
  await expect(
    testStep.getByRole('table', { name: 'Measured streams' }).getByRole('row'),
  ).toHaveCount(3, { timeout: 60_000 });
  await testStep.getByRole('button', { name: 'Start recording' }).click();
  await expect(page.getByRole('table', { name: 'Devices' }).locator('tbody tr')).toHaveCount(1);
  await expect
    .poll(
      () =>
        page.evaluate(async () => {
          const answer = await fetch('api/v1/devices');
          const body = (await answer.json()) as { items?: { status?: string }[] };
          return body.items?.[0]?.status;
        }),
      { timeout: 40_000 },
    )
    .toBe('online');
}

const SIZES = [
  { width: 2560, height: 1440, scale: 1 },
  { width: 2048, height: 1152, scale: 1.25 },
  { width: 1920, height: 1080, scale: 1 },
  { width: 1280, height: 800, scale: 1 },
  { width: 390, height: 844, scale: 1 },
] as const;

interface Measure {
  picture: number[] | null;
  layers: { tag: string; box: number[]; fitted: number[] }[];
  clientWidth: number;
  scrollWidth: number;
  mainOverflow: number;
  figureRight: number;
}

/** Every drawn layer of the large picture, as the browser lays it out. */
function measure(page: Page): Promise<Measure> {
  return page.evaluate(() => {
    const root = document.documentElement;
    const fig = document.querySelector('figure[data-mode]');
    const pic = fig?.querySelector('[class*="tilePicture"]')?.getBoundingClientRect();
    const main = document.querySelector('main');
    const layers = [...(fig?.querySelectorAll('video, canvas') ?? [])]
      .filter((element) => {
        const style = getComputedStyle(element);
        return style.display !== 'none' && style.visibility !== 'hidden';
      })
      .map((element) => {
        const r = element.getBoundingClientRect();
        const natural =
          element instanceof HTMLVideoElement
            ? { w: element.videoWidth, h: element.videoHeight }
            : { w: (element as HTMLCanvasElement).width, h: (element as HTMLCanvasElement).height };
        // Where `object-fit: contain` draws the picture in the layer's box.
        const k =
          natural.w > 0 && natural.h > 0 ? Math.min(r.width / natural.w, r.height / natural.h) : 0;
        const w = natural.w * k;
        const h = natural.h * k;
        const left = r.left + (r.width - w) / 2;
        const top = r.top + (r.height - h) / 2;
        return {
          tag: element.tagName,
          box: [r.left, r.top, r.right, r.bottom],
          fitted:
            natural.w > 0 ? [left, top, left + w, top + h] : [r.left, r.top, r.right, r.bottom],
        };
      });
    return {
      picture: pic ? [pic.left, pic.top, pic.right, pic.bottom] : null,
      layers,
      clientWidth: root.clientWidth,
      scrollWidth: root.scrollWidth,
      mainOverflow: main ? main.scrollWidth - main.clientWidth : 0,
      figureRight: fig?.getBoundingClientRect().right ?? 0,
    };
  });
}

async function check(page: Page, label: string) {
  const m = await measure(page);
  expect(m.picture, `${label}: the stage has a picture box`).not.toBeNull();
  const [pl = 0, pt = 0, pr = 0, pb = 0] = m.picture ?? [];
  expect(m.layers.length, `${label}: a layer is drawn`).toBeGreaterThan(0);
  for (const layer of m.layers) {
    const [l = 0, t = 0, r = 0, b = 0] = layer.box;
    const [fl = 0, ft = 0, fr = 0, fb = 0] = layer.fitted;
    const where = `${label}: ${layer.tag}`;
    expect(l, `${where} left`).toBeGreaterThanOrEqual(pl - 1);
    expect(t, `${where} top`).toBeGreaterThanOrEqual(pt - 1);
    expect(r, `${where} right`).toBeLessThanOrEqual(pr + 1);
    expect(b, `${where} bottom`).toBeLessThanOrEqual(pb + 1);
    expect(fl, `${where} picture left`).toBeGreaterThanOrEqual(pl - 1);
    expect(fr, `${where} picture right`).toBeLessThanOrEqual(pr + 1);
    expect(ft, `${where} picture top`).toBeGreaterThanOrEqual(pt - 1);
    expect(fb, `${where} picture bottom`).toBeLessThanOrEqual(pb + 1);
  }
  expect(m.figureRight, `${label}: the stage ends inside the window`).toBeLessThanOrEqual(
    m.clientWidth + 1,
  );
  expect(m.scrollWidth, `${label}: the page scrolls sideways`).toBeLessThanOrEqual(m.clientWidth);
  expect(m.mainOverflow, `${label}: the screen scrolls sideways`).toBeLessThanOrEqual(0);
}

/** The large picture's visible video, as it is now: how wide its stream is, and its clock. */
function sample(page: Page) {
  return page.evaluate(() => {
    const video = [...document.querySelectorAll<HTMLVideoElement>('figure[data-mode] video')].find(
      (candidate) => {
        const style = getComputedStyle(candidate);
        return (
          style.display !== 'none' &&
          style.visibility !== 'hidden' &&
          !candidate.hasAttribute('data-hidden') &&
          candidate.videoWidth > 0 &&
          candidate.readyState >= 2
        );
      },
    );
    return video ? { width: video.videoWidth, at: video.currentTime } : null;
  });
}

/** Waits until the stage plays a picture (of `width` when given): its clock moves on within 400 ms. */
async function playing(page: Page, label: string, width?: number) {
  await expect
    .poll(
      async () => {
        const before = await sample(page);
        if (before === null || (width !== undefined && before.width !== width)) return false;
        await new Promise((resolve) => setTimeout(resolve, 400));
        const after = await sample(page);
        return after !== null && after.width === before.width && after.at > before.at;
      },
      { timeout: 30_000, message: `${label}: a picture that plays` },
    )
    .toBe(true);
}

/** Waits until the box has recorded the moment `agoMs` ago (the main stream, where Playback starts). */
async function recorded(page: Page, agoMs: number) {
  await expect
    .poll(
      () =>
        page.evaluate(async (ago) => {
          const list = (await (await fetch('api/v1/devices')).json()) as {
            items: { id: string }[];
          };
          const id = list.items[0]?.id ?? '';
          const now = Date.now();
          const query = new URLSearchParams({
            from: new Date(now - 300_000).toISOString(),
            to: new Date(now).toISOString(),
          });
          const answer = (await (
            await fetch(`api/v1/devices/${id}/coverage?${query.toString()}`)
          ).json()) as {
            streams: { ranges: { start: string; end: string }[] }[];
          };
          return answer.streams.every((stream) =>
            stream.ranges.some(
              (range) => Date.parse(range.start) <= now - ago && Date.parse(range.end) >= now - ago,
            ),
          );
        }, agoMs),
      { timeout: 120_000, message: 'the box has recorded the moment Playback starts at' },
    )
    .toBe(true);
}

/** The one camera's bar, and whether it is the phone's fixed row (StageRow). */
const barOf = (page: Page) => page.getByRole('toolbar', { name: /^Controls of / });
const onPhone = async (page: Page) => (await barOf(page).getAttribute('data-phone-row')) !== null;

/** Presses a command of the sheet that "More controls" opens on a phone held upright. */
async function pressMore(page: Page, name: string) {
  await barOf(page).getByRole('button', { name: 'More controls' }).click();
  await page.getByRole('menuitem', { name, exact: true }).click();
}

/**
 * Picks the quality as a user does: LQ or HQ on the bar, or on a phone held upright in the Quality
 * sheet, which its row opens live and "More controls" opens in Playback.
 */
async function pickQuality(page: Page, quality: 'HQ' | 'LQ') {
  if (!(await onPhone(page))) {
    await page.getByText(quality, { exact: true }).click();
    return;
  }
  const inRow = barOf(page).getByRole('button', { name: /^Picture quality, / });
  if (await inRow.isVisible()) await inRow.click();
  else await pressMore(page, 'Quality');
  const sheet = page.getByRole('dialog', { name: 'Quality' });
  await sheet
    .getByRole('menuitemradio', { name: quality === 'HQ' ? 'High quality' : 'Low quality' })
    .click();
  await expect(sheet).toHaveCount(0);
}

/** Pauses live: a button of the bar, or a command of the phone's sheet. */
async function pause(page: Page) {
  if (await onPhone(page)) {
    await pressMore(page, 'Pause');
    await expect(barOf(page).getByText('Paused', { exact: true })).toHaveCount(1);
    return;
  }
  await page.getByRole('button', { name: 'Pause' }).click();
  await expect(page.getByRole('button', { name: 'Play', exact: true })).toBeVisible();
}

/** Goes on from a pause of live. */
async function resume(page: Page) {
  if (await onPhone(page)) {
    await pressMore(page, 'Resume');
    await expect(barOf(page).getByText('Paused', { exact: true })).toHaveCount(0);
    return;
  }
  await page.getByRole('button', { name: 'Play', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Pause' })).toBeVisible();
}

test('the picture stays inside the stage at every window size, through every switch', async ({
  browser,
  baseURL,
}) => {
  test.setTimeout(480_000);
  const context = await browser.newContext({
    baseURL,
    ignoreHTTPSErrors: true,
    viewport: { width: 2560, height: 1440 },
  });
  const page = await context.newPage();
  await signIn(page);
  await addCamera(page);
  await recorded(page, 25_000);
  let id = '';

  for (const size of SIZES) {
    await test.step(`${String(size.width)} x ${String(size.height)}`, async () => {
      await page.setViewportSize({ width: size.width, height: size.height });
      await page.goto('./#/live');
      const tile = page.getByRole('list', { name: 'Cameras' }).getByRole('listitem').first();
      await tile.getByRole('button', { name: /^Show .* large$/ }).click();
      id = new URL(page.url()).hash.split('/')[2]?.split('?')[0] ?? id;
      await playing(page, 'live');
      await check(page, 'live');
      await pickQuality(page, 'HQ');
      await playing(page, 'live HQ', 2560);
      await check(page, 'live HQ');
      await pickQuality(page, 'LQ');
      await playing(page, 'live LQ', 640);
      await check(page, 'live LQ');
      await pause(page);
      await check(page, 'paused');
      await pickQuality(page, 'HQ');
      await playing(page, 'paused, switched to HQ', 2560);
      await check(page, 'paused, switched to HQ');
      await resume(page);
      await page.evaluate(
        ([device, at]) => {
          window.location.hash = `#/live/${String(device)}?at=${String(at)}`;
        },
        [id, Date.now() - 20_000],
      );
      await playing(page, 'playback', 2560);
      await check(page, 'playback');
      await pickQuality(page, 'LQ');
      await playing(page, 'playback LQ', 640);
      await check(page, 'playback LQ');
      await pickQuality(page, 'HQ');
      await playing(page, 'playback HQ', 2560);
      await check(page, 'playback HQ');
      await page.getByRole('button', { name: 'Back to live' }).click();
      await check(page, 'back to live, at once');
      await playing(page, 'back to live');
      await check(page, 'back to live');
    });
  }
  await context.close();
});
