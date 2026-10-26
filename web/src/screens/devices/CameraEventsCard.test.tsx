import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { CameraEventPath } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { CameraEventsCard } from './CameraEventsCard';

function renderCard(cameraId: string, override?: CameraEventPath) {
  const box = createMockControlPlane(Date.now());
  const fetch: Fetch = (input, init) =>
    override && input.endsWith(`devices/${cameraId}/events`)
      ? Promise.resolve(
          new Response(JSON.stringify(override), {
            status: 200,
            headers: { 'content-type': 'application/json' },
          }),
        )
      : box.fetch(input, init);
  return render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <CameraEventsCard cameraId={cameraId} />
      </AsAdmin>
    </ApiContext>,
  );
}

test('front_gate_receives_by_pullpoint', async () => {
  renderCard('gate');
  expect(await screen.findByText('Receiving by PullPoint')).toBeInTheDocument();
  // It has had an event ten minutes ago, drawn in the box's formats.
  expect(screen.getByText('Last event')).toBeInTheDocument();
  expect(screen.queryByText('None yet')).toBeNull();
});

test('yard_receives_by_notification', async () => {
  renderCard('yard');
  expect(await screen.findByText('Receiving by notification')).toBeInTheDocument();
});

test('shed_says_it_sends_no_events_and_why', async () => {
  renderCard('shed');
  expect(await screen.findByText('This camera sends no events')).toBeInTheDocument();
  expect(screen.getByText('None yet')).toBeInTheDocument();
});

test('a_camera_that_is_reconnecting_says_so_with_its_reason', async () => {
  renderCard('yard', {
    path: 'basic',
    state: 'failing',
    lastEventAt: null,
    reason: 'Needs the server reachable from the camera.',
  });
  expect(await screen.findByText('Reconnecting…')).toBeInTheDocument();
  expect(screen.getByText('Needs the server reachable from the camera.')).toBeInTheDocument();
});
