import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane, type MockControlPlane } from '../../api/mock';
import type { Me, PushDevice } from '../../api/types';
import { AsAdmin, ADMIN_ME } from '../../test/asAdmin';
import { Settings } from '../Settings';
import { MailServerCard } from './MailServerCard';
import { NotificationMatrixCard, PushDevicesCard } from './NotificationsSection';

/*
 * The Notifications page against the mocked box. What the browser can do (push, a service worker)
 * is not in jsdom: `pushSetup` is replaced, and its own test covers the browser calls.
 */

const push = vi.hoisted(() => ({
  state: 'off',
  turnOn: vi.fn(),
  turnOff: vi.fn(),
  device: null as string | null,
}));

vi.mock('../../push/pushSetup', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../push/pushSetup')>();
  return {
    ...actual,
    pushState: () => Promise.resolve(push.state),
    thisDeviceId: () => push.device,
    turnOnPush: push.turnOn,
    turnOffPush: push.turnOff,
  };
});

const LIVE_ONLY: Me = {
  ...ADMIN_ME,
  id: 'ben',
  name: 'Ben',
  isAdmin: false,
  level: 'custom',
  permissions: ['live'],
};

beforeEach(() => {
  push.state = 'off';
  push.device = null;
  push.turnOn.mockReset();
  push.turnOff.mockReset();
  window.location.hash = '#/settings/notifications';
});

afterEach(() => {
  window.location.hash = '';
});

function setup(options: { as?: 'live'; me?: Me } = {}) {
  const box: MockControlPlane = createMockControlPlane(
    Date.now(),
    options.as ? { as: options.as } : {},
  );
  const bodies: string[] = [];
  const fetch: Fetch = (input, init) => {
    if (init?.method && init.method !== 'GET')
      bodies.push(
        `${init.method} ${input.replace(/^api\/v1\//, '')} ${typeof init.body === 'string' ? init.body : ''}`,
      );
    return box.fetch(input, init);
  };
  const api = createApiClient({ fetch });
  return { api, box, bodies, me: options.me ?? ADMIN_ME };
}

function show(ui: React.ReactNode, harness: ReturnType<typeof setup>) {
  return render(
    <ApiContext value={harness.api}>
      <AsAdmin me={harness.me}>{ui}</AsAdmin>
    </ApiContext>,
  );
}

const STORED_DEVICE: PushDevice = {
  id: 'x',
  label: 'x',
  createdAt: '',
  lastDeliveredAt: null,
  failing: false,
};

async function addDevice(api: ApiClient) {
  return api.addPushDevice({
    endpoint: 'https://push.example/one',
    keys: { p256dh: 'a', auth: 'b' },
    label: 'Chrome on Android',
  });
}

test('the matrix shows camera rows to everyone, the recorder row to all and storage to admins only', async () => {
  const admin = setup();
  show(<NotificationMatrixCard />, admin);

  expect(await screen.findByRole('button', { name: 'Push for Camera offline' })).toBeVisible();
  expect(screen.getByRole('button', { name: 'Push for Storage problem' })).toBeVisible();
  expect(screen.getByRole('heading', { name: 'Server' })).toBeVisible();
  // The groups of Search: the camera's alarms and its analytics, never merged.
  expect(screen.getByRole('heading', { name: 'Camera alarms' })).toBeVisible();
  expect(screen.getByRole('heading', { name: 'Camera analytics' })).toBeVisible();
  document.body.innerHTML = '';

  const user = setup({ as: 'live', me: LIVE_ONLY });
  show(<NotificationMatrixCard />, user);

  expect(await screen.findByRole('button', { name: 'Push for Camera offline' })).toBeVisible();
  expect(screen.queryByRole('button', { name: 'Push for Storage problem' })).toBeNull();
  expect(screen.getByRole('heading', { name: 'Server' })).toBeVisible();
  const recorder = screen.getByRole('button', { name: 'Push for Recorder not answering' });
  expect(recorder).toHaveAttribute('aria-pressed', 'false');
});

test('an unavailable toggle is greyed and its tip says why', async () => {
  show(<NotificationMatrixCard />, setup());

  const bell = await screen.findByRole('button', { name: 'Push for Camera offline' });
  const envelope = screen.getByRole('button', { name: 'E-mail for Camera offline' });

  expect(bell).toBeDisabled();
  expect(envelope).toBeDisabled();
  expect(
    screen.getByRole('button', { name: 'More about Camera offline' }),
  ).toHaveAccessibleDescription(/No device is subscribed to push\./);
});

test('saving the matrix sends every row and the camera filter', async () => {
  const harness = setup();
  await addDevice(harness.api);
  const user = userEvent.setup();
  show(<NotificationMatrixCard />, harness);

  const comes = await screen.findByRole('button', { name: 'Push for Camera back online' });
  await waitFor(() => {
    expect(comes).toBeEnabled();
  });
  const before = comes.getAttribute('aria-pressed');
  await user.click(comes);
  expect(comes).toHaveAttribute('aria-pressed', before === 'true' ? 'false' : 'true');
  await user.click(screen.getByRole('radio', { name: 'Only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(harness.bodies.some((line) => line.startsWith('PUT notifications/rules'))).toBe(true);
  });
  const line = harness.bodies.find((one) => one.startsWith('PUT notifications/rules')) ?? '';
  const body = JSON.parse(line.slice(line.indexOf('{'))) as {
    rules: { trigger: string; push: boolean; email: boolean }[];
    cameras: { kind: string; cameras: string[] };
  };
  const rows = screen.getAllByRole('button', { name: /^Push for / });
  expect(body.rules).toHaveLength(rows.length);
  expect(body.rules.find((rule) => rule.trigger === 'camera_online')?.push).toBe(before !== 'true');
  expect(body.cameras).toEqual({ kind: 'noneExcept', cameras: [] });
  expect(await screen.findByText('Saved.')).toBeInTheDocument();
});

test('The_matrix_has_the_groups_of_Search_and_motion_is_off', async () => {
  show(<NotificationMatrixCard />, setup());

  const motion = await screen.findByRole('button', { name: 'Push for Motion' });
  const headings = screen
    .getAllByRole('heading', { level: 4 })
    .map((heading) => heading.textContent);
  // The alert rules first, then the groups of Search, in its order: the camera's alarms, its analytics, and Server.
  expect(headings).toEqual(['Alert rules', 'Camera alarms', 'Camera analytics', 'Server']);

  // Plain motion is off, and is not an Alert by default, which its row says. Each source holds its own kinds.
  expect(motion).toHaveAttribute('aria-pressed', 'false');
  expect(motion).toHaveAccessibleDescription(NOT_AN_ALERT);
  const camera = screen.getByRole('region', { name: 'Camera alarms' });
  const analytics = screen.getByRole('region', { name: 'Camera analytics' });
  expect(within(camera).getByRole('button', { name: 'Push for Motion' })).toBe(motion);
  expect(within(camera).getByRole('button', { name: 'Push for Tamper' })).toBeVisible();
  expect(within(camera).queryByRole('button', { name: 'Push for Person' })).toBeNull();
  expect(within(analytics).getByRole('button', { name: 'Push for Person' })).toBeVisible();
  const server = screen.getByRole('region', { name: 'Server' });
  expect(within(server).queryByRole('button', { name: 'Push for Motion' })).toBeNull();
  // No camera status report is offered.
  expect(screen.queryByText(/Processor load|Restart|SD card/)).toBeNull();
});

test('Turning_a_row_on_saves_the_trigger_with_its_source_and_kind', async () => {
  const harness = setup();
  await addDevice(harness.api);
  const user = userEvent.setup();
  show(<NotificationMatrixCard />, harness);

  const motion = await screen.findByRole('button', { name: 'Push for Motion' });
  await waitFor(() => {
    expect(motion).toBeEnabled();
  });
  await user.click(motion);
  expect(motion).toHaveAttribute('aria-pressed', 'true');
  await user.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(harness.bodies.some((line) => line.startsWith('PUT notifications/rules'))).toBe(true);
  });
  const line = harness.bodies.find((one) => one.startsWith('PUT notifications/rules')) ?? '';
  const body = JSON.parse(line.slice(line.indexOf('{'))) as {
    rules: { trigger: string; push: boolean }[];
  };
  expect(body.rules.find((rule) => rule.trigger === 'onvif_profile_t.motion')?.push).toBe(true);
  // The same word under the other source is another row, and stays as it was.
  expect(body.rules.find((rule) => rule.trigger === 'onvif_profile_m.person')?.push).toBe(true);
  expect(body.rules.some((rule) => rule.trigger === 'motion')).toBe(false);
});

test('the matrix shows a row per alert rule by its name', async () => {
  const harness = setup();
  await addDevice(harness.api);
  const user = userEvent.setup();
  show(<NotificationMatrixCard />, harness);

  // A row per alert rule, by its name, in the rules' order; the detector's own rows are not shown.
  const rules = await screen.findByRole('region', { name: 'Alert rules' });
  const gate = within(rules).getByRole('button', { name: 'Push for Gate' });
  expect(
    within(rules)
      .getAllByRole('button', { name: /^Push for / })
      .map((button) => button.getAttribute('aria-label')),
  ).toEqual(['Push for Gate', 'Push for Objects anywhere']);
  expect(screen.queryByRole('region', { name: 'Bullseye detections' })).toBeNull();
  expect(screen.queryByText(/alert zone/)).toBeNull();
  await waitFor(() => {
    expect(gate).toBeEnabled();
  });
  expect(gate).toHaveAttribute('aria-pressed', 'true');

  await user.click(gate);
  await user.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(harness.bodies.some((line) => line.startsWith('PUT notifications/rules'))).toBe(true);
  });
  const line = harness.bodies.find((one) => one.startsWith('PUT notifications/rules')) ?? '';
  const body = JSON.parse(line.slice(line.indexOf('{'))) as {
    rules: { trigger: string; push: boolean }[];
  };
  expect(body.rules.find((rule) => rule.trigger === 'alert_rule.rule-gate')?.push).toBe(false);
  // The detector's own rows are not sent, and stay as they were, for the alerts made before the rules.
  expect(body.rules.some((rule) => rule.trigger.startsWith('server_analytics.'))).toBe(false);
  const saved = await harness.api.getNotificationRules();
  expect(saved.rules.find((rule) => rule.trigger === 'alert_rule.rule-gate')?.push).toBe(false);
  expect(saved.rules.find((rule) => rule.trigger === 'server_analytics.person')?.push).toBe(true);
});

test('the camera events rule shows its kinds under it', async () => {
  show(<NotificationMatrixCard />, setup());

  // The camera's own rows push through the built-in rule "Camera events ticked Alert", by kind.
  const alarms = await screen.findByRole('region', { name: 'Camera alarms' });
  const analytics = screen.getByRole('region', { name: 'Camera analytics' });
  expect(within(alarms).getByText('Camera events ticked Alert')).toBeVisible();
  expect(within(analytics).getByText('Camera events ticked Alert')).toBeVisible();
  expect(within(alarms).getByRole('button', { name: 'Push for Tamper' })).toBeVisible();
  const rules = screen.getByRole('region', { name: 'Alert rules' });
  expect(within(rules).queryByRole('button', { name: /Camera events ticked Alert/ })).toBeNull();
});

const NOT_DETECTED = 'Not detected: turn on in Events › Event types';
const NOT_AN_ALERT = 'Not an alert: turn on Alert in Events › Event types';

test('a type that is not detected says so under its row, and its channels stay usable but say why', async () => {
  const harness = setup();
  await addDevice(harness.api);
  await harness.api.updateSettings({
    values: { 'events.record.onvif_profile_t.motion': false },
  });
  show(<NotificationMatrixCard />, harness);

  const motion = await screen.findByRole('button', { name: 'Push for Motion' });
  // The choice is kept for when the type is detected again.
  expect(motion).toBeEnabled();
  expect(motion).toHaveAccessibleDescription(NOT_DETECTED);
  expect(screen.getByRole('button', { name: 'E-mail for Motion' })).toHaveAccessibleDescription(
    NOT_DETECTED,
  );
  const alarms = screen.getByRole('region', { name: 'Camera alarms' });
  // Motion, switched off here, and Input signal, which starts off (`eventRecordDefault`).
  expect(within(alarms).getAllByText(/^Not detected: turn on in/)).toHaveLength(2);
  expect(
    within(alarms).getByRole('button', { name: 'Push for Input signal' }),
  ).toHaveAccessibleDescription(NOT_DETECTED);
  // Tamper is detected and an Alert by default: nothing to say.
  expect(within(alarms).getByRole('button', { name: 'Push for Tamper' })).not.toHaveAttribute(
    'aria-describedby',
  );
  // A detected Alert type is not affected, nor is a server row.
  const analytics = screen.getByRole('region', { name: 'Camera analytics' });
  expect(within(analytics).queryByText(/^Not (detected|an alert)/)).toBeNull();
  expect(screen.getByRole('button', { name: 'Push for Camera offline' })).not.toHaveAttribute(
    'aria-describedby',
  );
});

test('a detected type that is not an Alert says so under its row', async () => {
  const harness = setup();
  await addDevice(harness.api);
  // Audio alarm is detected by default but is not an Alert (of Profile T only tamper is).
  show(<NotificationMatrixCard />, harness);

  const audio = await screen.findByRole('button', { name: 'Push for Audio alarm' });
  expect(audio).toBeEnabled();
  expect(audio).toHaveAccessibleDescription(NOT_AN_ALERT);
  // Not detected wins over not an alert: one reason per row.
  expect(screen.getByRole('button', { name: 'Push for Input signal' })).toHaveAccessibleDescription(
    NOT_DETECTED,
  );

  // Made an Alert, the row says nothing more.
  await harness.api.updateSettings({
    values: {
      'events.counted': [
        { source: 'onvif_profile_m' },
        { source: 'server_analytics' },
        { source: 'onvif_profile_t', kind: 'tamper' },
        { source: 'onvif_profile_t', kind: 'audio_alarm' },
      ],
    },
  });
  cleanup();
  show(<NotificationMatrixCard />, harness);
  expect(await screen.findByRole('button', { name: 'Push for Audio alarm' })).not.toHaveAttribute(
    'aria-describedby',
  );
});

test('a type off on some cameras says on how many, and its channels are not muted', async () => {
  const harness = setup();
  await addDevice(harness.api);
  // The gate makes motion an Alert and detects its input signal; the other cameras follow the global settings.
  await harness.api.updateCameraSettings('gate', {
    values: {
      'events.counted': [{ source: 'onvif_profile_t', kind: 'motion' }],
      'events.record.onvif_profile_t.io_input': true,
    },
  });
  show(<NotificationMatrixCard />, harness);

  const motion = await screen.findByRole('button', { name: 'Push for Motion' });
  const some =
    /^Not an alert on (\d+) of (\d+) cameras: turn on Alert in Events › Event types$/.exec(
      motion.getAttribute('aria-describedby') === null
        ? ''
        : (document.getElementById(motion.getAttribute('aria-describedby') ?? '')?.textContent ??
            ''),
    );
  expect(some).not.toBeNull();
  expect(Number(some?.[1])).toBe(Number(some?.[2]) - 1);
  expect(motion.className).not.toMatch(/toggleSilent/);

  // Input signal: not detected on the others, and the gate detects it but does not alert.
  const input = screen.getByRole('button', { name: 'Push for Input signal' });
  expect(input).toHaveAccessibleDescription(
    /^Not detected on \d+ and not an alert on 1 of \d+ cameras: turn on in Events › Event types$/,
  );
  // No camera can notify of it, so its channels read as inactive.
  expect(input.className).toMatch(/toggleSilent/);
});

test('a silent row links an admin to the type in Recording, and a non-admin gets the words alone', async () => {
  const harness = setup();
  const user = userEvent.setup();
  show(<Routed />, harness);

  const input = await screen.findByRole('button', { name: 'Push for Input signal' });
  const row = input.closest('li');
  if (row === null) throw new Error('The Input signal row is not a list item.');
  const link = within(row).getByRole('link', { name: 'Events › Event types' });
  expect(link).toHaveAttribute('href', '#/settings/events');
  await user.click(link);

  // The Input signal row of the Event types tree takes the focus.
  await waitFor(() => {
    expect(screen.getByRole('checkbox', { name: 'Detect Input signal' })).toHaveFocus();
  });

  cleanup();
  window.location.hash = '#/settings/notifications';
  show(<NotificationMatrixCard />, { ...setup({ me: LIVE_ONLY, as: 'live' }) });
  expect(await screen.findAllByText(/^Not detected: turn on in/)).not.toHaveLength(0);
  expect(screen.queryByRole('link', { name: 'Events › Event types' })).toBeNull();
});

test('the mail password is never shown, only that it is set', async () => {
  const harness = setup();
  await harness.api.putMailServer({
    host: 'mail.example.net',
    port: 587,
    security: 'starttls',
    userName: 'box',
    password: 'a secret that must not be drawn',
    fromAddress: 'box@example.net',
  });
  const user = userEvent.setup();
  show(<MailServerCard />, harness);

  expect(await screen.findByText('Password is set')).toBeVisible();
  expect(screen.queryByLabelText('Password')).toBeNull();
  expect(document.body.innerHTML).not.toContain('a secret that must not be drawn');

  await user.click(screen.getByRole('button', { name: 'Change' }));
  expect(screen.getByLabelText('Password')).toHaveValue('');
  expect(screen.getByLabelText('Password')).toHaveAttribute('type', 'password');
});

test('changing the mail password can be cancelled with Keep current', async () => {
  const harness = setup();
  await harness.api.putMailServer({
    host: 'mail.example.net',
    port: 587,
    security: 'starttls',
    userName: 'box',
    password: 'kept',
    fromAddress: 'box@example.net',
  });
  const user = userEvent.setup();
  show(<MailServerCard />, harness);

  await user.click(await screen.findByRole('button', { name: 'Change' }));
  await user.type(screen.getByLabelText('Password'), 'half typed');
  await user.click(screen.getByRole('button', { name: 'Keep current' }));

  expect(screen.getByText('Password is set')).toBeVisible();
  expect(screen.queryByLabelText('Password')).toBeNull();
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('the mail card offers the usual ports for each security', async () => {
  const user = userEvent.setup();
  show(<MailServerCard />, setup());

  const port = await screen.findByRole('spinbutton', { name: 'Mail port' });
  await waitFor(() => {
    expect(port).toBeEnabled();
  });
  expect(port).toHaveValue(587);
  await user.click(screen.getByRole('radio', { name: 'TLS' }));
  expect(port).toHaveValue(465);
  await user.click(screen.getByRole('radio', { name: 'STARTTLS' }));
  expect(port).toHaveValue(587);

  // A port typed by hand is the person's own, and stays.
  await user.clear(port);
  await user.type(port, '2525');
  await user.click(screen.getByRole('radio', { name: 'TLS' }));
  expect(port).toHaveValue(2525);
});

test('the mail card saves without the password when it is not changed', async () => {
  const harness = setup();
  await harness.api.putMailServer({
    host: 'mail.example.net',
    port: 587,
    security: 'starttls',
    userName: 'box',
    password: 'kept',
    fromAddress: 'box@example.net',
  });
  const user = userEvent.setup();
  show(<MailServerCard />, harness);

  const host = await screen.findByLabelText('Mail host');
  await waitFor(() => {
    expect(host).toBeEnabled();
  });
  await user.clear(host);
  await user.type(host, 'smtp.example.net');
  await user.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(
      harness.bodies.some(
        (line) => line.startsWith('PUT notifications/mail') && line.includes('smtp.example.net'),
      ),
    ).toBe(true);
  });
  const sent =
    harness.bodies.filter((line) => line.startsWith('PUT notifications/mail')).pop() ?? '';
  expect(sent).not.toContain('password');
});

test.each([
  ['insecure', /does not trust the server's address/],
  ['iosNeedsInstall', /add Bullseye to the Home Screen/],
  ['blocked', /blocked for this site/],
] as const)(
  'this device explains the state %s in words, with nothing to turn on',
  async (state, words) => {
    push.state = state;
    show(<PushDevicesCard />, setup());

    expect(await screen.findByText(words)).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Turn on push on this device' })).toBeNull();
  },
);

test('turning push on lists the device, and turning it off removes it', async () => {
  const harness = setup();
  const user = userEvent.setup();
  push.turnOn.mockImplementation(async () => {
    const device = await addDevice(harness.api);
    push.device = device.id;
    return device;
  });
  push.turnOff.mockImplementation(async (api: ApiClient, device: PushDevice) => {
    await api.removePushDevice(device.id);
    push.device = null;
  });
  show(<PushDevicesCard />, harness);

  await user.click(await screen.findByRole('button', { name: 'Turn on push on this device' }));

  expect(await screen.findByRole('button', { name: 'Turn off' })).toBeVisible();
  expect(screen.getByRole('button', { name: 'Send a test' })).toBeVisible();
  const list = screen.getByRole('list');
  expect(within(list).getByText(/Chrome on Android/)).toBeVisible();

  await user.click(screen.getByRole('button', { name: 'Turn off' }));
  expect(await screen.findByText('No device gets push yet.')).toBeVisible();
  expect(STORED_DEVICE.id).toBe('x');
});

test('removing a device the box already removed takes it off the list without an error', async () => {
  const harness = setup();
  const user = userEvent.setup();
  const device = await addDevice(harness.api);
  show(<PushDevicesCard />, harness);
  const remove = await screen.findByRole('button', { name: 'Remove Chrome on Android' });
  // The box prunes it behind the screen's back, as after repeated refusals.
  await harness.api.removePushDevice(device.id);

  await user.click(remove);

  expect(await screen.findByText('Chrome on Android was removed.')).toBeVisible();
  expect(screen.getByText('No device gets push yet.')).toBeVisible();
  expect(screen.getByRole('alert')).toBeEmptyDOMElement();
});

test('the push card warns when the box has no e-mail address for Apple, and only then', async () => {
  const harness = setup();
  show(<PushDevicesCard />, harness);
  expect(await screen.findByText('No device gets push yet.')).toBeVisible();
  expect(screen.queryByText(/get no push until an admin has an e-mail address/)).toBeNull();

  await harness.api.updateUser('you', { email: null });
  show(<PushDevicesCard />, harness);

  expect(
    await screen.findByText(
      'iPhones, iPads and Macs get no push until an admin has an e-mail address.',
    ),
  ).toBeVisible();
});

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

test('the Notifications page is in the settings, with the offline time for an admin', async () => {
  show(<Routed />, setup());

  expect(
    await screen.findByRole('spinbutton', { name: 'Camera counts as offline after' }),
  ).toBeVisible();
  expect(screen.getByRole('heading', { name: 'Mail server' })).toBeVisible();
  expect(screen.getByRole('heading', { name: 'What to notify' })).toBeVisible();
});

test('a user who is not an admin opens the Notifications page: their own rules, no server settings', async () => {
  // The server-wide settings are for admins only (403 to others): the page must not wait on them.
  const harness = setup({ as: 'live', me: LIVE_ONLY });
  const forbidden: Fetch = (input, init) =>
    input.replace(/^api\/v1\//, '') === 'settings' && (init?.method ?? 'GET') === 'GET'
      ? Promise.resolve(
          new Response(JSON.stringify({ status: 403, title: 'Forbidden' }), {
            status: 403,
            headers: { 'content-type': 'application/problem+json' },
          }),
        )
      : harness.box.fetch(input, init);
  show(<Routed />, { ...harness, api: createApiClient({ fetch: forbidden }) });

  expect(await screen.findByRole('heading', { name: 'What to notify' })).toBeVisible();
  expect(screen.queryByText('Loading settings…')).toBeNull();
  expect(screen.queryByRole('heading', { name: 'Mail server' })).toBeNull();
  expect(screen.queryByRole('spinbutton', { name: 'Camera counts as offline after' })).toBeNull();
});

/** The settings save bar's Save: the button beside the unsaved count, not a card's own. */
function barSave() {
  const row = screen.getByText(/^\d+ unsaved changes?$/).parentElement;
  if (!row) throw new Error('The save bar has no row.');
  return within(row).getByRole('button', { name: 'Save' });
}

test('the break between pushes starts at a minute, saves seconds through the save bar and resets to the default', async () => {
  const user = userEvent.setup();
  const harness = setup();
  show(<Routed />, harness);

  const field = await screen.findByRole('spinbutton', { name: 'Break between pushes' });
  expect(field).toHaveValue(1);
  expect(screen.getByRole('combobox', { name: 'Break between pushes unit' })).toHaveTextContent(
    'min',
  );
  expect(screen.getByRole('button', { name: 'More about Break between pushes' })).toBeVisible();

  await user.clear(field);
  await user.type(field, '2');
  await user.click(barSave());

  await waitFor(() => {
    expect(harness.bodies).toContain(
      'PATCH settings {"values":{"notifications.break_time":120},"revision":1}',
    );
  });
  await user.click(
    await screen.findByRole('button', { name: /^Reset Break between pushes to default/ }),
  );
  expect(screen.getByRole('spinbutton', { name: 'Break between pushes' })).toHaveValue(1);
  await user.click(barSave());
  await waitFor(() => {
    expect(harness.bodies.at(-1)).toBe(
      'PATCH settings {"inherit":["notifications.break_time"],"revision":2}',
    );
  });
});

test('the break between pushes is for admins only', async () => {
  show(<Routed />, setup({ as: 'live', me: LIVE_ONLY }));

  expect(await screen.findByRole('heading', { name: 'What to notify' })).toBeVisible();
  expect(screen.queryByRole('spinbutton', { name: 'Break between pushes' })).toBeNull();
});

test.each([
  ['push', 'Notifications › This device'],
  ['e-mail', 'Notifications › Mail server'],
  ['offline', 'Notifications › Offline cameras'],
  ['mail server', 'Notifications › Mail server'],
  ['break between pushes', 'Notifications › Camera pushes'],
  ['too many pushes', 'Notifications › Camera pushes'],
])('the settings search finds "%s"', async (query, place) => {
  window.location.hash = `#/settings?q=${encodeURIComponent(query)}`;
  show(<Routed />, setup());

  await waitFor(() => {
    expect(screen.getAllByRole('link').some((link) => link.textContent.includes(place))).toBe(true);
  });
  act(() => undefined);
});
