import { render, screen, within } from '@testing-library/react';
import { expect, test } from 'vitest';
import { createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { recheckOf } from '../../api/mockAiLoad';
import type { AiLoadRecheck, MetricsRange } from '../../api/types';
import { formatDateTime, setBoxFormat } from '../../time/boxTime';
import { RecheckView } from './Recheck';

const NOW = Date.UTC(2026, 10, 19, 12, 0);

function mockClient(): ApiClient {
  return createApiClient({ fetch: createMockControlPlane(NOW).fetch });
}

function renderView(recheck: AiLoadRecheck | null, range: MetricsRange = '6h') {
  return render(
    <ApiContext value={mockClient()}>
      <RecheckView recheck={recheck} range={range} nowMs={NOW} />
    </ApiContext>,
  );
}

test('nothing is drawn while no camera has the option on', () => {
  const { container } = renderView(null);
  expect(container).toBeEmptyDOMElement();
});

test('it says what waits, how old the oldest is and what came of it since its counts began', () => {
  renderView(recheckOf(NOW));
  expect(screen.getByText('Look again at skipped moments')).toBeInTheDocument();
  expect(screen.getByText('520 moments, 44 min of footage')).toBeInTheDocument();
  expect(screen.getByText('1 day old')).toBeInTheDocument();
  expect(screen.getByText('7 detections')).toBeInTheDocument();
  expect(screen.getByText('Looked at', { selector: 'dt' })).toBeInTheDocument();
  expect(screen.getByText('39')).toBeInTheDocument();
  // In the box's time zone and format, as every time the app shows.
  const since = recheckOf(NOW).countsSinceUnixMs ?? 0;
  expect(screen.getByText(`Counted since ${formatDateTime(since)}.`)).toBeInTheDocument();
  expect(screen.queryByText(/·/)).toBeNull();
});

test("the counts' date is the box's, in its zone and its clock, not the browser's", () => {
  setBoxFormat({ zone: 'Asia/Tokyo', clockFormat: '24h', dateFormat: 'dmy' });
  try {
    renderView({ ...recheckOf(NOW), countsSinceUnixMs: Date.UTC(2026, 10, 18, 18, 15) });
    const shown = formatDateTime(Date.UTC(2026, 10, 18, 18, 15));
    expect(shown).toMatch(/03:15/);
    expect(screen.getByText(`Counted since ${shown}.`)).toBeInTheDocument();
  } finally {
    setBoxFormat(null);
  }
});

test('counts from before the box dated them say so without a date', () => {
  renderView({ ...recheckOf(NOW), countsSinceUnixMs: null });
  expect(screen.getByText('Counted since the option was first turned on.')).toBeInTheDocument();
});

test('falling behind is one plain line with its evidence; keeping up says nothing', () => {
  const { unmount } = renderView(recheckOf(NOW));
  expect(
    screen.getByText('It falls behind: moments come in faster than Bullseye can look at them.'),
  ).toBeInTheDocument();
  expect(screen.getByText('96 more moments wait than 3 h ago.')).toBeInTheDocument();
  unmount();

  renderView({ ...recheckOf(NOW), behind: true, grewBy: 0, dropped: 12 });
  expect(
    screen.getByText('12 moments were dropped in the last 3 h because too many were waiting.'),
  ).toBeInTheDocument();
});

test('keeping up draws no verdict line', () => {
  renderView({ ...recheckOf(NOW), behind: false, grewBy: -20 });
  expect(screen.queryByText(/falls behind/)).toBeNull();
});

test('its charts follow the range, and 7 d says the box keeps a day', async () => {
  const { unmount } = renderView(recheckOf(NOW), '1h');
  expect(await screen.findByRole('img', { name: /^Moments a minute, / })).toBeInTheDocument();
  expect(screen.getByRole('img', { name: /^Detector time, / })).toBeInTheDocument();
  expect(screen.getByRole('img', { name: /^Moments waiting, / })).toBeInTheDocument();
  expect(screen.queryByText(/7 d shows the last 24 h/)).toBeNull();
  unmount();

  renderView(recheckOf(NOW), '7d');
  expect(
    await screen.findByText('These charts keep a day: 7 d shows the last 24 h.'),
  ).toBeInTheDocument();
});

test('the mock serves its series under the recheck source', async () => {
  const { series } = await mockClient().getAiLoadSeries('recheck');
  expect(series.map((each) => each.key)).toEqual([
    'recheck.waiting',
    'recheck.added',
    'recheck.looked',
    'recheck.too_many',
    'recheck.detector',
    'recheck.pace',
    'recheck.live_skips',
  ]);
});

test('it shows its pace beside the live cameras and the live frames skipped while it looked', async () => {
  renderView(recheckOf(NOW), '1h');
  expect(await screen.findByRole('img', { name: /^Pace, / })).toBeInTheDocument();
  expect(screen.getByText('Pace', { selector: 'dt' })).toBeInTheDocument();
  expect(screen.getByText(/^[\d.]+ frames a second$/)).toBeInTheDocument();
  expect(
    screen.getByText('Live frames skipped while it looked, last 24 h', { selector: 'dt' }),
  ).toBeInTheDocument();
});

test('a pace whose newest minute is over 5 min old is not running now', async () => {
  render(
    <ApiContext value={mockClient()}>
      <RecheckView recheck={recheckOf(NOW)} range="1h" nowMs={NOW + 10 * 60_000} />
    </ApiContext>,
  );
  expect(await screen.findByText('Not running now')).toBeInTheDocument();
  expect(screen.queryByText(/frames a second$/)).toBeNull();
});

test('skipped live frames never measured say so, not 0', async () => {
  const series = (key: string, value: number | null) => ({
    key,
    startUnixMs: NOW - 59 * 60_000,
    stepMs: 60_000,
    values: Array.from({ length: 60 }, () => value),
  });
  const client: ApiClient = {
    ...mockClient(),
    getAiLoadSeries: () =>
      Promise.resolve({
        series: [series('recheck.pace', 1.5), series('recheck.live_skips', null)],
      }),
  };
  render(
    <ApiContext value={client}>
      <RecheckView recheck={recheckOf(NOW)} range="1h" nowMs={NOW} />
    </ApiContext>,
  );
  expect(await screen.findByText('1.5 frames a second')).toBeInTheDocument();
  // Its fact, not the charts' legends (a series the mock leaves out says Not measured yet too).
  const skips = screen.getByText(/^Live frames skipped while it looked/).parentElement;
  if (skips === null) throw new Error('the skipped frames fact has no row');
  expect(within(skips).getByText('Not measured yet')).toBeInTheDocument();
  expect(within(skips).queryByText('0')).toBeNull();
});
