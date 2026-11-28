import { render, screen, within } from '@testing-library/react';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { openSpaceSplit } from '../test/spaceSplit';
import { Settings } from './Settings';

/* The Retention tab's layout (Task 64): the storage bar, the split with its estimates, the age limit. */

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

beforeEach(() => {
  window.location.hash = '#/settings/storage/retention';
});

const retention = async () =>
  openSpaceSplit(await screen.findByRole('form', { name: 'Retention' }));

function renderSettings(fetchOf: (inner: Fetch) => Fetch = (inner) => inner) {
  const box = createMockControlPlane();
  render(
    <ApiContext value={createApiClient({ fetch: fetchOf(box.fetch) })}>
      <Routed />
    </ApiContext>,
  );
}

test('in the first hour the cards say not estimated yet and what is being measured', async () => {
  renderSettings((inner) => async (input, init) => {
    const answer = await inner(input, init);
    if ((init?.method ?? 'GET') !== 'GET' || !input.endsWith('health')) return answer;
    const health = (await answer.json()) as {
      storage: { streams: { bytesPerDay: number | null; estimatedDays: number | null }[] };
    };
    for (const stream of health.storage.streams) {
      stream.bytesPerDay = null;
      stream.estimatedDays = null;
    }
    return new Response(JSON.stringify(health), {
      status: 200,
      headers: { 'content-type': 'application/json' },
    });
  });
  const form = await retention();

  expect((await within(form).findAllByText('Not estimated yet')).length).toBeGreaterThanOrEqual(2);
  expect(within(form).getAllByText('Measuring what the cameras record (about 1 h)')).toHaveLength(
    2,
  );
  expect(within(form).getByRole('slider', { name: 'History or quality' })).toHaveAttribute(
    'aria-valuetext',
    '30% high quality',
  );
});

test('the card shows the storage bar, the split, the estimates and the age limit, and no days', async () => {
  renderSettings();
  const form = await retention();

  expect(await within(form).findByRole('button', { name: /^Recordings volume:/ })).toBeVisible();
  expect(within(form).getByRole('slider', { name: 'History or quality' })).toBeVisible();
  expect(await within(form).findAllByText(/^About /)).toHaveLength(2);
  expect(
    within(form).getByRole('switch', { name: 'Never keep footage longer than' }),
  ).toBeVisible();
  expect(within(form).queryByRole('spinbutton', { name: 'Total days' })).toBeNull();
  expect(within(form).queryByRole('spinbutton', { name: 'High-quality days' })).toBeNull();
});

test('under the automatic retention the grid holds the kept footage: no fixed-day rows, greyed or not', async () => {
  renderSettings();
  const form = await retention();

  expect(within(form).getByRole('group', { name: 'Kept footage' })).toBeVisible();
  expect(
    within(form).queryByRole('button', { name: 'Show fixed-day settings (kept, not in use)' }),
  ).toBeNull();
  expect(within(form).queryByRole('spinbutton', { name: 'Total days' })).toBeNull();
});
