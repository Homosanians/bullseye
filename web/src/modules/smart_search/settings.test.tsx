import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { aiLoadOf } from '../../api/mockAiLoad';
import { AiLoadView } from '../../screens/system/AiLoad';
import { AsAdmin } from '../../test/asAdmin';
import { Settings } from '../../screens/Settings';
import { CATALOG } from '../../screens/settings/search/catalog';

/*
 * Smart search's settings are the module's: the core draws none of them. Its switch
 * is on Settings › Modules; its card on Intelligence is its contribution, drawn only while it is on.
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

/** The Settings page on the demo box with the module's models; `on` switches it on everywhere. */
async function renderPage({ on, gate }: { on: boolean; gate?: Record<string, number> }) {
  const box = createMockControlPlane(Date.now(), { modelsFor: ['smart_search'] });
  const api = createApiClient({ fetch: box.fetch });
  if (on) await api.updateSettings({ values: { 'analysis.smart_search': true } });
  if (gate) await api.updateCameraSettings('gate', { values: gate });
  render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <AsAdmin>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
}

beforeEach(() => {
  window.location.hash = '#/settings/intelligence';
});

test('smart search rows appear only while the module is on', async () => {
  await renderPage({ on: false });
  const detection = await screen.findByRole('region', { name: 'Detection' });
  await within(detection).findByRole('radiogroup', { name: 'Woken by' });
  expect(screen.queryByRole('region', { name: 'Smart search' })).toBeNull();
  expect(screen.queryByRole('spinbutton', { name: 'Minimum confidence' })).toBeNull();

  document.body.innerHTML = '';
  window.location.hash = '#/settings/intelligence/smart_search';
  await renderPage({ on: true });
  const panel = await screen.findByRole('tabpanel', { name: 'Smart search' });
  const card = await within(panel).findByRole('region', { name: 'Settings' });
  expect(within(card).getByRole('spinbutton', { name: 'Minimum confidence' })).toHaveValue(50);
  expect(within(card).getByRole('spinbutton', { name: 'Keep descriptions for' })).toHaveValue(0);
});

test('the core search catalogue names no smart search setting: the module brings its own', () => {
  expect(CATALOG.filter((entry) => entry.key.includes('smart_search'))).toEqual([]);
});

test('the scene interval row shows its per-camera override', async () => {
  await renderPage({ on: true, gate: { 'smart_search.scene_interval': 600 } });
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras/gate';
  const panel = await screen
    .findByRole('dialog', { name: 'Gate' })
    .catch(() => screen.findByRole('complementary', { name: 'Gate' }));
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const group = await within(panel).findByRole('region', { name: 'Detection' });
  const interval = await within(group).findByRole('spinbutton', {
    name: 'Describe the whole picture every',
  });
  // Gate's own 10 min, with the way back to everyone's 5 min beside it.
  expect(interval).toHaveValue(10);
  expect(
    within(group).getByRole('button', {
      name: /^Use the global value for Describe the whole picture every/,
    }),
  ).toBeInTheDocument();
});

test("the module's models are rows on Intelligence, each opening onto what it does and its licence", async () => {
  window.location.hash = '#/settings/intelligence/models';
  await renderPage({ on: true });
  // The tests' class names are not scoped: another sheet's `.chevron` takes the pointer away.
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  // The two towers are one set (PR 390, one choice per set): one row, opening onto each model.
  const setName = 'SigLIP 2 B/16';
  const row = (await screen.findByText(setName, { exact: true })).closest('tr');
  if (!row) throw new Error(`no row for ${setName}`);
  await user.click(within(row).getByRole('button', { name: `Show details for ${setName}` }));
  const details = row.nextElementSibling as HTMLElement;
  for (const [name, does] of [
    ['siglip2-b16-224-image', 'Describes people, vehicles and whole pictures for Smart search'],
    ['siglip2-b16-224-text', 'Reads the sentences Smart search is asked'],
  ] as const) {
    const part = await within(details).findByRole('group', { name });
    expect(within(part).getByText(does)).toBeInTheDocument();
    expect(within(part).getByText('Apache-2.0 (to verify)')).toBeInTheDocument();
  }
});

test("the AI load row's own figures read in the module's words", async () => {
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(Date.now()).fetch })}>
      <AiLoadView data={aiLoadOf(Date.now())} error={null} layout="wide" />
    </ApiContext>,
  );
  const table = screen.getByRole('table', { name: 'AI load' });
  const row = within(table).getByText('Smart search').closest('tr') as HTMLElement;
  await userEvent
    .setup({ pointerEventsCheck: 0 })
    .click(within(row).getByRole('button', { expanded: false }));
  expect(await screen.findByText('Descriptions in memory', { selector: 'dt' })).toBeInTheDocument();
  expect(screen.getByText('Objects described', { selector: 'dt' })).toBeInTheDocument();
  expect(screen.queryByText('index_rows')).toBeNull();
});
