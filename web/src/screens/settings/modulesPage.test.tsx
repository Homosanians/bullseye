import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test } from 'vitest';
import { createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import type { Device, ModelLibrary, ModuleInfo, Settings } from '../../api/types';
import { createMockControlPlane } from '../../api/mock';
import { App } from '../../App';
import { LiveSocketContext } from '../../video/context';
import { createMockLiveSocket } from '../../video/mockLive';

/*
 * Settings › Modules: a table of the box's modules, a row opening its panel
 * with the switch, the cameras it runs on (the switch's camera layer), its settings elsewhere,
 * what it is, what it may touch, and the deletion of its data, only while it is off.
 */

afterEach(() => {
  cleanup();
  window.location.hash = '';
});

/** Changes each module of `GET modules` before the app reads it. */
type ModuleChange = (module: ModuleInfo) => ModuleInfo;

function renderApp(hash: string, change?: ModuleChange): ApiClient {
  const mock = createMockControlPlane(Date.now()).fetch;
  const fetch: typeof mock = async (input, init) => {
    const response = await mock(input, init);
    if (!change || (init?.method ?? 'GET') !== 'GET' || !/\/modules$/.test(input)) return response;
    const modules = (await response.json()) as ModuleInfo[];
    return Response.json(modules.map(change));
  };
  const api = createApiClient({ fetch });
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

test('the menu has Modules before System, and the table lists the modules the box has', async () => {
  renderApp('#/settings/modules');
  const menu = await screen.findByRole('navigation', { name: 'Settings' });
  const labels = within(menu)
    .getAllByRole('link')
    .map((link) => link.textContent);
  expect(labels.indexOf('Modules')).toBe(labels.indexOf('System') - 1);
  const table = await screen.findByRole('table', { name: 'Modules' });
  expect(within(table).getByRole('button', { name: 'Licence plates' })).toBeInTheDocument();
  expect(within(table).getByRole('button', { name: 'Face recognition' })).toBeInTheDocument();
  // Detection is a module too (1f Task 4): the demo box detects on its last camera.
  expect(within(table).getByRole('button', { name: 'Object detection' })).toBeInTheDocument();
  expect(within(table).getAllByText('Free')).toHaveLength(3);
  expect(await within(table).findByText('1 camera')).toBeInTheDocument();
  // Plates and faces lack their models in the demo box's library (1f Q7): that is their state.
  expect(await within(table).findAllByText('Needs models')).toHaveLength(2);
});

test("ticking some cameras turns the switch on for each of them, through the page's Save bar", async () => {
  const user = userEvent.setup();
  const api = renderApp('#/settings/modules/plates');
  const panel = await screen.findByRole('complementary', { name: 'Licence plates' });
  const gate = await within(panel).findByRole('checkbox', { name: 'Gate' });

  await user.click(gate);
  await user.click(await screen.findByRole('button', { name: 'Save' }));

  await waitFor(async () => {
    expect((await api.getCameraSettings('gate')).values).toContainEqual(
      expect.objectContaining({ path: 'analysis.plates', value: true, source: 'camera' }),
    );
  });
  expect((await api.getSettings()).values).toContainEqual(
    expect.objectContaining({ path: 'analysis.plates', value: false }),
  );
  // Detection's (the demo box detects on its last camera); plates, on for the gate now, still
  // says it needs its models (1f Q7).
  const table = await screen.findByRole('table', { name: 'Modules' });
  expect(within(table).getAllByText('1 camera')).toHaveLength(1);
  expect(within(table).getAllByText('Needs models').length).toBeGreaterThan(0);
  // The module is on now: its data cannot be deleted until it is off again.
  expect(within(panel).getByRole('button', { name: "Delete this module's data" })).toBeDisabled();
});

test('the panel says what the module is and what it may touch, and links to its settings elsewhere', async () => {
  renderApp('#/settings/modules/plates');
  const panel = await screen.findByRole('complementary', { name: 'Licence plates' });
  const permissions = await within(panel).findByRole('list', { name: 'Permissions' });
  expect(within(permissions).getByText('Read recorded footage')).toBeInTheDocument();
  expect(within(permissions).getByText('Sensitive')).toBeInTheDocument();
  expect(within(panel).getByRole('list', { name: 'About' })).toHaveTextContent('1.0.0');
  expect(within(panel).getByRole('link', { name: 'Detection settings' })).toHaveAttribute(
    'href',
    '#/settings/intelligence',
  );
  // No arrow after a link's words (DS README rule 25).
  for (const link of within(panel).getAllByRole('link')) {
    expect(link.textContent).not.toMatch(/[›>]\s*$/);
  }
});

test("deleting a module's data asks first, and goes while the module is off", async () => {
  const user = userEvent.setup();
  renderApp('#/settings/modules/plates');
  const panel = await screen.findByRole('complementary', { name: 'Licence plates' });
  await user.click(within(panel).getByRole('button', { name: "Delete this module's data" }));
  const dialog = await screen.findByRole('dialog', { name: "Delete this module's data" });
  expect(within(dialog).getByRole('button', { name: 'Cancel' })).toHaveFocus();
  await user.click(within(dialog).getByRole('button', { name: 'Delete' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog', { name: "Delete this module's data" })).toBeNull();
  });
});

test('a module no worker can run says what it lacks, and is switched off but not on', async () => {
  const noWorker = (on: boolean) => (module: ModuleInfo) =>
    module.id === 'plates'
      ? { ...module, on, state: 'no_worker' as const, worker: null, unmet: ['nvidia'] }
      : module;
  renderApp('#/settings/modules/plates', noWorker(false));
  let panel = await screen.findByRole('complementary', { name: 'Licence plates' });
  expect(
    await within(panel).findByText('Needs an NVIDIA GPU, which no worker has'),
  ).toBeInTheDocument();
  expect(within(panel).getByRole('list', { name: 'About' })).toHaveTextContent(
    'No worker can run this',
  );
  expect(within(panel).getByRole('switch', { name: 'Licence plates' })).toBeDisabled();
  cleanup();

  renderApp('#/settings/modules/plates', noWorker(true));
  panel = await screen.findByRole('complementary', { name: 'Licence plates' });
  expect(await within(panel).findByRole('switch', { name: 'Licence plates' })).toBeEnabled();
});

/** The Modules page with plates on, and the library's plate models installed as `names` says. */
function renderWithModels(
  names: readonly string[] = [],
  gop: Readonly<Record<string, number>> = {},
) {
  const box = createMockControlPlane(Date.now());
  const fetch: typeof box.fetch = async (input, init) => {
    const method = init?.method ?? 'GET';
    const target = input.replace(/^api\/v1\//, '');
    if (method === 'GET' && target === 'settings') {
      const answer = await box.fetch(input, init);
      const settings = (await answer.json()) as Settings;
      return Response.json({
        ...settings,
        values: settings.values.map((value) =>
          value.path === 'analysis.plates' ? { ...value, value: true, source: 'global' } : value,
        ),
      });
    }
    const answer = await box.fetch(input, init);
    if (method !== 'GET') return answer;
    if (target === 'modules') {
      const modules = (await answer.json()) as ModuleInfo[];
      return Response.json(
        modules.map((module) =>
          module.id === 'plates' ? { ...module, on: true, state: 'on' as const } : module,
        ),
      );
    }
    if (target === 'intelligence/models') {
      const library = (await answer.json()) as ModelLibrary;
      return Response.json({
        ...library,
        models: library.models.map((model) =>
          names.includes(model.name) ? { ...model, state: 'installed' as const } : model,
        ),
      });
    }
    if (target === 'devices') {
      const page = (await answer.json()) as { items: Device[] };
      return Response.json({
        ...page,
        items: page.items.map((device) => ({
          ...device,
          streams: device.streams.map((stream) =>
            stream.role === 'main' && device.id in gop
              ? { ...stream, gopSeconds: gop[device.id] ?? null }
              : stream,
          ),
        })),
      });
    }
    return answer;
  };
  window.location.hash = '#/settings/modules/plates';
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={createMockLiveSocket}>
        <App />
      </LiveSocketContext>
    </ApiContext>,
  );
}

/** The plates row of the table, and its panel. */
async function platesPlaces() {
  const table = await screen.findByRole('table', { name: 'Modules' });
  const row = within(table).getByRole('button', { name: 'Licence plates' }).closest('tr');
  if (!row) throw new Error('no plates row');
  const panel = await screen.findByRole('complementary', { name: 'Licence plates' });
  return { row, panel };
}

test('plates show needs models until both are present', async () => {
  // Neither plate model: "Needs models" in the table and beside the switch, with the way to them.
  renderWithModels();
  let { row, panel } = await platesPlaces();
  expect(await within(row).findByText('Needs models')).toBeInTheDocument();
  expect(await within(panel).findByText('Needs models')).toBeInTheDocument();
  expect(
    within(panel).getByRole('link', { name: 'Download its models on Intelligence' }),
  ).toHaveAttribute('href', '#/settings/intelligence');
  // Its switch is not blocked: the models are downloaded while it is on.
  expect(within(panel).getByRole('switch', { name: 'Licence plates' })).toBeEnabled();
  cleanup();

  // One of the two is not enough.
  renderWithModels(['oim-v9t-384']);
  ({ row, panel } = await platesPlaces());
  expect(await within(row).findByText('Needs models')).toBeInTheDocument();
  cleanup();

  // Both: the reach again, and no badge.
  renderWithModels(['oim-v9t-384', 'fpo-cct-xs-v1']);
  ({ row, panel } = await platesPlaces());
  expect(await within(row).findByText('All')).toBeInTheDocument();
  expect(within(row).queryByText('Needs models')).toBeNull();
  expect(within(panel).queryByText('Needs models')).toBeNull();
});

test('plates hint at a camera whose keyframes are over 2 s apart, as their reads come a gap late', async () => {
  renderWithModels(['oim-v9t-384', 'fpo-cct-xs-v1'], { gate: 4 });
  const { panel } = await platesPlaces();
  expect(
    await within(panel).findByText(
      'Keyframes are far apart on Gate (4 s), so plates are read late. For plates, set keyframes to 1–2 s and turn off the smart codec.',
    ),
  ).toBeInTheDocument();
});

test("a module's panel says what it declares it costs, estimated until measured, and that restarts are not reported", async () => {
  renderApp('#/settings/modules/plates', (module) =>
    module.id === 'plates'
      ? { ...module, budget: { memoryMiB: 300, cpuShare: 0.25, gpuSecondsPerHour: 120 } }
      : module,
  );
  const panel = await screen.findByRole('complementary', { name: 'Licence plates' });
  const resources = await within(panel).findByRole('list', { name: 'Resources' });
  expect(resources).toHaveTextContent('300 MiB, estimated');
  expect(resources).toHaveTextContent('25% of the CPU, estimated');
  expect(resources).toHaveTextContent('2 min an hour, estimated');
  expect(resources).toHaveTextContent('Not reported by this system');
});
