import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { Settings } from '../Settings';

/*
 * The camera health thresholds (`health.*`) on Settings › Notifications, and a camera's own five on
 * its Notifications tab: the two about cameras going down together are the whole box's.
 */

vi.setConfig({ testTimeout: 20_000 });

afterEach(() => {
  window.location.hash = '';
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

/** The settings against the mocked box; a PATCH waits for `release` while `hold` is set. */
function show() {
  const box = createMockControlPlane(Date.now());
  const bodies: string[] = [];
  const held: { hold: boolean; release: () => void } = { hold: false, release: () => undefined };
  const fetch: Fetch = async (input, init) => {
    if (init?.method === 'PATCH') {
      bodies.push(
        `${input.replace(/^api\/v1\//, '')} ${typeof init.body === 'string' ? init.body : ''}`,
      );
      if (held.hold)
        await new Promise<void>((resolve) => {
          held.release = resolve;
        });
    }
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed />
    </ApiContext>,
  );
  return { bodies, held };
}

const SEVEN: readonly [string, number][] = [
  ['Stream counts as down after', 30],
  ['Stream counts as unstable after', 3],
  ['Unstable stream window', 10],
  ['Recording gaps allowed per hour', 2],
  ['Same problem if back within', 5],
  ['Cameras down together from', 2],
  ['Cameras down together within', 1],
];

async function healthCard() {
  const heading = await screen.findByRole('heading', { name: 'Camera health' });
  const card = heading.closest('section') ?? heading.parentElement?.parentElement;
  if (!card) throw new Error('The card has no section.');
  return card;
}

test('globalShowsSeven: the global layer shows the seven thresholds at the owner defaults', async () => {
  window.location.hash = '#/settings/notifications';
  show();

  const card = await healthCard();
  for (const [label, value] of SEVEN) {
    expect(await within(card).findByRole('spinbutton', { name: label })).toHaveValue(value);
  }
  expect(
    within(card).getByRole('combobox', { name: 'Unstable stream window unit' }),
  ).toHaveTextContent('min');
});

test('cameraShowsFive: a camera has the five of its own, not the two of the whole box', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  show();

  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Notifications' }));
  const form = await within(panel).findByRole('form', { name: 'Gate notifications' });

  for (const [label] of SEVEN.slice(0, 5)) {
    expect(await within(form).findByRole('spinbutton', { name: label })).toBeVisible();
  }
  expect(within(form).queryByRole('spinbutton', { name: 'Cameras down together from' })).toBeNull();
  expect(
    within(form).queryByRole('spinbutton', { name: 'Cameras down together within' }),
  ).toBeNull();
});

test('saveStateOnButton: Save waits for a change, is busy while saving, and no status line appears', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/notifications';
  const { bodies, held } = show();

  const card = await healthCard();
  const field = await within(card).findByRole('spinbutton', {
    name: 'Stream counts as unstable after',
  });
  const save = () => {
    const buttons = screen.getAllByRole('button', { name: 'Save' });
    const last = buttons.at(-1);
    if (!last) throw new Error('No Save button.');
    return last;
  };
  expect(save()).toBeDisabled();

  await user.clear(field);
  await user.type(field, '5');
  expect(save()).toBeEnabled();

  held.hold = true;
  await user.click(save());
  await waitFor(() => {
    expect(save()).toHaveAttribute('aria-busy', 'true');
  });
  expect(bodies.at(-1)).toBe('settings {"values":{"health.flap_count":5},"revision":1}');
  expect(screen.queryByText(/^Saving/)).toBeNull();

  held.release();
  await waitFor(() => {
    expect(save()).toBeDisabled();
  });
  expect(within(card).queryByText(/^Saved/)).toBeNull();
});
