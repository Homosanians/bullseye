import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { seedUpdates, type UpdatesDemoState } from '../../api/mockUpdates';
import manifest from '../../modules/faces/manifest.json';
import { AsAdmin } from '../../test/asAdmin';
import { Settings } from '../Settings';

/*
 * A settings page draws its settings as soon as they are read, and other answers (the updater's
 * state, the cameras, the AI host) come later. What a person has started to type or holds the focus
 * must be the same control after such an answer as before it.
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

afterEach(() => {
  window.location.hash = '';
});

const at = (offsetMs: number) => new Date(Date.now() + offsetMs).toISOString();

type Held = 'updates' | 'devices' | 'intelligence';

/** The page at `hash`; each GET in `held` waits until `answer` is called with its name. */
async function renderHeld(hash: string, held: readonly Held[], updates?: UpdatesDemoState) {
  const box = createMockControlPlane(Date.now(), { catalogued: manifest.models });
  const direct = createApiClient({ fetch: box.fetch });
  await direct.updateSettings({ values: { 'analysis.face_recognition': true } });
  const gates = new Map(
    held.map((name) => {
      let open: () => void = () => undefined;
      const opened = new Promise<void>((resolve) => {
        open = resolve;
      });
      return [name, { open, opened }] as const;
    }),
  );
  const asked: string[] = [];
  const fetch: Fetch = async (input, init) => {
    const path = (input.split('?')[0] ?? '').replace(/^api\/v1\//, '');
    if ((init?.method ?? 'GET') === 'GET') {
      asked.push(path);
      await gates.get(path as Held)?.opened;
      if (path === 'updates' && updates !== undefined) {
        return Response.json(seedUpdates(updates, at));
      }
    }
    return box.fetch(input, init);
  };
  window.location.hash = hash;
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
  return {
    direct,
    asked,
    answer: (name: Held) => {
      act(() => {
        gates.get(name)?.open();
      });
    },
  };
}

/** The Updates card's box. */
async function updatesCard() {
  const section = (await screen.findByRole('heading', { name: 'Updates' })).closest('section');
  if (!section) throw new Error('no Updates card');
  return section;
}

const facesPanel = () => screen.findByRole('tabpanel', { name: 'Face recognition' });

const vectorDays = async () =>
  within(await facesPanel()).findByRole('spinbutton', {
    name: 'Keep face vectors of unknown people for',
  });

/** The module's switch can be used once every camera's layer is read. */
async function camerasRead() {
  const panel = await facesPanel();
  await waitFor(() => {
    expect(within(panel).getByRole('switch', { name: 'Face recognition' })).toBeEnabled();
  });
}

test('the updater’s late answer leaves the version check’s field in use', async () => {
  const user = userEvent.setup();
  const { answer } = await renderHeld('#/settings/system', ['updates'], 'uptodate');
  const card = await updatesCard();
  const every = await within(card).findByRole('spinbutton', { name: 'Check every' });
  await user.clear(every);
  await user.type(every, '1');

  answer('updates');
  await within(card).findByRole('button', { name: 'Check now' });

  expect(every).toBeInTheDocument();
  expect(every).toHaveFocus();
  await user.keyboard('2');
  expect(every).toHaveValue(12);
});

test('Install is not offered before the updater’s state is known', async () => {
  const { answer } = await renderHeld('#/settings/system', ['updates'], 'uptodate');
  const card = await updatesCard();
  const auto = await within(card).findByRole('radiogroup', { name: 'Automatic updates' });
  const install = within(auto).getByRole('radio', { name: 'Install' });
  expect(install).toBeDisabled();
  expect(within(auto).getByRole('radio', { name: 'Notify' })).toBeEnabled();
  // Nothing is known of the updater yet, so nothing is said of it.
  expect(within(card).queryByText(/Install needs the updater/)).toBeNull();

  answer('updates');
  await waitFor(() => {
    expect(install).toBeEnabled();
  });
});

test('the cameras’ late answer leaves a module’s field in use', async () => {
  const user = userEvent.setup();
  const { answer } = await renderHeld('#/settings/intelligence/faces', ['devices', 'intelligence']);
  const days = await vectorDays();
  await user.clear(days);
  await user.type(days, '1');

  answer('devices');
  await camerasRead();

  expect(days).toBeInTheDocument();
  expect(days).toHaveFocus();
  await user.keyboard('2');
  expect(days).toHaveValue(12);
});

test('cameras the AI host reports later leave a module’s field in use', async () => {
  const user = userEvent.setup();
  const { asked, answer } = await renderHeld('#/settings/intelligence/faces', [
    'devices',
    'intelligence',
  ]);
  const days = await vectorDays();
  await user.clear(days);
  await user.type(days, '1');

  // The host's cameras come while the list of cameras is still on its way.
  expect(asked).not.toContain('devices/yard/settings');
  answer('intelligence');
  await waitFor(() => {
    expect(asked).toContain('devices/yard/settings');
  });
  await user.keyboard('2');
  answer('devices');
  await camerasRead();

  expect(days).toHaveFocus();
  expect(days).toHaveValue(12);
});

test('a camera’s own field takes every key, and is saved with the global change', async () => {
  const user = userEvent.setup();
  const { direct } = await renderHeld('#/settings/intelligence/detection', []);
  const rate = await screen.findByRole('spinbutton', { name: 'Frames a second on Yard' });
  await user.clear(rate);
  await user.type(rate, '12');
  await user.keyboard('{ArrowLeft}');
  await user.keyboard('{Backspace}');
  expect(rate).toHaveValue(2);
  expect(rate).toHaveFocus();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(async () => {
    const saved = (await direct.getCameraSettings('yard')).values.find(
      (one) => one.path === 'detection.rate_fps',
    );
    expect(saved).toMatchObject({ value: 2, source: 'camera' });
  });
});
