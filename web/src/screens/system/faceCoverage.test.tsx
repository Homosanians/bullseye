import { render, screen, waitFor, within } from '@testing-library/react';
import { expect, test } from 'vitest';
import { createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { FaceCoverageView } from './FaceCoverage';

const NOW = Date.UTC(2026, 10, 30, 12, 0);

function mockClient(): ApiClient {
  return createApiClient({ fetch: createMockControlPlane(NOW).fetch });
}

function renderView(client: ApiClient, cameras: { id: string; name: string }[] = []) {
  return render(
    <ApiContext value={client}>
      <FaceCoverageView cameras={cameras} />
    </ApiContext>,
  );
}

test('before the first measurement nothing is drawn', async () => {
  const client = mockClient();
  let asked = false;
  const { container } = renderView({
    ...client,
    getFaceCoverage: () => {
      asked = true;
      return client.getFaceCoverage();
    },
  });
  await waitFor(() => {
    expect(asked).toBe(true);
  });
  await new Promise((settle) => setTimeout(settle, 0));
  expect(container).toBeEmptyDOMElement();
});

test("the latest measurement is a table of numbers per camera, under the camera's name", async () => {
  const client = mockClient();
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
  const client = mockClient();
  await client.startFaceCoverage({ sample: 50 });

  renderView(client);

  const table = await screen.findByRole('table', { name: 'Dense re-read' });
  for (const header of ['Best face', 'Normal face', 'Gained', 'Best at']) {
    expect(within(table).getAllByText(header).length).toBeGreaterThan(0);
  }
});
