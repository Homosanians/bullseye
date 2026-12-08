import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { Scan, ScanNetworks } from '../api/types';
import { AdoptModal, CONTAINER_HINT } from './AdoptModal';
import { editableRanges, listAddresses, rangesProblem, scanTime } from './scanRanges';

/*
 * The Add camera window: help in tips, the scan range from the box's own network,
 * and the confirm step above one /24.
 */

interface Call {
  method: string;
  path: string;
  body: string | null;
}

const NONE = { listDiscoveredCameras: () => Promise.resolve([]) };

function renderFind(networks: Partial<ScanNetworks>, override: Partial<ApiClient> = {}) {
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
  const client: ApiClient = {
    ...real,
    ...NONE,
    getScanNetworks: () =>
      Promise.resolve({
        suggested: '198.51.100.0/24',
        networks: ['198.51.100.0/24'],
        inContainer: false,
        ...networks,
      }),
    ...override,
  };
  const view = render(
    <ApiContext value={client}>
      <AdoptModal onClose={vi.fn()} onAdopted={vi.fn()} />
    </ApiContext>,
  );
  return { calls, view };
}

const scanCalls = (calls: Call[]) =>
  calls.filter((call) => call.path === 'discovery/scan' && call.method === 'POST');

async function findDialog() {
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await waitFor(() => {
    expect(within(find).getByLabelText('Network to scan')).not.toHaveValue('');
  });
  return find;
}

test('the help of the fields is in tips beside their labels, not in paragraphs under them', async () => {
  renderFind({});
  const find = await findDialog();

  const tip = within(find).getByRole('button', { name: 'More about the camera address' });
  const description = tip.getAttribute('aria-describedby');
  expect(description).not.toBeNull();
  expect(document.getElementById(description ?? '')).toHaveTextContent(
    'A port may be given here or as address:port.',
  );
  expect(within(find).getByRole('button', { name: 'More about scanning' })).toBeVisible();
  // The list under a heading that names the place; the address part is named once, by its field
  // (no "By address" heading over "Add by address"); adding without ONVIF is a small action.
  expect(within(find).getByRole('region', { name: 'On your network' })).toBeVisible();
  expect(within(find).getByRole('textbox', { name: 'Add by address' })).toBeVisible();
  expect(within(find).queryByRole('heading', { name: 'By address' })).toBeNull();
  expect(within(find).queryByRole('region', { name: 'Without ONVIF' })).toBeNull();
  expect(within(find).getByRole('button', { name: 'Add without ONVIF' })).toBeVisible();
});

test('the scan range is the box’s own network, and the container sentence is said only when the box cannot see a LAN', async () => {
  renderFind({ suggested: '10.20.0.0/16', inContainer: false });
  const find = await findDialog();
  expect(within(find).getByLabelText('Network to scan')).toHaveValue('10.20.0.0/16');
  expect(find).not.toHaveTextContent(CONTAINER_HINT);
});

test('the container sentence is shown when the box sees no LAN interface', async () => {
  renderFind({ suggested: '192.0.2.0/24', inContainer: true });
  const find = await findDialog();
  await waitFor(() => {
    expect(find).toHaveTextContent(CONTAINER_HINT);
  });
});

test('a scan of up to one /24 starts at once', async () => {
  const user = userEvent.setup();
  const { calls } = renderFind({ suggested: '198.51.100.0/24' });
  const find = await findDialog();

  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));

  await waitFor(() => {
    expect(scanCalls(calls)).toHaveLength(1);
  });
  expect(screen.queryByRole('dialog', { name: 'Scan this network?' })).toBeNull();
});

test('a scan of more than one /24 shows what it covers and starts only on "Scan all"', async () => {
  const user = userEvent.setup();
  const { calls } = renderFind({ suggested: '10.20.0.0/16' });
  const find = await findDialog();

  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));

  const confirm = await screen.findByRole('dialog', { name: 'Scan this network?' });
  expect(confirm).toHaveTextContent('65,536 addresses');
  expect(confirm).toHaveTextContent('about 13 minutes');
  expect(within(confirm).getByRole('list', { name: 'Ranges to scan' })).toHaveTextContent(
    '10.20.0.0/16',
  );
  expect(scanCalls(calls)).toHaveLength(0);

  await user.click(within(confirm).getByRole('button', { name: 'Scan all' }));

  await waitFor(() => {
    expect(scanCalls(calls)).toHaveLength(1);
  });
  expect(scanCalls(calls)[0]?.body).toBe(
    JSON.stringify({ kind: 'network', range: '10.20.0.0/16' }),
  );
});

test('cancelling the confirm scans nothing', async () => {
  const user = userEvent.setup();
  const { calls } = renderFind({ suggested: '10.20.0.0/16' });
  const find = await findDialog();
  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));
  const confirm = await screen.findByRole('dialog', { name: 'Scan this network?' });

  await user.click(within(confirm).getByRole('button', { name: 'Cancel' }));

  expect(screen.queryByRole('dialog', { name: 'Scan this network?' })).toBeNull();
  expect(await screen.findByRole('dialog', { name: 'Add camera' })).toBeVisible();
  expect(scanCalls(calls)).toHaveLength(0);
});

test('"Edit ranges" starts from the box’s /24 and the /24s of the cameras found, and scans the list', async () => {
  const user = userEvent.setup();
  const { calls } = renderFind({
    suggested: '10.20.0.0/16',
    networks: ['10.20.30.0/24'],
    cameraNetworks: ['10.20.0.0/24', '10.20.50.0/24'],
  });
  const find = await findDialog();
  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));
  const confirm = await screen.findByRole('dialog', { name: 'Scan this network?' });

  await user.click(within(confirm).getByRole('button', { name: 'Edit ranges' }));

  const edit = await screen.findByRole('dialog', { name: 'Edit ranges' });
  const field = within(edit).getByLabelText('Ranges to scan');
  expect(field).toHaveValue('10.20.30.0/24, 10.20.0.0/24, 10.20.50.0/24');

  await user.click(within(edit).getByRole('button', { name: 'Scan' }));

  await waitFor(() => {
    expect(scanCalls(calls)).toHaveLength(1);
  });
  expect(scanCalls(calls)[0]?.body).toBe(
    JSON.stringify({ kind: 'network', range: '10.20.30.0/24, 10.20.0.0/24, 10.20.50.0/24' }),
  );
});

test('a list that is not networks is refused in the field before anything is sent', async () => {
  const user = userEvent.setup();
  const { calls } = renderFind({ suggested: '10.20.0.0/16', networks: ['10.20.30.0/24'] });
  const find = await findDialog();
  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));
  await user.click(await screen.findByRole('button', { name: 'Edit ranges' }));
  const edit = await screen.findByRole('dialog', { name: 'Edit ranges' });
  const field = within(edit).getByLabelText('Ranges to scan');

  await user.clear(field);
  await user.type(field, '10.20.0.0/24, cameras');
  await user.click(within(edit).getByRole('button', { name: 'Scan' }));

  expect(field).toHaveAccessibleDescription(
    '“cameras” is not a network. Write it as 192.0.2.0/24.',
  );
  expect(scanCalls(calls)).toHaveLength(0);
});

test('a scan on open of more than one /24 asks first, as a typed one does', async () => {
  const { calls } = renderFind({ suggested: '10.20.0.0/16', scanOnOpen: true, networkScan: true });

  const confirm = await screen.findByRole('dialog', { name: 'Scan this network?' });

  expect(confirm).toHaveTextContent('65,536 addresses');
  expect(scanCalls(calls)).toHaveLength(0);
});

test('a scan on open of up to one /24 starts at once', async () => {
  const { calls } = renderFind({
    suggested: '198.51.100.0/24',
    scanOnOpen: true,
    networkScan: true,
  });

  await waitFor(() => {
    expect(scanCalls(calls)).toHaveLength(1);
  });
  expect(screen.queryByRole('dialog', { name: 'Scan this network?' })).toBeNull();
});

test('a scan whose start is answered after the window was closed is cancelled', async () => {
  const user = userEvent.setup();
  let answer: (scan: Scan) => void = () => undefined;
  const cancelScan = vi.fn(() => Promise.resolve());
  const { view } = renderFind(
    { suggested: '198.51.100.0/24' },
    {
      startScan: () =>
        new Promise<Scan>((resolve) => {
          answer = resolve;
        }),
      cancelScan,
    },
  );
  const find = await findDialog();
  await user.click(within(find).getByRole('button', { name: 'Scan my network' }));

  view.unmount();
  answer({
    kind: 'network',
    state: 'running',
    done: 0,
    total: 254,
    cameras: [],
    message: null,
  });

  await waitFor(() => {
    expect(cancelScan).toHaveBeenCalledTimes(1);
  });
});

test('the list of ranges is counted, checked and timed', () => {
  expect(listAddresses('10.20.0.0/24')).toBe(256);
  expect(listAddresses('10.20.0.0/24, 10.20.50.0/24, 10.20.0.0/24')).toBe(512);
  expect(listAddresses('10.20.0.0/16')).toBe(65536);
  expect(listAddresses('nonsense')).toBeNull();
  expect(rangesProblem('10.20.0.0/16, 10.1.0.0/16')).toMatch(/at most 65536/);
  expect(rangesProblem('')).toMatch(/at least one/);
  expect(rangesProblem('10.20.0.0/24, 10.20.50.0/24')).toBeNull();
  expect(
    editableRanges(['10.20.30.0/24', '172.18.0.0/24'], ['10.20.30.0/24', '10.20.50.0/24']),
  ).toBe('10.20.30.0/24, 10.20.50.0/24');
  expect(scanTime(256)).toBe('under a minute');
  expect(scanTime(65536)).toBe('about 13 minutes');
});
