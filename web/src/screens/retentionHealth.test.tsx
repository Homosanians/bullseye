import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { isHealth } from '../api/shapes';
import { ALERT_KINDS, type Health, type StorageHealth, type StreamEstimate } from '../api/types';
import { HealthIndicator } from './HealthIndicator';
import { healthLabel } from './healthLabels';
import { formatHistory, previewHistory } from './settings/retentionPreview';

/** The health of a box on the automatic retention: an info alert, no days asked for. */

const storage: StorageHealth = {
  limitBytes: 900e9,
  usedBytes: 450e9,
  filesystemBytes: 1e12,
  reachDays: 0.5,
  totalDays: 30,
  limitedByFreeSpace: false,
  strategy: 'space',
  streams: [],
};

function renderHealth(health: Health) {
  const client = {
    ...createApiClient({ fetch: createMockControlPlane().fetch }),
    getHealth: () => Promise.resolve(health),
  };
  render(
    <ApiContext value={client}>
      <HealthIndicator />
    </ApiContext>,
  );
}

const shortHistory = {
  kind: 'retention-short-history',
  severity: 'info' as const,
  message: 'The low quality recording history of this camera is under a day.',
  cameraId: 'gate',
  since: '2026-10-13T08:00:00.000Z',
};

test('short recording history is a known kind with its own words', () => {
  expect(ALERT_KINDS).toContain('retention-short-history');
  expect(healthLabel('retention-short-history')).toBe('Short recording history');
});

test('the limit alert the recorder can raise under either strategy names no days', () => {
  // The automatic retention asks for no days, so "not enough space for the days asked" is never true of it.
  expect(healthLabel('retention-limit-not-met')).toBe('Footage is over the space limit');
  expect(healthLabel('retention-limit-not-met')).not.toMatch(/days/);
  expect(healthLabel('retention-target-not-met')).toBe('Not enough space for the days asked');
});

test('an info alert leaves the top bar quiet and is listed, by camera name, in the details', async () => {
  const user = userEvent.setup();
  renderHealth({ status: 'ok', alerts: [shortHistory], storage });

  const button = await screen.findByRole('button', { name: 'System health: all good' });
  expect(button.querySelector('[data-tone="success"]')).not.toBeNull();

  await user.click(button);
  const panel = await screen.findByRole('region', { name: 'System health' });
  expect(await within(panel).findByText('Gate: Short recording history')).toBeInTheDocument();
  expect(within(panel).getByText(/under a day/)).toBeInTheDocument();
});

test('a problem beside an info alert is the only one counted in the top bar', async () => {
  renderHealth({
    status: 'warning',
    alerts: [
      shortHistory,
      {
        kind: 'disk-too-slow',
        severity: 'warning',
        message: 'Footage was dropped.',
        cameraId: null,
        since: '2026-10-13T08:00:00.000Z',
      },
    ],
    storage,
  });

  expect(await screen.findByRole('button', { name: 'System health: Disk too slow' })).toBeVisible();
});

test('the details say how many days fit only on the fixed days', async () => {
  const user = userEvent.setup();
  renderHealth({ status: 'ok', alerts: [], storage });
  await user.click(await screen.findByRole('button', { name: 'System health: all good' }));
  const panel = await screen.findByRole('region', { name: 'System health' });
  expect(within(panel).queryByText(/days fit/)).toBeNull();
  expect(within(panel).getByText(/450 GB of 900 GB used/)).toBeInTheDocument();
});

const stream = (
  cameraId: string,
  role: 'main' | 'sub',
  budgetBytes: number,
  bytesPerDay: number | null,
): StreamEstimate => ({
  cameraId,
  stream: role,
  budgetBytes,
  usedBytes: 0,
  bytesPerDay,
  estimatedDays: bytesPerDay === null ? null : budgetBytes / bytesPerDay,
  oldest: null,
  settled: false,
});

test('the preview works the totals across cameras out again for the share asked', () => {
  // One camera of 1000 bytes of space: main writes 100 a day, sub 10.
  const streams = [stream('gate', 'main', 300, 100), stream('gate', 'sub', 700, 10)];

  expect(previewHistory(streams, 30)).toEqual({ high: 3, low: 70 });
  expect(previewHistory(streams, 60)).toEqual({ high: 6, low: 40 });
});

test('the preview adds up the cameras: all the space for main streams over all they write', () => {
  const streams = [
    stream('gate', 'main', 300, 100),
    stream('gate', 'sub', 700, 10),
    stream('yard', 'main', 600, 50),
    stream('yard', 'sub', 1400, 5),
  ];

  const preview = previewHistory(streams, 30);

  expect(preview.high).toBeCloseTo((300 + 600) / (100 + 50), 9);
  expect(preview.low).toBeCloseTo((700 + 1400) / (10 + 5), 9);
});

test('a camera set apart keeps its own share in the preview', () => {
  const streams = [stream('gate', 'main', 300, 100), stream('gate', 'sub', 700, 10)];

  expect(previewHistory(streams, 30, () => 50)).toEqual({ high: 5, low: 50 });
});

test('a camera that records one stream gives it all its space, whatever the share', () => {
  expect(previewHistory([stream('gate', 'main', 1000, 100)], 10)).toEqual({ high: 10, low: null });
});

test('cameras still being measured, or not recording, are left out; no rate at all is nothing to say', () => {
  const measuring = [stream('gate', 'main', 300, null), stream('gate', 'sub', 700, null)];
  const off = [{ ...stream('yard', 'main', 100, 10), settled: true }];

  expect(previewHistory(measuring, 30)).toEqual({ high: null, low: null });
  expect(previewHistory([...measuring, ...off], 30)).toEqual({ high: null, low: null });
  expect(previewHistory([...measuring, stream('yard', 'main', 100, 10)], 30).high).toBe(10);
});

test.each([
  [0.01, '1 hour'],
  [0.5, '12 hours'],
  [1, '1 day'],
  [4.24, '4.2 days'],
  [9.96, '10 days'],
  [37.6, '38 days'],
])('%s days are read as %s', (days, text) => {
  expect(formatHistory(days)).toBe(text);
});

test('the health answer is checked for the strategy and the figures of each stream', () => {
  const health: Health = {
    status: 'ok',
    alerts: [shortHistory],
    storage: { ...storage, streams: [stream('gate', 'main', 300, 100)] },
  };

  expect(isHealth(health)).toBe(true);
  expect(isHealth({ ...health, storage: { ...storage, strategy: 'other' } })).toBe(false);
  expect(isHealth({ ...health, storage: { ...storage, streams: [{ cameraId: 'gate' }] } })).toBe(
    false,
  );
  expect(isHealth({ ...health, alerts: [{ ...shortHistory, severity: 'note' }] })).toBe(false);
});
