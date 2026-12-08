import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type ApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import {
  MOCK_CAMERA_CERTIFICATE,
  MOCK_ONVIF_PASSWORD,
  MOCK_ONVIF_USERNAME,
  createMockControlPlane,
} from '../api/mock';
import {
  PROBLEM_CAMERA_LOGIN_REFUSED,
  type Device,
  type DiscoveredCamera,
  type StartAdoptionRequest,
} from '../api/types';
import { AdoptModal } from './AdoptModal';
import { BATCH_CONCURRENCY, chooseNames } from './AdoptMany';
import { fingerprintLines } from './CertificateFacts';

/*
 * Adopting several found cameras with one ONVIF login. The mock answers the single
 * flow's calls; the tests break single calls on purpose.
 */

interface Call {
  method: string;
  path: string;
  body: string | null;
}

const found = (id: string, name: string, address: string): DiscoveredCamera => ({
  id,
  name,
  model: 'Dome 2K',
  address,
  port: 80,
  secure: false,
});

const FIVE = [
  found('found-barn', 'Barn', '192.0.2.61'),
  found('found-attic', 'Attic', '192.0.2.62'),
  found('found-shed', 'Shed', '192.0.2.63'),
  found('found-quay', 'Quay', '198.51.100.15'),
  found('found-gate', 'Gate', '198.51.100.20'),
];

const LOFT: DiscoveredCamera = {
  id: 'found-loft',
  name: 'Loft',
  model: 'Dome 2K',
  address: '198.51.100.40',
  port: 443,
  secure: true,
};

const refused = () =>
  new ApiError({
    type: PROBLEM_CAMERA_LOGIN_REFUSED,
    title: 'The camera refused the login',
    status: 422,
  });

function setup(override: (real: ApiClient) => Partial<ApiClient> = () => ({})) {
  const box = createMockControlPlane();
  const calls: Call[] = [];
  const recording: Fetch = (input, init) => {
    calls.push({
      method: init?.method ?? 'GET',
      path: input.replace(/^api\/v1\//, ''),
      body: typeof init?.body === 'string' ? init.body : null,
    });
    return box.fetch(input, init);
  };
  const real = createApiClient({ fetch: recording });
  const client = { ...real, ...override(real) };
  const onClose = vi.fn();
  const onAdoptedMany = vi.fn<(devices: Device[]) => void>();
  render(
    <ApiContext value={client}>
      <AdoptModal onClose={onClose} onAdopted={vi.fn()} onAdoptedMany={onAdoptedMany} />
    </ApiContext>,
  );
  return { box, calls, client, onClose, onAdoptedMany };
}

async function selectAll(user: ReturnType<typeof userEvent.setup>, label: string) {
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await within(find).findByRole('list', { name: 'Cameras found' });
  // With cameras to choose, the choose-or-tick line is said.
  expect(find).toHaveTextContent('tick several to adopt them together');
  await user.click(within(find).getByRole('checkbox', { name: 'Select all' }));
  await user.click(within(find).getByRole('button', { name: label }));
}

async function signIn(
  user: ReturnType<typeof userEvent.setup>,
  password: string = MOCK_ONVIF_PASSWORD,
) {
  const dialog = await screen.findByRole('dialog', { name: /^Adopt \d+ cameras?$/ });
  await user.type(within(dialog).getByLabelText('Username'), MOCK_ONVIF_USERNAME);
  await user.type(within(dialog).getByLabelText('Password'), password);
  await user.click(within(dialog).getByRole('button', { name: 'Adopt' }));
}

const SLOW = { timeout: 8000 };

test('select all, adopt three cameras: two fail with a wrong login and are tried again with another login', async () => {
  const user = userEvent.setup();
  const asked: string[] = [];
  const refusedOnce = new Set<string>();
  const { onAdoptedMany, calls } = setup((real) => ({
    startAdoption: (request: StartAdoptionRequest) => {
      asked.push(request.cameraId);
      if (
        (request.cameraId === 'found-shed' || request.cameraId === 'found-attic') &&
        !refusedOnce.has(request.cameraId)
      ) {
        refusedOnce.add(request.cameraId);
        return Promise.reject(refused());
      }
      return real.startAdoption(request);
    },
  }));

  await selectAll(user, 'Adopt 3 cameras');
  await signIn(user);

  const dialog = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  await within(dialog).findByText('1 of 3 adopted, 2 failed', undefined, SLOW);
  expect(within(dialog).getByRole('list', { name: 'Cameras' })).toHaveTextContent(
    'The camera refused the login',
  );
  expect(onAdoptedMany).toHaveBeenCalledTimes(1);
  expect(onAdoptedMany.mock.calls[0]?.[0].map((device) => device.name)).toEqual(['Barn']);
  // Short verbs that say what happens; the primary Done comes last.
  expect(
    within(dialog)
      .getAllByRole('button')
      .map((button) => button.textContent),
  ).toEqual(expect.arrayContaining(['Try each again', 'Change login', 'Done']));
  expect(within(dialog).getAllByRole('button').at(-1)).toHaveTextContent('Done');

  // Only the failed cameras are run again, with a login typed anew.
  await user.click(within(dialog).getByRole('button', { name: 'Change login' }));
  const again = await screen.findByRole('dialog', { name: 'Adopt 2 cameras' });
  expect(within(again).getByLabelText('Username')).toHaveValue('');
  expect(within(again).getByLabelText('Password')).toHaveValue('');
  await user.type(within(again).getByLabelText('Username'), MOCK_ONVIF_USERNAME);
  await user.type(within(again).getByLabelText('Password'), MOCK_ONVIF_PASSWORD);
  await user.click(within(again).getByRole('button', { name: 'Adopt' }));

  const last = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  await within(last).findByText('3 of 3 adopted', undefined, SLOW);
  expect(asked.filter((id) => id === 'found-shed')).toHaveLength(2);
  expect(asked.filter((id) => id === 'found-attic')).toHaveLength(2);
  expect(asked.filter((id) => id === 'found-barn')).toHaveLength(1);
  expect(onAdoptedMany).toHaveBeenCalledTimes(2);
  expect(onAdoptedMany.mock.calls[1]?.[0].map((device) => device.name).sort()).toEqual([
    'Attic',
    'Shed',
  ]);
  // The refused tries never reach the box: Barn once, then Attic and Shed again.
  expect(calls.filter((call) => call.method === 'POST' && call.path === 'adoptions')).toHaveLength(
    3,
  );
});

test('one failed camera is offered one way on, "Try again", which opens its own steps', async () => {
  const user = userEvent.setup();
  let shedTries = 0;
  setup((real) => ({
    startAdoption: (request: StartAdoptionRequest) => {
      if (request.cameraId === 'found-shed' && shedTries++ === 0) return Promise.reject(refused());
      return real.startAdoption(request);
    },
  }));

  await selectAll(user, 'Adopt 3 cameras');
  await signIn(user);

  const dialog = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  await within(dialog).findByText('2 of 3 adopted, 1 failed', undefined, SLOW);
  // No "each" or "one by one" for one camera, and no second way that asks for the login too.
  expect(
    within(dialog)
      .getAllByRole('button')
      .map((button) => button.textContent)
      .filter((words) => words !== ''),
  ).toEqual(['Try again', 'Done']);

  await user.click(within(dialog).getByRole('button', { name: 'Try again' }));
  const login = await screen.findByRole('dialog', { name: 'New camera found' });
  expect(login).toHaveTextContent('Shed');
});

test('a failed camera lists the causes its detail leads to, as the single flow does', async () => {
  const user = userEvent.setup();
  setup(() => ({
    startAdoption: () =>
      Promise.reject(
        new ApiError({
          type: PROBLEM_CAMERA_LOGIN_REFUSED,
          title: 'The camera refused the login',
          status: 422,
          detail: 'Check the user name and password, then the usual causes:',
          hints: ['ONVIF is switched off on the camera', 'The camera needs a separate ONVIF user'],
        }),
      ),
  }));
  await selectAll(user, 'Adopt 3 cameras');
  await signIn(user);
  const dialog = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  await within(dialog).findByText('0 of 3 adopted, 3 failed', undefined, SLOW);
  const row = within(dialog).getAllByRole('listitem')[0];
  if (!row) throw new Error('no row');
  const causes = within(row).getByRole('list', { name: 'Causes' });
  expect(
    within(causes)
      .getAllByRole('listitem')
      .map((item) => item.textContent),
  ).toEqual(['ONVIF is switched off on the camera', 'The camera needs a separate ONVIF user']);
});

test('no more than three cameras are adopted at the same time', async () => {
  const user = userEvent.setup();
  let running = 0;
  let most = 0;
  setup((real) => ({
    listDiscoveredCameras: () => Promise.resolve(FIVE),
    testAdoption: async (id: string) => {
      running += 1;
      most = Math.max(most, running);
      await new Promise((resolve) => setTimeout(resolve, 40));
      running -= 1;
      return real.testAdoption(id);
    },
  }));

  await selectAll(user, 'Adopt 5 cameras');
  await signIn(user);

  const dialog = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  await within(dialog).findByText('5 of 5 adopted', undefined, SLOW);
  expect(BATCH_CONCURRENCY).toBe(3);
  expect(most).toBe(3);
});

test('cameras named alike, or like a device there is, are told apart before they are stored, in list order', async () => {
  const user = userEvent.setup();
  const { calls, onAdoptedMany } = setup(() => ({
    listDiscoveredCameras: () =>
      Promise.resolve([
        found('found-barn', 'Dome', '192.0.2.61'),
        found('found-attic', 'Dome', '192.0.2.62'),
        found('found-shed', 'Gate', '192.0.2.63'),
      ]),
  }));

  await selectAll(user, 'Adopt 3 cameras');
  await signIn(user);
  const dialog = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  await within(dialog).findByText('3 of 3 adopted', undefined, SLOW);

  // The names go with the confirmation: the first Dome keeps the camera's own name, and there is
  // a Gate already (the mock's), so that one is the second.
  const confirms = calls.filter((call) => call.path.endsWith('/confirm'));
  expect(confirms.map((call) => call.body).sort()).toEqual(
    [null, JSON.stringify({ name: 'Dome 2' }), JSON.stringify({ name: 'Gate 2' })].sort(),
  );
  expect(calls.some((call) => call.method === 'PATCH')).toBe(false);
  expect(onAdoptedMany).toHaveBeenCalledTimes(1);
});

test('each selected camera has a name field, prefilled; an edited name goes with the confirmation', async () => {
  const user = userEvent.setup();
  const { calls } = setup(() => ({
    listDiscoveredCameras: () =>
      Promise.resolve([
        found('found-barn', 'Dome', '192.0.2.61'),
        found('found-attic', 'Dome', '192.0.2.62'),
      ]),
  }));

  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await within(find).findByRole('list', { name: 'Cameras found' });
  await user.click(within(find).getByRole('checkbox', { name: 'Select all' }));
  const first = within(find).getByLabelText('Name for Dome', {
    selector: '[name="camera-name-found-barn"]',
  });
  const second = within(find).getByLabelText('Name for Dome', {
    selector: '[name="camera-name-found-attic"]',
  });
  expect(first).toHaveValue('Dome');
  expect(second).toHaveValue('Dome 2');

  await user.clear(second);
  await user.type(second, 'Frontage');
  await user.click(within(find).getByRole('button', { name: 'Adopt 2 cameras' }));
  await signIn(user);
  const dialog = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  await within(dialog).findByText('2 of 2 adopted', undefined, SLOW);

  const confirms = calls.filter((call) => call.path.endsWith('/confirm'));
  expect(confirms.map((call) => call.body).sort()).toEqual(
    [null, JSON.stringify({ name: 'Frontage' })].sort(),
  );
});

test('a name that is taken is refused at its field and Adopt waits', async () => {
  const user = userEvent.setup();
  setup();

  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await within(find).findByRole('list', { name: 'Cameras found' });
  await user.click(within(find).getByRole('checkbox', { name: 'Select all' }));
  const barn = within(find).getByLabelText('Name for Barn');
  await user.clear(barn);
  // Gate is a device the mock has; Attic is the next camera of the batch.
  await user.type(barn, 'gate');
  expect(within(find).getAllByText('Another camera already has this name.')).toHaveLength(1);
  expect(within(find).getByRole('button', { name: 'Adopt 3 cameras' })).toBeDisabled();
  await user.clear(barn);
  await user.type(barn, 'attic');
  expect(within(find).getAllByText('Another camera already has this name.').length).toBeGreaterThan(
    0,
  );
  expect(within(find).getByRole('button', { name: 'Adopt 3 cameras' })).toBeDisabled();
  await user.clear(barn);
  await user.type(barn, 'Barn');
  expect(within(find).getByRole('button', { name: 'Adopt 3 cameras' })).toBeEnabled();
});

test('each row of the progress list shows its name and its status word as separate elements', async () => {
  const user = userEvent.setup();
  setup();

  await selectAll(user, 'Adopt 3 cameras');
  await signIn(user);

  const dialog = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  await within(dialog).findByText('3 of 3 adopted', undefined, SLOW);
  const rows = within(within(dialog).getByRole('list', { name: 'Cameras' })).getAllByRole(
    'listitem',
  );
  expect(rows).toHaveLength(3);
  for (const row of rows) {
    const name = within(row).getByText(/^(Barn|Attic|Shed)$/);
    const status = within(row).getByText('Adopted');
    expect(name).not.toBe(status);
    expect(name.title).toBe(name.textContent);
  }
});

test('the names to store are worked out against the devices and the batch', () => {
  expect(chooseNames(['Dome', 'Dome', 'Dome'], [])).toEqual([null, 'Dome 2', 'Dome 3']);
  expect(chooseNames(['Dome', 'Dome'], ['dome', 'Dome 2'])).toEqual(['Dome 3', 'Dome 4']);
  expect(chooseNames(['Barn', 'Attic'], ['Gate'])).toEqual([null, null]);
});

test('"Try each again" opens the single flow for each failed camera in turn, then the list', async () => {
  const user = userEvent.setup();
  const refusedOnce = new Set<string>();
  const { onAdoptedMany } = setup((real) => ({
    startAdoption: (request: StartAdoptionRequest) => {
      if (
        (request.cameraId === 'found-barn' || request.cameraId === 'found-attic') &&
        !refusedOnce.has(request.cameraId)
      ) {
        refusedOnce.add(request.cameraId);
        return Promise.reject(refused());
      }
      return real.startAdoption(request);
    },
  }));
  await selectAll(user, 'Adopt 3 cameras');
  await signIn(user);
  const batch = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  await within(batch).findByText('1 of 3 adopted, 2 failed', undefined, SLOW);
  await user.click(within(batch).getByRole('button', { name: 'Try each again' }));

  // Wrong for the batch, right for each by itself: login, streams, test, then the next.
  for (const camera of ['Barn', 'Attic']) {
    const login = await screen.findByRole('dialog', { name: 'New camera found' });
    expect(login).toHaveTextContent(camera);
    await user.type(within(login).getByLabelText('Username'), MOCK_ONVIF_USERNAME);
    await user.type(within(login).getByLabelText('Password'), MOCK_ONVIF_PASSWORD);
    await user.click(within(login).getByRole('button', { name: 'Proceed' }));
    await user.click(await screen.findByRole('button', { name: 'Continue' }));
    await user.click(
      within(await screen.findByRole('dialog', { name: 'Tune streams' })).getByRole('button', {
        name: 'Skip',
      }),
    );
    await user.click(await screen.findByRole('button', { name: 'Start recording' }, SLOW));
  }

  // After the last one: the list again, with the window still open.
  expect(await screen.findByRole('dialog', { name: 'Add camera' })).toBeVisible();
  expect(
    onAdoptedMany.mock.calls
      .flatMap((call) => call[0])
      .map((device) => device.name)
      .sort(),
  ).toEqual(['Attic', 'Barn', 'Shed']);
});

test('a batch that is stopped adopts nothing more', async () => {
  const user = userEvent.setup();
  let release: () => void = () => undefined;
  const { onClose, onAdoptedMany } = setup((real) => ({
    testAdoption: async (id: string) => {
      await new Promise<void>((resolve) => {
        release = resolve;
      });
      return real.testAdoption(id);
    },
  }));
  await selectAll(user, 'Adopt 3 cameras');
  await signIn(user);
  const dialog = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  await within(dialog).findByText('0 of 3 adopted', undefined, SLOW);

  await user.click(within(dialog).getByRole('button', { name: 'Close' }));
  const ask = await screen.findByRole('dialog', { name: 'Stop adopting the rest?' });
  expect(ask).toHaveTextContent('Cameras being added right now may still finish');
  await user.click(within(ask).getByRole('button', { name: 'Stop' }));
  expect(onClose).toHaveBeenCalledTimes(1);

  release();
  await new Promise((resolve) => setTimeout(resolve, 200));
  expect(onAdoptedMany).not.toHaveBeenCalled();
});

test('an HTTPS camera whose certificate is not trusted waits for the user, who trusts what the box saw', async () => {
  const user = userEvent.setup();
  const { calls } = setup(() => ({
    listDiscoveredCameras: () => Promise.resolve([FIVE[0] as DiscoveredCamera, LOFT]),
  }));

  await selectAll(user, 'Adopt 2 cameras');
  await signIn(user);

  const dialog = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  const panel = await within(dialog).findByRole('region', { name: 'Trust these certificates' });
  expect(panel).toHaveTextContent(
    fingerprintLines(MOCK_CAMERA_CERTIFICATE.sha256).join(':').slice(0, 23),
  );
  expect(panel).toHaveTextContent('CN=Loft camera, O=Simulated');
  // The plain camera was adopted meanwhile; the HTTPS one got no login.
  await within(dialog).findByText('1 of 2 adopted', undefined, SLOW);
  expect(
    calls.some((call) => call.path === 'adoptions' && call.body?.includes('found-loft') === true),
  ).toBe(false);

  await user.click(within(panel).getByRole('button', { name: 'Trust all listed' }));
  await within(dialog).findByText('2 of 2 adopted', undefined, SLOW);
  const trust = calls.find((call) => call.path === 'discovery/cameras/found-loft/certificate');
  expect(trust?.body).toBe(JSON.stringify({ sha256: MOCK_CAMERA_CERTIFICATE.sha256 }));
});

test('a certificate that is unticked is not trusted and its camera fails', async () => {
  const user = userEvent.setup();
  const { calls } = setup(() => ({
    listDiscoveredCameras: () => Promise.resolve([FIVE[0] as DiscoveredCamera, LOFT]),
  }));
  await selectAll(user, 'Adopt 2 cameras');
  await signIn(user);
  const dialog = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  const panel = await within(dialog).findByRole('region', { name: 'Trust these certificates' });

  await user.click(within(panel).getByRole('checkbox', { name: /Loft/ }));
  await user.click(within(panel).getByRole('button', { name: 'Trust all listed' }));

  await within(dialog).findByText('1 of 2 adopted, 1 failed', undefined, SLOW);
  expect(calls.some((call) => call.path.endsWith('/certificate'))).toBe(false);
});

test('with a trusted certificate required the HTTPS camera fails as in the single flow', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const real = createApiClient({ fetch: box.fetch });
  const settings = await real.getSettings();
  await real.updateSettings({
    values: { 'cameras.tls_trust': 'require_trusted' },
    revision: settings.revision,
  });
  render(
    <ApiContext
      value={{
        ...real,
        listDiscoveredCameras: () => Promise.resolve([FIVE[0] as DiscoveredCamera, LOFT]),
      }}
    >
      <AdoptModal onClose={vi.fn()} onAdopted={vi.fn()} onAdoptedMany={vi.fn()} />
    </ApiContext>,
  );

  await selectAll(user, 'Adopt 2 cameras');
  await signIn(user);

  const dialog = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  await within(dialog).findByText('1 of 2 adopted, 1 failed', undefined, SLOW);
  expect(within(dialog).getByRole('list', { name: 'Cameras' })).toHaveTextContent(
    "The camera's certificate is not trusted",
  );
  expect(within(dialog).queryByRole('region', { name: 'Trust these certificates' })).toBeNull();
});

test('closing in the middle asks, keeps the cameras already adopted and adopts no more', async () => {
  const user = userEvent.setup();
  const ids = new Map<string, string>();
  const asked: string[] = [];
  const { onClose, onAdoptedMany } = setup((real) => ({
    listDiscoveredCameras: () => Promise.resolve(FIVE),
    startAdoption: async (request: StartAdoptionRequest) => {
      asked.push(request.cameraId);
      const adoption = await real.startAdoption(request);
      ids.set(adoption.id, request.cameraId);
      return adoption;
    },
    // The cameras after the first three never finish their test, so the rest stay waiting.
    testAdoption: (id: string) =>
      ids.get(id) === 'found-barn' ? real.testAdoption(id) : new Promise(() => undefined),
  }));
  await selectAll(user, 'Adopt 5 cameras');
  await signIn(user);
  const dialog = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  await within(dialog).findByText('1 of 5 adopted', undefined, SLOW);

  await user.click(within(dialog).getByRole('button', { name: 'Close' }));
  const ask = await screen.findByRole('dialog', { name: 'Stop adopting the rest?' });
  // Not now: the batch goes on.
  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  expect(onClose).not.toHaveBeenCalled();
  await user.click(await screen.findByRole('button', { name: 'Stop' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Stop adopting the rest?' })).getByRole(
      'button',
      { name: 'Stop' },
    ),
  );

  expect(onClose).toHaveBeenCalledTimes(1);
  expect(onAdoptedMany).toHaveBeenCalledTimes(1);
  expect(onAdoptedMany.mock.calls[0]?.[0].map((device) => device.name)).toEqual(['Barn']);
  // The last camera never began.
  expect(asked).not.toContain('found-gate');
});

test('the password is sent in the body of the request only: not in an address, not in storage', async () => {
  const user = userEvent.setup();
  const { calls } = setup();
  await selectAll(user, 'Adopt 3 cameras');
  await signIn(user);
  const dialog = await screen.findByRole('dialog', { name: 'Adopting cameras' });
  await within(dialog).findByText('3 of 3 adopted', undefined, SLOW);

  expect(calls.some((call) => call.path.includes(MOCK_ONVIF_PASSWORD))).toBe(false);
  expect(window.location.href).not.toContain(MOCK_ONVIF_PASSWORD);
  expect(Object.entries(localStorage).join()).not.toContain(MOCK_ONVIF_PASSWORD);
  expect(Object.entries(sessionStorage).join()).not.toContain(MOCK_ONVIF_PASSWORD);
  const sent = calls.filter((call) => call.body?.includes(MOCK_ONVIF_PASSWORD) === true);
  expect(sent.map((call) => `${call.method} ${call.path}`)).toEqual([
    'POST adoptions',
    'POST adoptions',
    'POST adoptions',
  ]);
  // The window shows no password once the batch is under way.
  expect(document.body.innerHTML).not.toContain(MOCK_ONVIF_PASSWORD);
});
