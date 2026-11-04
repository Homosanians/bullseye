import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { PLATES_MODULE } from '../../api/mockPhase1f';
import type { ModuleInfo } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { Settings } from '../Settings';
import { CATALOG } from './search/catalog';

/*
 * Face recognition once its module is on: the box here has a faces module that is on (it arrives
 * in 1h), so its rows and its search entry are drawn where they belong. Without it they are
 * hidden, as the first test shows.
 */
const FACES: ModuleInfo = {
  ...PLATES_MODULE,
  id: 'faces',
  name: 'Faces',
  switch: 'analysis.face_recognition',
  settings: ['analysis.face_recognition', 'analysis.unknown_face_days'],
  screens: [],
  searchFilters: [],
  eventKinds: [],
  apiPrefix: '/api/v1/faces',
  on: true,
  onCameras: [],
  state: 'on',
};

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

function renderPage({ faces = true }: { faces?: boolean } = {}) {
  const box = createMockControlPlane(Date.now(), faces ? { modules: [FACES] } : {});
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
  await within(group).findByRole('group', { name: 'Woken by' });
  return { panel, group };
}

beforeEach(() => {
  window.location.hash = '#/settings/intelligence';
});

test('the face rows stay hidden until a faces module is on', async () => {
  renderPage({ faces: false });
  const card = await screen.findByRole('region', { name: 'Detection' });
  await within(card).findByRole('group', { name: 'Woken by' });
  expect(within(card).queryByRole('checkbox', { name: 'Face recognition' })).toBeNull();

  document.body.innerHTML = '';
  window.location.hash = '#/settings?q=face recognition';
  renderPage({ faces: false });
  await waitFor(() => {
    expect(
      screen.queryByRole('list', { name: 'Settings found' }) ??
        screen.queryByText(/No settings match/),
    ).not.toBeNull();
  });
  expect(screen.queryByRole('checkbox', { name: 'Face recognition' })).toBeNull();
});

test('the face switch is on the Intelligence page in the Detection card, and writes the global layer', async () => {
  const user = userEvent.setup();
  const { writes } = renderPage();
  const card = await screen.findByRole('region', { name: 'Detection' });
  const face = await within(card).findByRole('checkbox', { name: 'Face recognition' });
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
  renderPage();
  const form = await screen.findByRole('form', { name: 'General' });
  expect(within(form).getByRole('combobox', { name: 'Jurisdiction preset' })).toBeInTheDocument();
  expect(
    within(form).getByRole('radiogroup', { name: 'Faces of unknown people' }),
  ).toBeInTheDocument();
  expect(within(form).queryByRole('checkbox', { name: 'Face recognition' })).toBeNull();
});

test('the search finds face recognition in the Detection card', async () => {
  expect(CATALOG.find((entry) => entry.key === 'analysis.face_recognition')?.card).toBe(
    'intelligence.detection',
  );
  window.location.hash = '#/settings?q=face recognition';
  renderPage();
  const found = await screen.findByRole('list', { name: 'Settings found' });
  expect(
    await within(found).findByRole('checkbox', { name: 'Face recognition' }),
  ).toBeInTheDocument();
});

test("a camera's face switch is in its Detection group, not under Advanced, and writes the camera layer", async () => {
  const user = userEvent.setup();
  const { writes } = renderPage();
  const { panel, group } = await cameraDetection(user);
  const face = within(group).getByRole('checkbox', { name: 'Recognize faces on this camera' });
  expect(
    within(panel).getAllByRole('checkbox', { name: 'Recognize faces on this camera' }),
  ).toEqual([face]);
  await user.click(face);
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(writes.find((write) => write.startsWith('PATCH devices/gate/settings'))).toContain(
      '"analysis.face_recognition":true',
    );
  });
});
