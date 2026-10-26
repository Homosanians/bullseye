import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane, type MockControlPlane } from '../../api/mock';
import { getResetButton, resetButton, settingRow } from '../../test/settingReset';
import { Settings } from '../Settings';
import { alarmKinds, MOTION_HELP } from './EventKindSettings';

/*
 * The Record settings of the camera's alarm types (`events.record.<source>.<kind>`): the global
 * card on the Recording page and the same card in a camera's panel, where a type follows the global
 * value until the camera has its own. Status reports are always recorded and never listed.
 */

const MOTION = 'events.record.onvif_profile_t.motion';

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

async function kindsCard() {
  const form = await screen.findByRole('form', { name: 'Recording' });
  return within(form).findByRole('region', { name: 'Events' });
}

async function openCamera(user: ReturnType<typeof userEvent.setup>, name: string) {
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name }));
  const panel = await screen.findByRole('complementary', { name });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const form = await within(panel).findByRole('form', { name: `${name} settings` });
  const card = await within(form).findByRole('region', { name: 'Events' });
  return { panel, form, card };
}

beforeEach(() => {
  window.location.hash = '#/settings/recording';
});

test('the Recording page lists every alarm type the cameras sent, each recorded, and no status report', async () => {
  renderSettings();
  const card = await kindsCard();

  const headings = within(card)
    .getAllByRole('heading', { level: 3 })
    .map((heading) => heading.textContent);
  expect(headings).toContain('Event types');
  expect(headings).not.toContain('Camera status');
  // Gate sent its processor load, a restart and a clock sync: diagnostics, which have no switch.
  const names = within(card)
    .getAllByRole('checkbox')
    .map((box) => box.getAttribute('aria-label'))
    .filter((name) => name?.startsWith('Record '));
  expect(names).toEqual([
    'Record Motion',
    'Record Person',
    'Record Vehicle',
    'Record Tamper',
    'Record Cell motion',
    'Record Object left behind near the south loading bay gate',
  ]);
  expect(within(card).getByText(/status reports are always recorded/)).toBeInTheDocument();
  for (const kind of ['Motion', 'Person', 'Vehicle', 'Tamper']) {
    expect(within(card).getByRole('checkbox', { name: `Record ${kind}` })).toBeChecked();
  }
  // Motion carries the note about false alarms, and the card says that off means no notifications.
  expect(within(settingRow(card, 'Motion')).getByText(MOTION_HELP.global)).toBeInTheDocument();
  expect(MOTION_HELP.global).toContain('for all cameras');
  expect(within(card).getByText(/^An event type that is not recorded/)).toBeInTheDocument();
  expect(within(card).getByText(/no timeline marks and no notifications/)).toBeInTheDocument();
});

test('switching Motion off globally is saved as its own setting and offers the default back', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const card = await kindsCard();

  await user.click(within(card).getByRole('checkbox', { name: 'Record Motion' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(patches(calls).at(-1)).toContain(`"${MOTION}":false`);
  });
  await waitFor(() => {
    expect(getResetButton(card, 'Motion', /Reset Motion to default: on/)).toBeInTheDocument();
  });
  expect(within(card).getByRole('checkbox', { name: 'Record Motion' })).not.toBeChecked();
  expect(within(card).getByRole('checkbox', { name: 'Record Tamper' })).toBeChecked();
});

test('a camera says it uses the global value until it overrides, and the reset goes back to it', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now());
  await createApiClient({ fetch: box.fetch }).updateSettings({ values: { [MOTION]: false } });
  window.location.hash = '#/settings/cameras';
  const { calls } = renderSettings(box);
  const { card, panel } = await openCamera(user, 'Gate');

  const motion = () => settingRow(card, 'Motion');
  expect(within(motion()).getByText('Uses global (Off)')).toBeInTheDocument();
  expect(within(settingRow(card, 'Tamper')).getByText('Uses global (On)')).toBeInTheDocument();
  expect(resetButton(card, 'Motion')).toBeNull();
  // On a camera, Motion's note speaks of this camera.
  expect(within(motion()).getByText(MOTION_HELP.camera)).toBeInTheDocument();
  expect(MOTION_HELP.camera).toContain('for this camera');

  // The override: Motion on for this camera only.
  await user.click(within(card).getByRole('checkbox', { name: 'Record Motion' }));
  expect(within(motion()).queryByText(/Uses global/)).toBeNull();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls).at(-1)).toContain(`devices/gate/settings`);
  });
  expect(patches(calls).at(-1)).toContain(`"${MOTION}":true`);
  await waitFor(() => {
    expect(
      getResetButton(card, 'Motion', 'Use the global value for Motion: off'),
    ).toBeInTheDocument();
  });

  // The reset: back to the global value, which says so again.
  await user.click(getResetButton(card, 'Motion'));
  expect(within(motion()).getByText('Uses global (Off)')).toBeInTheDocument();
  expect(within(card).getByRole('checkbox', { name: 'Record Motion' })).not.toBeChecked();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(patches(calls).at(-1)).toContain(`"inherit":["${MOTION}"]`);
  });
});

test('an alarm type no camera has sent is not listed', async () => {
  renderSettings();
  const card = await kindsCard();
  await within(card).findByRole('checkbox', { name: 'Record Motion' });
  expect(within(card).queryByRole('checkbox', { name: 'Record Line crossing' })).toBeNull();
});

test('the alarm types are labelled and ordered by the shared event words, two sources kept apart, and status left out', () => {
  const classes = new Map([
    ['onvif_profile_t.vendor.Monitoring/ProcessorUsage', 'status' as const],
    ['onvif_profile_t.motion', 'alarm' as const],
    ['onvif_profile_m.person', 'alarm' as const],
    ['onvif_profile_t.person', 'alarm' as const],
  ]);
  const kinds = alarmKinds(
    [
      { source: 'onvif_profile_t', kind: 'vendor.Monitoring/ProcessorUsage' },
      { source: 'onvif_profile_m', kind: 'person' },
      { source: 'onvif_profile_t', kind: 'motion' },
      { source: 'onvif_profile_t', kind: 'person' },
    ],
    classes,
  );

  expect(kinds.map((kind) => kind.label)).toEqual([
    'Motion',
    'Person (analytics)',
    'Person (alarm)',
  ]);
});
