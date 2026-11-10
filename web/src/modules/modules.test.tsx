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
 * while it is on. Its switch is a setting, in its panel on Settings › Modules; saving it brings
 * the rest at once, with no reload: its menu entry (its screen, 1f Task 17) and its contributed card on Intelligence among them.
 * The search filter stands in here (`ModuleGate`) until the Plates filter of 1f Task 18 is drawn inside one.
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

test('the plates menu entry is absent while plates are off, and its address is a page that is not there', async () => {
  renderApp('#/plates');
  expect(await railLinks()).not.toContain('Plates');
  expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
  expect(screen.queryByText('Plate filter')).toBeNull();
});

test('switching plates on in its panel adds the menu entry, the filter and its card on Intelligence', async () => {
  const user = userEvent.setup();
  renderApp('#/settings/modules/plates');
  const panel = await screen.findByRole('complementary', { name: 'Licence plates' });
  const plates = await within(panel).findByRole('switch', { name: 'Licence plates' });

  await user.click(plates);
  await user.click(await screen.findByRole('button', { name: 'Save' }));

  expect(await screen.findByText('Plate filter')).toBeInTheDocument();
  await waitFor(async () => {
    expect(await railLinks()).toContain('Plates');
  });
  const entry = within(screen.getByRole('navigation', { name: 'Main' })).getByRole('link', {
    name: 'Plates',
  });
  expect(entry).toHaveAttribute('href', '#/plates');

  window.location.hash = '#/settings/intelligence';
  const card = await screen.findByRole('region', { name: 'Licence plates' });
  expect(
    await within(card).findByRole('spinbutton', { name: 'Minimum confidence' }),
  ).toBeInTheDocument();
  expect(
    within(card).getByRole('spinbutton', { name: 'Minimum plate height' }),
  ).toBeInTheDocument();
  expect(within(card).getByRole('link', { name: 'Module settings' })).toHaveAttribute(
    'href',
    '#/settings/modules/plates',
  );
});

test('while plates are off Intelligence has no card of theirs', async () => {
  renderApp('#/settings/intelligence');
  await screen.findByRole('region', { name: 'Detection' });
  expect(screen.queryByRole('region', { name: 'Licence plates' })).toBeNull();
  expect(screen.queryByRole('spinbutton', { name: 'Minimum confidence' })).toBeNull();
});

test('a settings search for "plate" finds only the switch while plates are off', async () => {
  renderApp('#/settings?q=plate');
  const found = await screen.findByRole('list', { name: 'Settings found' });
  expect(await within(found).findByRole('switch', { name: 'Licence plates' })).toBeInTheDocument();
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
