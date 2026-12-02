import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent, { type UserEvent } from '@testing-library/user-event';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import {
  MOCK_ONVIF_PASSWORD,
  MOCK_ONVIF_USERNAME,
  createMockControlPlane,
  type MockControlPlane,
} from '../api/mock';
import { App, parseRoute } from '../App';
import { AREAS } from './areas';
import { Live } from './Live';
import { formatLastEvent } from './format';

const NOW = Date.parse('2026-10-12T12:00:00Z');

type Reply = Response | Error | undefined;

/** The mock, except where `reply` answers a request itself: an Error fails the fetch. */
function intercept(
  box: MockControlPlane,
  reply: (method: string, path: string) => Reply,
): { fetch: Fetch; calls: string[] } {
  const calls: string[] = [];
  return {
    calls,
    fetch: (input, init) => {
      const method = init?.method ?? 'GET';
      const path = input.replace(/^api\/v1\//, '');
      calls.push(`${method} ${path}`);
      const answer = reply(method, path);
      if (answer === undefined) return box.fetch(input, init);
      return answer instanceof Error ? Promise.reject(answer) : Promise.resolve(answer);
    },
  };
}

function renderApp(fetch: Fetch = createMockControlPlane().fetch) {
  return render(
    <ApiContext value={createApiClient({ fetch })}>
      <App />
    </ApiContext>,
  );
}

const problem = (status: number, body: object) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });

async function openFind(user: UserEvent) {
  await screen.findByRole('table');
  await user.click(screen.getByRole('button', { name: 'Add camera' }));
  return screen.findByRole('dialog', { name: 'Add camera' });
}

async function openLogin(user: UserEvent) {
  const find = await openFind(user);
  await user.click(await within(find).findByRole('button', { name: /Barn/ }));
  return screen.getByRole('dialog', { name: 'New camera found' });
}

async function logIn(user: UserEvent, password = MOCK_ONVIF_PASSWORD) {
  const login = await openLogin(user);
  await user.type(within(login).getByLabelText('Username'), MOCK_ONVIF_USERNAME);
  await user.type(within(login).getByLabelText('Password'), password);
  await user.click(within(login).getByRole('button', { name: 'Proceed' }));
}

beforeEach(() => {
  window.location.hash = '#/devices';
});

test('formats the last event relative to now, then as a date', () => {
  expect(formatLastEvent(null, NOW)).toBe('None');
  expect(formatLastEvent('2026-10-12T11:59:40Z', NOW)).toBe('Just now');
  expect(formatLastEvent('2026-10-12T11:59:00Z', NOW)).toBe('1 minute ago');
  expect(formatLastEvent('2026-10-12T11:29:00Z', NOW)).toBe('31 minutes ago');
  expect(formatLastEvent('2026-10-12T09:00:00Z', NOW)).toBe('3 hours ago');
  expect(formatLastEvent('2026-10-09T09:00:00Z', NOW)).toMatch(/^Oct 9, 2026/);
});

// ---------- Shell and routing ----------

test('a route is an area and the rest of the path, which belongs to the area', () => {
  expect(parseRoute('')).toEqual({ areaId: '', path: '' });
  expect(parseRoute('#/devices')).toEqual({ areaId: 'devices', path: '' });
  expect(parseRoute('#/devices/gate/streams')).toEqual({ areaId: 'devices', path: 'gate/streams' });
  expect(parseRoute('#timeline/2026-10-12')).toEqual({ areaId: 'timeline', path: '2026-10-12' });
  // The dashboard's camera counts lead to Devices with a filter in the query.
  expect(parseRoute('#/devices?status=offline')).toEqual({
    areaId: 'devices',
    path: '?status=offline',
  });
  expect(parseRoute('#/devices/gate?view=grid')).toEqual({
    areaId: 'devices',
    path: 'gate?view=grid',
  });
});

test('a query after the area or its path stays with the path, never with the area', () => {
  expect(parseRoute('#/devices?status=online')).toEqual({
    areaId: 'devices',
    path: '?status=online',
  });
  expect(parseRoute('#/devices/gate?view=grid&q=a/b')).toEqual({
    areaId: 'devices',
    path: 'gate?view=grid&q=a/b',
  });
});

test('every area names its screen, so a new screen is one line in the list', () => {
  // A module's screen is loaded when first opened (`React.lazy`, modules/screens.ts).
  const lazy = Symbol.for('react.lazy');
  for (const area of AREAS) {
    const screen = area.screen as unknown as { $$typeof?: symbol };
    expect(typeof area.screen === 'function' || screen.$$typeof === lazy, area.id).toBe(true);
  }
  // Live is in the first download; every other core area loads when first opened.
  expect(AREAS.find((area) => area.id === 'live')?.screen).toBe(Live);
  const devices = AREAS.find((area) => area.id === 'devices')?.screen as unknown as {
    $$typeof?: symbol;
  };
  expect(devices.$$typeof).toBe(lazy);
});

test('the shell opens on the live grid', async () => {
  window.location.hash = '';
  renderApp();

  expect(screen.getByRole('link', { name: 'Live' })).toHaveAttribute('aria-current', 'page');
  expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Live');
  const grid = await screen.findByRole('list', { name: 'Cameras' });
  expect(within(grid).getAllByRole('listitem')).toHaveLength(10);
  expect(AREAS.find((area) => area.id === 'live')?.screen).toBe(Live);
});

test('Devices lists the cameras', async () => {
  renderApp();

  expect(screen.getByRole('link', { name: 'Devices' })).toHaveAttribute('aria-current', 'page');
  // A first load says nothing (README rule 24).
  expect(screen.queryByText(/Loading/)).not.toBeInTheDocument();

  const table = await screen.findByRole('table', { name: 'Devices' });
  expect(within(table).getAllByRole('row')).toHaveLength(11);
  expect(within(table).getByRole('button', { name: 'Gate' })).toBeInTheDocument();
});

test('the component gallery is not part of a build that does not ask for it', async () => {
  window.location.hash = '#/gallery';
  renderApp();

  // The address of the gallery is an unknown one in such a build, and shows the default area.
  expect(await screen.findByRole('list', { name: 'Cameras' })).toBeInTheDocument();
  expect(screen.queryByRole('region', { name: 'Buttons' })).not.toBeInTheDocument();
});

// ---------- Devices: what the user sees when loading fails ----------

test('devices: an unreachable server is the calm connection state, with Try now', async () => {
  const user = userEvent.setup();
  let down = true;
  const box = createMockControlPlane();
  renderApp(
    intercept(box, (_method, path) =>
      down && path === 'devices' ? new TypeError('Failed to fetch') : undefined,
    ).fetch,
  );

  expect(await screen.findByText("Can't reach Bullseye")).toBeInTheDocument();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  expect(screen.queryByRole('table')).not.toBeInTheDocument();

  down = false;
  await user.click(screen.getByRole('button', { name: 'Try now' }));

  expect(await screen.findByRole('table', { name: 'Devices' })).toBeInTheDocument();
  expect(screen.queryByText("Can't reach Bullseye")).not.toBeInTheDocument();
});

test('devices: a 2xx without items is an error, not an empty list', async () => {
  const box = createMockControlPlane();
  renderApp(
    intercept(box, (_method, path) => (path === 'devices' ? Response.json({}) : undefined)).fetch,
  );

  const alert = await screen.findByRole('alert');
  expect(alert).toHaveTextContent('The devices could not be loaded');
  expect(alert).toHaveTextContent('The server sent an answer this app does not understand');
  expect(screen.queryByText('No devices yet.')).not.toBeInTheDocument();
  expect(screen.queryByRole('table')).not.toBeInTheDocument();
});

test('devices: a server error shows what the server said', async () => {
  const box = createMockControlPlane();
  renderApp(
    intercept(box, (_method, path) =>
      path === 'devices' ? problem(503, { title: 'The database is starting' }) : undefined,
    ).fetch,
  );

  expect(await screen.findByRole('alert')).toHaveTextContent('The database is starting');
});

test('devices: an empty list is said to be empty, and points to the wizard', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  renderApp(
    intercept(box, (_method, path) =>
      path === 'devices' ? Response.json({ items: [] }) : undefined,
    ).fetch,
  );

  expect(await screen.findByText('No cameras yet')).toBeInTheDocument();
  // No table and no filters for no cameras: the way on is the wizard.
  expect(screen.queryByRole('table')).not.toBeInTheDocument();
  expect(screen.queryByRole('region', { name: 'Device filters' })).not.toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Add a camera' }));
  expect(await screen.findByRole('dialog', { name: 'Add camera' })).toBeInTheDocument();
});

// ---------- Adoption: find ----------

test('find: the focus goes to the first camera once the list is there', async () => {
  const user = userEvent.setup();
  renderApp();

  const find = await openFind(user);

  await waitFor(() => {
    expect(within(find).getByRole('button', { name: /Barn/ })).toHaveFocus();
  });
});

test('find: with no camera found, the focus goes to the address field', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  renderApp(
    intercept(box, (_method, path) =>
      path === 'discovery/cameras' ? Response.json({ items: [] }) : undefined,
    ).fetch,
  );

  const find = await openFind(user);

  expect(await within(find).findByText('No new cameras found')).toBeInTheDocument();
  expect(within(find).getByLabelText('Add by address')).toHaveFocus();
  // Nothing to choose: the heading names the place, and the choose-or-tick line waits for a camera.
  expect(within(find).getByRole('heading', { name: 'On your network' })).toBeVisible();
  expect(find).not.toHaveTextContent('tick several');
});

test('find: an answer of the wrong shape has its own message', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  renderApp(
    intercept(box, (_method, path) =>
      path === 'discovery/cameras' ? Response.json({ cameras: [] }) : undefined,
    ).fetch,
  );

  const find = await openFind(user);

  const alert = await within(find).findByRole('alert');
  expect(alert).toHaveTextContent('The server sent an answer this app does not understand');
  expect(within(find).queryByText('No new cameras found')).not.toBeInTheDocument();
});

test('find: an unreachable server is the calm connection state, not a red block', async () => {
  const user = userEvent.setup();
  let down = true;
  const box = createMockControlPlane();
  renderApp(
    intercept(box, (_method, path) =>
      down && path === 'discovery/cameras' ? new TypeError('Failed to fetch') : undefined,
    ).fetch,
  );

  const find = await openFind(user);

  expect(await within(find).findByText("Can't reach Bullseye")).toBeInTheDocument();
  expect(within(find).queryByRole('alert')).not.toBeInTheDocument();

  down = false;
  await user.click(within(find).getByRole('button', { name: 'Try now' }));
  expect(await within(find).findByRole('button', { name: /Barn/ })).toBeInTheDocument();
});

test('find: a camera on another subnet is added by its address', async () => {
  const user = userEvent.setup();
  renderApp();
  const find = await openFind(user);
  const address = within(find).getByLabelText('Add by address');
  const findIt = within(find).getByRole('button', { name: 'Find' });
  expect(findIt).toBeDisabled();

  await user.type(address, '198.51.100.99');
  await user.click(findIt);
  expect(await within(find).findByRole('alert')).toHaveTextContent(
    'No camera answered at that address',
  );
  expect(screen.getByRole('dialog', { name: 'Add camera' })).toBeInTheDocument();

  await user.clear(address);
  await user.type(address, ' 198.51.100.15{Enter}');

  const login = await screen.findByRole('dialog', { name: 'New camera found' });
  expect(login).toHaveTextContent('Quay');
  expect(login).toHaveTextContent('Dome 2K at 198.51.100.15');
});

// ---------- Adoption: log in ----------

test('login: the camera credential fields are not treated as a site login or as prose', async () => {
  const user = userEvent.setup();
  renderApp();
  const login = await openLogin(user);
  const username = within(login).getByLabelText('Username');
  const password = () => within(login).getByLabelText('Password');

  expect(username).toHaveAttribute('name', 'onvif-user');
  expect(username).toHaveAttribute('autocomplete', 'off');
  expect(password()).toHaveAttribute('name', 'onvif-password');
  expect(password()).toHaveAttribute('type', 'password');

  const plain = () => {
    for (const field of [username, password()]) {
      expect(field).toHaveAttribute('spellcheck', 'false');
      expect(field).toHaveAttribute('autocapitalize', 'none');
      expect(field).toHaveAttribute('autocorrect', 'off');
    }
    expect(password()).toHaveAttribute('autocomplete', 'new-password');
  };
  plain();

  // Revealed, the password is an ordinary text input: the same rules must still hold.
  await user.click(within(login).getByRole('button', { name: 'Show password' }));
  expect(password()).toHaveAttribute('type', 'text');
  plain();
});

test('login: a refused login keeps the card open, marks the password and names the usual causes', async () => {
  const user = userEvent.setup();
  renderApp();

  await logIn(user, 'not-the-password');

  const login = screen.getByRole('dialog', { name: 'New camera found' });
  const alert = await within(login).findByRole('alert');
  expect(alert).toHaveTextContent('The camera refused the login');
  expect(within(alert).getAllByRole('listitem')).toHaveLength(3);
  expect(within(login).getByLabelText('Password')).toBeInvalid();
  expect(within(login).getByLabelText('Username')).toBeInvalid();

  await user.clear(within(login).getByLabelText('Password'));
  await user.type(within(login).getByLabelText('Password'), `${MOCK_ONVIF_PASSWORD}{Enter}`);

  expect(await screen.findByRole('dialog', { name: 'Assign streams' })).toBeInTheDocument();
  expect(screen.getByLabelText('Main stream')).toHaveValue('profile_1');
  expect(screen.getByLabelText('Sub stream')).toHaveValue('profile_2');
});

test('login: a 401 is not read as a refused camera login', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  renderApp(
    intercept(box, (method, path) =>
      method === 'POST' && path === 'adoptions'
        ? problem(401, { title: 'Your session has expired' })
        : undefined,
    ).fetch,
  );

  await logIn(user);

  const login = screen.getByRole('dialog', { name: 'New camera found' });
  expect(await within(login).findByRole('alert')).toHaveTextContent('Your session has expired');
  expect(within(login).getByLabelText('Password')).toBeValid();
});

test('login: hints that are not a list are left out, the message stays', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  renderApp(
    intercept(box, (method, path) =>
      method === 'POST' && path === 'adoptions'
        ? problem(422, { title: 'The camera refused the login', hints: 'check ONVIF' })
        : undefined,
    ).fetch,
  );

  await logIn(user);

  const alert = await screen.findByRole('alert');
  expect(alert).toHaveTextContent('The camera refused the login');
  expect(alert).not.toHaveTextContent('check ONVIF');
  expect(within(alert).queryByRole('list')).not.toBeInTheDocument();
});

// ---------- Adoption: confirm ----------

test('confirm: an error stays in the modal and can be tried again', async () => {
  const user = userEvent.setup();
  let failing = true;
  const box = createMockControlPlane();
  renderApp(
    intercept(box, (_method, path) =>
      failing && path.endsWith('/confirm')
        ? problem(500, { title: 'The recorder could not start' })
        : undefined,
    ).fetch,
  );
  await logIn(user);
  await user.click(await screen.findByRole('button', { name: 'Continue' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Tune streams' })).getByRole('button', {
      name: 'Skip',
    }),
  );
  const testStep = await screen.findByRole('dialog', { name: 'Test streams' });
  const start = within(testStep).getByRole('button', { name: 'Start recording' });
  // Recording can start once the test has passed.
  await waitFor(() => {
    expect(start).toBeEnabled();
  });

  await user.click(start);

  expect(await within(testStep).findByRole('alert')).toHaveTextContent(
    'The recorder could not start',
  );
  expect(start).toBeEnabled();
  expect(box.openAdoptions()).toHaveLength(1);

  failing = false;
  await user.click(start);

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
  expect(screen.getByRole('button', { name: 'Barn' })).toBeInTheDocument();
});

test('confirm: the new camera is announced in a region that was there before, and can be dismissed', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { calls, fetch } = intercept(box, () => undefined);
  renderApp(fetch);
  await screen.findByRole('table');
  const region = screen
    .getAllByRole('status')
    .find((candidate) => candidate.hasAttribute('data-toasts'));
  expect(region).toBeEmptyDOMElement();

  await logIn(user);
  await user.click(await screen.findByRole('button', { name: 'Continue' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Tune streams' })).getByRole('button', {
      name: 'Skip',
    }),
  );
  const start = await screen.findByRole('button', { name: 'Start recording' });
  await waitFor(() => {
    expect(start).toBeEnabled();
  });
  await user.click(start);

  await waitFor(() => {
    expect(region).toHaveTextContent('Camera added');
  });
  expect(region).toHaveTextContent('Barn');
  // A confirmed adoption is finished, not abandoned.
  expect(calls.filter((call) => call.startsWith('DELETE'))).toEqual([]);

  await user.click(within(region as HTMLElement).getByRole('button', { name: 'Dismiss' }));
  expect(region).toBeEmptyDOMElement();
});

// ---------- Adoption: leaving ----------

test.each([
  ['Cancel', (user: UserEvent) => user.click(screen.getByRole('button', { name: 'Cancel' }))],
  ['Escape', (user: UserEvent) => user.keyboard('{Escape}')],
  [
    'the close button',
    (user: UserEvent) => user.click(screen.getByRole('button', { name: 'Close' })),
  ],
  [
    'a press on the backdrop',
    (user: UserEvent) => user.pointer({ keys: '[MouseLeft]', target: screen.getByTestId('scrim') }),
  ],
])('leaving through %s deletes the adoption the login created', async (_name, leave) => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  renderApp(box.fetch);
  await logIn(user);
  await screen.findByRole('dialog', { name: 'Assign streams' });
  expect(box.openAdoptions()).toHaveLength(1);

  await leave(user);

  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  await waitFor(() => {
    expect(box.openAdoptions()).toEqual([]);
  });
});

test('leaving the screen deletes the adoption too', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { unmount } = renderApp(box.fetch);
  await logIn(user);
  await user.click(await screen.findByRole('button', { name: 'Continue' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Tune streams' })).getByRole('button', {
      name: 'Skip',
    }),
  );
  await screen.findByRole('dialog', { name: 'Test streams' });

  unmount();

  await waitFor(() => {
    expect(box.openAdoptions()).toEqual([]);
  });
});

test('leaving before any login asks the server for nothing', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const { calls, fetch } = intercept(box, () => undefined);
  renderApp(fetch);
  await openLogin(user);

  await user.keyboard('{Escape}');

  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(calls.filter((call) => call.startsWith('DELETE'))).toEqual([]);
});

test('leaving while the login is still on its way deletes the adoption once it arrives', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  // The camera takes its time: the login's answer waits until the test lets it go.
  let release: () => void = () => undefined;
  const held = new Promise<void>((resolve) => {
    release = resolve;
  });
  const methods: string[] = [];
  const fetch: Fetch = async (input, init) => {
    methods.push(init?.method ?? 'GET');
    if (init?.method === 'POST' && input.endsWith('/adoptions')) await held;
    return box.fetch(input, init);
  };
  renderApp(fetch);
  const login = await openLogin(user);
  await user.type(within(login).getByLabelText('Username'), MOCK_ONVIF_USERNAME);
  await user.type(within(login).getByLabelText('Password'), MOCK_ONVIF_PASSWORD);
  await user.click(within(login).getByRole('button', { name: 'Proceed' }));

  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(methods).not.toContain('DELETE');
  release();

  // The server created the adoption after the modal was gone; it must not be left there.
  await waitFor(() => {
    expect(methods).toContain('DELETE');
  });
  await waitFor(() => {
    expect(box.openAdoptions()).toEqual([]);
  });
});
