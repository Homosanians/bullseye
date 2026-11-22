import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { AdoptModal, NO_MULTICAST } from './AdoptModal';

/*
 * The find step's ways to a camera that multicast discovery does not list: an address with or
 * without a port, a scan of that camera's ports, and a scan of a network. The mock's Gate
 * answers ONVIF on 8899 at 198.51.100.20, Pier only on 34567 at 198.51.100.30, and a scan ends after
 * two polls.
 */

interface Call {
  method: string;
  path: string;
  body: string | null;
}

/** A scan polls once a second and ends after two polls. */
const SCAN_WAIT = { timeout: 8000 };

function renderFind(override: Partial<ApiClient> = {}) {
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
  const client = { ...createApiClient({ fetch: recording }), ...override };
  const view = render(
    <ApiContext value={client}>
      <AdoptModal onClose={vi.fn()} onAdopted={vi.fn()} />
    </ApiContext>,
  );
  return { calls, view };
}

const noMulticast = { listDiscoveredCameras: () => Promise.resolve([]) };

async function findDialog() {
  return screen.findByRole('dialog', { name: 'Add camera' });
}

test('the address form says a port may be given and has a port field of its own', async () => {
  renderFind();
  const find = await findDialog();

  expect(within(find).getByLabelText('Port (optional)')).toBeInTheDocument();
  expect(find).toHaveTextContent(
    'A port may be given here or as address:port. Without one, the usual ONVIF ports are tried.',
  );
});

test('an address alone finds a camera on a usual ONVIF port other than 80 and sends no port', async () => {
  const user = userEvent.setup();
  const { calls } = renderFind();
  const find = await findDialog();

  await user.type(within(find).getByLabelText('Add by address'), '198.51.100.20');
  await user.click(within(find).getByRole('button', { name: 'Find' }));

  const login = await screen.findByRole('dialog', { name: 'New camera found' });
  expect(login).toHaveTextContent('Bullet 2K at 198.51.100.20');
  expect(calls.find((call) => call.path === 'discovery/probe')?.body).toBe(
    JSON.stringify({ address: '198.51.100.20' }),
  );
});

test('a port typed in its field is sent as a number, and one that is not a port is refused before sending', async () => {
  const user = userEvent.setup();
  const { calls } = renderFind();
  const find = await findDialog();
  await user.type(within(find).getByLabelText('Add by address'), '198.51.100.20');

  await user.type(within(find).getByLabelText('Port (optional)'), '99999');
  await user.click(within(find).getByRole('button', { name: 'Find' }));
  expect(within(find).getByLabelText('Port (optional)')).toHaveAccessibleDescription(
    'Give a port from 1 to 65535, or leave it empty.',
  );
  expect(calls.some((call) => call.path === 'discovery/probe')).toBe(false);

  await user.clear(within(find).getByLabelText('Port (optional)'));
  await user.type(within(find).getByLabelText('Port (optional)'), '8899');
  await user.click(within(find).getByRole('button', { name: 'Find' }));
  await screen.findByRole('dialog', { name: 'New camera found' });
  expect(calls.find((call) => call.path === 'discovery/probe')?.body).toBe(
    JSON.stringify({ address: '198.51.100.20', port: 8899 }),
  );
});

test('when no usual port answers, the alert says what was tried and a scan of the camera’s ports finds it', async () => {
  const user = userEvent.setup();
  renderFind();
  const find = await findDialog();
  await user.type(within(find).getByLabelText('Add by address'), '198.51.100.30');
  await user.click(within(find).getByRole('button', { name: 'Find' }));

  const alert = await within(find).findByRole('alert');
  expect(alert).toHaveTextContent('No camera answered at that address');
  expect(alert).toHaveTextContent(
    'Nothing answered on 80, 8080, 8000, 8899, 2020, 5000, 6688, 10080, 443 and 8443 (10 ports).',
  );
  await waitFor(() => {
    expect(find).toHaveTextContent('Tries every port of the camera. Takes up to about 2 minutes.');
  });

  await user.click(within(find).getByRole('button', { name: 'Scan this camera’s ports' }));
  expect(await within(find).findByRole('progressbar', { name: 'Scan progress' })).toBeVisible();
  expect(within(find).getByRole('button', { name: 'Cancel scan' })).toBeVisible();

  const pier = await within(find).findByRole('button', { name: /Pier/ }, SCAN_WAIT);
  expect(pier).toHaveTextContent('198.51.100.30:34567');
  // The live region is filled after it renders.
  await waitFor(() => {
    expect(find).toHaveTextContent('Found ONVIF on port 34567.');
  });
  await user.click(pier);
  expect(await screen.findByRole('dialog', { name: 'New camera found' })).toHaveTextContent(
    'Turret HD at 198.51.100.30',
  );
});

test('a probe on a port given by hand offers no scan of the camera’s ports', async () => {
  const user = userEvent.setup();
  renderFind();
  const find = await findDialog();
  await user.type(within(find).getByLabelText('Add by address'), '198.51.100.30:80');
  await user.click(within(find).getByRole('button', { name: 'Find' }));

  expect(await within(find).findByRole('alert')).toHaveTextContent('Nothing answered on port 80.');
  expect(within(find).queryByRole('button', { name: 'Scan this camera’s ports' })).toBeNull();
});

test('a failed find is one red title, then the reason and its one hint as plain text, not a list', async () => {
  const user = userEvent.setup();
  renderFind();
  const find = await findDialog();
  await user.type(within(find).getByLabelText('Add by address'), '198.51.100.30:8080');
  await user.click(within(find).getByRole('button', { name: 'Find' }));

  const alert = await within(find).findByRole('alert');
  // Only the title is in the danger colour; the reason and the hint are the body's secondary text.
  const title = within(alert).getByText('No camera answered at that address');
  const body = within(alert).getByTestId('error-block-body');
  expect(body).not.toContainElement(title);
  expect(body).toHaveTextContent('Nothing answered on port 8080.');
  expect(body).toHaveTextContent(
    'Check the address and the port, that ONVIF is switched on in the camera, and that this server can reach it.',
  );
  // A single hint is a sentence, never a one-item bulleted list.
  expect(within(alert).queryByRole('list')).toBeNull();
});

test('a failed find without a port gives its two hints as steps', async () => {
  const user = userEvent.setup();
  renderFind();
  const find = await findDialog();
  await user.type(within(find).getByLabelText('Add by address'), '198.51.100.30');
  await user.click(within(find).getByRole('button', { name: 'Find' }));

  const alert = await within(find).findByRole('alert');
  expect(within(alert).getAllByRole('listitem')).toHaveLength(2);
});

test('when multicast finds nothing the step says why and offers a scan of the network, prefilled', async () => {
  const user = userEvent.setup();
  const { calls } = renderFind(noMulticast);
  const find = await findDialog();

  expect(await within(find).findByText(NO_MULTICAST)).toBeVisible();
  const range = within(find).getByLabelText('Network to scan');
  await waitFor(() => {
    expect(range).toHaveValue('198.51.100.0/24');
  });
  await waitFor(() => {
    expect(find).toHaveTextContent('The server runs in a container and cannot see your network');
  });

  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));
  await within(find).findByRole('button', { name: /Quay/ }, SCAN_WAIT);
  expect(within(find).getByRole('button', { name: /Gate/ })).toHaveTextContent(
    '198.51.100.20:8899',
  );
  // The HTTPS camera is found on the port it serves ONVIF over TLS on.
  expect(within(find).getByRole('button', { name: /Loft/ })).toHaveTextContent('198.51.100.40:443');
  // The live region is filled after it renders.
  await waitFor(() => {
    expect(find).toHaveTextContent('Found 3 cameras.');
  });
  expect(calls.find((call) => call.path === 'discovery/scan' && call.method === 'POST')?.body).toBe(
    JSON.stringify({ kind: 'network', range: '198.51.100.0/24' }),
  );
});

test('with cameras found by multicast the network scan is one button away', async () => {
  const user = userEvent.setup();
  renderFind();
  const find = await findDialog();
  await within(find).findByRole('button', { name: /Barn/ });

  expect(within(find).queryByText(NO_MULTICAST)).toBeNull();
  expect(within(find).queryByLabelText('Network to scan')).toBeNull();
  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));
  expect(within(find).getByLabelText('Network to scan')).toBeVisible();
});

test('a scan can be cancelled, and says so', async () => {
  const user = userEvent.setup();
  const { calls } = renderFind(noMulticast);
  const find = await findDialog();
  await waitFor(() => {
    expect(within(find).getByLabelText('Network to scan')).toHaveValue('198.51.100.0/24');
  });
  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));
  await user.click(await within(find).findByRole('button', { name: 'Cancel scan' }));

  await within(find).findByText('The scan was cancelled.', undefined, SCAN_WAIT);
  expect(calls.some((call) => call.path === 'discovery/scan' && call.method === 'DELETE')).toBe(
    true,
  );
  expect(within(find).queryByRole('button', { name: /Quay/ })).toBeNull();
});

test('closing the wizard while its scan runs cancels the scan', async () => {
  const user = userEvent.setup();
  const { calls, view } = renderFind(noMulticast);
  const find = await findDialog();
  await waitFor(() => {
    expect(within(find).getByLabelText('Network to scan')).toHaveValue('198.51.100.0/24');
  });
  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));
  await within(find).findByRole('button', { name: 'Cancel scan' });

  view.unmount();

  expect(calls.some((call) => call.path === 'discovery/scan' && call.method === 'DELETE')).toBe(
    true,
  );
});

test('a scan the box refuses to start is explained', async () => {
  const user = userEvent.setup();
  renderFind({
    ...noMulticast,
    startScan: () => Promise.reject(new Error('A scan is running already')),
  });
  const find = await findDialog();
  await waitFor(() => {
    expect(within(find).getByLabelText('Network to scan')).toHaveValue('198.51.100.0/24');
  });
  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));

  expect(await within(find).findByRole('alert')).toHaveTextContent(
    'Something went wrong in the app',
  );
  expect(within(find).getByRole('button', { name: 'Scan my network' })).toBeEnabled();
});
