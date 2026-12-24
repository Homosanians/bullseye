import { expect, test, type Page } from '@playwright/test';

/*
 * The speaker through a real browser, against the running box and CameraSim: a live
 * camera's sound turned on grows the picture's audio buffer while the picture plays on, the
 * picture plays on when the audio feed gives up, and a camera without an audio input has no
 * speaker. It asserts on buffered ranges and decoded byte counts, never on hearing.
 *
 * The cameras:
 * - AAC: cam2 (8582, H.265 with AAC) where this browser plays H.265; else cam1 (8581) with its
 *   main stream's audio encoder set to AAC, which CameraSim serves as cam1/main-aac (H.264 with
 *   AAC). The test says which it used.
 * - G.711 A-law: cam1 again on 8899 (the "moved" camera). Chromium plays no G.711: the box
 *   transcodes it to Opus, and the sound decodes as Opus.
 * - No audio input: 8583 ("secure", cam1's sub stream, which carries no audio).
 *
 * Not run in the mocked e2e: the mocked box sends no sound. Playback with sound plays the box's
 * both-tracks view of the recording.
 */

const HEVC_CAMERA = process.env.BULLSEYE_E2E_HEVC_AAC_CAMERA ?? 'camera:8582';
const H264_CAMERA = process.env.BULLSEYE_E2E_CAMERA ?? 'camera:8581';
const PCMA_CAMERA = process.env.BULLSEYE_E2E_PCMA_CAMERA ?? 'camera:8899';
const SILENT_CAMERA = process.env.BULLSEYE_E2E_SILENT_CAMERA ?? 'camera:8583';
const ADMIN_USER = process.env.BULLSEYE_E2E_ADMIN_USER ?? 'admin';
const ADMIN_PASSWORD = process.env.BULLSEYE_E2E_ADMIN_PASSWORD ?? 'sim-admin-password';
const HEVC = 'video/mp4; codecs="hvc1.1.6.L93.B0"';
/** How long the picture is watched for growth. */
const WATCH_MS = 3000;

test.describe.configure({ mode: 'serial' });

/** The ids of the cameras this file added, to remove them again. */
const added: string[] = [];
const cameras = { aac: '', pcma: '', silent: '' };

async function signIn(page: Page) {
  await page.goto('./');
  const form = page.getByRole('form', { name: 'Sign in' });
  await form.getByLabel('Username').fill(ADMIN_USER);
  await form.getByLabel('Password').fill(ADMIN_PASSWORD);
  await form.getByRole('button', { name: 'Sign in' }).click();
  await expect(form).toHaveCount(0);
}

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
  const roles = page.getByRole('dialog', { name: 'Assign streams' });
  const tune = page.getByRole('dialog', { name: 'Tune streams' });
  const testStep = page.getByRole('dialog', { name: 'Test streams' });
  // Each step is left only once it has gone, so that a step on its way out is not taken twice.
  for (let step = 0; step < 3; step += 1) {
    await expect(roles.or(tune).or(testStep)).toBeVisible({ timeout: 60_000 });
    if (await testStep.isVisible()) break;
    const current = (await roles.isVisible()) ? roles : tune;
    await current.getByRole('button', { name: current === roles ? 'Continue' : 'Skip' }).click();
    await expect(current).toBeHidden({ timeout: 60_000 });
  }
  await testStep.getByRole('button', { name: 'Start recording' }).click({ timeout: 60_000 });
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
  await expect
    .poll(async () => (await devices(page)).find((device) => device.id === id)?.status, {
      timeout: 60_000,
      message: 'the camera is online',
    })
    .toBe('online');
  return id;
}

interface StreamAudio {
  role: string;
  state: string;
  codec: string | null;
}

/** The camera's audio as the box has it. */
function cameraAudio(
  page: Page,
  id: string,
): Promise<{ hasInput: boolean; streams: StreamAudio[]; transcodeTarget: string | null }> {
  return page.evaluate(async (camera) => {
    const answer = await fetch(`api/v1/devices/${camera}/audio`);
    return (await answer.json()) as {
      hasInput: boolean;
      streams: StreamAudio[];
      transcodeTarget: string | null;
    };
  }, id);
}

/** What the picture in front has: its time, its buffered end and what it decoded. */
function sample(page: Page) {
  return page.evaluate(() => {
    const video = document.querySelector<HTMLVideoElement>('figure[data-mode] video[data-front]');
    if (!video) return null;
    const counts = video as HTMLVideoElement & {
      webkitAudioDecodedByteCount?: number;
      webkitVideoDecodedByteCount?: number;
    };
    const buffered = video.buffered.length > 0 ? video.buffered.end(video.buffered.length - 1) : 0;
    return {
      currentTime: video.currentTime,
      buffered,
      muted: video.muted,
      audioBytes: counts.webkitAudioDecodedByteCount ?? 0,
      videoBytes: counts.webkitVideoDecodedByteCount ?? 0,
    };
  });
}

/** Watches the picture in front for WATCH_MS: it plays on (time and buffer move, frames decode). */
async function expectPlaying(page: Page) {
  const before = await sample(page);
  await page.waitForTimeout(WATCH_MS);
  const after = await sample(page);
  expect(before).not.toBeNull();
  expect(after).not.toBeNull();
  if (!before || !after) return { before, after };
  expect(after.currentTime).toBeGreaterThan(before.currentTime + 1);
  expect(after.buffered).toBeGreaterThan(before.buffered + 1);
  expect(after.videoBytes).toBeGreaterThan(before.videoBytes);
  return { before, after };
}

test.beforeAll(async ({ browser }) => {
  // Three cameras through the wizard, each to online, and the sound heard: longer than one test.
  test.setTimeout(600_000);
  const page = await browser.newPage();
  await signIn(page);
  // H.265 where this browser plays it; else the H.264 camera with its sound set to AAC.
  const hevc = await page.evaluate((type) => MediaSource.isTypeSupported(type), HEVC);
  if (hevc) {
    cameras.aac = await addCamera(page, HEVC_CAMERA);
  } else {
    cameras.aac = await addCamera(page, H264_CAMERA);
    await page.evaluate(async (id) => {
      await fetch(`api/v1/devices/${id}/streams/main/audio-encoder`, {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
        body: JSON.stringify({ encoding: 'AAC' }),
      });
      await fetch(`api/v1/devices/${id}`, { method: 'DELETE' });
    }, cameras.aac);
    // CameraSim gives the AAC sound a stream address of its own, and the box asks a camera for its
    // addresses as it adds it: the camera is added again, now with AAC.
    added.splice(added.indexOf(cameras.aac), 1);
    await expect
      .poll(async () => (await devices(page)).some((device) => device.id === cameras.aac), {
        timeout: 30_000,
        message: 'the camera is removed',
      })
      .toBe(false);
    cameras.aac = await addCamera(page, H264_CAMERA);
  }
  // Recording the sound is off by default (`recording.audio`): on for this camera, for playback with
  // sound. A segment takes it from the next one that opens with the camera's sound heard.
  const recordSound = await page.evaluate(async (id) => {
    const answer = await fetch(`api/v1/devices/${id}/settings`, {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
      body: JSON.stringify({ values: { 'recording.audio': true } }),
    });
    return answer.status;
  }, cameras.aac);
  expect(recordSound).toBe(200);
  test.info().annotations.push({
    type: 'aac camera',
    description: hevc ? `${HEVC_CAMERA} (H.265 and AAC)` : `${H264_CAMERA} set to AAC`,
  });
  await expect
    .poll(
      async () =>
        (await cameraAudio(page, cameras.aac)).streams.find((stream) => stream.state === 'on')
          ?.codec,
      { timeout: 90_000, message: 'the box hears AAC from the camera' },
    )
    .toBe('AAC');
  cameras.pcma = await addCamera(page, PCMA_CAMERA);
  cameras.silent = await addCamera(page, SILENT_CAMERA);
  await page.close();
});

test.afterAll(async ({ browser }) => {
  const ids = added.splice(0);
  if (ids.length === 0) return;
  const page = await browser.newPage();
  await signIn(page);
  await page.evaluate(
    (gone) => Promise.all(gone.map((id) => fetch(`api/v1/devices/${id}`, { method: 'DELETE' }))),
    ids,
  );
  await page.close();
});

/**
 * Watches the picture in front until it is one without sound: the tile changes to a connection
 * without sound a moment after the feed gave up, on another video element whose clock starts
 * anew. Gives the longest time the picture stood still meanwhile, in ms.
 */
function stillUntilSilent(page: Page): Promise<number> {
  return page.evaluate(async () => {
    const limit = performance.now() + 20_000;
    let last = '';
    let moved = performance.now();
    let longest = 0;
    for (;;) {
      const video = document.querySelector<HTMLVideoElement>('figure[data-mode] video[data-front]');
      const now = performance.now();
      const shown = video ? `${video.src} ${String(video.currentTime)}` : last;
      longest = Math.max(longest, now - moved);
      if (shown !== last) {
        last = shown;
        moved = now;
      }
      const counts: (HTMLVideoElement & { webkitAudioDecodedByteCount?: number }) | null = video;
      if (counts?.webkitAudioDecodedByteCount === 0) return longest;
      if (now > limit) throw new Error('the picture in front still has its sound');
      await new Promise((resolve) => setTimeout(resolve, 50));
    }
  });
}

test('turning sound on grows the audio buffer and keeps the picture playing', async ({ page }) => {
  const sockets: string[] = [];
  page.on('websocket', (socket) => sockets.push(socket.url()));
  await signIn(page);
  await page.goto(`./#/live/${cameras.aac}`);
  const bar = page.getByRole('toolbar', { name: /^Controls of / });
  const speaker = bar.getByRole('button', { name: 'Turn sound on' });
  await expect(speaker).toBeEnabled({ timeout: 30_000 });
  await expect(page.locator('figure[data-mode][data-state="playing"]')).toHaveCount(1, {
    timeout: 30_000,
  });
  // Muted: no audio socket, and the picture plays.
  expect(sockets.filter((url) => url.includes('/audio'))).toEqual([]);
  await expectPlaying(page);

  await speaker.click();

  await expect(bar.getByRole('button', { name: 'Turn sound off' })).toBeVisible();
  await expect
    .poll(() => sockets.filter((url) => url.includes('/audio')).length, {
      message: 'one audio socket is opened',
    })
    .toBeGreaterThan(0);
  // The hand-over to the pair with the sound, then the sound decodes while the picture plays on.
  await expect
    .poll(async () => (await sample(page))?.audioBytes ?? 0, {
      timeout: 20_000,
      message: 'the browser decodes the sound',
    })
    .toBeGreaterThan(0);
  const { before, after } = await expectPlaying(page);
  expect(after?.audioBytes ?? 0).toBeGreaterThan(before?.audioBytes ?? 0);
  expect(after?.muted).toBe(false);
});

test('the picture keeps playing after the audio feed gives up', async ({ page }) => {
  // The audio socket is passed through to the box, and the page is told the server closed it
  // after a few seconds (a close of the page's side, as the box's would be).
  await page.routeWebSocket(/\/audio\?/, (socket) => {
    socket.connectToServer();
    setTimeout(() => {
      void socket.close({ code: 1011, reason: 'test cut' });
    }, 4000);
  });
  await signIn(page);
  await page.goto(`./#/live/${cameras.aac}`);
  const bar = page.getByRole('toolbar', { name: /^Controls of / });
  await expect(bar.getByRole('button', { name: 'Turn sound on' })).toBeEnabled({
    timeout: 30_000,
  });
  await expect(page.locator('figure[data-mode][data-state="playing"]')).toHaveCount(1, {
    timeout: 30_000,
  });
  await bar.getByRole('button', { name: 'Turn sound on' }).click();
  await expect
    .poll(async () => (await sample(page))?.audioBytes ?? 0, { timeout: 20_000 })
    .toBeGreaterThan(0);

  // The feed gives up: the tile is muted again, and the picture never stops.
  await expect(bar.getByRole('button', { name: 'Turn sound on' })).toBeVisible({
    timeout: 15_000,
  });
  expect(await stillUntilSilent(page)).toBeLessThan(WATCH_MS - 1000);
  await expectPlaying(page);
  await expect(page.locator('figure[data-mode][data-state="playing"]')).toHaveCount(1);
  await expectPlaying(page);
});

test('playback with sound decodes the recorded sound while the recording plays', async ({
  page,
}) => {
  await signIn(page);
  // The first segment of the main stream with sound recorded, once it holds a few seconds (one
  // opens every segment length, 60 s by default, after the sound was set to be recorded).
  let from = 0;
  await expect
    .poll(
      async () => {
        from = await page.evaluate(async (id) => {
          const range = `from=${new Date(Date.now() - 600_000).toISOString()}&to=${new Date(Date.now() + 60_000).toISOString()}`;
          const answer = await fetch(`api/v1/devices/${id}/segments?stream=main&${range}`);
          const body = (await answer.json()) as { items?: { start: string; audio: unknown }[] };
          const heard = body.items?.find((segment) => segment.audio !== null);
          return heard ? Date.parse(heard.start) : 0;
        }, cameras.aac);
        return from > 0 && Date.now() - from > 8000;
      },
      { timeout: 120_000, message: 'a segment with the sound recorded holds a few seconds' },
    )
    .toBe(true);
  // The grid plays every camera's recording: the one of this camera is told by its name.
  const name = await page.evaluate(async (id) => {
    const answer = await fetch('api/v1/devices');
    const body = (await answer.json()) as { items?: { id: string; name: string }[] };
    return body.items?.find((device) => device.id === id)?.name ?? '';
  }, cameras.aac);
  expect(name).not.toBe('');
  // From a second into it, or 20 s back where it holds more: what plays on is recorded.
  await page.goto(
    `./#/live/${cameras.aac}?at=${String(Math.max(from + 1000, Date.now() - 20_000))}`,
  );
  const bar = page.getByRole('toolbar', { name: /^Controls of / });
  const speaker = bar.getByRole('button', { name: 'Turn sound on' });
  await expect(speaker).toBeEnabled({ timeout: 30_000 });
  const recorded = () =>
    page.evaluate((label) => {
      const video = document.querySelector<HTMLVideoElement>(
        `figure[data-mode] video[aria-label=${JSON.stringify(label)}]`,
      );
      if (!video) return null;
      const counts = video as HTMLVideoElement & { webkitAudioDecodedByteCount?: number };
      return {
        currentTime: video.currentTime,
        muted: video.muted,
        audioBytes: counts.webkitAudioDecodedByteCount ?? 0,
      };
    }, `Recording of ${name}`);
  // Muted playback decodes no sound.
  await expect.poll(async () => (await recorded())?.currentTime ?? 0).toBeGreaterThan(0);
  expect((await recorded())?.audioBytes).toBe(0);

  await speaker.click();

  await expect(bar.getByRole('button', { name: 'Turn sound off' })).toBeVisible();
  await expect
    .poll(async () => (await recorded())?.audioBytes ?? 0, {
      timeout: 20_000,
      message: 'the browser decodes the recorded sound',
    })
    .toBeGreaterThan(0);
  const before = await recorded();
  await page.waitForTimeout(WATCH_MS);
  const after = await recorded();
  expect(after?.currentTime ?? 0).toBeGreaterThan((before?.currentTime ?? 0) + 1);
  expect(after?.audioBytes ?? 0).toBeGreaterThan(before?.audioBytes ?? 0);
  expect(after?.muted).toBe(false);
});

test('an older recording without sound plays on with the speaker on', async ({ page }) => {
  await signIn(page);
  // The last segment recorded before the sound was: its speaker takes the sound of the next one
  // (the run's one format), and its view must still bring an audio track to the both-tracks buffer.
  let from = 0;
  await expect
    .poll(
      async () => {
        from = await page.evaluate(async (id) => {
          const range = `from=${new Date(Date.now() - 600_000).toISOString()}&to=${new Date(Date.now() + 60_000).toISOString()}`;
          const answer = await fetch(`api/v1/devices/${id}/segments?stream=main&${range}`);
          const body = (await answer.json()) as { items?: { start: string; audio: unknown }[] };
          const items = (body.items ?? []).sort(
            (a, b) => Date.parse(a.start) - Date.parse(b.start),
          );
          const heard = items.findIndex((segment) => segment.audio !== null);
          const before = heard > 0 ? items[heard - 1] : undefined;
          return before && before.audio === null ? Date.parse(before.start) : 0;
        }, cameras.aac);
        return from > 0;
      },
      { timeout: 120_000, message: 'a segment without sound before one with it' },
    )
    .toBe(true);
  const name = await page.evaluate(async (id) => {
    const answer = await fetch('api/v1/devices');
    const body = (await answer.json()) as { items?: { id: string; name: string }[] };
    return body.items?.find((device) => device.id === id)?.name ?? '';
  }, cameras.aac);
  await page.goto(`./#/live/${cameras.aac}?at=${String(from + 1000)}`);
  const bar = page.getByRole('toolbar', { name: /^Controls of / });
  const speaker = bar.getByRole('button', { name: 'Turn sound on' });
  await expect(speaker).toBeEnabled({ timeout: 30_000 });
  const currentTime = () =>
    page.evaluate(
      (label) =>
        document.querySelector<HTMLVideoElement>(
          `figure[data-mode] video[aria-label=${JSON.stringify(label)}]`,
        )?.currentTime ?? 0,
      `Recording of ${name}`,
    );
  await expect.poll(currentTime).toBeGreaterThan(0);

  await speaker.click();

  await expect(bar.getByRole('button', { name: 'Turn sound off' })).toBeVisible();
  // Before the fix the view was video-only, and Chrome refused it: "The browser could not decode
  // the video."
  const before = await currentTime();
  await page.waitForTimeout(WATCH_MS);
  expect(await currentTime()).toBeGreaterThan(before + 1);
  await expect(page.getByText('The browser could not decode the video.')).toHaveCount(0);
});

test('a camera without audio has no speaker', async ({ page }) => {
  await signIn(page);
  await page.goto(`./#/live/${cameras.silent}`);
  await expect(page.locator('figure[data-mode][data-state="playing"]')).toHaveCount(1, {
    timeout: 30_000,
  });
  const audio = await cameraAudio(page, cameras.silent);
  expect(audio.hasInput).toBe(false);
  await expect(page.getByRole('button', { name: /^Turn sound/ })).toHaveCount(0);
});

test('a g.711 camera this browser cannot play is heard through the opus transcode', async ({
  page,
}) => {
  const sockets: string[] = [];
  page.on('websocket', (socket) => sockets.push(socket.url()));
  await signIn(page);
  expect((await cameraAudio(page, cameras.pcma)).transcodeTarget).toBe('opus');
  await page.goto(`./#/live/${cameras.pcma}`);
  const bar = page.getByRole('toolbar', { name: /^Controls of / });
  const speaker = bar.getByRole('button', { name: 'Turn sound on' });
  await expect(speaker).toBeEnabled({ timeout: 30_000 });
  await expect(page.locator('figure[data-mode][data-state="playing"]')).toHaveCount(1, {
    timeout: 30_000,
  });

  await speaker.click();

  await expect(bar.getByRole('button', { name: 'Turn sound off' })).toBeVisible();
  await expect
    .poll(
      () => sockets.filter((url) => url.includes('/audio') && url.includes('codec=opus')).length,
      {
        message: 'the audio socket asks for opus',
      },
    )
    .toBeGreaterThan(0);
  await expect
    .poll(async () => (await sample(page))?.audioBytes ?? 0, {
      timeout: 20_000,
      message: 'the browser decodes the transcoded sound',
    })
    .toBeGreaterThan(0);
  const { before, after } = await expectPlaying(page);
  expect(after?.audioBytes ?? 0).toBeGreaterThan(before?.audioBytes ?? 0);
});
