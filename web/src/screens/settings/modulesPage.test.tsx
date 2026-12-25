import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test } from 'vitest';
import { createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { PLATES_MODULE } from '../../api/mockPhase1f';
import type { ModuleInfo } from '../../api/types';
import { App } from '../../App';
import { LiveSocketContext } from '../../video/context';
import { createMockLiveSocket } from '../../video/mockLive';
import { reachText } from './ModulesSection';

/*
 * Settings › Modules: a list of the server's modules whose rows go
 * to each module's tab on Intelligence. Nothing is edited here: no panel, no Save bar, and the
 * Cameras cell says what is saved, as the module's switch does.
 */

afterEach(() => {
  cleanup();
  window.location.hash = '';
});

async function renderApp(
  hash: string,
  prepare?: (api: ApiClient) => Promise<unknown>,
): Promise<ApiClient> {
  const api = createApiClient({ fetch: createMockControlPlane(Date.now()).fetch });
  await prepare?.(api);
  window.location.hash = hash;
  render(
    <ApiContext value={api}>
      <LiveSocketContext value={createMockLiveSocket}>
        <App />
      </LiveSocketContext>
    </ApiContext>,
  );
  return api;
}

test('the menu has Modules before System, and the table lists the modules the server has', async () => {
  await renderApp('#/settings/modules');
  const menu = await screen.findByRole('navigation', { name: 'Settings' });
  const labels = within(menu)
    .getAllByRole('link')
    .map((link) => link.textContent);
  expect(labels.indexOf('Modules')).toBe(labels.indexOf('System') - 1);
  const table = await screen.findByRole('table', { name: 'Modules' });
  expect(within(table).getByRole('button', { name: 'Licence plates' })).toBeInTheDocument();
  expect(within(table).getByRole('button', { name: 'Face recognition' })).toBeInTheDocument();
  // Detection is a module too: the demo server detects on its last camera.
  expect(within(table).getByRole('button', { name: 'Object detection' })).toBeInTheDocument();
  expect(within(table).getByRole('button', { name: 'Smart search' })).toBeInTheDocument();
  expect(within(table).getAllByText('Free')).toHaveLength(4);
  expect(await within(table).findByText('1 camera')).toBeInTheDocument();
  // Plates and Smart search are off; faces, with no model in the catalogue at all, are not
  // available yet.
  expect(within(table).getAllByText('Off')).toHaveLength(2);
  expect(within(table).getAllByText('Coming later')).toHaveLength(1);
});

test('row opens the tab', async () => {
  const user = userEvent.setup();
  await renderApp('#/settings/modules');
  const table = await screen.findByRole('table', { name: 'Modules' });
  await user.click(within(table).getByRole('button', { name: 'Licence plates' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/settings/intelligence/plates');
  });
  expect(await screen.findByRole('tabpanel', { name: 'Licence plates' })).toBeInTheDocument();
});

test("detection's row opens the Detection tab", async () => {
  const user = userEvent.setup();
  await renderApp('#/settings/modules');
  const table = await screen.findByRole('table', { name: 'Modules' });
  await user.click(within(table).getByRole('button', { name: 'Object detection' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/settings/intelligence/detection');
  });
});

test('redirects the old address', async () => {
  await renderApp('#/settings/modules/plates');
  await waitFor(() => {
    expect(window.location.hash).toBe('#/settings/intelligence/plates');
  });
  expect(await screen.findByRole('tabpanel', { name: 'Licence plates' })).toBeInTheDocument();
  expect(screen.queryByRole('complementary', { name: 'Licence plates' })).toBeNull();
});

test('no Save bar on Modules', async () => {
  await renderApp('#/settings/modules');
  const table = await screen.findByRole('table', { name: 'Modules' });
  await within(table).findByText('1 camera');
  expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
  expect(screen.queryByRole('complementary')).toBeNull();
});

test("the Cameras cell agrees with the module's switch: on for some cameras is not Off", async () => {
  // Seen on a real server: plates ticked for some cameras read Off.
  await renderApp('#/settings/modules', async (api) => {
    await api.updateCameraSettings('gate', { values: { 'analysis.plates': true } });
    await api.updateCameraSettings('yard', { values: { 'analysis.plates': true } });
  });
  const table = await screen.findByRole('table', { name: 'Modules' });
  const row = within(table).getByRole('button', { name: 'Licence plates' }).closest('tr');
  if (!row) throw new Error('no plates row');
  // On, it still needs its models: the state is said where the reach would be.
  expect(await within(row).findByText('Needs models')).toBeInTheDocument();
  expect(within(row).queryByText('Off')).toBeNull();
});

test('a module whose models are coming says Downloading, not Needs models', async () => {
  await renderApp('#/settings/modules', async (api) => {
    await api.updateSettings({ values: { 'analysis.plates': true } });
    await api.downloadModuleModels('plates', 11_115_510);
  });
  const table = await screen.findByRole('table', { name: 'Modules' });
  const row = within(table).getByRole('button', { name: 'Licence plates' }).closest('tr');
  if (!row) throw new Error('no plates row');
  expect(await within(row).findByText('Downloading')).toBeInTheDocument();
  expect(within(row).queryByText('Needs models')).toBeNull();
});

test('the Cameras cell reads the cameras the server says the module is on for', () => {
  const plates = (on: boolean, onCameras: string[]): ModuleInfo => ({
    ...PLATES_MODULE,
    on,
    onCameras,
    state: on ? 'on' : 'off',
  });
  const cameras = ['gate', 'yard', 'hall', 'porch'];
  expect(reachText(plates(false, []), cameras)).toBe('Off');
  expect(reachText(plates(true, ['gate', 'yard']), cameras)).toBe('2 cameras');
  expect(reachText(plates(true, ['gate']), cameras)).toBe('1 camera');
  expect(reachText(plates(true, ['gate', 'yard', 'hall']), cameras)).toBe('All but 1');
  expect(reachText(plates(true, cameras), cameras)).toBe('All');
});
