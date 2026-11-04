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
  // A typed address of the module's screen is a page that is not there.
  expect(await screen.findByRole('heading', { level: 1, name: 'Not found' })).toBeInTheDocument();
  expect(await railLinks()).not.toContain('Plates');
  expect(screen.queryByText('Plate filter')).toBeNull();
});

test('switching plates on adds the menu entry, the filter and the setting rows', async () => {
  const user = userEvent.setup();
  renderApp('#/settings/intelligence');
  const card = await screen.findByRole('region', { name: 'Modules' });
  const plates = await within(card).findByRole('switch', { name: 'Licence plates' });
  expect(within(card).queryByRole('spinbutton', { name: 'Minimum confidence' })).toBeNull();

  await user.click(plates);
  await user.click(await screen.findByRole('button', { name: 'Save' }));

  await waitFor(async () => {
    expect(await railLinks()).toContain('Plates');
  });
  expect(screen.getByText('Plate filter')).toBeInTheDocument();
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
