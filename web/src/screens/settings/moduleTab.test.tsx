import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import type { Device, ModuleInfo } from '../../api/types';
import { createMockControlPlane } from '../../api/mock';
import { App } from '../../App';
import { LiveSocketContext } from '../../video/context';
import { createMockLiveSocket } from '../../video/mockLive';

// No shipped manifest marks a module coming later now (faces' flag was lifted, 2026-11-28), so the
// test of that state stands in a fixture set: the mechanism stays, and a module can use it again.
const comingLater = vi.hoisted(() => new Set<string>());
vi.mock('../../modules/comingLater', () => ({ COMING_LATER: comingLater }));

/*
 * A module's tab on Settings › Intelligence: its one home. Its switch
 * reads On while the module runs on any camera (it read Off while plates ran on
 * three cameras), its Cameras list picks them, its own settings and what it shares are drawn while
 * it is on, and what it is and its data stay while it is off.
 */

/** What the app asked of the modules' routes since the test began, reads aside: "POST modules/plates/models". */
const asked: string[] = [];

afterEach(() => {
  asked.length = 0;
  comingLater.clear();
  cleanup();
  window.location.hash = '';
});

/** Changes each module of `GET modules` before the app reads it. */
type ModuleChange = (module: ModuleInfo) => ModuleInfo;

/**
 * The app at `hash` on a mock whose stored settings `prepare` set first (global and per camera);
 * `change` edits the modules list as it is read.
 */
async function renderApp(
  hash: string,
  prepare?: (api: ApiClient) => Promise<unknown>,
  change?: ModuleChange,
  cameras: 'listed' | 'pending' | 'failing' = 'listed',
  /** What a delete waits for before the server answers it. */
  beforeDelete: Promise<void> = Promise.resolve(),
): Promise<ApiClient> {
  const box = createMockControlPlane(Date.now());
  const fetch: typeof box.fetch = async (input, init) => {
    const route = input.replace(/^\/?api\/v1\//, '');
    if ((init?.method ?? 'GET') !== 'GET' && route.startsWith('modules/')) {
      asked.push(`${init?.method ?? ''} ${route}`);
      if (init?.method === 'DELETE') await beforeDelete;
    }
    if ((init?.method ?? 'GET') === 'GET' && /^(api\/v1\/)?devices(\?|$)/.test(input)) {
      if (cameras === 'pending') return new Promise<Response>(() => undefined);
      if (cameras === 'failing') {
        return Response.json(
          { type: 'about:blank', title: 'The server is busy', status: 503 },
          { status: 503 },
        );
      }
    }
    const response = await box.fetch(input, init);
    if (!change || (init?.method ?? 'GET') !== 'GET' || !/\/modules$/.test(input)) return response;
    const modules = (await response.json()) as ModuleInfo[];
    return Response.json(modules.map(change));
  };
  const api = createApiClient({ fetch });
  await prepare?.(api);
  asked.length = 0;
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

const platesOn = (api: ApiClient) => api.updateSettings({ values: { 'analysis.plates': true } });

/** Plates on for Gate and Yard only: off globally, on in each camera's own layer. */
async function platesOnSome(api: ApiClient) {
  await api.updateCameraSettings('gate', { values: { 'analysis.plates': true } });
  await api.updateCameraSettings('yard', { values: { 'analysis.plates': true } });
}

/** The module's tab panel. */
const tab = (name: string) => screen.findByRole('tabpanel', { name });

/** The module switch once it can be used: it waits for every camera's layer. */
async function platesSwitch(panel: HTMLElement) {
  return waitFor(() => {
    const toggle = within(panel).getByRole('switch', { name: 'Licence plates' });
    expect(toggle).toBeEnabled();
    return toggle;
  });
}

async function save(user: ReturnType<typeof userEvent.setup>) {
  await user.click(await screen.findByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(screen.queryByText(/unsaved change/)).toBeNull();
  });
}

const valueOf = (settings: Awaited<ReturnType<ApiClient['getSettings']>>, path: string) =>
  settings.values.find((value) => value.path === path);

test('draws switch, cameras, settings, about, permissions, data in order', async () => {
  await renderApp('#/settings/intelligence/plates', platesOn);
  const panel = await tab('Licence plates');
  await platesSwitch(panel);
  await waitFor(() => {
    const settings = within(panel).getByRole('region', { name: 'Settings' });
    expect(within(settings).getByText('Minimum confidence')).toBeInTheDocument();
    expect(within(settings).getByText('Plate formats')).toBeInTheDocument();
    // No subheading repeats the module's name inside its own card.
    expect(within(settings).queryByText('Licence plates')).toBeNull();
  });
  // The module's own panel (plates: its learned on-screen text places) comes after its settings.
  await within(panel).findByRole('region', { name: 'On-screen text' });
  const order = within(panel)
    .getAllByRole('region')
    .map((region) => region.getAttribute('aria-labelledby'))
    .map((id) => (id ? document.getElementById(id)?.textContent : null))
    .filter((title): title is string => typeof title === 'string');
  expect(order).toEqual([
    'Cameras',
    'Settings',
    'On-screen text',
    'Shared',
    'About',
    'Resources',
    'Permissions',
    'Data',
  ]);
  // The switch's card comes first, before Cameras.
  const toggle = within(panel).getByRole('switch', { name: 'Licence plates' });
  const cameras = within(panel).getByRole('region', { name: 'Cameras' });
  expect(toggle.compareDocumentPosition(cameras) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  // No arrow after a link's words (DS README rule 25).
  for (const link of within(panel).getAllByRole('link')) {
    expect(link.textContent).not.toMatch(/[›>]\s*$/);
  }
});

test('off module keeps its home', async () => {
  const user = userEvent.setup();
  await renderApp('#/settings/intelligence/plates', platesOn);
  const panel = await tab('Licence plates');
  await within(panel).findByRole('region', { name: 'Settings' });
  await user.click(await platesSwitch(panel));
  await save(user);
  await waitFor(() => {
    expect(within(panel).queryByRole('region', { name: 'Settings' })).toBeNull();
  });
  expect(within(panel).queryByRole('region', { name: 'Shared' })).toBeNull();
  expect(window.location.hash).toBe('#/settings/intelligence/plates');
  expect(within(panel).getByRole('switch', { name: 'Licence plates' })).not.toBeChecked();
  expect(within(panel).getByRole('region', { name: 'About' })).toBeInTheDocument();
  expect(within(panel).getByRole('button', { name: "Delete this module's data" })).toBeEnabled();
});

test('shared names the other tier2 modules', async () => {
  const smartOn: ModuleChange = (module) =>
    module.id === 'smart_search' || module.id === 'faces'
      ? { ...module, on: true, onCameras: ['gate'], state: 'on' }
      : module;
  await renderApp('#/settings/intelligence/plates', platesOn, smartOn);
  const panel = await tab('Licence plates');
  await waitFor(() => {
    const shared = within(panel).getByRole('region', { name: 'Shared' });
    expect(
      within(shared).getByText(
        'Its work on recorded footage runs in the background with Face recognition and Smart search, after live work.',
      ),
    ).toBeInTheDocument();
    expect(within(shared).getByRole('link', { name: 'Background analysis' })).toHaveAttribute(
      'href',
      '#/settings/intelligence/budget',
    );
    expect(within(shared).getByRole('link', { name: 'Models' })).toHaveAttribute(
      'href',
      '#/settings/intelligence/models',
    );
  });
  cleanup();

  // Faces reads recorded footage too: it names the others, and its models.
  await renderApp('#/settings/intelligence/faces', platesOn, smartOn);
  const faces = await tab('Face recognition');
  await waitFor(() => {
    const facesShared = within(faces).getByRole('region', { name: 'Shared' });
    expect(
      within(facesShared).getByText(/^Its work on recorded footage runs in the background with /),
    ).toBeInTheDocument();
    expect(within(facesShared).getByText('Its models are on the Models tab.')).toBeInTheDocument();
  });
});

test('the switch reads On while the module runs on some cameras, and names them', async () => {
  await renderApp('#/settings/intelligence/plates', platesOnSome);
  const panel = await tab('Licence plates');
  expect(await platesSwitch(panel)).toBeChecked();
  expect(await within(panel).findByText('On for Gate, Yard')).toBeInTheDocument();
});

test('a module on for every camera names none', async () => {
  await renderApp('#/settings/intelligence/plates', platesOn);
  const panel = await tab('Licence plates');
  expect(await platesSwitch(panel)).toBeChecked();
  expect(within(panel).queryByText(/^On for /)).toBeNull();
});

test('switching it Off turns it off on every camera', async () => {
  const user = userEvent.setup();
  const api = await renderApp('#/settings/intelligence/plates', platesOnSome);
  const panel = await tab('Licence plates');
  await user.click(await platesSwitch(panel));
  expect(within(panel).getByRole('switch', { name: 'Licence plates' })).not.toBeChecked();
  expect(within(panel).queryByText(/^On for /)).toBeNull();
  await save(user);
  expect(valueOf(await api.getSettings(), 'analysis.plates')?.value).toBe(false);
  await waitFor(async () => {
    for (const camera of ['gate', 'yard']) {
      const own = valueOf(await api.getCameraSettings(camera), 'analysis.plates');
      expect(own?.source === 'camera' && own.value === true).toBe(false);
    }
  });
});

test('switching it On with no camera ticked turns it on for all cameras', async () => {
  const user = userEvent.setup();
  const api = await renderApp('#/settings/intelligence/plates');
  const panel = await tab('Licence plates');
  const toggle = await platesSwitch(panel);
  expect(toggle).not.toBeChecked();
  await user.click(toggle);
  expect(within(panel).getByRole('checkbox', { name: 'All cameras' })).toBeChecked();
  await save(user);
  expect(valueOf(await api.getSettings(), 'analysis.plates')?.value).toBe(true);
  expect(valueOf(await api.getCameraSettings('gate'), 'analysis.plates')?.source).not.toBe(
    'camera',
  );
});

test('ticking some cameras turns the switch on and names them, saved with the Save bar', async () => {
  const user = userEvent.setup();
  const api = await renderApp('#/settings/intelligence/plates');
  const panel = await tab('Licence plates');
  await platesSwitch(panel);
  await user.click(await within(panel).findByRole('checkbox', { name: 'Gate' }));
  expect(within(panel).getByRole('switch', { name: 'Licence plates' })).toBeChecked();
  expect(within(panel).getByText('On for Gate')).toBeInTheDocument();
  await save(user);
  expect((await api.getCameraSettings('gate')).values).toContainEqual(
    expect.objectContaining({ path: 'analysis.plates', value: true, source: 'camera' }),
  );
  expect(valueOf(await api.getSettings(), 'analysis.plates')?.value).toBe(false);
  // The module is on now: its data cannot be deleted until it is off again.
  expect(within(panel).getByRole('button', { name: "Delete this module's data" })).toBeDisabled();
});

test('unticking one camera of a module on everywhere keeps it on for the others', async () => {
  const user = userEvent.setup();
  const api = await renderApp('#/settings/intelligence/plates', platesOn);
  const panel = await tab('Licence plates');
  await platesSwitch(panel);
  // The others' value equals the stored global one, but the global one is changing in the same
  // save: each keeps its own value, or the module would go off everywhere.
  await user.click(await within(panel).findByRole('checkbox', { name: 'Gate' }));
  await save(user);
  expect(valueOf(await api.getSettings(), 'analysis.plates')?.value).toBe(false);
  const devices = await api.listDevices();
  const others = devices.filter((device) => device.id !== 'gate' && device.kind === 'camera');
  expect(others.length).toBeGreaterThan(0);
  await waitFor(async () => {
    for (const device of others) {
      expect((await api.getCameraSettings(device.id)).values).toContainEqual(
        expect.objectContaining({ path: 'analysis.plates', value: true, source: 'camera' }),
      );
    }
  });
});

test("a camera's panel has a module's block only where the module runs", async () => {
  await renderApp('#/settings/cameras/gate/settings', platesOnSome);
  const gate = await screen.findByRole('region', { name: 'Detection' });
  expect(await within(gate).findByRole('switch', { name: 'Licence plates' })).toBeInTheDocument();
  cleanup();

  await renderApp('#/settings/cameras/hall/settings', platesOnSome);
  const hall = await screen.findByRole('region', { name: 'Detection' });
  await within(hall).findAllByRole('switch');
  expect(within(hall).queryByRole('switch', { name: 'Licence plates' })).toBeNull();
  expect(within(hall).queryByText('Licence plates')).toBeNull();
});

test('a module the catalogue has no models for is coming later: its switch cannot be turned on', async () => {
  // Seen on a real server: faces said "Needs models" with a download link to a library
  // that has no face models. It says it is not available yet, even with its switch stored on.
  const noModels: ModuleChange = (module) =>
    module.id === 'plates' ? { ...module, on: false, onCameras: [], state: 'unavailable' } : module;
  await renderApp('#/settings/intelligence/plates', undefined, noModels);
  const panel = await tab('Licence plates');
  expect(await within(panel).findByRole('switch', { name: 'Licence plates' })).toBeDisabled();
  expect(
    within(panel).getByText('Not available yet: there are no models for it to run.'),
  ).toBeInTheDocument();
  expect(within(panel).queryByText('Needs models')).toBeNull();
  expect(within(panel).queryByRole('link', { name: /Download its models/ })).toBeNull();
});

test('Smart search on without its text model says so at its switch and links to that family, downloading nothing', async () => {
  // A fresh install: its image model there, its text model not; the server names the one missing.
  const textMissing: ModuleChange = (module) =>
    module.id === 'smart_search'
      ? {
          ...module,
          on: true,
          onCameras: ['gate'],
          state: 'needs_models',
          missingModels: [{ task: 'text_embed', family: 'embed-text' }],
        }
      : module;
  await renderApp('#/settings/intelligence/smart_search', undefined, textMissing);
  const panel = await tab('Smart search');
  expect(await within(panel).findByText('Smart search needs its text model.')).toBeInTheDocument();
  expect(within(panel).getByText('Needs models')).toBeInTheDocument();
  expect(within(panel).getByRole('link', { name: 'See it in the model library' })).toHaveAttribute(
    'href',
    '#/settings/intelligence/models/embed-text',
  );
  expect(asked).toEqual([]);
});

test('a module its manifest marks coming later says Coming later, never no models, with its switch disabled', async () => {
  // A module whose manifest says comingLater is read unavailable by the server even
  // with every model present (a fixture marks faces here). No model is missing, so none is named.
  comingLater.add('faces');
  await renderApp('#/settings/intelligence/faces');
  const panel = await tab('Face recognition');
  expect(await within(panel).findByRole('switch', { name: 'Face recognition' })).toBeDisabled();
  expect(within(panel).getByText('Coming later')).toBeInTheDocument();
  expect(within(panel).queryByText(/there are no models/)).toBeNull();
  expect(within(panel).queryByText('Needs models')).toBeNull();
});

test('a module switched on before it became unavailable can still be switched off', async () => {
  const storedOn: ModuleChange = (module) =>
    module.id === 'faces'
      ? { ...module, on: true, onCameras: ['gate'], state: 'unavailable' }
      : module;
  await renderApp('#/settings/intelligence/faces', undefined, storedOn);
  const panel = await tab('Face recognition');
  expect(await within(panel).findByText('Coming later')).toBeInTheDocument();
  await waitFor(() => {
    expect(within(panel).getByRole('switch', { name: 'Face recognition' })).toBeEnabled();
  });
  // Not on in this app's sense: no settings drawn.
  expect(within(panel).queryByRole('spinbutton', { name: 'Match threshold' })).toBeNull();
});

test('its tab says what it is and what it may touch', async () => {
  await renderApp('#/settings/intelligence/plates');
  const panel = await tab('Licence plates');
  // Read afresh in one go: the tab's content is drawn again as the cameras come (each one nests a
  // settings layer around it), so a list held from an earlier read can be one that left the page.
  await waitFor(() => {
    const permissions = within(panel).getByRole('list', { name: 'Permissions' });
    expect(within(permissions).getByText('Read recorded footage')).toBeInTheDocument();
    expect(within(permissions).getByText('Sensitive')).toBeInTheDocument();
    expect(within(panel).getByRole('list', { name: 'About' })).toHaveTextContent('1.0.0');
  });
});

test("deleting a module's data asks first, and goes while the module is off", async () => {
  const user = userEvent.setup();
  await renderApp('#/settings/intelligence/plates');
  const panel = await tab('Licence plates');
  await user.click(await within(panel).findByRole('button', { name: "Delete this module's data" }));
  const dialog = await screen.findByRole('dialog', { name: "Delete this module's data" });
  expect(within(dialog).getByRole('button', { name: 'Cancel' })).toHaveFocus();
  await user.click(within(dialog).getByRole('button', { name: 'Delete' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog', { name: "Delete this module's data" })).toBeNull();
  });
});

test("deleting a module's data waits for the server with the question open", async () => {
  const user = userEvent.setup();
  let answer = () => {};
  const held = new Promise<void>((resolve) => {
    answer = resolve;
  });
  await renderApp('#/settings/intelligence/plates', undefined, undefined, 'listed', held);
  const panel = await tab('Licence plates');
  await user.click(await within(panel).findByRole('button', { name: "Delete this module's data" }));
  const dialog = await screen.findByRole('dialog', { name: "Delete this module's data" });
  await user.click(within(dialog).getByRole('button', { name: 'Delete' }));

  expect(dialog).toBeInTheDocument();
  expect(within(dialog).getByRole('button', { name: 'Delete' })).toHaveAttribute(
    'aria-busy',
    'true',
  );
  answer();
  await waitFor(() => {
    expect(dialog).not.toBeInTheDocument();
  });
});

test('a module no worker can run says what it lacks, and is switched off but not on', async () => {
  const noWorker = (on: boolean) => (module: ModuleInfo) =>
    module.id === 'plates'
      ? { ...module, on, state: 'no_worker' as const, worker: null, unmet: ['nvidia'] }
      : module;
  await renderApp('#/settings/intelligence/plates', undefined, noWorker(false));
  let panel = await tab('Licence plates');
  expect(
    await within(panel).findByText('Needs an NVIDIA GPU, which no worker has'),
  ).toBeInTheDocument();
  expect(within(panel).getByRole('list', { name: 'About' })).toHaveTextContent(
    'No worker can run this',
  );
  expect(within(panel).getByRole('switch', { name: 'Licence plates' })).toBeDisabled();
  cleanup();

  await renderApp('#/settings/intelligence/plates', platesOn, noWorker(true));
  panel = await tab('Licence plates');
  await waitFor(() => {
    expect(within(panel).getByRole('switch', { name: 'Licence plates' })).toBeEnabled();
  });
});

test("a module's tab says what it declares it costs, estimated until measured", async () => {
  await renderApp('#/settings/intelligence/plates', undefined, (module) =>
    module.id === 'plates'
      ? { ...module, budget: { memoryMiB: 300, cpuShare: 0.25, gpuSecondsPerHour: 120 } }
      : module,
  );
  const panel = await tab('Licence plates');
  await waitFor(() => {
    const resources = within(panel).getByRole('list', { name: 'Resources' });
    expect(resources).toHaveTextContent('300 MiB, estimated');
    expect(resources).toHaveTextContent('25% of the CPU, estimated');
    expect(resources).toHaveTextContent('2 min an hour, estimated');
    expect(resources).toHaveTextContent('Not reported by this system');
  });
});

/**
 * Plates on, with the library's models `names` downloaded (the server then says whether plates
 * need models), and the main streams' keyframe gaps `gop`.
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
    const answer = await box.fetch(input, init);
    if ((init?.method ?? 'GET') !== 'GET' || input.replace(/^api\/v1\//, '') !== 'devices') {
      return answer;
    }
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
  };
  window.location.hash = '#/settings/intelligence/plates';
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={createMockLiveSocket}>
        <App />
      </LiveSocketContext>
    </ApiContext>,
  );
  return tab('Licence plates');
}

test('plates show needs models until both are present', async () => {
  // Neither plate model: "Needs models" beside the switch, with the way to them.
  let panel = await renderWithModels();
  expect(await within(panel).findByText('Needs models')).toBeInTheDocument();
  // What is missing in words, and the way to the first one's family in the model library.
  expect(within(panel).getByText(/It needs 2 models that are not installed\./)).toBeInTheDocument();
  expect(
    within(panel).getByRole('link', { name: 'See them in the model library' }),
  ).toHaveAttribute('href', '#/settings/intelligence/models/plate-yolo-e2e');
  // Its switch is not blocked: the models are downloaded while it is on.
  await platesSwitch(panel);
  cleanup();

  // Both: no badge.
  panel = await renderWithModels(['oim-v9t-384', 'fpo-cct-xs-v2']);
  await platesSwitch(panel);
  expect(within(panel).queryByText('Needs models')).toBeNull();
});

test('plates hint at a camera whose keyframes are over 2 s apart, as their reads come a gap late', async () => {
  const panel = await renderWithModels(['oim-v9t-384', 'fpo-cct-xs-v2'], { gate: 4 });
  expect(
    await within(panel).findByText(
      'Keyframes are far apart on Gate (4 s), so plates are read late. For plates, set keyframes to 1–2 s and turn off the smart codec.',
    ),
  ).toBeInTheDocument();
});

test('while the cameras are read, the switch reads the saved reach and waits', async () => {
  await renderApp('#/settings/intelligence/plates', platesOnSome, undefined, 'pending');
  const panel = await tab('Licence plates');
  await waitFor(() => {
    const toggle = within(panel).getByRole('switch', { name: 'Licence plates' });
    expect(toggle).toBeChecked();
    expect(toggle).toBeDisabled();
  });
  expect(within(panel).queryByRole('region', { name: 'Cameras' })).toBeNull();
  // On its own tab it does not link to itself.
  expect(within(panel).queryByRole('link', { name: 'Choose its cameras on its tab' })).toBeNull();
});

test('when the cameras cannot be read, the switch still reads the saved reach and Cameras says why', async () => {
  await renderApp('#/settings/intelligence/plates', platesOnSome, undefined, 'failing');
  const panel = await tab('Licence plates');
  await waitFor(() => {
    const toggle = within(panel).getByRole('switch', { name: 'Licence plates' });
    expect(toggle).toBeChecked();
    expect(toggle).toBeDisabled();
    const cameras = within(panel).getByRole('region', { name: 'Cameras' });
    expect(within(cameras).getByText(/^The cameras cannot be read: /)).toBeInTheDocument();
    expect(within(cameras).queryByRole('checkbox')).toBeNull();
  });
});

// ---------- A module's models, downloaded with its switch ----------

// The size it was shown goes with the ask: 7,771,218 and 3,344,292 bytes.
const DOWNLOAD = 'POST modules/plates/models?size=11115510';

/** The line under the switch, not the hidden region that reads it out. */
const LINE = { selector: '[data-setting-note] span' };

test('switching a module on says how much it downloads before Save, and Save starts it', async () => {
  const user = userEvent.setup();
  await renderApp('#/settings/intelligence/plates');
  const panel = await tab('Licence plates');
  const toggle = await platesSwitch(panel);
  // Off and untouched: nothing is about to come.
  expect(within(panel).queryByText(/Saving downloads/)).toBeNull();

  await user.click(toggle);
  expect(
    await within(panel).findByText('Saving downloads its models, 11.1 MB.', LINE),
  ).toBeInTheDocument();
  expect(asked).toEqual([]);

  await save(user);
  // It runs: the figure on its button, Stop beside it, and no warning to act on.
  expect(await within(panel).findByRole('button', { name: /^Downloading, \d+%$/ })).toBeDisabled();
  expect(within(panel).getByRole('button', { name: 'Stop' })).toBeEnabled();
  expect(within(panel).getByText('Downloading')).toBeInTheDocument();
  expect(within(panel).queryByText('Needs models')).toBeNull();
  expect(asked.filter((one) => one === DOWNLOAD)).toHaveLength(1);

  // The page follows it to the end by itself.
  await waitFor(
    () => {
      expect(within(panel).queryByText('Downloading')).toBeNull();
    },
    { timeout: 8000 },
  );
  expect(within(panel).queryByText('Needs models')).toBeNull();
  expect(within(panel).getByRole('switch', { name: 'Licence plates' })).toBeChecked();
}, 20_000);

test('a module switched on for one camera only starts its download too', async () => {
  const user = userEvent.setup();
  await renderApp('#/settings/intelligence/plates');
  const panel = await tab('Licence plates');
  await platesSwitch(panel);
  await user.click(await within(panel).findByRole('checkbox', { name: 'Gate' }));
  expect(
    await within(panel).findByText('Saving downloads its models, 11.1 MB.', LINE),
  ).toBeInTheDocument();
  await save(user);
  expect(await within(panel).findByRole('button', { name: 'Stop' })).toBeInTheDocument();
  expect(asked.filter((one) => one === DOWNLOAD)).toHaveLength(1);
});

test('a switch put back, and a module switched on elsewhere, download nothing', async () => {
  const user = userEvent.setup();
  const api = await renderApp('#/settings/intelligence/plates');
  const panel = await tab('Licence plates');
  await user.click(await platesSwitch(panel));
  await within(panel).findByText(/Saving downloads/, LINE);
  await user.click(within(panel).getByRole('switch', { name: 'Licence plates' }));
  await waitFor(() => {
    expect(within(panel).queryByText(/Saving downloads/)).toBeNull();
  });

  // On by another admin, or an API client: this page never showed that save its size.
  await platesOn(api);
  asked.length = 0;
  window.dispatchEvent(new Event('bullseye:modules-changed'));
  expect(await within(panel).findByText('Needs models')).toBeInTheDocument();
  expect(asked).toEqual([]);
});

test('a module on without its models downloads them from its button, and Stop ends it', async () => {
  const user = userEvent.setup();
  await renderApp('#/settings/intelligence/plates', platesOn);
  const panel = await tab('Licence plates');
  await user.click(await within(panel).findByRole('button', { name: 'Download 11.1 MB' }));
  await user.click(await within(panel).findByRole('button', { name: 'Stop' }));

  // Stopped by hand is no failure: it is offered again, with nothing said of the last one.
  expect(await within(panel).findByRole('button', { name: /^Download / })).toBeEnabled();
  expect(within(panel).getByText('Needs models')).toBeInTheDocument();
  expect(within(panel).queryByText(/last download/)).toBeNull();
  expect(asked).toEqual([DOWNLOAD, 'DELETE modules/plates/models']);
});

test('a download that failed says why beside the button that tries again', async () => {
  const failed =
    (reason: string): ModuleChange =>
    (module) =>
      module.id === 'plates'
        ? {
            ...module,
            modelDownload: { size: 11_115_510, done: 0, models: 2, running: false, failed: reason },
          }
        : module;
  await renderApp('#/settings/intelligence/plates', platesOn, failed('NoSpace'));
  let panel = await tab('Licence plates');
  expect(
    await within(panel).findByText(
      /The last download failed\. The server's disk has no room for it\./,
      LINE,
    ),
  ).toBeInTheDocument();
  expect(within(panel).getByRole('button', { name: 'Download 11.1 MB' })).toBeEnabled();
  cleanup();

  // No answer: most often a server with no way out to the internet, and never about "the link".
  await renderApp('#/settings/intelligence/plates', platesOn, failed('NoAnswer'));
  panel = await tab('Licence plates');
  expect(
    await within(panel).findByText(/Check that the server can reach the internet/, LINE),
  ).toBeInTheDocument();
});

test('the size is read out before the save, and the edit keeps it on another tab', async () => {
  const user = userEvent.setup();
  await renderApp('#/settings/intelligence/plates');
  const panel = await tab('Licence plates');
  await user.click(await platesSwitch(panel));
  await waitFor(() => {
    expect(
      within(panel)
        .getAllByRole('status')
        .map((region) => region.textContent),
    ).toContain('Saving downloads its models, 11.1 MB.');
  });

  // The Save bar is the page's: what the card said holds wherever it is pressed.
  await user.click(screen.getByRole('tab', { name: 'Smart search' }));
  await tab('Smart search');
  await save(user);
  await waitFor(() => {
    expect(asked).toEqual([DOWNLOAD]);
  });
});

test('a module switched off while its models come says it is off, not that it will start', async () => {
  const comes: ModuleChange = (module) =>
    module.id === 'plates'
      ? {
          ...module,
          modelDownload: { size: 11_115_510, done: 9, models: 2, running: true, failed: null },
        }
      : module;
  await renderApp('#/settings/intelligence/plates', undefined, comes);
  const panel = await tab('Licence plates');
  expect(
    await within(panel).findByText(
      'Its models are still downloading, 11.1 MB. The module is off.',
      LINE,
    ),
  ).toBeInTheDocument();
  expect(within(panel).getByRole('button', { name: 'Stop' })).toBeEnabled();
});

test("one module's late refusal is not said on another module's tab, whose question is its own", async () => {
  const user = userEvent.setup();
  let refuse: () => void = () => undefined;
  const api = await renderApp('#/settings/intelligence/plates');
  const deletion = vi.spyOn(api, 'deleteModuleData').mockImplementationOnce(
    () =>
      new Promise<never>((_resolve, reject) => {
        refuse = () => {
          reject(new ApiError({ type: 'about:blank', title: 'The server is busy', status: 503 }));
        };
      }),
  );
  const name = "Delete this module's data";
  await user.click(await within(await tab('Licence plates')).findByRole('button', { name }));
  const question = await screen.findByRole('dialog', { name });
  await user.click(within(question).getByRole('button', { name: 'Delete' }));
  // Back, or a link, leads to another module while the first one's question is open.
  act(() => {
    window.location.hash = '#/settings/intelligence/faces';
    window.dispatchEvent(new HashChangeEvent('hashchange'));
  });
  const faces = await tab('Face recognition');
  const own = await within(faces).findByRole('button', { name });
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  await user.click(own);
  const other = await screen.findByRole('dialog', { name });
  expect(within(other).getByRole('button', { name: 'Delete' })).not.toHaveAttribute('aria-busy');
  refuse();
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(other).toBeInTheDocument();
  await user.click(within(other).getByRole('button', { name: 'Cancel' }));
  expect(within(faces).queryByText('The server is busy')).not.toBeInTheDocument();
  expect(deletion).toHaveBeenCalledTimes(1);

  // It waits on the tab it is about.
  act(() => {
    window.location.hash = '#/settings/intelligence/plates';
    window.dispatchEvent(new HashChangeEvent('hashchange'));
  });
  expect(
    await within(await tab('Licence plates')).findByText('The server is busy'),
  ).toBeInTheDocument();
});
