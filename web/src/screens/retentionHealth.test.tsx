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
import { cameraCost, reallocate } from './settings/retentionNumbers';
import type { PreviewOptions } from './settings/retentionPreview';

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
  deletedCameras: [],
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

/**
 * The days the space holds over all cameras, as the timeline works them out (`reallocate`, one helper with the
 * recorder's division): the main streams' budgets over their rates, and the same for sub streams. A camera still
 * being measured shares the space but has no days of its own; no rate at all is nothing to say.
 */
function previewHistory(
  streams: readonly StreamEstimate[],
  options: PreviewOptions,
): { high: number | null; low: number | null } {
  const moved = reallocate(streams, options).filter((each) => !each.settled);
  const rated = new Set(
    [...new Set(moved.map((each) => each.cameraId))].filter((id) =>
      moved
        .filter((each) => each.cameraId === id)
        .every((each) => each.bytesPerDay !== null && each.bytesPerDay > 0),
    ),
  );
  const days = (role: 'main' | 'sub') => {
    const mine = moved.filter((each) => each.stream === role && rated.has(each.cameraId));
    const rate = mine.reduce((sum, each) => sum + (each.bytesPerDay ?? 0), 0);
    return rate > 0 ? mine.reduce((sum, each) => sum + each.budgetBytes, 0) / rate : null;
  };
  return { high: days('main'), low: days('sub') };
}

const SPACE = { sharing: 'equal_space', split: 'space' } as const;
const TIME = { sharing: 'equal_time', split: 'time' } as const;

test('the preview works the totals across cameras out again for the share asked', () => {
  // One camera of 1000 bytes of space: main writes 100 a day, sub 10.
  const streams = [stream('gate', 'main', 300, 100), stream('gate', 'sub', 700, 10)];

  expect(previewHistory(streams, { share: 30, ...SPACE })).toEqual({ high: 3, low: 70 });
  expect(previewHistory(streams, { share: 60, ...SPACE })).toEqual({ high: 6, low: 40 });
});

test('by time, high quality is the share of the low quality days', () => {
  // 1000 bytes: main 100 a day, sub 10. Cost of a day of history at 30%: 100 x 0.3 + 10 = 40, so 25 days.
  const streams = [stream('gate', 'main', 300, 100), stream('gate', 'sub', 700, 10)];

  const preview = previewHistory(streams, { share: 30, ...TIME });

  expect(preview.low).toBeCloseTo(25, 9);
  expect(preview.high).toBeCloseTo(7.5, 9);
});

test('the same history gives every camera the same days; the same space gives each the same bytes', () => {
  const streams = [
    stream('gate', 'main', 300, 100),
    stream('gate', 'sub', 700, 10),
    stream('yard', 'main', 600, 50),
    stream('yard', 'sub', 1400, 5),
  ];

  const same = previewHistory(streams, { share: 30, ...TIME });
  // 3000 bytes; the wants are 40 and 20 a day: 50 days of low quality, 15 of high quality, for both cameras.
  expect(same.low).toBeCloseTo(50, 9);
  expect(same.high).toBeCloseTo(15, 9);

  // 1500 bytes each: the gate 1500 / 40 = 37.5 days, the yard 1500 / 20 = 75; the totals add the budgets and the rates.
  const space = previewHistory(streams, { share: 30, sharing: 'equal_space', split: 'time' });
  expect(space.low).toBeCloseTo((1500 * (10 / 40) + 1500 * (5 / 20)) / 15, 9);
});

test('a camera set apart keeps its own share and its own split in the preview', () => {
  const streams = [stream('gate', 'main', 300, 100), stream('gate', 'sub', 700, 10)];

  expect(previewHistory(streams, { share: 30, ...SPACE, shareOf: () => 50 })).toEqual({
    high: 5,
    low: 50,
  });
  const own = previewHistory(streams, { share: 30, ...TIME, splitOf: () => 'space' });
  expect(own).toEqual({ high: 3, low: 70 });
});

test('a camera that records one stream gives it all its space, whatever the share', () => {
  expect(previewHistory([stream('gate', 'main', 1000, 100)], { share: 10, ...TIME })).toEqual({
    high: 10,
    low: null,
  });
});

test('cameras still being measured, or not recording, are left out; no rate at all is nothing to say', () => {
  const measuring = [stream('gate', 'main', 300, null), stream('gate', 'sub', 700, null)];
  const off = [{ ...stream('yard', 'main', 100, 10), settled: true }];

  expect(previewHistory(measuring, { share: 30, ...TIME })).toEqual({ high: null, low: null });
  expect(previewHistory([...measuring, ...off], { share: 30, ...TIME })).toEqual({
    high: null,
    low: null,
  });
  // The camera being measured counts the mean of the others when the space is shared, and has no days of its own.
  const mixed = previewHistory([...measuring, stream('yard', 'main', 100, 10)], {
    share: 30,
    ...TIME,
  });
  expect(mixed.high).toBeGreaterThan(0);
  // Pinned against the code the screens use: a camera still being measured has no projection, so its rows say
  // "Not estimated yet" and its lane draws nothing that fits.
  const read = () => null;
  expect(
    cameraCost(measuring, [...measuring, stream('yard', 'main', 100, 10)], read, 'space', 1000),
  ).toBeNull();
  expect(
    cameraCost(
      [stream('yard', 'main', 100, 10)],
      [...measuring, stream('yard', 'main', 100, 10)],
      read,
      'space',
      1000,
    )?.main?.regular,
  ).toBeGreaterThan(0);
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

test('a provisional estimate is a flag of the stream, absent from an older server', () => {
  const early = { ...stream('gate', 'main', 300, 100), provisional: true };
  const health: Health = { status: 'ok', alerts: [], storage: { ...storage, streams: [early] } };

  expect(isHealth(health)).toBe(true);
  expect(
    isHealth({ ...health, storage: { ...storage, streams: [{ ...early, provisional: 'yes' }] } }),
  ).toBe(false);
});
