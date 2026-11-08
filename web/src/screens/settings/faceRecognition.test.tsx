import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { AsAdmin } from '../../test/asAdmin';
import { Settings } from '../Settings';
import { CATALOG } from './search/catalog';

/*
 * Face recognition follows its module (1h Task 2): off on a new box, so its rows and its search
 * entry are hidden, as the first test shows. Switched on for one camera (Yard), the module is on,
 * and its rows are drawn where they belong: the switch in the Detection card and a camera's
 * Detection group, the module's own settings in their contributed card and group.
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

async function renderPage({ faces = true }: { faces?: boolean } = {}) {
  const box = createMockControlPlane(Date.now());
  if (faces) {
    await createApiClient({ fetch: box.fetch }).updateCameraSettings('yard', {
      values: { 'analysis.face_recognition': true },
    });
  }
  const writes: string[] = [];
  const fetch: Fetch = (input, init) => {
    const method = init?.method ?? 'GET';
    if (method !== 'GET') {
      writes.push(
        `${method} ${input.replace(/^api\/v1\//, '')} ${typeof init?.body === 'string' ? init.body : ''}`,
      );
    }
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
  return { writes };
}

/** The Gate camera panel's Settings tab, and its Detection group. */
async function cameraDetection(user: ReturnType<typeof userEvent.setup>) {
  window.location.hash = '#/settings/cameras/gate';
  const panel = await screen
    .findByRole('dialog', { name: 'Gate' })
    .catch(() => screen.findByRole('complementary', { name: 'Gate' }));
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const group = await within(panel).findByRole('region', { name: 'Detection' });
  await within(group).findByRole('radiogroup', { name: 'Woken by' });
  return { panel, group };
}

beforeEach(() => {
  window.location.hash = '#/settings/intelligence';
});

test('the face rows stay hidden until a faces module is on', async () => {
  await renderPage({ faces: false });
  const card = await screen.findByRole('region', { name: 'Detection' });
  await within(card).findByRole('radiogroup', { name: 'Woken by' });
  expect(within(card).queryByRole('checkbox', { name: 'Face recognition' })).toBeNull();

  document.body.innerHTML = '';
  window.location.hash = '#/settings?q=face recognition';
  await renderPage({ faces: false });
  await waitFor(() => {
    expect(
      screen.queryByRole('list', { name: 'Settings found' }) ??
        screen.queryByText(/No settings match/),
    ).not.toBeNull();
  });
  expect(screen.queryByRole('checkbox', { name: 'Face recognition' })).toBeNull();
});

test('face settings rows appear only while faces are on', async () => {
  await renderPage({ faces: false });
  await screen.findByRole('region', { name: 'Detection' });
  expect(screen.queryByRole('region', { name: 'Face recognition' })).toBeNull();
  expect(screen.queryByRole('spinbutton', { name: 'Match threshold' })).toBeNull();

  document.body.innerHTML = '';
  await renderPage();
  const card = await screen.findByRole('region', { name: 'Face recognition' });
  expect(within(card).getByRole('spinbutton', { name: 'Match threshold' })).toHaveValue(50);
  expect(within(card).getByRole('spinbutton', { name: 'Minimum face height' })).toHaveValue(80);
});

test('the face switch is on the Intelligence page in the Detection card, and writes the global layer', async () => {
  const user = userEvent.setup();
  const { writes } = await renderPage();
  const card = await screen.findByRole('region', { name: 'Detection' });
  const face = await within(card).findByRole('switch', { name: 'Face recognition' });
  expect(face).not.toBeChecked();
  expect(within(card).getByText('Labs')).toBeInTheDocument();

  await user.click(face);
  await user.click(await screen.findByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(writes.find((write) => write.startsWith('PATCH settings'))).toContain(
      '"analysis.face_recognition":true',
    );
  });
});

test('General keeps the privacy rows and has no face switch', async () => {
  window.location.hash = '#/settings/general';
  await renderPage();
  const form = await screen.findByRole('form', { name: 'General' });
  expect(within(form).getByRole('combobox', { name: 'Jurisdiction preset' })).toBeInTheDocument();
  expect(
    within(form).getByRole('radiogroup', { name: 'Faces of unknown people' }),
  ).toBeInTheDocument();
  expect(within(form).queryByRole('switch', { name: 'Face recognition' })).toBeNull();
});

test('the search finds face recognition in the Detection card', async () => {
  expect(CATALOG.find((entry) => entry.key === 'analysis.face_recognition')?.card).toBe(
    'intelligence.detection',
  );
  window.location.hash = '#/settings?q=face recognition';
  await renderPage();
  const found = await screen.findByRole('list', { name: 'Settings found' });
  // The switch is found where it is drawn: the Detection card, and the module's own card on
  // Settings › Modules, as every module's switch is.
  expect(await within(found).findAllByRole('switch', { name: 'Face recognition' })).toHaveLength(2);
});

test("a camera's face switch is in its Detection group, not under Advanced, and writes the camera layer", async () => {
  const user = userEvent.setup();
  const { writes } = await renderPage();
  const { panel, group } = await cameraDetection(user);
  const face = within(group).getByRole('switch', { name: 'Face recognition' });
  expect(within(panel).getAllByRole('switch', { name: 'Face recognition' })).toEqual([face]);
  await user.click(face);
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(writes.find((write) => write.startsWith('PATCH devices/gate/settings'))).toContain(
      '"analysis.face_recognition":true',
    );
  });
});
