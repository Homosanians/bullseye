import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import { PROBLEM_VALIDATION } from '../api/types';
import { getResetButton } from '../test/settingReset';
import { Settings } from './Settings';
import { draftsFor, presetGrid } from './settings/retentionGrid';

/*
 * The retention grid on its screens: the global Retention page and a
 * camera's Retention panel draw the grid in place of the day rows, the age limit per camera and the
 * event mode; the split moves under Space split. The screens hold the grid's drafts
 * (`useRetentionGridEdit`): Save sends exactly them, stays off while a cell has a problem, and
 * Discard drops a held grid. A cell's reset returns its paths to inheriting (`scope.reset`).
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

beforeEach(() => {
  window.location.hash = '#/settings/storage/retention';
});

interface Patch {
  url: string;
  body: { values?: Record<string, unknown>; inherit?: string[] };
}

function renderSettings(
  box: MockControlPlane = createMockControlPlane(),
  /** Answers a request itself (a refusal), else the mock does. */
  reply?: (method: string, path: string) => Response | undefined,
) {
  const patches: Patch[] = [];
  const fetch: Fetch = (input, init) => {
    if (init?.method === 'PATCH' && typeof init.body === 'string') {
      patches.push({ url: input, body: JSON.parse(init.body) as Patch['body'] });
    }
    const answer = reply?.(init?.method ?? 'GET', input.replace(/^api\/v1\//, ''));
    return answer ? Promise.resolve(answer) : box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed />
    </ApiContext>,
  );
  return { patches, box };
}

const retention = () => screen.findByRole('form', { name: 'Retention' });
const grid = (within_: HTMLElement) => within(within_).getByRole('group', { name: 'Kept footage' });
const cell = (container: HTMLElement, name: RegExp) =>
  within(container).getByRole('button', { name });

async function openGate(user: ReturnType<typeof userEvent.setup>) {
  window.location.hash = '#/settings/cameras';
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const form = await within(panel).findByRole('form', { name: 'Gate settings' });
  return { panel, form };
}

/** The phone's sheet comes in with a transition that jsdom never ends. */
const sheetUser = () => userEvent.setup({ pointerEventsCheck: 0 });

/** Opens a cell's editor (a sheet below 1024 px) and turns it to Up to, in hours. */
async function upToHours(
  user: ReturnType<typeof userEvent.setup>,
  container: HTMLElement,
  name: RegExp,
  hours: string,
) {
  await user.click(cell(container, name));
  const dialog = screen.getByRole('dialog');
  const rules = within(dialog).queryByRole('radiogroup', { name: 'Rule' });
  if (rules) await user.click(within(rules).getByRole('radio', { name: 'Up to' }));
  await user.click(within(dialog).getByRole('combobox', { name: 'Up to unit' }));
  await user.click(within(dialog).getByRole('option', { name: 'hours' }));
  const field = within(dialog).getByRole('spinbutton', { name: 'Up to' });
  await user.clear(field);
  await user.type(field, hours);
  await user.keyboard('{Escape}');
}

const cameraPatches = (patches: Patch[]) =>
  patches.filter((patch) => patch.url.includes('devices/gate/settings'));

test('the global Retention page shows the grid with presets under Automatic and without them under Fixed days', async () => {
  renderSettings();
  const form = await retention();
  const kept = grid(form);
  expect(within(kept).getByRole('radiogroup', { name: 'Preset' })).toBeInTheDocument();
  cleanup();

  renderSettings(createMockControlPlane(Date.now(), { retentionStrategy: 'days' }));
  const days = await retention();
  expect(within(grid(days)).queryByRole('radiogroup', { name: 'Preset' })).toBeNull();
  // The day rows are the grid's cells now.
  expect(within(days).queryByRole('spinbutton', { name: 'Total days' })).toBeNull();
  expect(within(days).queryByRole('radiogroup', { name: 'Event footage mode' })).toBeNull();
});

test('saving Saver on a camera sends exactly its drafts: cap_regular_hq 12, cap_event_hq 168 and the event quality high', async () => {
  const user = userEvent.setup();
  const { patches } = renderSettings();
  const { panel, form } = await openGate(user);
  await user.click(within(grid(form)).getByRole('radio', { name: 'Saver' }));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  expect(cameraPatches(patches)[0]?.body.values).toEqual({
    'retention.cap_regular_hq': 12,
    'retention.cap_event_hq': 168,
    'retention.event_quality': 'hq',
  });
  expect(cameraPatches(patches)[0]?.body.inherit).toBeUndefined();
});

test('the Events only preset saves recording.mode from the Retention page', async () => {
  const user = userEvent.setup();
  const { patches } = renderSettings();
  const form = await retention();
  await user.click(within(grid(form)).getByRole('radio', { name: 'Events only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches).toHaveLength(1);
  });
  expect(patches[0]?.body.values).toEqual({
    'recording.mode': 'events_only',
  });
});

test("editing one cell on a camera saves only that cell's paths", async () => {
  const user = sheetUser();
  const { patches } = renderSettings();
  const { panel, form } = await openGate(user);
  await upToHours(user, grid(form), /^Continuous, high quality/, '12');
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  expect(cameraPatches(patches)[0]?.body).toEqual({
    values: { 'retention.cap_regular_hq': 12 },
    revision: expect.anything() as unknown,
  });
});

test('Save is off while a cell has a problem, and Discard drops the held grid', async () => {
  const user = sheetUser();
  const { patches } = renderSettings();
  const form = await retention();
  await upToHours(user, grid(form), /^Continuous, high quality/, '0');
  expect(
    within(grid(form)).getByText(/Up to 0 h is not a cap; choose Max allocated/),
  ).toBeVisible();
  const save = screen.getByRole('button', { name: 'Save' });
  expect(save).toBeDisabled();
  await user.click(save);
  expect(patches).toHaveLength(0);

  await user.click(screen.getByRole('button', { name: 'Discard' }));
  expect(cell(grid(form), /^Continuous, high quality: Max allocated/)).toBeInTheDocument();
  expect(within(grid(form)).queryByText(/is not a cap/)).toBeNull();
});

test("a camera's own cell shows the reset icon, and the reset returns its paths to inheriting, not to Unset", async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
    values: { 'retention.cap_regular_hq': 12 },
  });
  const { patches } = renderSettings(box);
  const { panel, form } = await openGate(user);
  const kept = grid(form);
  expect(cell(kept, /^Continuous, high quality: Up to 12 h/)).toBeInTheDocument();
  // Only the camera's own cell offers the reset.
  expect(
    within(kept).queryByRole('button', {
      name: 'Use the global value for Continuous, low quality',
    }),
  ).toBeNull();
  await user.click(
    within(kept).getByRole('button', { name: 'Use the global value for Continuous, high quality' }),
  );
  expect(cell(kept, /^Continuous, high quality: Max allocated/)).toBeInTheDocument();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  expect(cameraPatches(patches)[0]?.body.inherit).toEqual(['retention.cap_regular_hq']);
  expect(cameraPatches(patches)[0]?.body.values).toBeUndefined();
});

test("a cell's reset holds through an edit of another cell when the camera's own value is the global one", async () => {
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: box.fetch });
  await client.updateSettings({ values: { 'retention.cap_regular_hq': 12 } });
  await client.updateCameraSettings('gate', { values: { 'retention.cap_regular_hq': 12 } });
  const { patches } = renderSettings(box);
  const { panel, form } = await openGate(user);
  const kept = grid(form);
  // Equal to the global value, the camera's own still pins it: the reset is offered.
  await user.click(
    within(kept).getByRole('button', { name: 'Use the global value for Continuous, high quality' }),
  );
  await upToHours(user, kept, /^Continuous, low quality/, '48');
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  expect(cameraPatches(patches)[0]?.body.inherit).toEqual(['retention.cap_regular_hq']);
  expect(cameraPatches(patches)[0]?.body.values).toEqual({ 'retention.cap_regular_lq': 48 });
});

test("a camera's own age limit stays visible with its reset", async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
    values: { 'retention.max_days': 14 },
  });
  renderSettings(box);
  const { form } = await openGate(user);
  expect(
    within(form).getByRole('switch', { name: 'Never keep footage longer than' }),
  ).toBeChecked();
  expect(
    within(form).getByRole('button', { name: /^Use the global value for Age limit/ }),
  ).toBeInTheDocument();
});

test('a camera without its own age limit shows no age limit row', async () => {
  const user = userEvent.setup();
  renderSettings();
  const { form } = await openGate(user);
  expect(within(form).queryByRole('switch', { name: 'Never keep footage longer than' })).toBeNull();
  // The global page keeps it, under Automatic.
  window.location.hash = '#/settings/storage/retention';
  expect(
    within(await retention()).getByRole('switch', { name: 'Never keep footage longer than' }),
  ).toBeInTheDocument();
});

test('the camera panel shows the strategy as text, not a toggle', async () => {
  const user = userEvent.setup();
  renderSettings();
  const { form } = await openGate(user);
  expect(within(form).getByText('By space, set on the Retention page')).toBeInTheDocument();
  expect(within(form).queryByRole('radiogroup', { name: 'Keep footage' })).toBeNull();
});

test('the Space split block holds the split, the slider and the event share, not the camera sharing', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'retention.event_mode': 'share' },
  });
  renderSettings(box);
  const form = await retention();
  const toggle = within(form).getByRole('button', { name: 'Space split' });
  expect(toggle).toHaveAttribute('aria-expanded', 'false');
  expect(within(form).queryByRole('slider', { name: 'HQ share' })).toBeNull();
  await user.click(toggle);
  const block = document.getElementById(toggle.getAttribute('aria-controls') ?? '') ?? form;
  expect(within(block).queryByRole('radiogroup', { name: 'Cameras' })).toBeNull();
  expect(within(block).getByRole('radiogroup', { name: 'HQ split' })).toBeVisible();
  expect(within(block).getByRole('slider', { name: 'HQ share' })).toBeVisible();
  expect(within(block).getByRole('spinbutton', { name: 'Events share' })).toBeVisible();
});

test('there is no fixed-day disclosure under Automatic', async () => {
  renderSettings();
  const form = await retention();
  expect(within(form).queryByText('Show fixed-day settings (kept, not in use)')).toBeNull();
  const user = userEvent.setup();
  const { form: camera } = await openGate(user);
  expect(within(camera).queryByText('Show fixed-day settings (kept, not in use)')).toBeNull();
});

test('the settings search finds "event days" and lands on the grid', async () => {
  window.location.hash = '#/settings?q=event%20days';
  renderSettings();
  const found = await screen.findByRole('list', { name: 'Settings found' });
  const lit = await waitFor(() => {
    const hit = found.querySelector('[data-search-hit]');
    expect(hit).not.toBeNull();
    return hit as HTMLElement;
  });
  expect(within(lit).getByText('Kept footage')).toBeInTheDocument();
  expect(within(found).getByRole('group', { name: 'Kept footage' })).toBeInTheDocument();
});

test("a refusal of an event cap on another page links to the grid's cell and focuses it", async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/recording';
  renderSettings(undefined, (method, path) =>
    method === 'PATCH' && path === 'settings'
      ? new Response(
          JSON.stringify({
            status: 422,
            type: PROBLEM_VALIDATION,
            title: 'A setting cannot be saved',
            errors: [{ path: 'retention.cap_event_hq', message: 'Too long.', cameraId: null }],
          }),
          { status: 422, headers: { 'Content-Type': 'application/problem+json' } },
        )
      : undefined,
  );
  const form = await screen.findByRole('form', { name: 'Recording' });
  const preRoll = within(form).getByRole('spinbutton', { name: 'Pre-roll' });
  await user.clear(preRoll);
  await user.type(preRoll, '8');
  await user.click(screen.getByRole('button', { name: 'Save' }));

  const link = await within(screen.getByRole('alert')).findByRole('link', {
    name: 'Kept footage, in Retention',
  });
  await user.click(link);
  const kept = grid(await retention());
  await waitFor(() => {
    expect(cell(kept, /^Events, high quality/)).toHaveFocus();
  });
});

// ---------- PR 530 review: the scope's drafts are the grid's one record ----------

const go = (hash: string) => {
  act(() => {
    window.location.hash = hash;
    window.dispatchEvent(new HashChangeEvent('hashchange'));
  });
};

/** Opens a cell's editor and picks its rule; with Up to, a length in the unit given. */
async function setRule(
  user: ReturnType<typeof userEvent.setup>,
  container: HTMLElement,
  name: RegExp,
  rule: 'Max allocated' | 'Up to' | 'Same as continuous',
  length?: { value: string; unit: 'hours' | 'days' },
) {
  await user.click(cell(container, name));
  const dialog = screen.getByRole('dialog');
  const rules = within(dialog).queryByRole('radiogroup', { name: 'Rule' });
  if (rules) await user.click(within(rules).getByRole('radio', { name: rule }));
  if (length) {
    await user.click(within(dialog).getByRole('combobox', { name: 'Up to unit' }));
    await user.click(within(dialog).getByRole('option', { name: length.unit }));
    const field = within(dialog).getByRole('spinbutton', { name: 'Up to' });
    await user.clear(field);
    await user.type(field, length.value);
  }
  await user.keyboard('{Escape}');
}

const resetOf = (container: HTMLElement, name: string) =>
  within(container).getByRole('button', { name: `Use the global value for ${name}` });

test('Fixed days: resetting Regular HQ of a camera with its own total days returns the cell to the global rule, pinning no tiered', async () => {
  const user = sheetUser();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  await createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
    values: { 'retention.total_days': 60 },
  });
  const { patches } = renderSettings(box);
  const { panel, form } = await openGate(user);
  const kept = grid(form);
  expect(cell(kept, /^Continuous, high quality: Up to 60 days/)).toBeInTheDocument();
  await user.click(resetOf(kept, 'Continuous, high quality'));
  expect(cell(kept, /^Continuous, high quality: Up to 30 days/)).toBeInTheDocument();
  // A reset never changes the other cell: low quality keeps the camera's 60 days.
  expect(cell(kept, /^Continuous, low quality: Up to 60 days/)).toBeInTheDocument();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  const body = cameraPatches(patches)[0]?.body;
  expect(body?.inherit ?? []).not.toContain('retention.total_days');
  expect(body?.values).toEqual({ 'retention.tiered': true, 'retention.high_quality_days': 30 });
});

test('Fixed days: resetting Regular HQ of an untiered camera under a tiered global layer keeps it the global 7 days', async () => {
  const user = sheetUser();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  const client = createApiClient({ fetch: box.fetch });
  await client.updateSettings({
    values: { 'retention.tiered': true, 'retention.high_quality_days': 7 },
  });
  await client.updateCameraSettings('gate', {
    values: { 'retention.tiered': false, 'retention.high_quality_days': 3 },
  });
  const { patches } = renderSettings(box);
  const { panel, form } = await openGate(user);
  const kept = grid(form);
  await user.click(resetOf(kept, 'Continuous, high quality'));
  expect(cell(kept, /^Continuous, high quality: Up to 7 days/)).toBeInTheDocument();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  const body = cameraPatches(patches)[0]?.body;
  expect(body?.values).toBeUndefined();
  expect(body?.inherit).toEqual(
    expect.arrayContaining(['retention.tiered', 'retention.high_quality_days']),
  );
});

test('a reset and then the camera rule again sends nothing', async () => {
  const user = sheetUser();
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: box.fetch });
  await client.updateSettings({ values: { 'retention.cap_regular_hq': 6 } });
  // The camera's own Unset: Max allocated over the global 6 h.
  await client.updateCameraSettings('gate', { values: { 'retention.cap_regular_hq': null } });
  const { patches } = renderSettings(box);
  const { panel, form } = await openGate(user);
  const kept = grid(form);
  expect(cell(kept, /^Continuous, high quality: Max allocated/)).toBeInTheDocument();
  await user.click(resetOf(kept, 'Continuous, high quality'));
  expect(cell(kept, /^Continuous, high quality: Up to 6 h/)).toBeInTheDocument();
  await setRule(user, kept, /^Continuous, high quality/, 'Max allocated');
  expect(cell(kept, /^Continuous, high quality: Max allocated/)).toBeInTheDocument();
  expect(within(panel).getByRole('button', { name: 'Save' })).toBeDisabled();
  expect(cameraPatches(patches)).toEqual([]);
});

test('Saver, a visit to Recording, then Events only: the save holds the Events only drafts and nothing of Saver', async () => {
  const user = userEvent.setup();
  const { patches } = renderSettings();
  await user.click(within(grid(await retention())).getByRole('radio', { name: 'Saver' }));
  go('#/settings/recording');
  await screen.findByRole('form', { name: 'Recording' });
  go('#/settings/storage/retention');
  await user.click(within(grid(await retention())).getByRole('radio', { name: 'Events only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches).toHaveLength(1);
  });
  expect(patches[0]?.body.values).toEqual({
    'recording.mode': 'events_only',
  });
});

test("Saver on a camera, its tab left and opened again, then Events only: the camera's save holds the Events only drafts", async () => {
  const user = userEvent.setup();
  const { patches } = renderSettings();
  const { panel, form } = await openGate(user);
  await user.click(within(grid(form)).getByRole('radio', { name: 'Saver' }));
  await user.click(within(panel).getByRole('tab', { name: 'Overview' }));
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const again = await within(panel).findByRole('form', { name: 'Gate settings' });
  await user.click(within(grid(again)).getByRole('radio', { name: 'Events only' }));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  expect(cameraPatches(patches)[0]?.body.values).toEqual({
    'recording.mode': 'events_only',
  });
});

test('a held problem outlives a visit to Recording: it shows again, Save says why, and Discard still drops it', async () => {
  const user = sheetUser();
  renderSettings();
  await upToHours(user, grid(await retention()), /^Continuous, high quality/, '0');
  go('#/settings/recording');
  const recording = await screen.findByRole('form', { name: 'Recording' });
  const preRoll = within(recording).getByRole('spinbutton', { name: 'Pre-roll' });
  await user.clear(preRoll);
  await user.type(preRoll, '8');
  go('#/settings/storage/retention');
  const kept = grid(await retention());
  const problem = 'Continuous, high quality: Up to 0 h is not a cap; choose Max allocated';
  expect(within(kept).getByText(problem)).toBeVisible();
  const save = screen.getByRole('button', { name: 'Save' });
  expect(save).toBeDisabled();
  expect(save).toHaveAccessibleDescription(expect.stringContaining(problem));

  await user.click(screen.getByRole('button', { name: 'Discard' }));
  expect(within(grid(await retention())).queryByText(problem)).toBeNull();
  expect(cell(grid(await retention()), /^Continuous, high quality: Max allocated/)).toBeVisible();
});

test('Fixed days: the days have no invented ceiling, up to the 100000 days the server takes', async () => {
  const user = sheetUser();
  const { patches } = renderSettings(
    createMockControlPlane(Date.now(), { retentionStrategy: 'days' }),
  );
  const kept = grid(await retention());
  await setRule(user, kept, /^Continuous, low quality/, 'Up to', { value: '5000', unit: 'days' });
  expect(within(kept).queryByText(/days at most/)).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches).toHaveLength(1);
  });
  // Low quality past high quality keeps high quality its 30 days apart: tiered.
  expect(patches[0]?.body.values).toEqual({
    'retention.total_days': 5000,
    'retention.tiered': true,
    'retention.high_quality_days': 30,
  });
});

test('Fixed days: resetting one event cell into a mixed row resets the whole event row to the global rule', async () => {
  const user = sheetUser();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  const client = createApiClient({ fetch: box.fetch });
  await client.updateSettings({ values: { 'retention.event_mode': 'share' } });
  await client.updateCameraSettings('gate', {
    values: {
      'retention.event_mode': 'days',
      'retention.event_hq_days': 10,
      'retention.event_lq_days': 10,
    },
  });
  const { patches } = renderSettings(box);
  const { panel, form } = await openGate(user);
  const kept = grid(form);
  await user.click(resetOf(kept, 'Events, high quality'));
  expect(cell(kept, /^Events, high quality: Max allocated/)).toBeInTheDocument();
  expect(cell(kept, /^Events, low quality: Max allocated/)).toBeInTheDocument();
  expect(within(kept).queryByText(/In time mode, keep both qualities/)).toBeNull();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  expect(cameraPatches(patches)[0]?.body.values).toBeUndefined();
  expect(cameraPatches(patches)[0]?.body.inherit).toEqual(
    expect.arrayContaining([
      'retention.event_mode',
      'retention.event_hq_days',
      'retention.event_lq_days',
    ]),
  );
});

test('a beyond-preset question raised before a held edit goes with the drafts the hold drops', async () => {
  const user = sheetUser();
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'privacy.jurisdiction': 'eu-gdpr' },
  });
  renderSettings(box);
  go('#/settings/recording');
  const recording = await screen.findByRole('form', { name: 'Recording' });
  await user.click(within(recording).getByRole('switch', { name: 'Record audio' }));
  go('#/settings/storage/retention');
  await user.click(within(grid(await retention())).getByRole('radio', { name: 'Saver' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await screen.findByRole('button', { name: 'Save beyond the preset' });

  await upToHours(user, grid(await retention()), /^Continuous, high quality/, '0');
  expect(screen.queryByRole('button', { name: 'Save beyond the preset' })).toBeNull();
});

test('an inherited recording mode that disagrees with a grid edit goes with the edit: Saver keeps the camera recording', async () => {
  const user = sheetUser();
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: box.fetch });
  await client.updateSettings({ values: { 'recording.mode': 'events_only' } });
  await client.updateCameraSettings('gate', { values: { 'recording.mode': 'always' } });
  const { patches } = renderSettings(box);
  const { panel, form } = await openGate(user);
  await user.click(
    getResetButton(form, 'Recording mode', /^Use the global value for Recording mode/),
  );
  await user.click(within(grid(form)).getByRole('radio', { name: 'Saver' }));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  const body = cameraPatches(patches)[0]?.body;
  expect(body?.inherit ?? []).not.toContain('recording.mode');
  expect(body?.values ?? {}).not.toHaveProperty('recording.mode');
});

test('a grid held under the other strategy is dropped when the strategy changes: Save is not stuck', async () => {
  const user = sheetUser();
  renderSettings();
  const form = await retention();
  await upToHours(user, grid(form), /^Continuous, high quality/, '0');
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
  await user.click(
    within(within(form).getByRole('radiogroup', { name: 'Keep footage' })).getByRole('radio', {
      name: 'By time',
    }),
  );
  expect(within(grid(form)).queryByText(/is not a cap/)).toBeNull();
  expect(screen.getByRole('button', { name: 'Save' })).toBeEnabled();
});

test('the reason Save is off is in its description, never a status line beside it', async () => {
  const user = sheetUser();
  renderSettings();
  await upToHours(user, grid(await retention()), /^Continuous, high quality/, '0');
  const problem = 'Continuous, high quality: Up to 0 h is not a cap; choose Max allocated';
  const save = screen.getByRole('button', { name: 'Save' });
  expect(save).toHaveAccessibleDescription(expect.stringContaining(problem));
  // Save's state is on the button (owner): the bar draws no line of text beside it.
  const row = save.closest('[data-save-row]') as HTMLElement;
  for (const text of within(row).queryAllByText(problem)) expect(text).toHaveClass('sr-only');
});

test('Fixed days: resetting Events HQ keeps Events LQ at its own Up to 100 h', async () => {
  const user = sheetUser();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  const client = createApiClient({ fetch: box.fetch });
  await client.updateSettings({
    values: {
      'retention.event_mode': 'days',
      'retention.event_quality': 'split',
      'retention.event_hq_days': 2,
      'retention.event_lq_days': 3,
    },
  });
  await client.updateCameraSettings('gate', {
    values: {
      'retention.event_mode': 'share',
      'retention.event_quality': 'split',
      'retention.cap_event_hq': 100,
      'retention.cap_event_lq': 100,
    },
  });
  const { patches } = renderSettings(box);
  const { panel, form } = await openGate(user);
  const kept = grid(form);
  expect(cell(kept, /^Events, low quality: Up to 100 h/)).toBeInTheDocument();
  await user.click(resetOf(kept, 'Events, high quality'));
  expect(cell(kept, /^Events, high quality: Up to 2 days/)).toBeInTheDocument();
  expect(cell(kept, /^Events, low quality: Up to 100 h/)).toBeInTheDocument();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  const body = cameraPatches(patches)[0]?.body;
  expect(body?.values).toEqual({ 'retention.event_lq_days': 5 });
  expect(body?.inherit).toEqual(
    expect.arrayContaining(['retention.event_mode', 'retention.cap_event_hq']),
  );
});

test('a never drafted in the Recording rows is not overwritten by the Events only preset', async () => {
  const user = userEvent.setup();
  const { patches } = renderSettings();
  go('#/settings/recording');
  const recording = await screen.findByRole('form', { name: 'Recording' });
  await user.click(
    within(within(recording).getByRole('radiogroup', { name: 'Recording mode' })).getByRole(
      'radio',
      { name: 'Never' },
    ),
  );
  go('#/settings/storage/retention');
  await user.click(within(grid(await retention())).getByRole('radio', { name: 'Events only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches).toHaveLength(1);
  });
  expect(patches[0]?.body.values?.['recording.mode']).toBe('never');
});

test("a camera's recording mode reset to a global never is not overwritten by the Events only preset", async () => {
  const user = sheetUser();
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: box.fetch });
  await client.updateSettings({ values: { 'recording.mode': 'never' } });
  await client.updateCameraSettings('gate', { values: { 'recording.mode': 'always' } });
  const { patches } = renderSettings(box);
  const { panel, form } = await openGate(user);
  await user.click(
    getResetButton(form, 'Recording mode', /^Use the global value for Recording mode/),
  );
  await user.click(within(grid(form)).getByRole('radio', { name: 'Events only' }));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  const body = cameraPatches(patches)[0]?.body;
  expect(body?.values ?? {}).not.toHaveProperty('recording.mode');
  expect(body?.inherit).toContain('recording.mode');
});

/*
 * Custom puts back the person's own grid, on a camera as on the global page:
 * the restore is a draft like any edit, so a camera's other rows stay inherited and Discard drops it.
 */
const presetRadio = (container: HTMLElement, name: string) =>
  within(within(container).getByRole('radiogroup', { name: 'Preset' })).getByRole('radio', {
    name,
  });

test("Custom on a camera puts back the camera's edit and leaves its other rows inherited", async () => {
  const user = sheetUser();
  const { patches } = renderSettings();
  const { panel, form } = await openGate(user);
  await upToHours(user, grid(form), /^Continuous, high quality/, '6');
  expect(presetRadio(grid(form), 'Custom')).toBeChecked();
  // Standard is the camera's Global here: another preset stands in for it.
  await user.click(presetRadio(grid(form), 'Saver'));
  expect(cell(grid(form), /^Continuous, high quality: Up to 12 h/)).toBeInTheDocument();

  await user.click(presetRadio(grid(form), 'Custom'));
  expect(cell(grid(form), /^Continuous, high quality: Up to 6 h/)).toBeInTheDocument();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  expect(cameraPatches(patches)[0]?.body).toEqual({
    values: { 'retention.cap_regular_hq': 6 },
    revision: expect.anything() as unknown,
  });
});

test('Discard after Custom puts the saved grid back', async () => {
  const user = sheetUser();
  const { patches } = renderSettings();
  const form = await retention();
  await upToHours(user, grid(form), /^Continuous, high quality/, '6');
  await user.click(presetRadio(grid(form), 'Standard'));
  await user.click(presetRadio(grid(form), 'Custom'));
  expect(cell(grid(form), /^Continuous, high quality: Up to 6 h/)).toBeInTheDocument();

  await user.click(screen.getByRole('button', { name: 'Discard' }));
  expect(cell(grid(form), /^Continuous, high quality: Max allocated/)).toBeInTheDocument();
  expect(presetRadio(grid(form), 'Standard')).toBeChecked();
  expect(patches).toHaveLength(0);
});

/*
 * Global on a camera's preset row: chosen while the camera holds none of the grid's paths, the cells showing what it
 * inherits. Pressing it takes every path the grid writes back to inheriting, as the cells' resets do, a draft the Save
 * bar counts. The global page has no Global. A line under it names the preset it inherits, "Global is Standard, set on
 * the Retention page", and that preset is not offered again beside it: picking it is following the global rows (Standard and Global read
 * as two choices on a camera, one of which could not be picked).
 */
test('a camera that inherits every row has Global chosen, names Standard under it and does not offer it twice; the global page has no Global', async () => {
  const user = userEvent.setup();
  renderSettings();
  const { form } = await openGate(user);
  const radios = within(grid(form)).getByRole('radiogroup', { name: 'Preset' });
  expect(
    within(radios)
      .getAllByRole('radio')
      .map((radio) => radio.closest('label')?.textContent),
  ).toEqual(['Global', 'Events only', 'Saver', 'Custom']);
  expect(presetRadio(grid(form), 'Global')).toBeChecked();
  expect(
    within(grid(form)).getByText('Global is Standard, set on the Retention page'),
  ).toBeVisible();

  window.location.hash = '#/settings/storage/retention';
  const page = grid(await retention());
  expect(
    within(within(page).getByRole('radiogroup', { name: 'Preset' })).queryByRole('radio', {
      name: 'Global',
    }),
  ).toBeNull();
  expect(
    within(within(page).getByRole('radiogroup', { name: 'Preset' }))
      .getAllByRole('radio')
      .map((radio) => radio.closest('label')?.textContent),
  ).toEqual(['Standard', 'Events only', 'Saver', 'Custom']);
  expect(presetRadio(page, 'Standard')).toBeChecked();
  expect(within(page).queryByText(/^Global is /)).toBeNull();
});

test('a camera under a global Saver names Saver under Global, and Standard is its own choice', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateSettings({
    // The global layer saved as Saver, as the Retention page's preset writes it.
    values: Object.fromEntries(draftsFor(presetGrid('saver'), presetGrid('standard'))),
  });
  renderSettings(box);
  const { form } = await openGate(user);
  const radios = within(grid(form)).getByRole('radiogroup', { name: 'Preset' });
  expect(
    within(radios)
      .getAllByRole('radio')
      .map((radio) => radio.closest('label')?.textContent),
  ).toEqual(['Global', 'Standard', 'Events only', 'Custom']);
  expect(presetRadio(grid(form), 'Global')).toBeChecked();
  expect(within(grid(form)).getByText('Global is Saver, set on the Retention page')).toBeVisible();
  await user.click(presetRadio(grid(form), 'Standard'));
  expect(presetRadio(grid(form), 'Standard')).toBeChecked();
});

test('Global on a camera with its own rows returns them to inheriting: Save sends them as inherit', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
    values: { 'retention.cap_regular_hq': 12, 'retention.cap_event_hq': 168 },
  });
  const { patches } = renderSettings(box);
  const { panel, form } = await openGate(user);
  expect(presetRadio(grid(form), 'Custom')).toBeChecked();
  expect(presetRadio(grid(form), 'Global')).not.toBeChecked();

  await user.click(presetRadio(grid(form), 'Global'));
  expect(presetRadio(grid(form), 'Global')).toBeChecked();
  expect(cell(grid(form), /^Continuous, high quality: Max allocated/)).toBeInTheDocument();
  expect(
    within(grid(form)).queryByRole('button', { name: /^Use the global value for/ }),
  ).toBeNull();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  expect(cameraPatches(patches)[0]?.body.inherit).toEqual([
    'retention.cap_regular_hq',
    'retention.cap_event_hq',
  ]);
  expect(cameraPatches(patches)[0]?.body.values).toBeUndefined();
});

test("a camera under a global Custom keeps four choices and says Global is the Retention page's rows", async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'retention.cap_regular_hq': 6 },
  });
  renderSettings(box);
  const { form } = await openGate(user);
  const radios = within(grid(form)).getByRole('radiogroup', { name: 'Preset' });
  expect(
    within(radios)
      .getAllByRole('radio')
      .map((radio) => radio.closest('label')?.textContent),
  ).toEqual(['Global', 'Standard', 'Events only', 'Saver']);
  expect(presetRadio(grid(form), 'Global')).toBeChecked();
  expect(
    within(grid(form)).getByText('Global is the rows set on the Retention page'),
  ).toBeVisible();
});

test('a row set back to its global rule by hand leaves Global chosen: no override', async () => {
  const user = sheetUser();
  renderSettings();
  const { panel, form } = await openGate(user);
  await upToHours(user, grid(form), /^Continuous, high quality/, '6');
  expect(presetRadio(grid(form), 'Global')).not.toBeChecked();
  await setRule(user, grid(form), /^Continuous, high quality/, 'Max allocated');
  expect(presetRadio(grid(form), 'Global')).toBeChecked();
  expect(within(panel).getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('a preset gives the camera its own rows; Global takes them back', async () => {
  const user = userEvent.setup();
  renderSettings();
  const { panel, form } = await openGate(user);
  await user.click(presetRadio(grid(form), 'Saver'));
  expect(presetRadio(grid(form), 'Saver')).toBeChecked();
  expect(presetRadio(grid(form), 'Global')).not.toBeChecked();

  // Standard is what the global layer has: it is Global's own choice, never a second one.
  expect(within(grid(form)).queryByRole('radio', { name: 'Standard' })).toBeNull();
  await user.click(presetRadio(grid(form), 'Global'));
  expect(presetRadio(grid(form), 'Global')).toBeChecked();
  expect(within(panel).getByRole('button', { name: 'Save' })).toBeDisabled();
});

test("Global leaves a camera's own never alone: the grid never makes a camera record", async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
    values: { 'recording.mode': 'never', 'retention.cap_regular_hq': 12 },
  });
  const { patches } = renderSettings(box);
  const { panel, form } = await openGate(user);
  await user.click(presetRadio(grid(form), 'Global'));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(cameraPatches(patches)).toHaveLength(1);
  });
  expect(cameraPatches(patches)[0]?.body.inherit).toEqual(['retention.cap_regular_hq']);
});
