import { cleanup, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { PROBLEM_MEASURE_RUNNING, type FaceCoverageReport } from '../../api/types';
import manifest from './manifest.json';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { SystemCard } from './systemCard';
import { SystemCardSlots } from '../systemCards';

const NOW = Date.UTC(2026, 10, 30, 12, 0);

/** A box with face recognition on, as the card needs. */
async function mockClient(): Promise<ApiClient> {
  const mock = createMockControlPlane(NOW, { catalogued: manifest.models });
  const client = createApiClient({ fetch: (input, init) => mock.fetch(input, init) });
  await client.updateCameraSettings('gate', {
    values: { 'analysis.face_recognition': true },
  });
  return client;
}

function renderView(client: ApiClient, cameras: { id: string; name: string }[] = []) {
  return render(
    <ApiContext value={client}>
      <SystemCard cameras={cameras} />
    </ApiContext>,
  );
}

test('before the first measurement the card says so and offers Run', async () => {
  renderView(await mockClient());

  const card = await screen.findByRole('region', { name: 'Face coverage' });
  expect(within(card).getByText('No measurement yet.')).toBeInTheDocument();
  expect(within(card).getByRole('button', { name: 'Run' })).toBeEnabled();
  expect(within(card).queryByRole('table')).toBeNull();
});

test('Run starts the measurement, busy on the button until it answers, then the table shows', async () => {
  const client = await mockClient();
  let answer: (report: FaceCoverageReport) => void = () => undefined;
  const startFaceCoverage = vi.fn(
    () =>
      new Promise<FaceCoverageReport>((resolve) => {
        answer = resolve;
      }),
  );
  renderView({ ...client, startFaceCoverage });

  const run = await screen.findByRole('button', { name: 'Run' });
  await userEvent.click(run);

  expect(startFaceCoverage).toHaveBeenCalledWith({});
  expect(run).toHaveAttribute('aria-busy', 'true');
  expect(screen.queryByRole('status')).toBeNull();

  answer(await createApiClient({ fetch: createMockControlPlane(NOW).fetch }).startFaceCoverage({}));
  expect(await screen.findByRole('table', { name: 'Face coverage' })).toBeInTheDocument();
  const again = screen.getByRole('button', { name: 'Run again' });
  expect(again).not.toHaveAttribute('aria-busy');
});

test('while the measurement plans or re-reads, its progress shows and the button is busy', async () => {
  const client = await mockClient();
  await client.startFaceCoverage({ sample: 50 });
  const done = await client.getFaceCoverage();
  const reading: FaceCoverageReport = { ...done, state: 'reading', pending: 12 };

  renderView({ ...client, getFaceCoverage: () => Promise.resolve(reading) });

  expect(await screen.findByText(/12 jobs left/)).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Run again' })).toHaveAttribute('aria-busy', 'true');
});

test('a 409 says its reason on the card', async () => {
  const client = await mockClient();
  const startFaceCoverage = vi.fn(() =>
    Promise.reject(
      new ApiError({
        type: PROBLEM_MEASURE_RUNNING,
        title: 'A measurement is running',
        status: 409,
        detail: 'The earlier measurement still reads. Try again when it is done.',
      }),
    ),
  );
  renderView({ ...client, startFaceCoverage });

  await userEvent.click(await screen.findByRole('button', { name: 'Run' }));

  expect(await screen.findByRole('alert')).toHaveTextContent(
    'The earlier measurement still reads. Try again when it is done.',
  );
  expect(screen.getByRole('button', { name: 'Run' })).not.toHaveAttribute('aria-busy');
});

test('a non-admin never sees the card, and nothing is asked', async () => {
  const client = await mockClient();
  const getFaceCoverage = vi.fn(() => client.getFaceCoverage());
  const { container } = render(
    <ApiContext value={{ ...client, getFaceCoverage }}>
      <AsAdmin me={{ ...ADMIN_ME, isAdmin: false }}>
        <SystemCard cameras={[]} />
      </AsAdmin>
    </ApiContext>,
  );
  await new Promise((settle) => setTimeout(settle, 20));
  expect(container).toBeEmptyDOMElement();
  expect(getFaceCoverage).not.toHaveBeenCalled();
});

test("the latest measurement is a table of numbers per camera, under the camera's name", async () => {
  const client = await mockClient();
  const [first] = (await client.listDevices()).map((device) => device.id);
  await client.startFaceCoverage({ days: 7, sample: 0 });

  renderView(client, [{ id: first ?? '', name: 'Front door' }]);

  const table = await screen.findByRole('table', { name: 'Face coverage' });
  for (const header of ['Tracks', 'With face', 'Face 80 px', 'Nearest cut', 'Lost faces']) {
    expect(within(table).getAllByText(header).length).toBeGreaterThan(0);
  }
  expect(within(table).getByText('Front door')).toBeInTheDocument();
  expect(screen.queryByRole('table', { name: 'Dense re-read' })).toBeNull();
  expect(screen.queryByText(/·/)).toBeNull();
});

test('a dense re-read is a second table beside the normal reads', async () => {
  const client = await mockClient();
  await client.startFaceCoverage({ sample: 50 });

  renderView(client);

  const table = await screen.findByRole('table', { name: 'Dense re-read' });
  for (const header of ['Best face', 'Normal face', 'Gained', 'Best at']) {
    expect(within(table).getAllByText(header).length).toBeGreaterThan(0);
  }
});

test('the System page slot draws the card only while face recognition is on', async () => {
  const mock = createMockControlPlane(NOW, { catalogued: manifest.models });
  const client = createApiClient({ fetch: (input, init) => mock.fetch(input, init) });
  render(
    <ApiContext value={client}>
      <AsAdmin>
        <SystemCardSlots cameras={[]} />
      </AsAdmin>
    </ApiContext>,
  );
  await new Promise((settle) => setTimeout(settle, 20));
  expect(screen.queryByRole('region', { name: 'Face coverage' })).toBeNull();
  cleanup();

  render(
    <ApiContext value={await mockClient()}>
      <AsAdmin>
        <SystemCardSlots cameras={[]} />
      </AsAdmin>
    </ApiContext>,
  );
  expect(await screen.findByRole('region', { name: 'Face coverage' })).toBeInTheDocument();
});
