import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { recheckOf } from '../../api/mockAiLoad';
import type { AiLoadRecheck, MetricsRange } from '../../api/types';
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
  expect(screen.getByText(/^Counted since /)).toBeInTheDocument();
  expect(screen.queryByText(/·/)).toBeNull();
});

test('counts from before the box dated them say so without a date', () => {
  renderView({ ...recheckOf(NOW), countsSinceUnixMs: null });
  expect(screen.getByText('Counted since the option was first turned on.')).toBeInTheDocument();
});

test('falling behind is one plain line with its evidence; keeping up says nothing', () => {
  const { unmount } = renderView(recheckOf(NOW));
  expect(
    screen.getByText('It falls behind: moments come in faster than the box can look at them.'),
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
  ]);
});
