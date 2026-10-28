import { act, render, screen, waitFor, within } from '@testing-library/react';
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
  // The groups of Search, in its order: the camera's alarms, its analytics, and Server.
  expect(headings).toEqual(['Camera alarms', 'Camera analytics', 'Server']);

  // Plain motion is off, and says why. Each source holds its own kinds.
  expect(motion).toHaveAttribute('aria-pressed', 'false');
  expect(screen.getByText('Off by default: motion is frequent.')).toBeVisible();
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

test('A_type_switched_off_for_recording_has_its_notify_cell_disabled_and_says_why', async () => {
  const harness = setup();
  await addDevice(harness.api);
  await harness.api.updateSettings({
    values: { 'events.record.onvif_profile_t.motion': false },
  });
  show(<NotificationMatrixCard />, harness);

  const motion = await screen.findByRole('button', { name: 'Push for Motion' });
  expect(motion).toBeDisabled();
  expect(screen.getByRole('button', { name: 'E-mail for Motion' })).toBeDisabled();
  const alarms = screen.getByRole('region', { name: 'Camera alarms' });
  // Motion, switched off here, and Input signal, which starts off (`eventRecordDefault`).
  expect(within(alarms).getAllByText('Turn on recording of this type first')).toHaveLength(2);
  expect(within(alarms).getByRole('button', { name: 'Push for Input signal' })).toBeDisabled();
  expect(within(alarms).getByRole('button', { name: 'Push for Tamper' })).toBeEnabled();
  // A recorded type is not affected, nor is a server row.
  const analytics = screen.getByRole('region', { name: 'Camera analytics' });
  expect(within(analytics).queryByText('Turn on recording of this type first')).toBeNull();
  expect(screen.getByRole('button', { name: 'Push for Camera offline' })).toBeEnabled();
  expect(within(analytics).getByRole('button', { name: 'Push for Person' })).toBeEnabled();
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

test.each([
  ['push', 'Notifications › This device'],
  ['e-mail', 'Notifications › Mail server'],
  ['offline', 'Notifications › Offline cameras'],
  ['mail server', 'Notifications › Mail server'],
])('the settings search finds "%s"', async (query, place) => {
  window.location.hash = `#/settings?q=${encodeURIComponent(query)}`;
  show(<Routed />, setup());

  await waitFor(() => {
    expect(screen.getAllByRole('link').some((link) => link.textContent.includes(place))).toBe(true);
  });
  act(() => undefined);
});
