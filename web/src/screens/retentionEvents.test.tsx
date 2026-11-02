import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import type { Health, StreamEstimate } from '../api/types';
import { applyThemeChoice } from '../theme';
import { Settings } from './Settings';
import {
  ALERT_MINIMUM_ALERT,
  alertCost,
  alertCostText,
  alertShortfall,
} from './settings/RetentionEvents';

/*
 * Event footage: keeping alerts in high quality (both strategies, off by default), with what it costs
 * from the measured figures, the share of the space and the upper age (automatic retention only), on
 * the global page and in a camera's panel, saved through the Save bar.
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
const alertSwitch = (form: HTMLElement) =>
  within(form).getByRole('switch', { name: 'Keep alerts in high quality for' });

test('alerts are off by default, and switching them on previews the cost before it is saved', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await retention();
  expect(alertSwitch(form)).toHaveAttribute('aria-checked', 'false');
  expect(await within(form).findByText(/^Regular high quality: \d+\.\d days$/)).toBeVisible();

  await user.click(alertSwitch(form));
  expect(within(form).getByRole('spinbutton', { name: 'Alert days' })).toHaveValue(30);
  expect(
    within(form).getByText(
      /^Regular high quality: \d+\.\d days, \d+\.\d with alerts kept 30 days · Alerts in high quality: \d+\.\d days$/,
    ),
  ).toBeVisible();

  const share = within(form).getByRole('spinbutton', { name: 'Share of the space' });
  await user.clear(share);
  await user.type(share, '40');
  expect(screen.getByText('2 unsaved changes')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.alert_hq_days":30,"retention.event_share":40},"revision":1}',
  );
  expect(await within(form).findByText(/with alerts kept 30 days/)).toBeVisible();
});

test('switching alerts off saves zero', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await retention();
  await user.click(alertSwitch(form));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await within(form).findByText(/with alerts kept 30 days/);

  await user.click(alertSwitch(form));
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.alert_hq_days":0},"revision":2}',
  );
});

test('the upper age is a switch with a number: off is no upper age, and it saves the event days', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await retention();
  const upper = within(form).getByRole('switch', { name: 'Event footage counts as events for' });
  expect(upper).toHaveAttribute('aria-checked', 'false');

  await user.click(upper);
  expect(within(form).getByRole('spinbutton', { name: 'Upper age in days' })).toHaveValue(30);
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.event_days":30},"revision":1}',
  );
});

test('a share out of range is refused at the field', async () => {
  const user = userEvent.setup();
  renderSettings();
  const form = await retention();
  const share = within(form).getByRole('spinbutton', { name: 'Share of the space' });

  await user.clear(share);
  await user.type(share, '95');
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(await within(form).findByText('Must be between 10 and 90 percent.')).toBeInTheDocument();
});

test('a camera keeps its own alerts in high quality from its panel', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  window.location.hash = '#/settings/cameras';
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const form = await within(panel).findByRole('form', { name: 'Gate settings' });

  await user.click(within(form).getByRole('switch', { name: 'Keep alerts in high quality for' }));
  expect(await within(form).findByText(/with alerts kept 30 days/)).toBeVisible();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/devices/gate/settings {"values":{"retention.alert_hq_days":30},"revision":1}',
  );
});

test('under fixed days alerts can be kept in high quality too, and the share is not shown', async () => {
  renderSettings(createMockControlPlane(Date.now(), { retentionStrategy: 'days' }));
  const form = await retention();

  expect(alertSwitch(form)).toBeInTheDocument();
  expect(within(form).queryByRole('spinbutton', { name: 'Share of the space' })).toBeNull();
  expect(within(form).getByRole('radiogroup', { name: 'Event footage' })).toBeInTheDocument();
});

const main = (
  bytesPerDay: number,
  budgetBytes: number,
  alertBytesPerDay: number,
): StreamEstimate => ({
  cameraId: 'gate',
  stream: 'main',
  budgetBytes,
  usedBytes: budgetBytes,
  bytesPerDay,
  estimatedDays: budgetBytes / bytesPerDay,
  oldest: null,
  settled: false,
  alertBytesPerDay,
});

test('the cost is the regular high-quality days with and without alerts kept, from the measured rates', () => {
  // Nine days of regular high quality; a seventy-first of the rate is alert footage.
  const cost = alertCost([main(710, 6390, 10)], 30, 50);
  const off = alertCost([main(710, 6390, 10)], 0, 50);
  if (!cost || !off) throw new Error('no cost');

  expect(alertCostText(cost, 30)).toBe(
    'Regular high quality: 9.0 days, 8.7 with alerts kept 30 days · Alerts in high quality: 30.0 days',
  );
  expect(alertCostText(off, 0)).toBe('Regular high quality: 9.0 days');
  // Alerts younger than the regular history cost nothing.
  expect(alertCost([main(100, 900, 10)], 5, 50)).toEqual({
    regular: 9,
    withAlerts: 9,
    alertReach: 5,
  });
  // The share caps what alerts may hold: half of 900 bytes at 50 a day is nine days.
  expect(alertCost([main(100, 900, 50)], 30, 50)).toEqual({
    regular: 9,
    withAlerts: 9,
    alertReach: 9,
  });
  expect(alertCost([{ ...main(100, 900, 10), bytesPerDay: null }], 30, 50)).toBeNull();
});

test('the shortfall is the media core own words, on the camera it is about', () => {
  const alert = {
    kind: ALERT_MINIMUM_ALERT,
    severity: 'warning' as const,
    message: 'Alert footage minimum not met: about 4.5 days of the 7 asked, 2.5 days short.',
    cameraId: 'gate',
    since: '2026-11-02T12:00:00Z',
  };
  const health = (alerts: Health['alerts']) => ({ alerts }) as unknown as Health;

  expect(alertShortfall(health([alert]), 'gate')).toBe(alert.message);
  expect(alertShortfall(health([alert]), 'yard')).toBeNull();
  expect(alertShortfall(health([alert, { ...alert, cameraId: 'yard' }]))).toBe(
    'Alert footage minimum not met on 2 cameras.',
  );
  expect(alertShortfall(null)).toBeNull();
});
