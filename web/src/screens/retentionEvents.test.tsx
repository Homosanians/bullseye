import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import type { Health } from '../api/types';
import { applyThemeChoice } from '../theme';
import { Settings } from './Settings';
import { EVENT_MINIMUM_ALERT, eventReach } from './settings/RetentionEvents';

/*
 * Event footage under automatic retention: the high-quality minimum, the share of the space and the
 * upper age, on the global page and in a camera's panel, saved through the Save bar. Under fixed days
 * the minimum is not a setting: fixed days keep event footage in high quality already.
 */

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

afterEach(() => {
  applyThemeChoice('system');
});

function renderSettings(box: MockControlPlane = createMockControlPlane()) {
  const calls: string[] = [];
  const fetch: Fetch = (input, init) => {
    calls.push(
      `${init?.method ?? 'GET'} ${input} ${typeof init?.body === 'string' ? init.body : ''}`.trim(),
    );
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed />
    </ApiContext>,
  );
  return { calls };
}

const retention = () => screen.findByRole('form', { name: 'Retention' });

test('the event footage rows are saved with the other settings through the save bar', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await retention();
  const minimum = within(form).getByRole('spinbutton', { name: 'High quality for at least' });
  const share = within(form).getByRole('spinbutton', { name: 'Share of the space' });
  expect(minimum).toHaveValue(7);
  expect(share).toHaveValue(50);
  expect(await within(form).findByText(/^High quality reaches ≈ .+ or more$/)).toBeVisible();

  await user.clear(minimum);
  await user.type(minimum, '14');
  await user.clear(share);
  await user.type(share, '40');
  expect(screen.getByText('2 unsaved changes')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.event_hq_min_days":14,"retention.event_share":40},"revision":1}',
  );
});

test('the upper age is a switch with a number: off is no upper age, and it saves the event days', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await retention();
  const upper = within(form).getByRole('switch', { name: 'Event footage counts as events for' });
  expect(upper).toHaveAttribute('aria-checked', 'false');

  await user.click(upper);
  const days = within(form).getByRole('spinbutton', { name: 'Upper age in days' });
  expect(days).toHaveValue(30);
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.event_days":30},"revision":1}',
  );
});

test('a minimum or a share out of range is refused at the field', async () => {
  const user = userEvent.setup();
  renderSettings();
  const form = await retention();
  const share = within(form).getByRole('spinbutton', { name: 'Share of the space' });

  await user.clear(share);
  await user.type(share, '95');
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(await within(form).findByText('Must be between 10 and 90 percent.')).toBeInTheDocument();
});

test('a camera overrides the minimum in its own panel', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  window.location.hash = '#/settings/cameras';
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const form = await within(panel).findByRole('form', { name: 'Gate settings' });
  const minimum = within(form).getByRole('spinbutton', { name: 'High quality for at least' });
  expect(minimum).toHaveAccessibleDescription(
    expect.stringContaining('Follows the global setting'),
  );

  await user.clear(minimum);
  await user.type(minimum, '3');
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/devices/gate/settings {"values":{"retention.event_hq_min_days":3},"revision":1}',
  );
});

test('under fixed days there is no minimum to set: event footage stays in high quality for all its days', async () => {
  renderSettings(createMockControlPlane(Date.now(), { retentionStrategy: 'days' }));
  const form = await retention();

  expect(within(form).queryByRole('spinbutton', { name: 'High quality for at least' })).toBeNull();
  expect(within(form).queryByRole('spinbutton', { name: 'Share of the space' })).toBeNull();
  expect(within(form).getByText('Kept in high quality for all its days')).toBeInTheDocument();
});

const health = (alerts: Health['alerts'], mainDays: number | null): Health =>
  ({
    alerts,
    storage: {
      strategy: 'space',
      streams: [
        { cameraId: 'gate', stream: 'main', estimatedDays: mainDays, settled: false },
        { cameraId: 'gate', stream: 'sub', estimatedDays: 40, settled: false },
        { cameraId: 'yard', stream: 'main', estimatedDays: 9, settled: false },
      ],
    },
  }) as unknown as Health;

test('the reach is at least the shortest high-quality history, and the alert words when the minimum is not met', () => {
  expect(eventReach(health([], 4.5))?.text).toMatch(/^High quality reaches ≈ .+ or more$/);
  expect(eventReach(health([], 4.5))?.short).toBe(false);
  expect(eventReach(health([], 4.5), 'yard')?.text).toMatch(/≈ 9/);

  const alert = {
    kind: EVENT_MINIMUM_ALERT,
    severity: 'warning' as const,
    message:
      'Event footage of this camera keeps its high quality for about 4.5 days of the 7 asked, 2.5 days short.',
    cameraId: 'gate',
    since: '2026-11-02T12:00:00Z',
  };
  expect(eventReach(health([alert], 4.5), 'gate')).toEqual({ text: alert.message, short: true });
  expect(eventReach(health([alert], 4.5), 'yard')?.short).toBe(false);
  expect(eventReach(health([alert, { ...alert, cameraId: 'yard' }], 4.5))?.text).toBe(
    'Short of the minimum on 2 cameras.',
  );
  expect(eventReach(null)).toBeNull();
});
