import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test } from 'vitest';
import { createApiClient, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { App } from '../App';
import { LiveSocketContext } from '../video/context';
import { createMockLiveSocket } from '../video/mockLive';
import { ModuleGate } from './ModuleGate';

/*
 * The  UI rule: a module's screens, menu entries, search filters and settings exist only
 * while it is on. Its switch is a setting, on the Intelligence page's Modules card; saving it
 * brings the rest at once, with no reload. The search filter stands in here (`ModuleGate`) until
 * the Plates filter of 1f Task 18 is drawn inside one.
 */

afterEach(() => {
  cleanup();
  window.location.hash = '';
});

function renderApp(hash: string, api?: ApiClient) {
  const client = api ?? createApiClient({ fetch: createMockControlPlane(Date.now()).fetch });
  window.location.hash = hash;
  render(
    <ApiContext value={client}>
      <LiveSocketContext value={createMockLiveSocket}>
        <App />
        <ModuleGate module="plates">
          <p>Plate filter</p>
        </ModuleGate>
      </LiveSocketContext>
    </ApiContext>,
  );
  return client;
}

const railLinks = async () =>
  within(await screen.findByRole('navigation', { name: 'Main' }))
    .getAllByRole('link')
    .map((link) => link.getAttribute('aria-label') ?? link.textContent);

test('the plates menu entry is absent while plates are off', async () => {
  renderApp('#/plates');
  // Its screen is not built yet (1f), so its address is unknown and opens Live, as any unknown one.
  expect(screen.queryByText(/not built yet/)).toBeNull();
  expect(await railLinks()).not.toContain('Plates');
  expect(screen.queryByText('Plate filter')).toBeNull();
});

test('switching plates on adds the filter and the setting rows; the menu entry waits for its screen (1f)', async () => {
  const user = userEvent.setup();
  renderApp('#/settings/intelligence');
  const card = await screen.findByRole('region', { name: 'Modules' });
  const plates = await within(card).findByRole('switch', { name: 'Licence plates' });
  expect(within(card).queryByRole('spinbutton', { name: 'Minimum confidence' })).toBeNull();

  await user.click(plates);
  await user.click(await screen.findByRole('button', { name: 'Save' }));

  // An area whose screen is not built is never shown, the module on or not.
  expect(await screen.findByText('Plate filter')).toBeInTheDocument();
  expect(await railLinks()).not.toContain('Plates');
  expect(
    await within(card).findByRole('spinbutton', { name: 'Minimum confidence' }),
  ).toBeInTheDocument();
  expect(
    within(card).getByRole('spinbutton', { name: 'Minimum plate height' }),
  ).toBeInTheDocument();
});

test('a settings search for "plate" finds nothing while plates are off', async () => {
  renderApp('#/settings?q=plate');
  await waitFor(() => {
    expect(
      screen.queryByRole('list', { name: 'Settings found' }) ??
        screen.queryByText(/No settings match/),
    ).not.toBeNull();
  });
  expect(screen.queryByRole('switch', { name: 'Licence plates' })).toBeNull();
  expect(screen.queryByRole('spinbutton', { name: 'Minimum confidence' })).toBeNull();
});

test('a settings search for "plate" finds the plate settings while plates are on', async () => {
  const api = createApiClient({ fetch: createMockControlPlane(Date.now()).fetch });
  await api.updateSettings({ values: { 'analysis.plates': true } });
  renderApp('#/settings?q=plate', api);
  const found = await screen.findByRole('list', { name: 'Settings found' });
  expect(
    await within(found).findByRole('spinbutton', { name: 'Minimum confidence' }),
  ).toBeInTheDocument();
});
