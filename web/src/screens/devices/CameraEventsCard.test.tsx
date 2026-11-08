import { render, screen, waitFor } from '@testing-library/react';
import { expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { CameraEventPath } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { CameraEventsCard } from './CameraEventsCard';

/** Renders the card; with `answers`, each read of the path takes the next one (the last one repeats). */
function renderCard(
  cameraId: string,
  override?: CameraEventPath,
  options: { answers?: CameraEventPath[]; refreshMs?: number } = {},
) {
  const box = createMockControlPlane(Date.now());
  const answers = options.answers ?? (override ? [override] : []);
  let reads = 0;
  const fetch: Fetch = (input, init) => {
    if (answers.length > 0 && input.endsWith(`devices/${cameraId}/events`)) {
      const answer = answers[Math.min(reads++, answers.length - 1)];
      return Promise.resolve(
        new Response(JSON.stringify(answer), {
          status: 200,
          headers: { 'content-type': 'application/json' },
        }),
      );
    }
    return box.fetch(input, init);
  };
  const view = render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <CameraEventsCard cameraId={cameraId} refreshMs={options.refreshMs} />
      </AsAdmin>
    </ApiContext>,
  );
  return { ...view, reads: () => reads };
}

/** Still checking is a wait (README rule 24): the card aria-busy, its value a skeleton, no words. */
async function checking() {
  const card = await screen.findByRole('region', { name: 'Events' });
  await waitFor(() => {
    expect(card.querySelector('[data-testid="skeleton-bone"]')).not.toBeNull();
  });
  expect(card).toHaveAttribute('aria-busy', 'true');
  expect(screen.queryByText(/Checking for events/)).toBeNull();
  expect(screen.getByText('Events')).toBeInTheDocument();
}

test('a_card_that_starts_checking_shows_the_settled_path_after_the_next_read_without_a_reopen', async () => {
  const card = renderCard('gate', undefined, {
    refreshMs: 300, // long enough to see the checking skeleton under a busy test run
    answers: [
      { path: null, state: 'checking', lastEventAt: null, reason: null },
      { path: 'pullpoint', state: 'receiving', lastEventAt: null, reason: null },
    ],
  });
  await checking();
  expect(await screen.findByText('Receiving by PullPoint')).toBeInTheDocument();
  expect(screen.getByRole('region', { name: 'Events' })).not.toHaveAttribute('aria-busy');
  // Settled: it reads no more.
  const settledAt = card.reads();
  await new Promise((resolve) => setTimeout(resolve, 400));
  expect(card.reads()).toBe(settledAt);
});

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

test('a_camera_the_box_has_not_looked_at_yet_says_it_is_checking_never_that_it_sends_none', async () => {
  renderCard('gantry');
  await checking();
  expect(screen.queryByText('This camera sends no events')).toBeNull();
});

test('a_path_not_known_yet_is_checking_whatever_the_state_says', async () => {
  renderCard('yard', { path: null, state: 'subscribing', lastEventAt: null, reason: null });
  await checking();
});

test('a_camera_confirmed_without_events_says_so_with_its_reason', async () => {
  const reason =
    'This camera has no PullPoint, and Basic Notification needs the server to listen on HTTP';
  renderCard('yard', { path: 'none', state: 'none', lastEventAt: null, reason });
  expect(await screen.findByText('This camera sends no events')).toBeInTheDocument();
  expect(screen.getByText(reason)).toBeInTheDocument();
});

test.each([
  "The camera's login cannot be opened. Give it again in the camera's settings.",
  'This server takes events from a limited number of cameras, and this one is beyond it.',
])('a_camera_the_box_cannot_check_says_so_with_its_reason_never_none: %s', async (reason) => {
  renderCard('yard', { path: null, state: 'blocked', lastEventAt: null, reason });
  expect(await screen.findByText("Can't check for events")).toBeInTheDocument();
  expect(screen.getByText(reason)).toBeInTheDocument();
  expect(screen.queryByText('This camera sends no events')).toBeNull();
});

test('the_mock_orchard_is_beyond_the_servers_camera_limit_for_events', async () => {
  renderCard('orchard');
  expect(await screen.findByText("Can't check for events")).toBeInTheDocument();
});
