import { mkdirSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';

/*
 * Push-to-talk through a real browser, against the running box and CameraSim (Task 19, D15): the
 * talk camera (8465, cam1 with a speaker on its ONVIF backchannel) is added, "Hold to talk" is
 * held with Chromium's fake microphone playing a 1 kHz tone from a file, and the simulated
 * speaker says it heard the tone (its Goertzel power at 1 kHz, as TalkSimulatorTests reads it).
 *
 * BULLSEYE_E2E_TALK_SPEAKER is the talk camera's port as this machine reaches it, for the
 * simulator's /camerasim/talk paths; BULLSEYE_E2E_TALK_CAMERA its address as the box reaches it.
 */

const TALK_CAMERA = process.env.BULLSEYE_E2E_TALK_CAMERA ?? 'camera:8465';
const SPEAKER = process.env.BULLSEYE_E2E_TALK_SPEAKER ?? 'http://127.0.0.1:8614';
const ADMIN_USER = process.env.BULLSEYE_E2E_ADMIN_USER ?? 'admin';
const ADMIN_PASSWORD = process.env.BULLSEYE_E2E_ADMIN_PASSWORD ?? 'sim-admin-password';
/** How long the button is held. */
const HOLD_MS = 3000;
/** A 1 kHz sine of this amplitude (of full scale) is what the fake microphone plays. */
const TONE_AMPLITUDE = 0.3;
/**
 * The speaker's 1 kHz power that says it heard the tone: an amplitude of ~450 of 32768 at least
 * (silence is 0). The browser's noise suppression and gain control take a steady tone down: one
 * run with Chrome heard 877 000 (an amplitude of ~1300) for the 9830 sent, before `audio.talk_volume`;
 * at its default of 50 percent that is a quarter, ~219 000, still twice this.
 */
const HEARD_POWER = 100_000;

/** Two seconds of a 1 kHz tone at 48 kHz, 16-bit mono: a whole number of cycles, so it loops cleanly. */
function toneFile(): string {
  const rate = 48000;
  const samples = rate * 2;
  const wav = Buffer.alloc(44 + samples * 2);
  wav.write('RIFF', 0, 'ascii');
  wav.writeUInt32LE(36 + samples * 2, 4);
  wav.write('WAVE', 8, 'ascii');
  wav.write('fmt ', 12, 'ascii');
  wav.writeUInt32LE(16, 16);
  wav.writeUInt16LE(1, 20);
  wav.writeUInt16LE(1, 22);
  wav.writeUInt32LE(rate, 24);
  wav.writeUInt32LE(rate * 2, 28);
  wav.writeUInt16LE(2, 32);
  wav.writeUInt16LE(16, 34);
  wav.write('data', 36, 'ascii');
  wav.writeUInt32LE(samples * 2, 40);
  for (let i = 0; i < samples; i += 1) {
    const value = Math.round(TONE_AMPLITUDE * 32767 * Math.sin((2 * Math.PI * 1000 * i) / rate));
    wav.writeInt16LE(value, 44 + i * 2);
  }
  const folder = join(tmpdir(), 'bullseye-e2e-talk');
  mkdirSync(folder, { recursive: true });
  const path = join(folder, 'tone-1k.wav');
  writeFileSync(path, wav);
  return path;
}

// The config's own arguments (the certificate pin) are kept: these replace them otherwise.
const pin = process.env.BULLSEYE_E2E_CERT_SPKI;
test.use({
  permissions: ['microphone'],
  launchOptions: {
    args: [
      ...(pin ? [`--ignore-certificate-errors-spki-list=${pin}`] : []),
      '--use-fake-device-for-media-stream',
      '--use-fake-ui-for-media-stream',
      `--use-file-for-fake-audio-capture=${toneFile()}`,
    ],
  },
});

test.describe.configure({ mode: 'serial' });

let added = '';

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
  await expect
    .poll(async () => (await devices(page)).find((device) => device.id === id)?.status, {
      timeout: 60_000,
      message: 'the camera is online',
    })
    .toBe('online');
  return id;
}

interface Heard {
  packets: number;
  samples: number;
  power1k: number;
}

async function heard(): Promise<Heard> {
  const answer = await fetch(`${SPEAKER}/camerasim/talk/heard`);
  return (await answer.json()) as Heard;
}

test.afterAll(async ({ browser }) => {
  if (added === '') return;
  const page = await browser.newPage();
  await signIn(page);
  await page.evaluate((id) => fetch(`api/v1/devices/${id}`, { method: 'DELETE' }), added);
  await page.close();
});

test("holding to talk with the browser's microphone plays the voice on the camera's speaker", async ({
  page,
}) => {
  test.setTimeout(300_000);
  await signIn(page);
  added = await addCamera(page, TALK_CAMERA);
  await expect
    .poll(
      () =>
        page.evaluate(async (id) => {
          const answer = await fetch(`api/v1/devices/${id}/audio`);
          const body = (await answer.json()) as { talk: { supported: boolean } | null };
          return body.talk?.supported ?? null;
        }, added),
      { timeout: 60_000, message: 'the box knows the camera takes the voice' },
    )
    .toBe(true);
  expect((await fetch(`${SPEAKER}/camerasim/talk/reset`, { method: 'POST' })).status).toBe(204);
  expect((await heard()).packets).toBe(0);

  const sockets: string[] = [];
  page.on('websocket', (socket) => sockets.push(socket.url()));
  await page.goto(`./#/live/${added}`);
  const talk = page
    .getByRole('toolbar', { name: /^Controls of / })
    .getByRole('button', { name: 'Hold to talk' });
  await expect(talk).toBeVisible({ timeout: 30_000 });

  await talk.hover();
  await page.mouse.down();
  await expect(talk).toHaveAttribute('data-held', '');
  await page.waitForTimeout(HOLD_MS);
  await page.mouse.up();
  await expect(talk).not.toHaveAttribute('data-held');

  expect(sockets.filter((url) => url.endsWith('/talk'))).toHaveLength(1);
  // No message: the talk ended at the release, not by itself.
  await expect(talk).toHaveAttribute('title', 'Hold to talk');
  // The voice goes out as it comes; the speaker has the last of it a moment after the release.
  let reading: Heard = await heard();
  await expect
    .poll(
      async () => {
        reading = await heard();
        return reading.packets;
      },
      { timeout: 15_000, message: 'the camera heard packets' },
    )
    .toBeGreaterThan(0);
  test.info().annotations.push({ type: 'heard', description: JSON.stringify(reading) });
  expect(reading.power1k, `the speaker heard ${JSON.stringify(reading)}`).toBeGreaterThan(
    HEARD_POWER,
  );
  // About the 3 s held at 8 kHz, give or take the first moments while the speaker opened.
  expect(reading.samples).toBeGreaterThan(8000);
});
