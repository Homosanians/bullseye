import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane, type MockControlPlane } from '../../api/mock';
import { getResetButton, resetButton, settingRow } from '../../test/settingReset';
import { Settings } from '../Settings';
import { MOTION_HELP } from './EventKindSettings';

/*
 * The Event types table: Detect (`events.record.<source>.<kind>`), on the Events page and in a
 * camera's panel, where a row follows the global value until the camera has its own. Status reports
 * are always recorded and never listed. Alerts and kept footage are the filters' (F8 item 7).
 */

const MOTION = 'events.record.onvif_profile_t.motion';
const TAMPER = 'events.record.onvif_profile_t.tamper';
const INPUT = 'events.record.onvif_profile_t.io_input';
const TOO_DARK = 'events.record.onvif_profile_t.vendor.VideoSource/ImageTooDark/ImagingService';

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

function renderSettings(box: MockControlPlane = createMockControlPlane(Date.now())) {
  const calls: string[] = [];
  const fetch: Fetch = (input, init) => {
    const method = init?.method ?? 'GET';
    calls.push(`${method} ${input} ${typeof init?.body === 'string' ? init.body : ''}`.trim());
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed />
    </ApiContext>,
  );
  return { calls, box };
}

const patches = (calls: string[]) => calls.filter((call) => call.startsWith('PATCH'));

/** The values of the last PATCH. */
function lastValues(calls: string[]): Record<string, unknown> {
  const body =
    patches(calls)
      .at(-1)
      ?.replace(/^PATCH \S+ /, '') ?? '{}';
  return (JSON.parse(body) as { values?: Record<string, unknown> }).values ?? {};
}

/** The Event types card of Settings › Events. */
async function eventsCard() {
  const form = await screen.findByRole('form', { name: 'Events' });
  const card = await within(form).findByRole('region', { name: 'Event types' });
  await within(card).findByRole('checkbox', { name: 'Detect Motion' });
  return card;
}

async function openCamera(user: ReturnType<typeof userEvent.setup>, name: string) {
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name }));
  const panel = await screen.findByRole('complementary', { name });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const form = await within(panel).findByRole('form', { name: `${name} settings` });
  const card = await within(form).findByRole('region', { name: 'Events' });
  await within(card).findByRole('checkbox', { name: 'Detect Motion' });
  return { panel, form, card };
}

const box = (card: HTMLElement, name: string) => within(card).getByRole('checkbox', { name });

beforeEach(() => {
  window.location.hash = '#/settings/events';
});

test('the Events page has one table: a group per camera source, the kinds seen and known, Detect only, and no status report', async () => {
  renderSettings();
  const card = await eventsCard();
  const table = within(card).getByRole('group', { name: 'Event types' });

  // One header row for every group: Type and Detect. The Alert and Keep footage columns are the
  // filters' now (F8 item 7): "Camera alarms" on the Events page, a link under the table.
  expect(table.firstElementChild?.textContent).toBe('TypeDetect');
  expect(within(table.firstElementChild as HTMLElement).queryAllByRole('button')).toHaveLength(0);
  expect(within(table).queryByRole('checkbox', { name: /^(Alert|Keep footage) / })).toBeNull();
  expect(within(table).queryByRole('link', { name: /^By rule/ })).toBeNull();
  const titleTip = within(card).getByRole('button', { name: 'More about Event types' });
  expect(titleTip).toHaveAccessibleDescription(/Detect: /);
  expect(titleTip).toHaveAccessibleDescription(
    /Alerts and kept footage: the filters on the Events page/,
  );
  expect(
    within(card).getByRole('link', { name: 'the filters on the Events page' }),
  ).toHaveAttribute('href', '#/events');

  // A group per source, never merged, each folding under its chevron; Bullseye's own come after the camera's.
  const folds = within(card)
    .getAllByRole('button', { name: /^Fold / })
    .map((button) => button.getAttribute('aria-label'));
  expect(folds).toEqual([
    'Fold Camera alarms',
    'Fold Camera analytics',
    'Fold Bullseye detections',
    'Fold Bullseye motion',
  ]);

  // Seen kinds (Cell motion), and the known ones no camera sent yet (Line crossing); no status.
  expect(box(table, 'Detect Cell motion')).toBeChecked();
  expect(box(table, 'Detect Line crossing')).toBeChecked();
  expect(within(table).queryByText('CPU usage')).toBeNull();
  expect(within(table).queryByText('Restart')).toBeNull();
  expect(box(table, 'Detect all Camera alarms')).toBeChecked();

  // Motion's long note is in its (i).
  expect(
    within(settingRow(card, 'Motion')).getByRole('button', { name: 'More about Motion' }),
  ).toBeInTheDocument();
  expect(MOTION_HELP.global).toContain('for all cameras');
  expect(within(card).getByText(/status reports .* are always recorded/)).toBeInTheDocument();
});
test("each kind's row leads with its glyph before its name, a source's group row with none", async () => {
  renderSettings();
  const card = await eventsCard();
  const table = within(card).getByRole('group', { name: 'Event types' });
  const rowOf = (name: string) => box(table, name).closest<HTMLElement>('[data-setting-row]');
  const person = rowOf('Detect Person')?.querySelector('[data-kind-icon]');
  expect(person).toHaveAttribute('data-kind-icon', 'person');
  expect(person?.querySelector('svg.lucide-kind-person-walking')).not.toBeNull();
  expect(rowOf('Detect Tamper')?.querySelector('[data-kind-icon]')).toHaveAttribute(
    'data-kind-icon',
    'tamper',
  );
  // Bullseye's plain motion is never drawn: its row keeps the glyph's room.
  expect(rowOf('Detect Motion, Bullseye motion')?.querySelector('[data-kind-icon]')).not.toBeNull();
  // The groups (sources) have none.
  for (const fold of within(table).getAllByRole('button', { name: /^Fold / })) {
    expect(fold.parentElement?.querySelector('[data-kind-icon], [data-kind-room]')).toBeNull();
  }
});

test('unticking Detect saves that kind off alone: no list of alerts goes with it', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const card = await eventsCard();

  await user.click(box(card, 'Detect Motion'));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(1);
  });
  expect(lastValues(calls)).toEqual({ [MOTION]: false });

  await user.click(box(card, 'Detect Motion'));
  await user.click(box(card, 'Detect Tamper'));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(2);
  });
  expect(lastValues(calls)).toEqual({ [MOTION]: true, [TAMPER]: false });
});
test('ticking a box and back is no change, and a kind no camera sent saves only when switched off', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const card = await eventsCard();

  await user.click(box(card, 'Detect Audio alarm'));
  await user.click(box(card, 'Detect Audio alarm'));
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();

  await user.click(box(card, 'Detect Audio alarm'));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(1);
  });
  expect(lastValues(calls)).toEqual({ 'events.record.onvif_profile_t.audio_alarm': false });
});

test('input signal starts with Detect off by default, and ticking it saves on', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const card = await eventsCard();

  // Off by default, with no mark or reset: the value is the default's, not one stored here.
  expect(box(card, 'Detect Input signal')).not.toBeChecked();
  expect(
    within(settingRow(card, 'Input signal')).queryByRole('button', { name: /^Use / }),
  ).toBeNull();
  expect(box(card, 'Detect all Camera alarms')).toHaveProperty('indeterminate', true);
  expect(box(card, 'Detect Motion')).toBeChecked();
  expect(box(card, 'Detect Tamper')).toBeChecked();

  // Ticking and back is no change.
  await user.click(box(card, 'Detect Input signal'));
  await user.click(box(card, 'Detect Input signal'));
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();

  await user.click(box(card, 'Detect Input signal'));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(1);
  });
  expect(lastValues(calls)).toEqual({ [INPUT]: true });
  await waitFor(() => {
    expect(box(card, 'Detect Input signal')).toBeChecked();
  });
});

test('a vendor type a camera sent with Detect off has a row, unticked from the default, and ticking it saves on', async () => {
  const user = userEvent.setup();
  const mock = createMockControlPlane(Date.now());
  // Off by default, so it makes no event: only its row tells that the gate sent it.
  expect(
    mock.cameraSays({
      id: 'too-dark-1',
      source: 'onvif_profile_t',
      kind: 'vendor.VideoSource/ImageTooDark/ImagingService',
      cameraId: 'gate',
      severity: 'info',
      start: new Date(Date.now() - 60_000).toISOString(),
      end: new Date(Date.now() - 56_000).toISOString(),
      message: 'Gate: too dark',
    }),
  ).toBe(false);

  const { calls } = renderSettings(mock);
  const card = await eventsCard();
  const [row] = await within(card).findAllByRole('checkbox', { name: /^Detect .*dark/i });
  if (row === undefined) throw new Error('no row for the too-dark type');
  expect(row).not.toBeChecked();

  await user.click(row);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(1);
  });
  expect(lastValues(calls)).toEqual({ [TOO_DARK]: true });
});

test('a camera follows the global values until it overrides, and each reset goes back to them', async () => {
  const user = userEvent.setup();
  const box0 = createMockControlPlane(Date.now());
  await createApiClient({ fetch: box0.fetch }).updateSettings({ values: { [MOTION]: false } });
  window.location.hash = '#/settings/cameras';
  const { calls } = renderSettings(box0);
  const { card, panel } = await openCamera(user, 'Gate');

  expect(box(card, 'Detect Motion')).not.toBeChecked();
  expect(box(card, 'Detect Tamper')).toBeChecked();
  expect(resetButton(card, 'Motion')).toBeNull();
  expect(
    within(card).getByRole('link', { name: 'the filters on the Events page' }),
  ).toBeInTheDocument();

  // Detect Motion here: this camera's own.
  await user.click(box(card, 'Detect Motion'));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls).at(-1)).toContain('devices/gate/settings');
  });
  expect(lastValues(calls)).toEqual({ [MOTION]: true });
  await waitFor(() => {
    expect(
      getResetButton(card, 'Motion', 'Use the global value for Motion: off'),
    ).toBeInTheDocument();
  });

  // Back to the global value.
  await user.click(getResetButton(card, 'Motion'));
  expect(box(card, 'Detect Motion')).not.toBeChecked();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls).at(-1)).toContain('"inherit":[');
  });
  expect(patches(calls).at(-1)).toContain(MOTION);
});
const OUR_MOTION = 'events.record.server_motion.motion';
const OUR_PERSON = 'events.record.server_analytics.person';

/** The rows of one group of the tree, by their Detect boxes' names. */
const rowsOfGroup = (table: HTMLElement, group: string) =>
  within(table)
    .getAllByRole('checkbox', { name: new RegExp(`^Detect .*, ${group}$`) })
    .map((input) => input.getAttribute('aria-label'));

test("Bullseye's motion and each label of its detector are groups of their own on the Events page, and unticking one saves it off", async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const card = await eventsCard();
  const table = within(card).getByRole('group', { name: 'Event types' });

  expect(rowsOfGroup(table, 'Bullseye motion')).toEqual(['Detect Motion, Bullseye motion']);
  expect(rowsOfGroup(table, 'Bullseye detections')).toEqual([
    'Detect Person, Bullseye detections',
    'Detect Vehicle, Bullseye detections',
    'Detect Animal, Bullseye detections',
  ]);
  // Bullseye's motion events start off; every label starts on.
  expect(box(table, 'Detect Motion, Bullseye motion')).not.toBeChecked();
  expect(box(table, 'Detect Person, Bullseye detections')).toBeChecked();
  expect(
    within(table).getByRole('button', { name: 'More about Motion, Bullseye motion' }),
  ).toBeInTheDocument();

  await user.click(box(table, 'Detect Person, Bullseye detections'));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(1);
  });
  expect(lastValues(calls)[OUR_PERSON]).toBe(false);
  // The camera's own person is a setting of its own and stays as it was.
  expect(lastValues(calls)['events.record.onvif_profile_m.person']).toBeUndefined();
  expect(box(card, 'Detect Person')).toBeChecked();
});

test("on a camera whose detector is on, Bullseye's motion starts unticked, its labels follow the camera's, and switching it on is the camera's own", async () => {
  const user = userEvent.setup();
  const box0 = createMockControlPlane(Date.now());
  await createApiClient({ fetch: box0.fetch }).updateCameraSettings('gate', {
    values: { 'detection.enabled': true, 'detection.labels': ['person', 'vehicle'] },
  });
  window.location.hash = '#/settings/cameras';
  const { calls } = renderSettings(box0);
  const { card, panel } = await openCamera(user, 'Gate');
  const table = within(card).getByRole('group', { name: 'Event types' });

  expect(rowsOfGroup(table, 'Bullseye detections')).toEqual([
    'Detect Person, Bullseye detections',
    'Detect Vehicle, Bullseye detections',
  ]);
  expect(box(table, 'Detect Motion, Bullseye motion')).not.toBeChecked();

  await user.click(box(table, 'Detect Motion, Bullseye motion'));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls).at(-1)).toContain('devices/gate/settings');
  });
  expect(lastValues(calls)[OUR_MOTION]).toBe(true);
  // Its reset says what the camera returns to, which follows its own detector: off.
  const reset = await within(table).findByRole('button', {
    name: 'Use the global value for Motion, Bullseye motion: off',
  });
  await user.click(reset);
  expect(box(table, 'Detect Motion, Bullseye motion')).not.toBeChecked();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls).at(-1)).toContain(`"inherit":["${OUR_MOTION}"]`);
  });
  const stored = await createApiClient({ fetch: box0.fetch }).getCameraSettings('gate');
  expect(stored.values.find((value) => value.path === OUR_MOTION)?.value).toBe(false);
  expect(box(table, 'Detect Motion, Bullseye motion')).not.toBeChecked();
});

test("Bullseye's rows are Detect only: unticking a label's Detect saves it off and nothing else", async () => {
  const user = userEvent.setup();
  const box0 = createMockControlPlane(Date.now());
  const api = createApiClient({ fetch: box0.fetch });
  await api.updateSettings({ values: { 'detection.labels': ['person', 'vehicle'] } });
  const { calls } = renderSettings(box0);
  const card = await eventsCard();
  const ours = within(card).getByRole('group', { name: 'Event types' });

  // No Keep footage box and no "By rule": their footage and alerts are the filters' rules now.
  expect(within(ours).queryByRole('checkbox', { name: /^Keep footage / })).toBeNull();
  expect(within(ours).queryByRole('link', { name: /^By rule/ })).toBeNull();

  await user.click(box(ours, 'Detect Person, Bullseye detections'));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(1);
  });
  expect(lastValues(calls)).toEqual({ [OUR_PERSON]: false });
});
test("on the global page, Bullseye's motion resets to what the global detector gives it", async () => {
  const user = userEvent.setup();
  const box0 = createMockControlPlane(Date.now());
  await createApiClient({ fetch: box0.fetch }).updateSettings({
    values: { 'detection.enabled': true, [OUR_MOTION]: true },
  });
  renderSettings(box0);
  const card = await eventsCard();
  const ours = within(card).getByRole('group', { name: 'Event types' });

  expect(box(ours, 'Detect Motion, Bullseye motion')).toBeChecked();
  await user.click(
    within(ours).getByRole('button', { name: 'Reset Motion, Bullseye motion to default: off' }),
  );
  expect(box(ours, 'Detect Motion, Bullseye motion')).not.toBeChecked();
});

const tipOf = (table: HTMLElement, group: string) =>
  within(table).getByRole('button', { name: `More about ${group}` });

test('each group says in its (i) where its events come from', async () => {
  renderSettings();
  const card = await eventsCard();
  const table = within(card).getByRole('group', { name: 'Event types' });

  expect(tipOf(table, 'Camera alarms')).toHaveAccessibleDescription(
    'Sent by the camera over ONVIF (Profile T alarms, or Profile S events).',
  );
  expect(tipOf(table, 'Camera analytics')).toHaveAccessibleDescription(
    "The camera's own analytics, over ONVIF Profile M.",
  );
  expect(tipOf(table, 'Bullseye detections')).toHaveAccessibleDescription(
    'Found by Bullseye on the server.',
  );
  expect(tipOf(table, 'Bullseye motion')).toHaveAccessibleDescription(
    'Found by Bullseye on the server.',
  );
});

test("in a camera's panel the (i) also says whether this camera offers the profile, as read from it", async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  renderSettings();
  const { card, panel } = await openCamera(user, 'Gate');
  const table = within(card).getByRole('group', { name: 'Event types' });

  // Gate says it offers Profiles S and T, and not M.
  await waitFor(() => {
    expect(tipOf(table, 'Camera alarms')).toHaveAccessibleDescription(
      /^Sent by the camera over ONVIF .* This camera offers Profile T\.$/,
    );
  });
  expect(tipOf(table, 'Camera analytics')).toHaveAccessibleDescription(
    /^The camera's own analytics, over ONVIF Profile M\. This camera does not offer Profile M\.$/,
  );
  expect(tipOf(table, 'Bullseye motion')).toHaveAccessibleDescription(
    'Found by Bullseye on the server.',
  );

  expect(panel).toBeVisible();
});

test('a camera that sends no events says so in the (i), and one not read yet says that', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  renderSettings();
  const { card } = await openCamera(user, 'Hall');
  const table = within(card).getByRole('group', { name: 'Event types' });
  await waitFor(() => {
    expect(tipOf(table, 'Camera analytics')).toHaveAccessibleDescription(
      / This camera sends no events\.$/,
    );
  });
  // Gantry was added a moment ago: the box has not read it, which is not "does not offer".
  await user.click(screen.getByRole('button', { name: 'Close' }));
  const gantry = await openCamera(user, 'Gantry');
  const gantryTable = within(gantry.card).getByRole('group', { name: 'Event types' });
  await waitFor(() => {
    expect(tipOf(gantryTable, 'Camera alarms')).toHaveAccessibleDescription(
      / Not read from this camera yet\.$/,
    );
  });
});

test('Recording keeps pre-roll, post-roll and the longest event, and no event types', async () => {
  window.location.hash = '#/settings/recording';
  renderSettings();
  const form = await screen.findByRole('form', { name: 'Recording' });
  await within(form).findByRole('spinbutton', { name: 'Longest event' });
  expect(within(form).getByRole('spinbutton', { name: 'Pre-roll' })).toBeInTheDocument();
  expect(within(form).getByRole('spinbutton', { name: 'Post-roll' })).toBeInTheDocument();
  expect(within(form).queryByRole('group', { name: 'Event types' })).toBeNull();
});
