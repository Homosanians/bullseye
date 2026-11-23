import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { App } from '../App';
import { LiveSocketContext } from '../video/context';
import { createMockLiveSocket } from '../video/mockLive';
import { stubViewportWidth } from '../test/viewport';

/*
 * The  UI rule: a module's screens, menu entries, search filters and settings exist only
 * while it is on. Its switch is a setting, on its tab of Settings › Intelligence; saving it brings
 * the rest at once, with no reload: its menu entry (its screen, 1f Task 17), its search filters on
 * the Events page (1f Task 18) and its settings on its tab among them.
 */

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  window.location.hash = '';
});

function renderApp(hash: string, api?: ApiClient) {
  const client = api ?? createApiClient({ fetch: createMockControlPlane(Date.now()).fetch });
  window.location.hash = hash;
  render(
    <ApiContext value={client}>
      <LiveSocketContext value={createMockLiveSocket}>
        <App />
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
});

test('the plate filter is absent while plates are off', async () => {
  // A wide screen: the Events page's filter column is open beside the results.
  stubViewportWidth(1600);
  renderApp('#/events?show=all&text=QA2002');
  // The core's groups are drawn, and no group of a module that is off: no placeholder, no disabled copy.
  expect(await screen.findByRole('button', { name: 'Event type' })).toBeInTheDocument();
  expect(screen.queryByRole('searchbox', { name: 'Plate' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'List' })).toBeNull();
});

test('switching plates on in its tab adds the menu entry, the filter and its settings', async () => {
  const user = userEvent.setup();
  renderApp('#/settings/intelligence/plates');
  const panel = await screen.findByRole('tabpanel', { name: 'Licence plates' });
  // Read afresh: the tab's content is drawn again as the cameras come (each one nests a settings
  // layer around it), so a switch held from an earlier read can be one that left the page.
  const plates = () => within(panel).getByRole('switch', { name: 'Licence plates' });
  await waitFor(() => {
    expect(plates()).toBeEnabled();
  });

  await user.click(plates());
  await user.click(await screen.findByRole('button', { name: 'Save' }));

  await waitFor(async () => {
    expect(await railLinks()).toContain('Plates');
  });
  const entry = within(screen.getByRole('navigation', { name: 'Main' })).getByRole('link', {
    name: 'Plates',
  });
  expect(entry).toHaveAttribute('href', '#/plates');

  // Its settings are on its own tab now that it is on.
  await waitFor(() => {
    const card = within(panel).getByRole('region', { name: 'Settings' });
    expect(
      within(card).getByRole('spinbutton', { name: 'Minimum confidence' }),
    ).toBeInTheDocument();
    expect(
      within(card).getByRole('spinbutton', { name: 'Minimum plate height' }),
    ).toBeInTheDocument();
  });

  stubViewportWidth(1600);
  window.location.hash = '#/events?show=all';
  expect(await screen.findByRole('searchbox', { name: 'Plate' })).toBeInTheDocument();
  // The mock's Staff list, a read on any list ticked.
  expect(await screen.findByRole('checkbox', { name: 'Staff' })).toBeInTheDocument();
});

test('while plates are off their tab has no settings of theirs', async () => {
  renderApp('#/settings/intelligence/plates');
  const panel = await screen.findByRole('tabpanel', { name: 'Licence plates' });
  await within(panel).findByRole('region', { name: 'About' });
  expect(within(panel).queryByRole('region', { name: 'Settings' })).toBeNull();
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
