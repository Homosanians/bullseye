import { act as reactAct, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane, type MockControlPlane } from '../../api/mock';
import {
  PROBLEM_MODEL_LIBRARY,
  PROBLEM_SETTINGS_CHANGED,
  type IntelligenceStatus,
  type Me,
  type ModelCard,
} from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { stubViewportWidth } from '../../test/viewport';
import { Settings } from '../Settings';
import { english } from '../../i18n/generated/english';
import { cameraEventsWake, wakeOf } from './Intelligence';
import { cssClass } from '../../test/cssClass';
import badgeStyles from '../../components/Badge.module.css';
import libraryStyles from './modelLibrary.module.css';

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

const route = (input: string) => input.replace(/^api\/v1\//, '');

/** The page on the mock, with the AI host's status changed by `change`; every write is kept. */
function renderPage(
  change?: (status: IntelligenceStatus) => IntelligenceStatus,
  me?: Me,
  /** An answer of its own for a write (`PATCH devices/gate/settings`), instead of the mock's. */
  answerWrite?: (target: string, init?: RequestInit) => Response | Promise<Response> | undefined,
  box: MockControlPlane = createMockControlPlane(Date.now()),
  /** An answer of its own for a read (`GET intelligence/models`), instead of the mock's. */
  answerRead?: (target: string) => Response | undefined,
) {
  const writes: string[] = [];
  const fetch: Fetch = async (input, init) => {
    const method = init?.method ?? 'GET';
    if (method === 'GET') {
      const own = answerRead?.(route(input));
      if (own) return own;
    }
    if (method !== 'GET') {
      writes.push(`${method} ${route(input)} ${typeof init?.body === 'string' ? init.body : ''}`);
      const own = await answerWrite?.(`${method} ${route(input)}`, init);
      if (own) return own;
    }
    const answer = await box.fetch(input, init);
    if (!change || method !== 'GET' || route(input) !== 'intelligence' || !answer.ok) {
      return answer;
    }
    const status = (await answer.json()) as IntelligenceStatus;
    return new Response(JSON.stringify(change(status)), {
      headers: { 'Content-Type': 'application/json' },
    });
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin {...(me ? { me } : {})}>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
  return { writes };
}

const page = () => screen.findByRole('region', { name: 'Detection status' });
const camerasTable = () => screen.findByRole('table', { name: 'Cameras' });

/** The table row of a camera, once its own settings have come. */
async function rowOf(name: string) {
  const table = await camerasTable();
  const cell = await within(table).findByRole('cell', { name });
  const row = cell.closest('tr');
  if (!row) throw new Error(`no row for ${name}`);
  await within(row).findByRole('switch', { name: `Detection on ${name}` });
  return row;
}

const lastWrite = (writes: string[], target: string) =>
  [...writes].reverse().find((write) => write.startsWith(target));

/** The Gate camera panel's Settings tab, and its Detection group. */
async function cameraDetection(user: ReturnType<typeof userEvent.setup>) {
  window.location.hash = '#/settings/cameras/gate';
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const group = await within(panel).findByRole('region', { name: 'Detection' });
  await within(group).findByRole('radiogroup', { name: 'Woken by' });
  return { panel, group };
}

beforeEach(() => {
  window.location.hash = '#/settings/intelligence';
});

test('the page says when detection is not running and why', async () => {
  renderPage((status) => ({
    ...status,
    running: false,
    device: null,
    model: null,
    modelVersion: null,
    modelLoaded: false,
    cameras: status.cameras.map((camera) => ({ ...camera, enabled: false })),
  }));
  const status = await page();
  expect(
    await within(status).findByText('Not running: no camera has detection on'),
  ).toBeInTheDocument();
  expect(within(status).queryByText(/Detection runs on/)).not.toBeInTheDocument();
});

test('the page says where detection runs, the model and whether it is loaded', async () => {
  renderPage((status) => ({ ...status, modelLoaded: false }));
  const status = await page();
  expect(await within(status).findByText('Intel GPU (OpenVINO)')).toBeInTheDocument();
  // The model loaded is the one in use in the library, with the same catalogue entry's facts.
  expect(within(status).getByText(/yolo26n, version 2026-11-02-88690e11/)).toBeInTheDocument();
  expect(within(status).getByText(/Ultralytics licence/)).toBeInTheDocument();
  expect(within(status).getByText('Trained on')).toBeInTheDocument();
  expect(within(status).getByText('COCO train2017 (80 classes)')).toBeInTheDocument();
  expect(within(status).getByText('Model unloaded (loads on the next motion)')).toBeInTheDocument();
});

test("the loaded model's licence and training data say so when the registry has none", async () => {
  renderPage((status) => ({
    ...status,
    models: status.models.map((model) =>
      model.name === status.model ? { ...model, licence: '', trainingData: '' } : model,
    ),
  }));
  const status = await page();
  await within(status).findByText('Trained on');
  expect(within(status).getAllByText('Not recorded')).toHaveLength(2);
});

/** The Save that is on: with a camera's panel open, the page's own Save is there too, off. */
const saveBar = () =>
  waitFor(() => {
    const on = screen
      .getAllByRole<HTMLButtonElement>('button', { name: 'Save' })
      .filter((button) => !button.disabled);
    expect(on).toHaveLength(1);
    return on[0] as HTMLButtonElement;
  });

const patches = (writes: string[], target: string) =>
  writes.filter((write) => write.startsWith(target));

test('a table change marks the form dirty and writes nothing until save', async () => {
  const user = userEvent.setup();
  const { writes } = renderPage();
  const row = await rowOf('Gate');
  await user.click(within(row).getByRole('switch', { name: 'Detection on Gate' }));
  expect(await screen.findByText('1 unsaved change')).toBeInTheDocument();
  await new Promise((resolve) => setTimeout(resolve, 700));
  expect(writes.filter((write) => write.startsWith('PATCH'))).toEqual([]);
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH devices/gate/settings')).toContain('"detection.enabled":true');
  });
  await waitFor(() => {
    expect(screen.queryByText(/unsaved change/)).toBeNull();
  });
});

test('a camera switch writes the camera override and reset returns to inherited', async () => {
  const user = userEvent.setup();
  const { writes } = renderPage();
  const row = await rowOf('Gate');
  const toggle = within(row).getByRole('switch', { name: 'Detection on Gate' });
  // The mock's global value is off: Gate follows it until it is switched.
  expect(toggle).not.toBeChecked();
  expect(within(row).queryByRole('button', { name: /Use the global value/ })).toBeNull();
  await user.click(toggle);
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH devices/gate/settings')).toContain('"detection.enabled":true');
  });
  const reset = await within(row).findByRole('button', {
    name: 'Use the global value for Detection on Gate: off',
  });
  // The reset is staged like any other change: nothing is written until Save.
  await user.click(reset);
  expect(await screen.findByText('1 unsaved change')).toBeInTheDocument();
  expect(patches(writes, 'PATCH devices/gate/settings')).toHaveLength(1);
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH devices/gate/settings')).toContain(
      '"inherit":["detection.enabled"]',
    );
  });
  await waitFor(() => {
    expect(within(row).getByRole('switch', { name: 'Detection on Gate' })).not.toBeChecked();
  });
  expect(within(row).queryByRole('button', { name: /Use the global value/ })).toBeNull();
});

test('the rate cap writes the camera override', async () => {
  const user = userEvent.setup();
  const { writes } = renderPage();
  const row = await rowOf('Yard');
  const rate = within(row).getByRole('spinbutton', { name: 'Frames a second on Yard' });
  await user.clear(rate);
  await user.type(rate, '3');
  expect(patches(writes, 'PATCH devices/yard/settings')).toEqual([]);
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH devices/yard/settings')).toContain('"detection.rate_fps":3');
  });
});

/** The cell around a control: its first child is the mark's slot, then the control. */
function cellParts(control: HTMLElement) {
  const cell = control.closest('[data-setting-path]');
  if (!cell) throw new Error('no setting cell');
  return { cell, mark: cell.firstElementChild };
}

test('a changed cell keeps its control in place: the mark has its slot before and after', async () => {
  const user = userEvent.setup();
  renderPage();
  const row = await rowOf('Yard');
  const rate = () => within(row).getByRole('spinbutton', { name: 'Frames a second on Yard' });
  const toggle = () => within(row).getByRole('switch', { name: 'Detection on Yard' });
  const source = () => within(row).getByRole('button', { name: /^Woken by on Yard:/ });
  // Follows the global value: the slot is there, held empty, in front of every kind of control.
  for (const control of [rate(), toggle(), source()]) {
    const { mark } = cellParts(control);
    expect(mark).toHaveAttribute('data-setting-mark', 'space');
    expect(mark?.nextElementSibling?.contains(control)).toBe(true);
  }
  await user.clear(rate());
  await user.type(rate(), '3');
  await user.click(toggle());
  await user.click(source());
  const box = await screen.findByRole('dialog', { name: 'Woken by on Yard' });
  await user.click(within(box).getByRole('checkbox', { name: 'Camera events' }));
  // Changed: the same slot now shows the mark; nothing is put in front of the control.
  for (const control of [rate(), toggle(), source()]) {
    const { mark } = cellParts(control);
    expect(mark).toHaveAttribute('data-setting-mark', 'shown');
    expect(mark?.nextElementSibling?.contains(control)).toBe(true);
  }
});

test('one save writes every changed camera and the detection card together', async () => {
  const user = userEvent.setup();
  const { writes } = renderPage();
  const gate = await rowOf('Gate');
  const yard = await rowOf('Yard');
  await user.click(within(gate).getByRole('switch', { name: 'Detection on Gate' }));
  const rate = within(yard).getByRole('spinbutton', { name: 'Frames a second on Yard' });
  await user.clear(rate);
  await user.type(rate, '2');
  const card = await screen.findByRole('region', { name: 'Detection' });
  await user.click(within(card).getByRole('checkbox', { name: 'Animal' }));
  expect(await screen.findByText('3 unsaved changes')).toBeInTheDocument();
  expect(writes.filter((write) => write.startsWith('PATCH'))).toEqual([]);
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH devices/gate/settings')).toContain('"detection.enabled":true');
    expect(lastWrite(writes, 'PATCH devices/yard/settings')).toContain('"detection.rate_fps":2');
    expect(lastWrite(writes, 'PATCH settings')).toContain(
      '"detection.labels":["person","vehicle"]',
    );
  });
  expect(writes.filter((write) => write.startsWith('PATCH'))).toHaveLength(3);
});

test('discard drops the table changes and the card changes together', async () => {
  const user = userEvent.setup();
  const { writes } = renderPage();
  const gate = await rowOf('Gate');
  await user.click(within(gate).getByRole('switch', { name: 'Detection on Gate' }));
  const card = await screen.findByRole('region', { name: 'Detection' });
  await user.click(within(card).getByRole('checkbox', { name: 'Animal' }));
  await user.click(await screen.findByRole('button', { name: 'Discard' }));
  await waitFor(() => {
    expect(screen.queryByText(/unsaved change/)).toBeNull();
  });
  expect(within(gate).getByRole('switch', { name: 'Detection on Gate' })).not.toBeChecked();
  expect(writes.filter((write) => write.startsWith('PATCH'))).toEqual([]);
});

test('leaving the page with unsaved table changes asks first', async () => {
  const user = userEvent.setup();
  renderPage();
  const gate = await rowOf('Gate');
  await user.click(within(gate).getByRole('switch', { name: 'Detection on Gate' }));
  await screen.findByText('1 unsaved change');
  const menu = screen.getByRole('navigation', { name: 'Settings' });
  await user.click(within(menu).getByRole('link', { name: 'Time' }));
  const dialog = await screen.findByRole('dialog', { name: 'Discard unsaved changes?' });
  expect(dialog).toHaveTextContent('The unsaved change on the Intelligence page is lost.');
});

const problemAnswer = (status: number, body: Record<string, unknown>) =>
  new Response(JSON.stringify({ status, ...body }), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });

test('a camera whose save fails is named in the bar, and saving again recovers', async () => {
  const user = userEvent.setup();
  let fail = true;
  const { writes } = renderPage(undefined, undefined, (target) =>
    target === 'PATCH devices/gate/settings' && fail
      ? problemAnswer(500, { title: 'The server could not save the settings' })
      : undefined,
  );
  const gate = await rowOf('Gate');
  await user.click(within(gate).getByRole('switch', { name: 'Detection on Gate' }));
  await user.click(await saveBar());
  const alert = await screen.findByText(/^Gate: /);
  expect(alert).toHaveTextContent('Gate: The server could not save the settings');
  expect(screen.getByText('1 unsaved change')).toBeInTheDocument();
  fail = false;
  await user.click(await saveBar());
  await waitFor(() => {
    expect(patches(writes, 'PATCH devices/gate/settings')).toHaveLength(2);
    expect(screen.queryByText(/^Gate: /)).toBeNull();
  });
});

test('a camera whose settings changed meanwhile offers to load them, beside a global save that succeeds', async () => {
  const user = userEvent.setup();
  let conflict = true;
  const { writes } = renderPage(undefined, undefined, (target) =>
    target === 'PATCH devices/yard/settings' && conflict
      ? problemAnswer(409, {
          type: PROBLEM_SETTINGS_CHANGED,
          title: 'The settings were changed by someone else',
        })
      : undefined,
  );
  const yard = await rowOf('Yard');
  await user.click(within(yard).getByRole('switch', { name: 'Detection on Yard' }));
  const card = await screen.findByRole('region', { name: 'Detection' });
  await user.click(within(card).getByRole('checkbox', { name: 'Animal' }));
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH settings')).toContain(
      '"detection.labels":["person","vehicle"]',
    );
  });
  expect(
    await screen.findByText(/The settings of Yard were changed by someone else/),
  ).toBeInTheDocument();
  conflict = false;
  await user.click(screen.getByRole('button', { name: 'Load the current settings of Yard' }));
  await waitFor(() => {
    expect(screen.queryByText(/The settings of Yard were changed/)).toBeNull();
  });
  expect(screen.queryByText(/unsaved change/)).toBeNull();
});

test('a settings search keeps the table changes, and the page shows them again after it', async () => {
  const user = userEvent.setup();
  renderPage();
  const gate = await rowOf('Gate');
  await user.click(within(gate).getByRole('switch', { name: 'Detection on Gate' }));
  await screen.findByText('1 unsaved change');
  const search = screen.getByRole('searchbox', { name: 'Search settings' });
  await user.type(search, 'disk');
  await user.keyboard('{Escape}');
  await waitFor(() => {
    expect(screen.getByRole('switch', { name: 'Detection on Gate' })).toBeChecked();
  });
  expect(screen.getByText('1 unsaved change')).toBeInTheDocument();
});

test('saving only camera changes says the settings were saved', async () => {
  const user = userEvent.setup();
  renderPage();
  const gate = await rowOf('Gate');
  await user.click(within(gate).getByRole('switch', { name: 'Detection on Gate' }));
  await user.click(await saveBar());
  expect(await screen.findByText('Settings saved')).toBeInTheDocument();
});

test("a cell's Woken by is its value in words, and opens Always or When woken by with the sources under it", async () => {
  const user = userEvent.setup();
  const { writes } = renderPage();
  const row = await rowOf('Gate');
  const source = () => within(row).getByRole('button', { name: /^Woken by on Gate:/ });
  // Plain words in the cell, never a select cut short.
  expect(within(row).queryByRole('combobox', { name: /Woken by/ })).toBeNull();
  expect(source()).toHaveTextContent(/^Motion$/);
  expect(source()).toHaveAttribute('aria-haspopup', 'dialog');
  await user.click(source());
  const box = await screen.findByRole('dialog', { name: 'Woken by on Gate' });
  const radio = (name: string) => within(box).getByRole('radio', { name });
  const tick = (name: string) => within(box).getByRole('checkbox', { name });
  expect(radio('When woken by')).toBeChecked();
  // Always is a choice of its own, never a box among the sources.
  expect(within(box).queryByRole('checkbox', { name: 'Always' })).toBeNull();
  // The last one ticked cannot be unticked; the others tick one after another with the box open.
  expect(tick('Motion')).toBeDisabled();
  await user.click(tick('Camera events'));
  await user.click(tick('Sound'));
  expect(source()).toHaveTextContent(/^All sources$/);
  expect(source()).toHaveAttribute('title', 'Motion, camera events, sound');
  expect(source()).toHaveAccessibleName('Woken by on Gate: Motion, camera events, sound');
  // Always: the sources are cleared and disabled until When woken by is chosen again, which brings them back.
  await user.click(radio('Always'));
  expect(source()).toHaveTextContent(/^Always$/);
  for (const name of ['Motion', 'Camera events', 'Sound']) {
    expect(tick(name)).not.toBeChecked();
    expect(tick(name)).toBeDisabled();
  }
  await user.click(radio('When woken by'));
  expect(source()).toHaveTextContent(/^All sources$/);
  expect(source()).toHaveAttribute('title', 'Motion, camera events, sound');
  expect(source()).toHaveAccessibleName('Woken by on Gate: Motion, camera events, sound');
  await user.click(tick('Camera events'));
  expect(source()).toHaveTextContent(/^2 sources$/);
  // Tab past the last box closes the box and gives the focus back to the field.
  tick('Sound').focus();
  await user.tab();
  expect(screen.queryByRole('dialog', { name: 'Woken by on Gate' })).toBeNull();
  expect(source()).toHaveFocus();
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH devices/gate/settings')).toContain(
      '"detection.wake":["motion","sound"]',
    );
  });
});

test('the camera table and the camera panel write the same override', async () => {
  const user = userEvent.setup();
  renderPage();
  const row = await rowOf('Gate');
  await user.click(within(row).getByRole('button', { name: /^Woken by on Gate:/ }));
  const box = await screen.findByRole('dialog', { name: 'Woken by on Gate' });
  await user.click(within(box).getByRole('checkbox', { name: 'Camera events' }));
  await user.click(await saveBar());
  await waitFor(() => {
    expect(screen.queryByText(/unsaved change/)).toBeNull();
  });
  await within(row).findByRole('button', { name: /Use the global value for Woken by on Gate/ });

  window.location.hash = '#/settings/cameras/gate';
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const group = await within(panel).findByRole('region', { name: 'Detection' });
  const woken = within(group).getByRole('group', { name: 'When woken by' });
  expect(within(woken).getByRole('checkbox', { name: 'Camera events' })).toBeChecked();
});

/** The model library's row of one model: the table row whose name cell says it. */
async function modelRow(name: string) {
  const library = await screen.findByRole('region', { name: 'Models' });
  return waitFor(() => {
    const row = within(library)
      .getAllByRole('row')
      .find((each) => within(each).queryByText(name, { exact: true }) !== null);
    if (!row) throw new Error(`no row for ${name}`);
    return row;
  });
}

/** Opens a model's row onto its details: the row under it. */
async function modelDetails(user: ReturnType<typeof userEvent.setup>, name: string) {
  const row = await modelRow(name);
  await user.click(within(row).getByRole('button', { name: `Show details for ${name}` }));
  const details = row.nextElementSibling;
  if (!(details instanceof HTMLElement)) throw new Error(`no details for ${name}`);
  return details;
}

/** A model of the library as the box reports it, for a read the test answers itself. */
const modelOf = (model: Partial<ModelCard> & Pick<ModelCard, 'name'>): ModelCard => ({
  version: '1',
  task: 'detect',
  module: null,
  family: 'yolo',
  size: 10_000_000,
  licence: 'MIT',
  licenceUrl: null,
  trainingData: 'not recorded',
  state: 'installed',
  custom: false,
  downloadable: true,
  offered: true,
  inUse: false,
  done: null,
  inferenceMs: null,
  notTakenByAiHost: false,
  notLoadedByAiHost: false,
  refusedByAiHost: false,
  usage: 'not_used',
  choice: null,
  set: null,
  ...model,
});

/** A read of the library answered with these models. */
const libraryOf =
  (...models: ModelCard[]) =>
  (target: string) =>
    target === 'intelligence/models' ? json(200, { models, customFamilies: [] }) : undefined;

test('the model library is a compact list: a row per model with its name, use, state, size and action, never a card', async () => {
  window.location.hash = '#/settings/intelligence/models';
  renderPage();
  const library = await screen.findByRole('region', { name: 'Models' });
  const builtIn = await modelRow('yolo26n');
  expect(builtIn).toHaveTextContent('In use');
  expect(builtIn).toHaveTextContent('Built in');
  expect(builtIn).toHaveTextContent('9.94 MB');
  // The muted second line: its version and its output format in words.
  expect(builtIn).toHaveTextContent('Version 2026-11-02-88690e11, YOLO, end to end');
  const upload = await modelRow('dfine-n');
  expect(upload).toHaveTextContent('Not installed');
  expect(upload).toHaveTextContent('15.5 MB');
  expect(within(upload).getByRole('button', { name: 'Upload the file to install' })).toBeEnabled();
  // What it does and its licence wait behind its details.
  expect(library).not.toHaveTextContent('Apache-2.0');
  // A list, not a card per model.
  expect(within(library).queryByRole('region', { name: 'yolo26n' })).toBeNull();
  expect(
    within(library).getByRole('table', { name: 'Object detection models' }),
  ).toBeInTheDocument();
  expect(library).not.toHaveTextContent(/refused|\.onnx|models directory|·/i);
  // A module's models show only while the module is on.
  expect(within(library).queryByText('oim-v9t-384')).toBeNull();
});

test('the model library opened at a family lands on the group that lists it', async () => {
  // Where Search and a module's switch send a missing text model: the library, at Smart search's group.
  const box = createMockControlPlane(Date.now());
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'analysis.smart_search': true },
  });
  window.location.hash = '#/settings/intelligence/models/embed-text';
  renderPage(undefined, undefined, undefined, box);
  const library = await screen.findByRole('region', { name: 'Models' });
  await within(library).findByText('siglip2-b16-224-text');
  await waitFor(() => {
    expect(document.activeElement).toHaveTextContent('Smart search');
  });
  expect(document.activeElement?.closest('[data-model-families]')).toHaveAttribute(
    'data-model-families',
    expect.stringContaining('embed-text') as string,
  );
});

test("a model's details say what it does, its licence and its speed, and hold its Remove", async () => {
  window.location.hash = '#/settings/intelligence/models';
  // The tests' class names are not scoped: another sheet's `.chevron` takes the pointer away.
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  renderPage(
    undefined,
    undefined,
    undefined,
    undefined,
    libraryOf(
      modelOf({ name: 'yolo26n', state: 'built_in', inUse: true, inferenceMs: 11.5 }),
      modelOf({ name: 'dfine-n', family: 'detr-post', licence: 'Apache-2.0' }),
    ),
  );
  const used = await modelDetails(user, 'yolo26n');
  expect(used).toHaveTextContent('Finds people, vehicles and animals');
  expect(used).toHaveTextContent('12 ms a frame');
  // The model in use is never removed.
  expect(within(used).queryByRole('button', { name: 'Remove' })).toBeNull();
  const installed = await modelDetails(user, 'dfine-n');
  expect(installed).toHaveTextContent('Apache-2.0');
  expect(within(installed).getByRole('button', { name: 'Remove' })).toBeEnabled();
});

test("a refused removal says who uses the model in the page's words, never the box's", async () => {
  window.location.hash = '#/settings/intelligence/models';
  // The tests' class names are not scoped: another sheet's `.chevron` takes the pointer away.
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  renderPage(
    undefined,
    undefined,
    (target) =>
      target === 'DELETE intelligence/models/dfine-n'
        ? json(409, {
            type: PROBLEM_MODEL_LIBRARY,
            title: 'The model library did not do that',
            status: 409,
            detail: 'Words of Bullseye',
            reason: 'InUse',
            usedBy: 'detection',
          })
        : undefined,
    undefined,
    libraryOf(
      modelOf({ name: 'yolo26n', state: 'built_in', inUse: true }),
      modelOf({ name: 'dfine-n', module: 'detection' }),
    ),
  );
  const details = await modelDetails(user, 'dfine-n');
  await user.click(within(details).getByRole('button', { name: 'Remove' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Remove dfine-n?' })).getByRole('button', {
      name: 'Remove',
    }),
  );
  const said = english.core.modelLibrary.removeInUseBy.replace('{module}', 'Object detection');
  // The refusal, said once in the library's hidden region: the catalog's sentence, its argument as
  // formatted (ICU may isolate it with invisible marks), never the box's detail.
  const page = () => document.body.textContent.replace(/[⁦-⁩]/g, '');
  await waitFor(() => {
    expect(page()).toContain(`Remove was not changed. ${said}`);
  });
  expect(page()).not.toContain('Words of Bullseye');
});

test('a download shows its progress and its Stop in its row', async () => {
  window.location.hash = '#/settings/intelligence/models';
  renderPage(
    undefined,
    undefined,
    undefined,
    undefined,
    libraryOf(
      modelOf({ name: 'yolo26n', state: 'built_in', inUse: true }),
      modelOf({ name: 'yolo11n', state: 'downloading', size: 1000, done: 450 }),
    ),
  );
  const row = await modelRow('yolo11n');
  expect(within(row).getByRole('button', { name: 'Installing, 45%' })).toBeDisabled();
  expect(within(row).getByRole('button', { name: 'Stop' })).toBeEnabled();
});

test('a model the AI host did not keep says so in its row', async () => {
  window.location.hash = '#/settings/intelligence/models';
  renderPage(
    undefined,
    undefined,
    undefined,
    undefined,
    libraryOf(modelOf({ name: 'yolo26n', state: 'built_in', inUse: true, notTakenByAiHost: true })),
  );
  expect(await modelRow('yolo26n')).toHaveTextContent('Not loaded');
});

test('while a chosen model is not loaded, the model that runs offers Use this model to go back', async () => {
  window.location.hash = '#/settings/intelligence/models';
  renderPage(
    undefined,
    undefined,
    undefined,
    undefined,
    libraryOf(
      modelOf({ name: 'yolo26n', state: 'built_in', inUse: true }),
      modelOf({ name: 'yolo26s', notLoadedByAiHost: true, refusedByAiHost: true }),
    ),
  );
  const running = await modelRow('yolo26n');
  expect(running).toHaveTextContent('In use');
  expect(within(running).getByRole('button', { name: /use this model/i })).toBeEnabled();
  expect(
    within(await modelRow('yolo26s')).queryByRole('button', { name: /use this model/i }),
  ).toBeNull();
});

test('a chosen model the AI host does not run says Not loaded, and the one it runs stays In use', async () => {
  window.location.hash = '#/settings/intelligence/models';
  // The tests' class names are not scoped: another sheet's `.chevron` takes the pointer away.
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  renderPage(
    undefined,
    undefined,
    undefined,
    undefined,
    libraryOf(
      modelOf({ name: 'yolo26n', state: 'built_in', inUse: true }),
      modelOf({ name: 'yolo26s', notLoadedByAiHost: true }),
    ),
  );
  const chosen = await modelRow('yolo26s');
  expect(chosen).toHaveTextContent('Not loaded');
  expect(chosen).not.toHaveTextContent('In use');
  // Chosen already: nothing to use again, and the box keeps it, so its Remove is off.
  expect(within(chosen).queryByRole('button', { name: /use this model/i })).toBeNull();
  expect(
    within(await modelDetails(user, 'yolo26s')).getByRole('button', { name: 'Remove' }),
  ).toBeDisabled();
  expect(await modelRow('yolo26n')).toHaveTextContent('In use');
});

test('a download says Installing once: the state in words, the figure on its button', async () => {
  window.location.hash = '#/settings/intelligence/models';
  renderPage(
    undefined,
    undefined,
    undefined,
    undefined,
    libraryOf(
      modelOf({ name: 'yolo26n', state: 'built_in', inUse: true }),
      modelOf({ name: 'yolo11n', state: 'downloading', size: 1000, done: 450 }),
    ),
  );
  const row = await modelRow('yolo11n');
  expect(row.textContent.match(/Installing/g)).toHaveLength(1);
  expect(within(row).getByRole('button', { name: 'Installing, 45%' })).toHaveTextContent(/^45%$/);
});

test('the details give the version whole, never the size the row says', async () => {
  window.location.hash = '#/settings/intelligence/models';
  // The tests' class names are not scoped: another sheet's `.chevron` takes the pointer away.
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  renderPage(
    undefined,
    undefined,
    undefined,
    undefined,
    libraryOf(modelOf({ name: 'yolo26n', state: 'built_in', inUse: true, version: 'v-77' })),
  );
  const details = await modelDetails(user, 'yolo26n');
  expect(within(details).queryByText('Size')).toBeNull();
  // The wide row's muted line may be cut short: the version is read whole here.
  expect(within(details).getByText('Version')).toBeInTheDocument();
  expect(within(details).getByText('v-77')).toBeInTheDocument();
});

test('a narrow box stacks the rows: the name whole, Not tested yet still a warning Badge', async () => {
  window.location.hash = '#/settings/intelligence/models';
  stubViewportWidth(375);
  try {
    renderPage(
      undefined,
      undefined,
      undefined,
      undefined,
      libraryOf(
        modelOf({ name: 'yolo26n', state: 'built_in', inUse: true }),
        modelOf({ name: 'my-yard', state: 'unconfirmed', custom: true }),
      ),
    );
    const row = await modelRow('my-yard');
    expect(within(row).getAllByRole('cell')).toHaveLength(1);
    expect(within(row).getByText('Not tested yet')).toHaveClass(cssClass(badgeStyles, 'warning'));
    expect(within(row).getByText('my-yard')).toHaveClass(cssClass(libraryStyles, 'stackedName'));
  } finally {
    vi.unstubAllGlobals();
  }
});

test('a row drawn again in another form keeps its upload going and its button busy', async () => {
  window.location.hash = '#/settings/intelligence/models';
  // The list's box is measured: a ResizeObserver the test drives, and a width it sets.
  let width = 1200;
  const observers: (() => void)[] = [];
  vi.stubGlobal(
    'ResizeObserver',
    class {
      constructor(callback: () => void) {
        observers.push(callback);
      }
      observe() {}
      disconnect() {}
    },
  );
  const clientWidth = Object.getOwnPropertyDescriptor(HTMLElement.prototype, 'clientWidth');
  Object.defineProperty(HTMLElement.prototype, 'clientWidth', {
    configurable: true,
    get: () => width,
  });
  try {
    let signal: AbortSignal | null = null;
    renderPage(
      undefined,
      undefined,
      (target, init) => {
        if (!target.startsWith('PUT intelligence/models/yolo11n')) return undefined;
        signal = init?.signal ?? null;
        // The upload never ends while the test looks.
        return new Promise<Response>(() => undefined);
      },
      undefined,
      libraryOf(
        modelOf({ name: 'yolo26n', state: 'built_in', inUse: true }),
        modelOf({ name: 'yolo11n', state: 'not_installed', downloadable: false }),
      ),
    );
    const row = await modelRow('yolo11n');
    expect(within(row).getAllByRole('cell').length).toBeGreaterThan(1);
    const input = row.querySelector('input[type="file"]');
    if (!(input instanceof HTMLInputElement)) throw new Error('no file input');
    await userEvent.upload(input, new File([new Uint8Array(10)], 'model.onnx'));
    await waitFor(() => {
      expect(
        within(row).getByRole('button', { name: 'Upload the file to install' }),
      ).toHaveAttribute('aria-busy', 'true');
    });
    // The box narrows: the rows stack.
    width = 500;
    reactAct(() => {
      for (const observe of observers) observe();
    });
    const stacked = await modelRow('yolo11n');
    await waitFor(() => {
      expect(within(stacked).getAllByRole('cell')).toHaveLength(1);
    });
    expect(
      within(stacked).getByRole('button', { name: 'Upload the file to install' }),
    ).toHaveAttribute('aria-busy', 'true');
    expect((signal as AbortSignal | null)?.aborted).toBe(false);
  } finally {
    if (clientWidth) Object.defineProperty(HTMLElement.prototype, 'clientWidth', clientWidth);
    vi.unstubAllGlobals();
  }
});

test('yolo26s, an export with no public copy, is offered as an upload and is chosen once uploaded', async () => {
  window.location.hash = '#/settings/intelligence/models';
  const user = userEvent.setup();
  const { writes } = renderPage();
  const card = await modelRow('yolo26s');
  expect(card).toHaveTextContent('Not installed');
  expect(card).toHaveTextContent('38.3 MB');
  expect(within(card).queryByRole('button', { name: /download/i })).toBeNull();
  const input = card.querySelector('input[type="file"]');
  if (!(input instanceof HTMLInputElement)) throw new Error('no file input');
  await user.upload(input, new File([new Uint8Array(38_291_209)], 'yolo26s.onnx'));

  await user.click(await within(card).findByRole('button', { name: 'Use this model' }));
  const dialog = await screen.findByRole('dialog', { name: 'Switch the model to yolo26s?' });
  await user.click(within(dialog).getByRole('button', { name: 'Switch the model' }));
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH settings')).toContain('"detection.model":"yolo26s"');
  });
});

test('an uploaded model joins the library and is chosen after one confirmation', async () => {
  window.location.hash = '#/settings/intelligence/models';
  const user = userEvent.setup();
  const { writes } = renderPage();
  const card = await modelRow('yolo11n');
  const input = card.querySelector('input[type="file"]');
  if (!(input instanceof HTMLInputElement)) throw new Error('no file input');
  await user.upload(input, new File([new Uint8Array(10_741_396)], 'model.onnx'));
  await within(card).findByRole('button', { name: 'Use this model' });
  expect(card).toHaveTextContent('Installed');
  expect(writes.some((write) => write.startsWith('PUT intelligence/models/yolo11n'))).toBe(true);

  await user.click(within(card).getByRole('button', { name: 'Use this model' }));
  const dialog = await screen.findByRole('dialog', { name: 'Switch the model to yolo11n?' });
  expect(dialog).toHaveTextContent(
    'Live tracks end and the new model loads; objects already stored keep their model.',
  );
  expect(writes.some((write) => write.includes('detection.model'))).toBe(false);
  await user.click(within(dialog).getByRole('button', { name: 'Switch the model' }));
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH settings')).toContain('"detection.model":"yolo11n"');
  });
});

test('a file that is not the model refuses on its button, never in a line of text', async () => {
  window.location.hash = '#/settings/intelligence/models';
  const user = userEvent.setup();
  renderPage();
  const card = await modelRow('yolo11n');
  const input = card.querySelector('input[type="file"]');
  if (!(input instanceof HTMLInputElement)) throw new Error('no file input');
  await user.upload(input, new File([new Uint8Array(10)], 'other.onnx'));
  const button = within(card).getByRole('button', { name: 'Upload the file to install' });
  await waitFor(() => {
    expect(button).toHaveAttribute('title', "This file is not the model's published file.");
  });
  expect(card).toHaveTextContent('Not installed');
});

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

test("the library shows its cards' places while it is first read, and a failed read offers Try again", async () => {
  window.location.hash = '#/settings/intelligence/models';
  const user = userEvent.setup();
  let fail = true;
  renderPage(undefined, undefined, undefined, undefined, (target) =>
    target === 'intelligence/models' && fail
      ? json(500, { type: 'about:blank', title: 'Broken', status: 500 })
      : undefined,
  );
  const library = await screen.findByRole('region', { name: 'Models' });
  const retry = await within(library).findByRole('button', { name: 'Try again' });
  expect(library).toHaveTextContent('The models could not be read.');
  fail = false;
  await user.click(retry);
  await modelRow('yolo26n');
});

test('a user who may not manage the box sees the model in use, read only', async () => {
  window.location.hash = '#/settings/intelligence/models';
  renderPage(undefined, undefined, undefined, undefined, (target) =>
    target === 'intelligence/models'
      ? json(403, { type: 'urn:bullseye:problem:forbidden', title: 'No', status: 403 })
      : undefined,
  );
  const card = await modelRow('yolo26n');
  expect(card).toHaveTextContent('In use');
  expect(within(card).queryByRole('button')).toBeNull();
  const library = await screen.findByRole('region', { name: 'Models' });
  expect(within(library).queryByRole('button', { name: 'Add a custom model' })).toBeNull();
});

test('a model in use that the library does not list still shows as in use, not in the library', async () => {
  window.location.hash = '#/settings/intelligence/models';
  renderPage(undefined, undefined, undefined, undefined, (target) =>
    target === 'intelligence/models' ? json(200, { models: [], customFamilies: [] }) : undefined,
  );
  const card = await modelRow('yolo26n');
  expect(card).toHaveTextContent('In use');
  expect(card).toHaveTextContent('Not in the library');
});

test('a switch the box refuses keeps the dialog, its reason on the button', async () => {
  window.location.hash = '#/settings/intelligence/models';
  const user = userEvent.setup();
  renderPage(undefined, undefined, (target) =>
    target.startsWith('PATCH settings')
      ? json(422, {
          type: 'urn:bullseye:problem:validation',
          title: 'No',
          status: 422,
          errors: [{ path: 'detection.model', message: 'This model is not installed.' }],
        })
      : undefined,
  );
  const card = await modelRow('yolo11n');
  const input = card.querySelector('input[type="file"]');
  if (!(input instanceof HTMLInputElement)) throw new Error('no file input');
  await user.upload(input, new File([new Uint8Array(10_741_396)], 'model.onnx'));
  await user.click(await within(card).findByRole('button', { name: 'Use this model' }));
  const dialog = await screen.findByRole('dialog', { name: 'Switch the model to yolo11n?' });
  const confirm = within(dialog).getByRole('button', { name: 'Switch the model' });
  await user.click(confirm);
  await waitFor(() => {
    expect(confirm).toHaveAttribute('title', 'This model is not installed.');
  });
  expect(screen.getByRole('dialog', { name: 'Switch the model to yolo11n?' })).toBeInTheDocument();
});

test('a custom model is uploaded with its output format, then waits for its test before it is added', async () => {
  window.location.hash = '#/settings/intelligence/models';
  const user = userEvent.setup();
  const { writes } = renderPage();
  const library = await screen.findByRole('region', { name: 'Models' });
  await user.click(await within(library).findByRole('button', { name: 'Add a custom model' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add a custom model' });
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'my-yard');
  await user.click(within(dialog).getByRole('radio', { name: 'YOLO' }));
  const input = dialog.querySelector('input[type="file"]');
  if (!(input instanceof HTMLInputElement)) throw new Error('no file input');
  await user.upload(input, new File([new Uint8Array(1500)], 'mine.onnx'));
  expect(dialog).toHaveTextContent('Chosen, 1.50 KB');
  expect(dialog).not.toHaveTextContent('mine.onnx');
  await user.click(within(dialog).getByRole('button', { name: 'Upload' }));

  const test = await screen.findByRole('dialog', { name: 'Test my-yard on a picture' });
  expect(lastWrite(writes, 'PUT intelligence/models/my-yard')).toContain('family=yolo');
  // Added only after a test: the confirmation waits for one.
  expect(within(test).getByRole('button', { name: 'Add to the library' })).toBeDisabled();
  await user.click(within(test).getByRole('button', { name: 'Remove it' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog', { name: 'Test my-yard on a picture' })).toBeNull();
  });
  expect(lastWrite(writes, 'DELETE intelligence/models/my-yard')).toBeDefined();
});

test('a custom model comes from a link, its figure on the button, then waits for its test', async () => {
  window.location.hash = '#/settings/intelligence/models';
  const user = userEvent.setup();
  const { writes } = renderPage();
  const library = await screen.findByRole('region', { name: 'Models' });
  await user.click(await within(library).findByRole('button', { name: 'Add a custom model' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add a custom model' });
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'my-yard');
  await user.click(within(dialog).getByRole('radio', { name: 'YOLO' }));
  await user.click(within(dialog).getByRole('radio', { name: 'From a link' }));
  const download = within(dialog).getByRole('button', { name: 'Download' });
  expect(download).toBeDisabled();
  const field = within(dialog).getByRole('textbox', { name: 'Link to the ONNX file' });

  // Refused at once: the reason is on the button and the dialog keeps what was typed.
  await user.type(field, 'http://example.com/yard.onnx');
  await user.click(download);
  await waitFor(() => {
    expect(download).toHaveAttribute('title', 'Use an https link with no login in it.');
  });
  await user.clear(field);
  await user.type(field, 'https://example.com/yard.onnx');
  await user.click(download);
  // The figure stands on the button by itself: a busy button would fade it out under its spinner.
  const figure = await within(dialog).findByRole('button', { name: /^Downloading, \d+%$/ });
  expect(figure).toHaveTextContent(/^\d+%$/);
  expect(figure).toBeDisabled();
  expect(figure.className).not.toContain('busy');
  expect(within(dialog).getByRole('textbox', { name: 'Name' })).toBeDisabled();
  expect(within(dialog).getByRole('radio', { name: 'DETR' })).toBeDisabled();
  // Cancel would stop the download: a second Enter must not press it.
  await waitFor(() => {
    expect(dialog).toHaveFocus();
  });

  const test = await screen.findByRole(
    'dialog',
    { name: 'Test my-yard on a picture' },
    { timeout: 15_000 },
  );
  // The next step starts at its own first control, and its last button is not the one that was pressed.
  await waitFor(() => {
    expect(within(test).getByRole('button', { name: 'Choose a picture' })).toHaveFocus();
  });
  expect(lastWrite(writes, 'POST intelligence/models/my-yard/link')).toContain(
    '"url":"https://example.com/yard.onnx"',
  );
});

test('a link that opens a web page says so on the button, and can be put right', async () => {
  window.location.hash = '#/settings/intelligence/models';
  const user = userEvent.setup();
  renderPage();
  const library = await screen.findByRole('region', { name: 'Models' });
  await user.click(await within(library).findByRole('button', { name: 'Add a custom model' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add a custom model' });
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'my-yard');
  await user.click(within(dialog).getByRole('radio', { name: 'From a link' }));
  const field = within(dialog).getByRole('textbox', { name: 'Link to the ONNX file' });
  await user.type(field, 'https://example.com/models');
  const download = within(dialog).getByRole('button', { name: 'Download' });
  await user.click(download);
  await waitFor(() => {
    expect(download).toHaveAttribute(
      'title',
      'The link opens a web page. Open the file itself there and copy its link.',
    );
  });
  expect(download).toBeEnabled();
  expect(field).toBeEnabled();
  expect(field).toHaveValue('https://example.com/models');
});

test.each([
  ['one lost answer does not end the download of a link', 1],
  ['a link whose progress cannot be read any more is stopped, not left running', 99],
])(
  '%s',
  async (_, lost) => {
    window.location.hash = '#/settings/intelligence/models';
    const user = userEvent.setup();
    let asked = 0;
    const { writes } = renderPage(undefined, undefined, undefined, undefined, (target) =>
      target === 'intelligence/models/my-yard/link' && ++asked <= lost
        ? new Response('', { status: 500 })
        : undefined,
    );
    const library = await screen.findByRole('region', { name: 'Models' });
    await user.click(await within(library).findByRole('button', { name: 'Add a custom model' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a custom model' });
    await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'my-yard');
    await user.click(within(dialog).getByRole('radio', { name: 'From a link' }));
    await user.type(
      within(dialog).getByRole('textbox', { name: 'Link to the ONNX file' }),
      'https://example.com/yard.onnx',
    );
    await user.click(within(dialog).getByRole('button', { name: 'Download' }));
    const stopped = () => lastWrite(writes, 'DELETE intelligence/models/my-yard/link');
    if (lost === 1) {
      await screen.findByRole('dialog', { name: 'Test my-yard on a picture' }, { timeout: 15_000 });
      expect(stopped()).toBeUndefined();
    } else {
      await waitFor(
        () => {
          expect(stopped()).toBeDefined();
        },
        { timeout: 15_000 },
      );
      expect(await within(dialog).findByRole('button', { name: 'Download' })).toBeEnabled();
    }
  },
  20_000,
);

test('closing the dialog stops the download of a link', async () => {
  window.location.hash = '#/settings/intelligence/models';
  const user = userEvent.setup();
  const { writes } = renderPage();
  const library = await screen.findByRole('region', { name: 'Models' });
  await user.click(await within(library).findByRole('button', { name: 'Add a custom model' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add a custom model' });
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'my-yard');
  await user.click(within(dialog).getByRole('radio', { name: 'From a link' }));
  await user.type(
    within(dialog).getByRole('textbox', { name: 'Link to the ONNX file' }),
    'https://example.com/yard.onnx',
  );
  await user.click(within(dialog).getByRole('button', { name: 'Download' }));
  await waitFor(() => {
    expect(lastWrite(writes, 'POST intelligence/models/my-yard/link')).toBeDefined();
  });
  await within(dialog).findByRole('button', { name: /^Downloading, \d+%$/ });
  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  await waitFor(() => {
    expect(lastWrite(writes, 'DELETE intelligence/models/my-yard/link')).toBeDefined();
  });
});

test('a camera shedding more than a tenth of its frames gets the camera motion suggestion', async () => {
  const user = userEvent.setup();
  const { writes } = renderPage((status) => ({
    ...status,
    cameras: status.cameras.map((camera) =>
      camera.camera === 'gate'
        ? { ...camera, wake: ['motion'], rateInForce: 5, shedFramesHour: 5 * 3600 * 0.2 }
        : { ...camera, shedFramesHour: 0 },
    ),
  }));
  const advice = await screen.findByRole('region', { name: 'Advice' });
  const link = await within(advice).findByRole('button', {
    name: "Use the camera's own motion events on Gate",
  });
  expect(within(advice).getAllByRole('button', { name: /own motion events/ })).toHaveLength(1);
  // A suggestion, never done on its own: the link stages the change, and Save writes it.
  expect(writes.some((write) => write.includes('detection.wake'))).toBe(false);
  await user.click(link);
  expect(writes.some((write) => write.includes('detection.wake'))).toBe(false);
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH devices/gate/settings')).toContain(
      '"detection.wake":["camera_events"]',
    );
  });
});

test('a camera whose decode is costly gets the lower sub stream fps suggestion linking to stream tuning', async () => {
  renderPage((status) => ({
    ...status,
    cameras: status.cameras.map((camera) => ({
      ...camera,
      lowerSubFpsAdvised: camera.camera === 'yard',
    })),
  }));
  const advice = await screen.findByRole('region', { name: 'Advice' });
  const links = await within(advice).findAllByRole('link', {
    name: /Lower this camera's sub stream to 5–10 fps/,
  });
  expect(links).toHaveLength(1);
  expect(links[0]).toHaveAttribute('href', '#/settings/cameras/yard/streams');
  expect(within(advice).getByText(/Yard/)).toBeInTheDocument();
});

test('the stream tuning link opens the camera panel on its Streams tab', async () => {
  window.location.hash = '#/settings/cameras/yard/streams';
  renderPage();
  const tab = await screen.findByRole('tab', { name: 'Streams' });
  expect(tab).toHaveAttribute('aria-selected', 'true');
});

test('the shed figure says its unit and its window: frames in the last hour', async () => {
  renderPage((status) => ({
    ...status,
    cameras: status.cameras.map((camera) =>
      camera.camera === 'gate'
        ? { ...camera, shedFramesHour: 1 }
        : camera.camera === 'yard'
          ? { ...camera, shedFramesHour: null }
          : camera,
    ),
  }));
  const shedOf = await shedCells();
  expect(await shedOf('Gantry')).toHaveTextContent(/^120 frames$/);
  expect(await shedOf('Gate')).toHaveTextContent(/^1 frame$/);
  // Not measured: a dash, read out as before.
  expect(await shedOf('Yard')).toHaveTextContent(/^–Not measured yet$/);
});

test('a camera that shed nothing reads "0 frames"', async () => {
  renderPage((status) => ({
    ...status,
    cameras: status.cameras.map((camera) =>
      camera.camera === 'gate' ? { ...camera, shedFramesHour: 0 } : camera,
    ),
  }));
  const shedOf = await shedCells();
  expect(await shedOf('Gate')).toHaveTextContent(/^0 frames$/);
});

/** The Shed column, found by its header ("Shed/hour"): a camera's cell in it. */
async function shedCells() {
  const table = await camerasTable();
  const headers = await within(table).findAllByRole('columnheader');
  const column = headers.findIndex((header) => header.textContent.startsWith('Shed/hour'));
  expect(column).toBeGreaterThan(-1);
  return async (name: string) =>
    within(await rowOf(name)).getAllByRole('cell')[column] as HTMLElement;
}

test('the feed is said in plain words', async () => {
  renderPage((status) => ({
    ...status,
    cameras: status.cameras.map((camera) =>
      camera.camera === 'gate'
        ? { ...camera, feed: 'open' }
        : camera.camera === 'yard'
          ? { ...camera, feed: 'ended: the stream closed', ptzAway: true }
          : { ...camera, feed: 'waiting; last decode error: bad frame' },
    ),
  }));
  const table = await camerasTable();
  expect((await within(table).findAllByText('Receiving')).length).toBeGreaterThan(0);
  // One short word on one line, away from home first; the whole state is the title and read out.
  const away = within(table).getByTitle('Stream ended: the stream closed, away from home');
  expect(within(away).getByText('Away')).toHaveAttribute('aria-hidden', 'true');
  expect(within(away).getByText('Stream ended: the stream closed, away from home')).toHaveClass(
    'sr-only',
  );
  const [failing] = within(table).getAllByTitle(
    'Waiting for the stream; last decode error: bad frame',
  );
  expect(within(failing as HTMLElement).getByText('Error')).toBeInTheDocument();
});

test('gpu figures show as not reported when unavailable', async () => {
  renderPage((status) => ({
    ...status,
    gpuBusy: null,
    gpuMemoryBytes: null,
    capacityEstimate: 0,
  }));
  const load = await screen.findByRole('region', { name: 'Load' });
  expect(await within(load).findAllByText('Not reported by this system')).toHaveLength(2);
  expect(within(load).getByText('Not measured yet')).toBeInTheDocument();
});

test('gpu figures and the capacity are shown in plain words when measured', async () => {
  renderPage((status) => ({ ...status, gpuBusy: 0.354, capacityEstimate: 6 }));
  const load = await screen.findByRole('region', { name: 'Load' });
  expect(
    await within(load).findByText('This server can analyse about 6 cameras at 5 fps'),
  ).toBeInTheDocument();
  expect(within(load).getByText('35 %')).toBeInTheDocument();
});

test('clearing the wrong detection dataset asks first', async () => {
  const user = userEvent.setup();
  const { writes } = renderPage((status) => ({
    ...status,
    wrongDetections: { count: 3, bytes: 3_000_000 },
  }));
  const dataset = await screen.findByRole('region', { name: 'Wrong detections' });
  expect(await within(dataset).findByText(/3 detections/)).toBeInTheDocument();
  expect(within(dataset).getByText(/3\.00 MB/)).toBeInTheDocument();
  await user.click(within(dataset).getByRole('button', { name: 'Clear the dataset' }));
  const dialog = await screen.findByRole('dialog', { name: 'Clear the dataset?' });
  expect(dialog).toHaveTextContent(/3 detections/);
  expect(writes.some((write) => write.startsWith('DELETE intelligence/wrong-detections'))).toBe(
    false,
  );
  await user.click(within(dialog).getByRole('button', { name: 'Clear the dataset' }));
  await waitFor(() => {
    expect(writes.some((write) => write.startsWith('DELETE intelligence/wrong-detections'))).toBe(
      true,
    );
  });
});

test('clearing the dataset waits for the server, and a refusal is said beside its link', async () => {
  const user = userEvent.setup();
  let refuse: () => void = () => undefined;
  renderPage(
    (status) => ({ ...status, wrongDetections: { count: 3, bytes: 3_000_000 } }),
    undefined,
    (target) =>
      target.startsWith('DELETE intelligence/wrong-detections')
        ? new Promise<Response>((resolve) => {
            refuse = () => {
              resolve(
                Response.json(
                  { type: 'about:blank', title: 'The server is busy', status: 503 },
                  { status: 503 },
                ),
              );
            };
          })
        : undefined,
  );
  const dataset = await screen.findByRole('region', { name: 'Wrong detections' });
  await within(dataset).findByText(/3 detections/);
  await user.click(within(dataset).getByRole('button', { name: 'Clear the dataset' }));
  const dialog = await screen.findByRole('dialog', { name: 'Clear the dataset?' });
  await user.click(within(dialog).getByRole('button', { name: 'Clear the dataset' }));

  expect(dialog).toBeInTheDocument();
  expect(within(dialog).getByRole('button', { name: 'Clear the dataset' })).toHaveAttribute(
    'aria-busy',
    'true',
  );
  refuse();
  await waitFor(() => {
    expect(dialog).not.toBeInTheDocument();
  });
  expect(within(dataset).getByText('The server is busy')).toBeInTheDocument();
});

test('the global detection card writes the global layer', async () => {
  const user = userEvent.setup();
  const { writes } = renderPage();
  const card = await screen.findByRole('region', { name: 'Detection' });
  await user.click(within(card).getByRole('checkbox', { name: 'Animal' }));
  await user.click(await screen.findByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH settings')).toContain(
      '"detection.labels":["person","vehicle"]',
    );
  });
});

/** A box whose Bullseye motion events are switched on: they start off, and their sensitivity shows only then. */
async function motionEventsOn() {
  const box = createMockControlPlane(Date.now());
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'events.record.server_motion.motion': true },
  });
  return box;
}

test('the detector keeps the wake sensitivity; the motion event sensitivity moved to Settings › Events', async () => {
  renderPage(undefined, undefined, undefined, await motionEventsOn());
  const card = await screen.findByRole('region', { name: 'Detection' });
  await within(card).findByRole('spinbutton', { name: 'Motion sensitivity' });
  expect(within(card).queryByRole('spinbutton', { name: 'Motion event sensitivity' })).toBeNull();
});

test('the motion event sensitivity sits under Bullseye motion on the Events page and saves to the global layer', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/events';
  const { writes } = renderPage(undefined, undefined, undefined, await motionEventsOn());
  const card = await screen.findByRole('region', { name: 'Event types' });
  const event = await within(card).findByRole('spinbutton', { name: 'Motion event sensitivity' });
  // Right after the table, whose last group is Bullseye motion.
  const table = within(card).getByRole('group', { name: 'Event types' });
  expect(table.compareDocumentPosition(event) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  expect(event).toHaveValue(50);

  await user.clear(event);
  await user.type(event, '30');
  expect(patches(writes, 'PATCH settings')).toEqual([]);
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH settings')).toContain(
      '"detection.motion_event_sensitivity":30',
    );
  });
  await within(card).findByRole('button', {
    name: 'Reset Motion event sensitivity to default: 50',
  });

  // Bullseye motion's Detect off: nothing uses it, so it goes.
  await user.click(within(table).getByRole('checkbox', { name: 'Detect Motion, Bullseye motion' }));
  expect(within(card).queryByRole('spinbutton', { name: 'Motion event sensitivity' })).toBeNull();
});

test('a camera panel sets its own motion event sensitivity, in its Events group, and resets it to the global value', async () => {
  const user = userEvent.setup();
  const { writes } = renderPage(undefined, undefined, undefined, await motionEventsOn());
  const { panel, group: detection } = await cameraDetection(user);
  expect(
    within(detection).queryByRole('spinbutton', { name: 'Motion event sensitivity' }),
  ).toBeNull();
  const group = within(panel).getByRole('region', { name: 'Events' });
  const event = within(group).getByRole('spinbutton', { name: 'Motion event sensitivity' });
  expect(event).toHaveValue(50);
  expect(
    within(group).queryByRole('button', {
      name: /Use the global value for Motion event sensitivity/,
    }),
  ).toBeNull();

  await user.clear(event);
  await user.type(event, '20');
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH devices/gate/settings')).toContain(
      '"detection.motion_event_sensitivity":20',
    );
  });
  await user.click(
    await within(group).findByRole('button', {
      name: 'Use the global value for Motion event sensitivity: 50',
    }),
  );
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH devices/gate/settings')).toContain(
      '"inherit":["detection.motion_event_sensitivity"]',
    );
  });
});

test('woken by: Always or When woken by, the sources under it enabled only for the second', async () => {
  const user = userEvent.setup();
  const { writes } = renderPage();
  const card = await screen.findByRole('region', { name: 'Detection' });
  // One name for the radios, the row's label; the boxes are named by the radio over them.
  const radios = await within(card).findByRole('radiogroup', { name: 'Woken by' });
  expect(within(card).queryByRole('group', { name: 'Woken by' })).toBeNull();
  const woken = radios.closest<HTMLElement>('[data-setting-path="detection.wake"]') ?? card;
  const box = (name: string) => within(woken).getByRole('checkbox', { name });
  const radio = (name: string) => within(woken).getByRole('radio', { name });

  // The starting value: motion, the last one ticked, which cannot be unticked.
  expect(radio('When woken by')).toBeChecked();
  expect(box('Motion')).toBeChecked();
  expect(box('Motion')).toBeDisabled();
  // Why it is disabled is read out with it.
  expect(box('Motion')).toHaveAttribute('aria-description', english.core.detectionWake.keepOne);
  expect(box('Sound')).not.toBeChecked();
  expect(within(woken).queryByRole('checkbox', { name: 'Always' })).toBeNull();

  await user.click(radio('Always'));
  expect(radio('Always')).toBeChecked();
  for (const name of ['Motion', 'Camera events', 'Sound']) {
    expect(box(name)).not.toBeChecked();
    expect(box(name)).toBeDisabled();
  }

  await user.click(radio('When woken by'));
  expect(box('Motion')).toBeChecked();

  // A set of the three others: with two ticked, either can go.
  await user.click(box('Sound'));
  expect(box('Motion')).toBeEnabled();
  await user.click(box('Motion'));
  expect(box('Sound')).toBeChecked();
  expect(box('Sound')).toBeDisabled();
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH settings')).toContain('"detection.wake":["sound"]');
  });
});

test('a camera lists Look back on motion only while its own motion wakes the detector', async () => {
  const user = userEvent.setup();
  renderPage();
  const card = await screen.findByRole('region', { name: 'Detection' });
  expect(await within(card).findByRole('spinbutton', { name: 'Look back on motion' })).toHaveValue(
    1,
  );

  const { group } = await cameraDetection(user);
  expect(
    within(group).getByRole('spinbutton', { name: 'Look back on motion' }),
  ).toBeInTheDocument();
  const woken = within(group).getByRole('radiogroup', { name: 'Woken by' });
  await user.click(within(woken).getByRole('radio', { name: 'Always' }));
  expect(within(group).queryByRole('spinbutton', { name: 'Look back on motion' })).toBeNull();
});

test('looking again at skipped moments is off by default, and a camera may have its own', async () => {
  const user = userEvent.setup();
  renderPage();
  const card = await screen.findByRole('region', { name: 'Detection' });
  expect(
    await within(card).findByRole('switch', { name: 'Look again at skipped moments' }),
  ).not.toBeChecked();

  const { group } = await cameraDetection(user);
  expect(
    within(group).getByRole('switch', { name: 'Look again at skipped moments' }),
  ).toBeInTheDocument();
});

test('a camera panel sets what wakes its own detector and resets it to the global value', async () => {
  const user = userEvent.setup();
  const { writes } = renderPage();
  const { group } = await cameraDetection(user);
  const woken = within(group).getByRole('radiogroup', { name: 'Woken by' });
  await user.click(within(woken).getByRole('radio', { name: 'Always' }));
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH devices/gate/settings')).toContain(
      '"detection.wake":["always"]',
    );
  });
  await user.click(
    await within(group).findByRole('button', { name: /^Use the global value for Woken by/ }),
  );
  await user.click(await saveBar());
  await waitFor(() => {
    expect(lastWrite(writes, 'PATCH devices/gate/settings')).toContain(
      '"inherit":["detection.wake"]',
    );
  });
});

test('the detection card has no face switch while face recognition does not work yet', async () => {
  renderPage();
  const card = await screen.findByRole('region', { name: 'Detection' });
  await within(card).findByRole('checkbox', { name: 'Animal' });
  expect(within(card).queryByRole('checkbox', { name: 'Face recognition' })).toBeNull();
  // Its module's tab is listed (empty until module tabs are drawn); the page draws nothing of it.
  const panel = screen.getByRole('tabpanel', { name: 'Detection' });
  expect(within(panel).queryByText('Face recognition')).toBeNull();
});

test('a camera panel has no face switch while face recognition does not work yet', async () => {
  const user = userEvent.setup();
  renderPage();
  const { panel } = await cameraDetection(user);
  expect(
    within(panel).queryByRole('checkbox', { name: /Recognize faces|Face recognition/ }),
  ).toBeNull();
  expect(within(panel).queryByText('Face recognition')).toBeNull();
});

test('a non admin does not see the menu entry', async () => {
  renderPage(undefined, {
    id: 'ben',
    name: 'Ben',
    email: null,
    level: 'custom',
    permissions: ['live'],
    isAdmin: false,
    mustChangePassword: false,
  });
  const menu = await screen.findByRole('navigation', { name: 'Settings' });
  expect(within(menu).queryByRole('link', { name: 'Intelligence' })).not.toBeInTheDocument();
  // Every section is an administrator's since Settings holds only server-wide settings
  // (9cb883b19): General is gone from a non-admin's menu too, not only Intelligence.
  expect(within(menu).queryByRole('link', { name: 'General' })).not.toBeInTheDocument();
});

test('an admin sees the menu entry', async () => {
  renderPage();
  const menu = await screen.findByRole('navigation', { name: 'Settings' });
  expect(within(menu).getByRole('link', { name: 'Intelligence' })).toBeInTheDocument();
});

test('a wake value stored in any order is read in the choices order, so the table select finds it', () => {
  expect(wakeOf(['sound', 'motion'])).toEqual(['motion', 'sound']);
  expect(wakeOf(['camera_events', 'always'])).toEqual(['always', 'camera_events']);
  expect(wakeOf(null)).toEqual([]);
});

test('the camera events suggestion keeps sound and drops motion or always', () => {
  expect(cameraEventsWake(['motion'])).toEqual(['camera_events']);
  expect(cameraEventsWake(['always'])).toEqual(['camera_events']);
  expect(cameraEventsWake(['motion', 'sound'])).toEqual(['camera_events', 'sound']);
});
