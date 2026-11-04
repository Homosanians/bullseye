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
 * The Event types table: Detect (`events.record.<source>.<kind>`) and Alert (the row's place in
 * `events.counted`), on the Recording page and in a camera's panel, where a row follows the global
 * value until the camera has its own. Status reports are always recorded and never listed.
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

test('the Events page has one table: a group per camera source, the kinds seen and known, Detect and Alert, and no status report', async () => {
  renderSettings();
  const card = await eventsCard();
  const table = within(card).getByRole('group', { name: 'Event types' });

  // One header row for every group: Type, Detect, Keep (footage), Alert; each header once.
  // The headers are words only; the title's (i) explains the three columns.
  expect(table.firstElementChild?.textContent).toBe('TypeDetectKeepAlert');
  expect(within(table.firstElementChild as HTMLElement).queryAllByRole('button')).toHaveLength(0);
  const titleTip = within(card).getByRole('button', { name: 'More about Event types' });
  for (const column of ['Detect', 'Keep', 'Alert']) {
    expect(titleTip).toHaveAccessibleDescription(new RegExp(`${column}: `));
  }
  // No line of words under the table.
  expect(within(card).queryByText(/^Alert is set/)).toBeNull();
  expect(within(card).queryByText(/^Alert follows/)).toBeNull();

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

  // The defaults: detections and tamper alert, plain motion does not.
  expect(box(table, 'Alert Person')).toBeChecked();
  expect(box(table, 'Alert Line crossing')).toBeChecked();
  expect(box(table, 'Alert Tamper')).toBeChecked();
  expect(box(table, 'Alert Motion')).not.toBeChecked();
  expect(box(table, 'Alert all Camera analytics')).toBeChecked();
  expect(box(table, 'Alert all Camera alarms')).toHaveProperty('indeterminate', true);
  expect(box(table, 'Detect all Camera alarms')).toBeChecked();

  // A camera row's footage is kept exactly when it alerts (one stored fact): shown, set by Alert.
  expect(box(table, 'Keep footage Person')).toBeChecked();
  expect(box(table, 'Keep footage Person')).toBeDisabled();
  expect(box(table, 'Keep footage Motion')).not.toBeChecked();
  expect(box(table, 'Keep footage all Camera alarms')).toBeDisabled();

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

test('unticking one kind of a source that alerts on every kind writes its other kinds and keeps the rest of the list', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const card = await eventsCard();

  await user.click(box(card, 'Alert Person'));
  expect(box(card, 'Alert all Camera analytics')).toHaveProperty('indeterminate', true);
  await user.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(patches(calls)).toHaveLength(1);
  });
  const counted = lastValues(calls)['events.counted'] as { source: string; kind?: string }[];
  expect(
    counted.filter((item) => item.source === 'onvif_profile_m').map((item) => item.kind),
  ).toEqual(expect.arrayContaining(['vehicle', 'face', 'plate', 'line_cross', 'intrusion']));
  expect(counted).not.toContainEqual({ source: 'onvif_profile_m', kind: 'person' });
  expect(counted).not.toContainEqual({ source: 'onvif_profile_m' });
  // The tamper entry and Bullseye's own source, which has no rows yet, stay as they were.
  expect(counted).toContainEqual({ source: 'onvif_profile_t', kind: 'tamper' });
  expect(counted).toContainEqual({ source: 'server_analytics' });

  // All again: the whole source, kinds a camera sends later too.
  await user.click(box(card, 'Alert all Camera analytics'));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(2);
  });
  expect(lastValues(calls)['events.counted']).toContainEqual({ source: 'onvif_profile_m' });
});

test('Alert ticks Detect, unticking Detect clears Alert, and unticking Detect of a kind that does not alert leaves the list alone', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const card = await eventsCard();

  await user.click(box(card, 'Detect Motion'));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(1);
  });
  expect(lastValues(calls)).toEqual({ [MOTION]: false });

  await user.click(box(card, 'Alert Motion'));
  expect(box(card, 'Detect Motion')).toBeChecked();
  await user.click(box(card, 'Detect Tamper'));
  expect(box(card, 'Alert Tamper')).not.toBeChecked();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(2);
  });
  const values = lastValues(calls);
  expect(values[MOTION]).toBe(true);
  expect(values[TAMPER]).toBe(false);
  expect(values['events.counted']).toContainEqual({ source: 'onvif_profile_t', kind: 'motion' });
  expect(values['events.counted']).not.toContainEqual({
    source: 'onvif_profile_t',
    kind: 'tamper',
  });
});

test('ticking a box and back is no change, and a kind no camera sent saves only when switched off', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const card = await eventsCard();

  await user.click(box(card, 'Alert Person'));
  await user.click(box(card, 'Alert Person'));
  await user.click(box(card, 'Detect Audio alarm'));
  await user.click(box(card, 'Detect Audio alarm'));
  expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();

  await user.click(box(card, 'Detect Audio alarm'));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(1);
  });
  // It did not alert, so the list is left alone.
  expect(lastValues(calls)).toEqual({ 'events.record.onvif_profile_t.audio_alarm': false });
});

test('input signal starts with Detect off by default, and ticking it saves on', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const card = await eventsCard();

  // Off by default, with no mark or reset: the value is the default's, not one stored here.
  expect(box(card, 'Detect Input signal')).not.toBeChecked();
  expect(box(card, 'Alert Input signal')).not.toBeChecked();
  expect(
    within(settingRow(card, 'Input signal')).queryByRole('button', { name: /^Use / }),
  ).toBeNull();
  expect(box(card, 'Detect all Camera alarms')).toHaveProperty('indeterminate', true);
  expect(box(card, 'Detect Motion')).toBeChecked();
  expect(box(card, 'Detect Tamper')).toBeChecked();

  // Ticking and back is no change.
  await user.click(box(card, 'Detect Input signal'));
  await user.click(box(card, 'Detect Input signal'));
  expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();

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

test('Alert on input signal ticks its Detect on too', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const card = await eventsCard();

  await user.click(box(card, 'Alert Input signal'));
  expect(box(card, 'Detect Input signal')).toBeChecked();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(1);
  });
  const values = lastValues(calls);
  expect(values[INPUT]).toBe(true);
  expect(values['events.counted']).toContainEqual({ source: 'onvif_profile_t', kind: 'io_input' });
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
  // Following the global list shows nothing: no mark and no reset by the title.
  expect(within(card).queryByText(/^Alert follows/)).toBeNull();
  expect(
    within(card).queryByRole('button', { name: /^Use the global value for Alert/ }),
  ).toBeNull();
  // It is read out with the Alert boxes instead.
  expect(box(card, 'Alert Motion')).toHaveAccessibleDescription(/^Follows the global setting/);

  // Alert Motion here: Detect follows, and both are this camera's own.
  await user.click(box(card, 'Alert Motion'));
  expect(box(card, 'Detect Motion')).toBeChecked();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls).at(-1)).toContain('devices/gate/settings');
  });
  const values = lastValues(calls);
  expect(values[MOTION]).toBe(true);
  expect(values['events.counted']).toContainEqual({ source: 'onvif_profile_t', kind: 'motion' });
  await waitFor(() => {
    expect(
      getResetButton(card, 'Motion', 'Use the global value for Motion: off'),
    ).toBeInTheDocument();
  });
  // The camera's own list: its reset sits on the title's line, with no line of words.
  expect(
    within(card).getByRole('button', { name: /^Use the global value for Alert/ }),
  ).toBeInTheDocument();
  expect(within(card).queryByText(/^Alert is set/)).toBeNull();

  // Back to the global values.
  await user.click(getResetButton(card, 'Motion'));
  await user.click(within(card).getByRole('button', { name: /^Use the global value for Alert/ }));
  expect(box(card, 'Detect Motion')).not.toBeChecked();
  expect(box(card, 'Alert Motion')).not.toBeChecked();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls).at(-1)).toContain('"inherit":[');
  });
  expect(patches(calls).at(-1)).toContain(MOTION);
  expect(patches(calls).at(-1)).toContain('events.counted');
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

test("Bullseye's rows keep footage rather than alert, and unticking and reticking a label's Detect leaves every label's footage kept, those added later too", async () => {
  const user = userEvent.setup();
  const box0 = createMockControlPlane(Date.now());
  const api = createApiClient({ fetch: box0.fetch });
  await api.updateSettings({ values: { 'detection.labels': ['person', 'vehicle'] } });
  const { calls } = renderSettings(box0);
  const card = await eventsCard();
  const ours = within(card).getByRole('group', { name: 'Event types' });

  // Their Keep footage is a box; their Alert is no box but "By zone", a link to the zones.
  expect(box(ours, 'Keep footage Person, Bullseye detections')).toBeChecked();
  expect(box(ours, 'Keep footage Person, Bullseye detections')).toBeEnabled();
  expect(within(ours).queryByRole('checkbox', { name: /^Alert .*Bullseye/ })).toBeNull();
  const byZone = within(ours).getAllByRole('link', { name: /^By zone/ });
  expect(byZone.map((link) => link.getAttribute('aria-label'))).toEqual([
    'By zone, Bullseye detections',
    'By zone, Person, Bullseye detections',
    'By zone, Vehicle, Bullseye detections',
    'By zone, Bullseye motion',
    'By zone, Motion, Bullseye motion',
  ]);
  // On the global page the zones are each camera's: the link goes to the cameras.
  for (const link of byZone) expect(link).toHaveAttribute('href', '#/settings/cameras');

  await user.click(box(ours, 'Detect Vehicle, Bullseye detections'));
  expect(box(ours, 'Keep footage Vehicle, Bullseye detections')).not.toBeChecked();
  await user.click(box(ours, 'Detect Vehicle, Bullseye detections'));
  await user.click(box(ours, 'Detect Person, Bullseye detections'));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(1);
  });
  expect(lastValues(calls)[OUR_PERSON]).toBe(false);
  expect(lastValues(calls)['events.counted']).toBeUndefined();

  // A label the detector looks for again still has its footage kept: the list still names the whole source.
  await api.updateSettings({ values: { 'detection.labels': ['person', 'vehicle', 'animal'] } });
  const counted = (await api.getSettings()).values.find((value) => value.path === 'events.counted');
  expect(counted?.value).toContainEqual({ source: 'server_analytics' });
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
    'Found by Bullseye on the box.',
  );
  expect(tipOf(table, 'Bullseye motion')).toHaveAccessibleDescription(
    'Found by Bullseye on the box.',
  );
});

test("in a camera's panel the (i) also says whether this camera offers the profile, as read from it, and By zone opens its zones", async () => {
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
    'Found by Bullseye on the box.',
  );

  for (const link of within(table).getAllByRole('link', { name: /^By zone/ })) {
    expect(link).toHaveAttribute('href', '#/settings/cameras/gate/zones');
  }
  // In the panel it opens the camera's Zones tab in place.
  await user.click(within(table).getByRole('link', { name: 'By zone, Bullseye motion' }));
  expect(await within(panel).findByRole('tab', { name: 'Zones', selected: true })).toBeVisible();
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
