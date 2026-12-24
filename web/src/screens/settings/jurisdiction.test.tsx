import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import manifest from '../../modules/faces/manifest.json';
import { AsAdmin } from '../../test/asAdmin';
import { Settings } from '../Settings';

/*
 * The jurisdiction picker: each preset, every one unverified until a qualified
 * person checks it, says what it suggests and what choosing it changes; a save that keeps something
 * longer than the chosen preset suggests asks first, and is saved only when confirmed.
 */

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

/** The page on the mock with faces available and on for Yard, `preset` chosen beforehand. */
async function renderPage({
  preset,
  hold,
}: {
  preset?: string;
  /** Holds a confirmed save's answer until the returned `release` is called. */
  hold?: boolean;
} = {}) {
  const box = createMockControlPlane(Date.now(), { catalogued: manifest.models });
  const direct = createApiClient({ fetch: box.fetch });
  await direct.updateCameraSettings('yard', { values: { 'analysis.face_recognition': true } });
  if (preset) await direct.updateSettings({ values: { 'privacy.jurisdiction': preset } });
  const writes: string[] = [];
  let release: () => void = () => undefined;
  const held = new Promise<void>((resolve) => {
    release = resolve;
  });
  const fetch: Fetch = async (input, init) => {
    const method = init?.method ?? 'GET';
    const body = typeof init?.body === 'string' ? init.body : '';
    if (method !== 'GET') {
      writes.push(`${method} ${input.replace(/^api\/v1\//, '')} ${body}`);
    }
    if (hold && body.includes('confirmBeyondPreset')) await held;
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
  const globalValue = async (path: string) =>
    (await direct.getSettings()).values.find((one) => one.path === path)?.value;
  const cameraValue = async (camera: string, path: string) =>
    (await direct.getCameraSettings(camera)).values.find((one) => one.path === path)?.value;
  return { writes, globalValue, cameraValue, release };
}

beforeEach(() => {
  window.location.hash = '#/settings/general';
});

test('the picker offers no preset and each preset, every preset marked Unverified', async () => {
  await renderPage();
  const form = await screen.findByRole('form', { name: 'General' });
  const picker = await within(form).findByRole('radiogroup', { name: 'Jurisdiction preset' });
  const radios = await within(picker).findAllByRole('radio');
  expect(radios.map((radio) => radio.closest('label')?.textContent)).toEqual([
    'No preset',
    'European Union (GDPR)Unverified',
    'United Kingdom (UK GDPR)Unverified',
    'United States, Illinois (BIPA)Unverified',
  ]);
  expect(within(picker).getByRole('radio', { name: 'No preset' })).toBeChecked();
  // Not legal advice, and the owner's responsibility: said with the presets.
  expect(within(form).getByText(/not legal advice/)).toBeInTheDocument();
});

test('choosing a preset says what Save changes, and Save sets only those', async () => {
  const user = userEvent.setup();
  const { globalValue } = await renderPage();
  const form = await screen.findByRole('form', { name: 'General' });
  const picker = await within(form).findByRole('radiogroup', { name: 'Jurisdiction preset' });
  await user.click(await within(picker).findByRole('radio', { name: /European Union/ }));

  expect(
    within(form).getByText('Keep faces of unknown people for: 14 days to 3 days'),
  ).toBeInTheDocument();
  expect(
    within(form).getByText('Keep face vectors of unknown people for: 14 days to 3 days'),
  ).toBeInTheDocument();
  // Sound is off already: nothing to say about it.
  expect(within(form).queryByText(/^Record audio/)).toBeNull();

  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(async () => {
    expect(await globalValue('privacy.jurisdiction')).toBe('eu-gdpr');
  });
  expect(await globalValue('analysis.unknown_face_days')).toBe(3);
  expect(await globalValue('analysis.face_embedding_days')).toBe(3);
  // Once saved, nothing is left to change.
  await waitFor(() => {
    expect(within(form).queryByText(/14 days to 3 days/)).toBeNull();
  });
}, 30_000);

/**
 * The faces tab's field for face vectors. The tab is drawn again as the cameras come, and a field
 * held from before that has left the page: the module's switch can be used once they are all in.
 */
async function vectorDays() {
  const panel = await screen.findByRole('tabpanel', { name: 'Face recognition' });
  await waitFor(() => {
    expect(within(panel).getByRole('switch', { name: 'Face recognition' })).toBeEnabled();
  });
  const card = within(panel).getByRole('region', { name: 'Settings' });
  return within(card).getByRole('spinbutton', { name: 'Keep face vectors of unknown people for' });
}

test('saving beyond the preset asks to confirm', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/intelligence/faces';
  const { writes, globalValue } = await renderPage({ preset: 'eu-gdpr' });
  const days = await vectorDays();
  expect(days).toHaveValue(3);
  await user.clear(days);
  await user.type(days, '30');
  await user.click(screen.getByRole('button', { name: 'Save' }));

  // Nothing saved yet: the bar asks, and the row says what the preset suggests.
  const confirm = await screen.findByRole('button', { name: 'Save beyond the preset' });
  expect(
    screen.getAllByText('Beyond the European Union (GDPR) preset, which suggests 3 days.').length,
  ).toBeGreaterThan(0);
  expect(await globalValue('analysis.face_embedding_days')).toBe(3);
  expect(writes.filter((write) => write.includes('confirmBeyondPreset'))).toEqual([]);

  await user.click(confirm);
  await waitFor(async () => {
    expect(await globalValue('analysis.face_embedding_days')).toBe(30);
  });
  expect(writes.at(-1)).toMatch(/"confirmBeyondPreset":true/);
  expect(screen.queryByRole('button', { name: 'Save beyond the preset' })).toBeNull();
}, 30_000);

test("a camera's own value beyond the preset asks in its panel too", async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras/yard';
  const { cameraValue } = await renderPage({ preset: 'eu-gdpr' });
  const panel = await screen.findByRole('complementary', { name: 'Yard' });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const group = await within(panel).findByRole('region', { name: 'Detection' });
  const days = await within(group).findByRole('spinbutton', {
    name: 'Keep face vectors of unknown people for',
  });
  await user.clear(days);
  await user.type(days, '30');
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  await user.click(await within(panel).findByRole('button', { name: 'Save beyond the preset' }));
  await waitFor(async () => {
    expect(await cameraValue('yard', 'analysis.face_embedding_days')).toBe(30);
  });
}, 60_000);

/** The faces tab with the EU preset, face vectors edited to `days` and saved: the question shows. */
async function askBeyond(user: ReturnType<typeof userEvent.setup>, days: string) {
  const field = await vectorDays();
  await user.clear(field);
  await user.type(field, days);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  return { field, confirm: await screen.findByRole('button', { name: 'Save beyond the preset' }) };
}

test('Save beyond the preset stays, busy and focused, until the answer comes', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/intelligence/faces';
  const { release, globalValue, writes } = await renderPage({ preset: 'eu-gdpr', hold: true });
  const { confirm } = await askBeyond(user, '30');
  await user.click(confirm);
  // The question and its button stay while Bullseye answers; the button waits on itself (its
  // spinner comes after the busy delay, an animation jsdom does not run), so a second press sends
  // nothing more.
  expect(confirm).toBeInTheDocument();
  expect(confirm).toHaveFocus();
  await user.click(confirm);
  expect(writes.filter((write) => write.includes('confirmBeyondPreset'))).toHaveLength(1);
  release();
  await waitFor(() => {
    expect(screen.queryByRole('button', { name: 'Save beyond the preset' })).toBeNull();
  });
  expect(await globalValue('analysis.face_embedding_days')).toBe(30);
}, 30_000);

test('an edit after the question drops it, so the old value is never confirmed', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/intelligence/faces';
  const { writes, globalValue } = await renderPage({ preset: 'eu-gdpr' });
  const { field } = await askBeyond(user, '30');
  await user.clear(field);
  await user.type(field, '7');
  // The question was about 30: it goes with the edit.
  expect(screen.queryByRole('button', { name: 'Save beyond the preset' })).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await user.click(await screen.findByRole('button', { name: 'Save beyond the preset' }));
  await waitFor(async () => {
    expect(await globalValue('analysis.face_embedding_days')).toBe(7);
  });
  expect(writes.filter((write) => write.includes('"analysis.face_embedding_days":30'))).toEqual([
    expect.not.stringContaining('confirmBeyondPreset'),
  ]);
}, 30_000);
