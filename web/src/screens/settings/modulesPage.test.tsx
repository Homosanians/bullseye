import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test } from 'vitest';
import { createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import type { Device, ModuleInfo } from '../../api/types';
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
  expect(within(table).getByRole('button', { name: 'Smart search' })).toBeInTheDocument();
  expect(within(table).getAllByText('Free')).toHaveLength(4);
  expect(await within(table).findByText('1 camera')).toBeInTheDocument();
  // Plates and Smart search are off, whatever models the library has (1f Q7 is of a module on; Smart
  // search's are catalogued, to upload); faces, with no model in the catalogue at all, are not
  // available yet.
  expect(within(table).getAllByText('Off')).toHaveLength(2);
  expect(within(table).getAllByText('Coming later')).toHaveLength(1);
});

test('a module the catalogue has no models for is coming later: its switch cannot be turned on, and nothing leads to a download', async () => {
  // Faces said "Needs models" with a download link to a library that
  // has no face models. The box says it is not available yet, even with its switch stored on.
  const box = createMockControlPlane(Date.now());
  const api = createApiClient({ fetch: box.fetch });
  await expect(
    api.updateSettings({ values: { 'analysis.face_recognition': true } }),
  ).rejects.toThrow();
  expect((await api.listModules()).find((module) => module.id === 'faces')).toMatchObject({
    on: false,
    state: 'unavailable',
  });
  cleanup();

  renderApp('#/settings/modules/faces');
  const table = await screen.findByRole('table', { name: 'Modules' });
  const row = within(table).getByRole('button', { name: 'Face recognition' }).closest('tr');
  if (!row) throw new Error('no faces row');
  expect(await within(row).findByText('Coming later')).toBeInTheDocument();
  const panel = await screen.findByRole('complementary', { name: 'Face recognition' });
  expect(within(panel).getByRole('switch', { name: 'Face recognition' })).toBeDisabled();
  expect(
    within(panel).getByText('Not available yet: there are no models for it to run.'),
  ).toBeInTheDocument();
  expect(within(panel).queryByText('Needs models')).toBeNull();
  expect(within(panel).queryByRole('link', { name: /Download its models/ })).toBeNull();
});

test('a module switched on before it became unavailable draws nothing, and its switch can still be turned off', async () => {
  const storedOn = (module: ModuleInfo) =>
    module.id === 'faces'
      ? { ...module, on: true, onCameras: ['gate'], state: 'unavailable' as const }
      : module;
  renderApp('#/settings/intelligence', storedOn);
  await screen.findByRole('region', { name: 'Detection' });
  expect(screen.queryByRole('region', { name: 'Face recognition' })).toBeNull();
  expect(screen.queryByRole('spinbutton', { name: 'Match threshold' })).toBeNull();
  cleanup();

  renderApp('#/settings/modules/faces', storedOn);
  const panel = await screen.findByRole('complementary', { name: 'Face recognition' });
  expect(await within(panel).findByText('Coming later')).toBeInTheDocument();
  expect(within(panel).getByRole('switch', { name: 'Face recognition' })).toBeEnabled();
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
  expect(await within(table).findAllByText('Needs models')).toHaveLength(1);
  expect(within(table).getAllByText('1 camera')).toHaveLength(1);
  // The module is on now: its data cannot be deleted until it is off again.
  expect(within(panel).getByRole('button', { name: "Delete this module's data" })).toBeDisabled();
});

test('unticking one camera of a module on everywhere keeps it on for the others', async () => {
  const user = userEvent.setup();
  const api = renderApp('#/settings/modules/plates');
  const panel = await screen.findByRole('complementary', { name: 'Licence plates' });
  await user.click(await within(panel).findByRole('checkbox', { name: 'All cameras' }));
  await user.click(await screen.findByRole('button', { name: 'Save' }));
  await waitFor(async () => {
    expect((await api.getSettings()).values).toContainEqual(
      expect.objectContaining({ path: 'analysis.plates', value: true }),
    );
  });

  // The others' value equals the stored global one, but the global one is changing in the same
  // save: each keeps its own value, or the module would go off everywhere.
  await user.click(await within(panel).findByRole('checkbox', { name: 'Gate' }));
  await user.click(await screen.findByRole('button', { name: 'Save' }));
  await waitFor(async () => {
    expect((await api.getSettings()).values).toContainEqual(
      expect.objectContaining({ path: 'analysis.plates', value: false }),
    );
  });
  const devices = await api.listDevices();
  const others = devices.filter((device) => device.id !== 'gate' && device.kind === 'camera');
  expect(others.length).toBeGreaterThan(0);
  for (const device of others) {
    expect((await api.getCameraSettings(device.id)).values).toContainEqual(
      expect.objectContaining({ path: 'analysis.plates', value: true, source: 'camera' }),
    );
  }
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

/**
 * The Modules page on the mock with plates on, the library's models `names` downloaded through its
 * API (the box then says whether plates need models), and the main streams' keyframe gaps `gop`.
 */
async function renderWithModels(
  names: readonly string[] = [],
  gop: Readonly<Record<string, number>> = {},
) {
  const box = createMockControlPlane(Date.now());
  const api = createApiClient({ fetch: box.fetch });
  await api.updateSettings({ values: { 'analysis.plates': true } });
  for (const name of names) await api.downloadModel(name);
  // The mock's downloads move on as the library is read.
  for (let read = 0; read < 50; read++) {
    const library = await api.getModelLibrary();
    const done = library.models.every(
      (model) => !names.includes(model.name) || model.state === 'installed',
    );
    if (done) break;
  }
  const fetch: typeof box.fetch = async (input, init) => {
    const method = init?.method ?? 'GET';
    const target = input.replace(/^api\/v1\//, '');
    const answer = await box.fetch(input, init);
    if (method !== 'GET') return answer;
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
  await renderWithModels();
  let { row, panel } = await platesPlaces();
  expect(await within(row).findByText('Needs models')).toBeInTheDocument();
  expect(await within(panel).findByText('Needs models')).toBeInTheDocument();
  expect(
    within(panel).getByRole('link', { name: 'Download its models on Intelligence' }),
  ).toHaveAttribute('href', '#/settings/intelligence/models');
  // Its switch is not blocked: the models are downloaded while it is on.
  expect(within(panel).getByRole('switch', { name: 'Licence plates' })).toBeEnabled();
  cleanup();

  // One of the two is not enough.
  await renderWithModels(['oim-v9t-384']);
  ({ row, panel } = await platesPlaces());
  expect(await within(row).findByText('Needs models')).toBeInTheDocument();
  cleanup();

  // Both: the reach again, and no badge.
  await renderWithModels(['oim-v9t-384', 'fpo-cct-xs-v2']);
  ({ row, panel } = await platesPlaces());
  expect(await within(row).findByText('All')).toBeInTheDocument();
  expect(within(row).queryByText('Needs models')).toBeNull();
  expect(within(panel).queryByText('Needs models')).toBeNull();
});

test('plates hint at a camera whose keyframes are over 2 s apart, as their reads come a gap late', async () => {
  await renderWithModels(['oim-v9t-384', 'fpo-cct-xs-v2'], { gate: 4 });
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
