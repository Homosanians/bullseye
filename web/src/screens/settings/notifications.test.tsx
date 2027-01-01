import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type ApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane, type MockControlPlane } from '../../api/mock';
import type { Me, PushDevice } from '../../api/types';
import { AsAdmin, ADMIN_ME } from '../../test/asAdmin';
import { Settings } from '../Settings';
import { MailServerCard } from './MailServerCard';
import { PushDevicesCard } from './NotificationsSection';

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
  ['insecure', /^Push isn't available in this browser$/],
  ['iosNeedsInstall', /^Push needs Bullseye on the Home Screen$/],
  ['blocked', /^Notifications are blocked for this site$/],
] as const)(
  'this device explains the state %s in words, with nothing to turn on',
  async (state, words) => {
    push.state = state;
    show(<PushDevicesCard />, setup());

    expect(await screen.findByText(words)).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Turn on push on this device' })).toBeNull();
  },
);

/** The mail card with a server set, and its question before removing it. */
async function askToRemoveMailServer(
  harness: ReturnType<typeof setup>,
  beside: React.ReactNode = null,
) {
  await harness.api.putMailServer({
    host: 'mail.example.net',
    port: 587,
    security: 'starttls',
    userName: 'box',
    password: 'kept',
    fromAddress: 'box@example.net',
  });
  const user = userEvent.setup();
  show(
    <>
      {beside}
      <MailServerCard />
    </>,
    harness,
  );
  await user.click(await screen.findByRole('button', { name: 'Remove' }));
  return { user, ask: await screen.findByRole('dialog', { name: 'Remove the mail server?' }) };
}

test('removing the mail server waits for the server with the question open', async () => {
  const harness = setup();
  let answer = () => {};
  const held = new Promise<void>((resolve) => {
    answer = resolve;
  });
  const other = createApiClient({ fetch: (input, init) => harness.box.fetch(input, init) });
  vi.spyOn(harness.api, 'deleteMailServer').mockImplementation(async () => {
    await held;
    return other.deleteMailServer();
  });
  const { user, ask } = await askToRemoveMailServer(harness);
  await user.click(within(ask).getByRole('button', { name: 'Remove' }));

  expect(ask).toBeInTheDocument();
  expect(within(ask).getByRole('button', { name: 'Remove' })).toHaveAttribute('aria-busy', 'true');
  answer();
  await waitFor(() => {
    expect(ask).not.toBeInTheDocument();
  });
  expect(screen.getByText('The mail server was removed.')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Remove' })).not.toBeInTheDocument();
});

test('a mail server that could not be removed stays, and the card says why in words', async () => {
  const harness = setup();
  vi.spyOn(harness.api, 'deleteMailServer').mockRejectedValueOnce(
    new ApiError({
      type: 'about:blank',
      title: 'The server is busy',
      detail: 'Try again.',
      status: 503,
    }),
  );
  const { user, ask } = await askToRemoveMailServer(harness);
  await user.click(within(ask).getByRole('button', { name: 'Remove' }));

  // On the page, not behind a hover: a phone has none.
  await waitFor(() => {
    expect(ask).not.toBeInTheDocument();
  });
  expect(screen.getByText('The server is busy. Try again.')).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Remove' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Remove the mail server?' })).getByRole(
      'button',
      { name: 'Remove' },
    ),
  );
  await waitFor(() => {
    expect(screen.queryByRole('button', { name: 'Remove' })).not.toBeInTheDocument();
  });
  expect(screen.queryByText('The server is busy. Try again.')).not.toBeInTheDocument();
});

test('a mail refusal that comes late leaves the focus with whoever is typing', async () => {
  const harness = setup();
  let refuse: () => void = () => undefined;
  vi.spyOn(harness.api, 'deleteMailServer').mockImplementationOnce(
    () =>
      new Promise<never>((_resolve, reject) => {
        refuse = () => {
          reject(new ApiError({ type: 'about:blank', title: 'The server is busy', status: 503 }));
        };
      }),
  );
  const { user, ask } = await askToRemoveMailServer(harness, <input aria-label="Another card" />);
  await user.click(within(ask).getByRole('button', { name: 'Remove' }));
  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  const field = screen.getByRole('textbox', { name: 'Another card' });
  await user.type(field, 'half');
  refuse();
  expect(await screen.findByText('The server is busy')).toBeInTheDocument();
  expect(field).toHaveFocus();
});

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
  expect(await screen.findByText('No device gets push yet')).toBeVisible();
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

  await waitFor(() => {
    expect(screen.getByText('No device gets push yet')).toBeVisible();
  });
  // Both cards' alerts (This device's and Your devices') stay empty.
  for (const alert of screen.getAllByRole('alert')) expect(alert).toBeEmptyDOMElement();
});

test('the push card warns when the box has no e-mail address for Apple, and only then', async () => {
  const harness = setup();
  show(<PushDevicesCard />, harness);
  expect(await screen.findByText('No device gets push yet')).toBeVisible();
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
    await screen.findByRole('spinbutton', { name: 'Stream counts as down after' }),
  ).toBeVisible();
  expect(screen.getByRole('heading', { name: 'Mail server' })).toBeVisible();
  // How notices reach one person is in Preferences.
  expect(screen.queryByText('E-mail address')).toBeNull();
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

test.each([
  // How push reaches one person is in Preferences: found as its link.
  ['push', 'Preferences › Push notifications'],
  ['e-mail', 'Notifications › Mail server'],
  ['offline', 'Notifications › Camera health'],
  ['flapping', 'Notifications › Camera health'],
  ['several cameras', 'Notifications › Camera health'],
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
