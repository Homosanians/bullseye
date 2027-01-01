import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, test } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { Me, ModuleInfo } from '../api/types';
import { App } from '../App';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { LiveSocketContext } from '../video/context';
import { createMockLiveSocket } from '../video/mockLive';

/*
 * A module's page says on which cameras the module is on, when that is not every one, and leads to
 * where it is set: the shell says it for every module's page, so a module does nothing for it.
 */

afterEach(() => {
  cleanup();
  window.location.hash = '';
});

const VIEWER: Me = {
  ...ADMIN_ME,
  id: 'viewer',
  name: 'Viewer',
  isAdmin: false,
  level: 'viewOnly',
  permissions: ['live', 'playback'],
  features: { faces: 'view', plates: 'view' },
};

const ON = 'analysis.plates';

/** A server with plates on for the cameras given, or for all; `modules` changes what it says of them. */
async function server(
  on: readonly string[] | 'all',
  modules: (list: ModuleInfo[]) => ModuleInfo[] = (list) => list,
) {
  const box = createMockControlPlane(Date.now());
  const fetch: Fetch = async (input, init) => {
    const answer = await box.fetch(input, init);
    if (!/\/modules$/.test(input)) return answer;
    return Response.json(modules((await answer.json()) as ModuleInfo[]));
  };
  const api = createApiClient({ fetch });
  if (on === 'all') await api.updateSettings({ values: { [ON]: true } });
  else for (const id of on) await api.updateCameraSettings(id, { values: { [ON]: true } });
  return api;
}

function open(api: ApiClient, me: Me = ADMIN_ME) {
  window.location.hash = '#/plates';
  render(
    <ApiContext value={api}>
      <LiveSocketContext value={createMockLiveSocket}>
        <AsAdmin me={me}>
          <App session={{ state: 'signedIn', userName: me.name, me }} />
        </AsAdmin>
      </LiveSocketContext>
    </ApiContext>,
  );
}

const pageDrawn = () => screen.findByRole('searchbox', { name: 'Search plates' });
const names = async (api: ApiClient) =>
  (await api.listDevices()).filter((one) => one.kind === 'camera');

test('on for some cameras, the page names them and leads to where they are chosen', async () => {
  open(await server(['gate', 'yard']));
  expect(await screen.findByText('Licence plates is on for Gate and Yard only.')).toBeVisible();
  expect(screen.getByRole('link', { name: 'Choose cameras' })).toHaveAttribute(
    'href',
    '#/settings/intelligence/plates',
  );
});

test('on for all but a few, the page names those', async () => {
  const api = await server('all');
  await api.updateCameraSettings('porch', { values: { [ON]: false } });
  open(api);
  expect(
    await screen.findByText('Licence plates is on for every camera but Porch.'),
  ).toBeVisible();
});

test('on for none of the cameras, the page says so', async () => {
  const api = await server('all');
  for (const { id } of await names(api))
    await api.updateCameraSettings(id, { values: { [ON]: false } });
  open(api);
  expect(
    await screen.findByText('Licence plates is on for none of the cameras, so nothing new comes.'),
  ).toBeVisible();
  expect(screen.getByRole('link', { name: 'Choose cameras' })).toBeVisible();
});

test('on for every camera, the page says nothing of them', async () => {
  open(await server('all'));
  await pageDrawn();
  expect(screen.queryByText(/is on for/)).toBeNull();
  expect(screen.queryByRole('link', { name: 'Choose cameras' })).toBeNull();
});

test('a user who cannot set it is told whose reads they see, and never led to a page they have not', async () => {
  open(
    await server(['gate'], (list) => list),
    VIEWER,
  );
  expect(
    await screen.findByText('You see what Licence plates finds on Gate. An administrator chooses the cameras.'),
  ).toBeVisible();
  expect(screen.queryByRole('link', { name: 'Choose cameras' })).toBeNull();
});

test('a module whose switch is for the whole server says nothing of cameras', async () => {
  open(
    await server(['gate'], (list) =>
      list.map((one) => (one.id === 'plates' ? { ...one, switchScopes: ['global'] } : one)),
    ),
  );
  await pageDrawn();
  expect(screen.queryByText(/is on for/)).toBeNull();
});

test('cameras that could not be read leave the page as it is', async () => {
  const api = await server(['gate']);
  open({ ...api, listDevices: () => Promise.reject(new Error('away')) });
  await pageDrawn();
  await waitFor(() => {
    expect(screen.queryByText(/is on for/)).toBeNull();
  });
});
