import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import type { ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import type { CameraHealth, CameraHealthRange } from '../../api/types';
import { HealthStrip } from './HealthStrip';

const FROM = Date.parse('2026-11-22T00:00:00Z');
const HOUR = 3_600_000;
const iso = (hours: number) => new Date(FROM + hours * HOUR).toISOString();

const DAY: CameraHealth = {
  from: iso(0),
  to: iso(24),
  mode: 'always',
  spans: [
    { from: iso(0), to: iso(6), state: 'recording' },
    { from: iso(6), to: iso(7), state: 'flapping' },
    { from: iso(7), to: iso(12), state: 'recording' },
    { from: iso(12), to: iso(13), state: 'low_quality' },
    { from: iso(13), to: iso(18), state: 'down' },
    { from: iso(18), to: iso(19), state: 'gap' },
    { from: iso(19), to: iso(24), state: 'recording' },
  ],
  availabilityPercent: 95.8,
  drops: 4,
  minutesLost: 60,
};

function renderStrip(answer: CameraHealth = DAY) {
  const getCameraHealth = vi.fn<(id: string, range: CameraHealthRange) => Promise<CameraHealth>>(
    () => Promise.resolve(answer),
  );
  const api = { getCameraHealth } as unknown as ApiClient;
  render(
    <ApiContext value={api}>
      <HealthStrip cameraId="gate" />
    </ApiContext>,
  );
  return getCameraHealth;
}

const spans = () => screen.getAllByTestId('health-span');

test('rendersSpansInOrder', async () => {
  renderStrip();
  await waitFor(() => {
    expect(spans()).toHaveLength(7);
  });
  expect(spans().map((span) => span.getAttribute('data-state'))).toEqual([
    'recording',
    'flapping',
    'recording',
    'low_quality',
    'down',
    'gap',
    'recording',
  ]);
  // Each span is as wide as its share of the range: six hours of 24 is a quarter.
  expect(spans()[0]).toHaveStyle({ width: '25%' });
  expect(screen.getByText('95.8%')).toBeInTheDocument();
  expect(screen.getByText('4')).toBeInTheDocument();
  expect(screen.getByText('60 minutes')).toBeInTheDocument();
});

test('switchesRange', async () => {
  const getCameraHealth = renderStrip();
  await waitFor(() => {
    expect(getCameraHealth).toHaveBeenCalledWith('gate', '24h');
  });
  await userEvent.click(screen.getByRole('radio', { name: '7 days' }));
  await waitFor(() => {
    expect(getCameraHealth).toHaveBeenCalledWith('gate', '7d');
  });
});

test('neverSaysNotRecorded', async () => {
  renderStrip({
    ...DAY,
    mode: 'never',
    spans: [],
    availabilityPercent: null,
    drops: 0,
    minutesLost: 0,
  });
  expect(await screen.findByText('Not recorded')).toBeInTheDocument();
  expect(screen.queryByText(/%/)).toBeNull();
});

test('spanTipOnFocus', async () => {
  renderStrip();
  await waitFor(() => {
    expect(spans()).toHaveLength(7);
  });
  const down = spans()[4];
  if (down === undefined) throw new Error('no down span');
  fireEvent.focus(down);
  const tip = await screen.findByRole('tooltip');
  expect(tip).toHaveTextContent('Down');
  expect(tip).toHaveTextContent('5 h');
  expect(down).toHaveAttribute('aria-describedby', tip.id);
  fireEvent.blur(down);
  expect(screen.queryByRole('tooltip')).toBeNull();
});

test('noMiddleDot', async () => {
  renderStrip();
  await waitFor(() => {
    expect(spans()).toHaveLength(7);
  });
  for (const span of spans()) {
    fireEvent.focus(span);
    expect(document.body.textContent).not.toContain('·');
    fireEvent.blur(span);
  }
});

function renderWith(
  getCameraHealth: (id: string, range: CameraHealthRange) => Promise<CameraHealth>,
) {
  const api = { getCameraHealth } as unknown as ApiClient;
  render(
    <ApiContext value={api}>
      <HealthStrip cameraId="gate" />
    </ApiContext>,
  );
}

test('availabilitySaysWhatItJudges', async () => {
  renderStrip();
  expect(
    await screen.findByText(
      'Judged by the current recording setting, from when the camera was added or its oldest footage kept',
    ),
  ).toBeInTheDocument();
  expect(screen.queryByText('Time it was not set to record is left out')).toBeNull();
});

test('aNewRangeShowsNoOldSpans', async () => {
  let answerWeek: (value: CameraHealth) => void = () => undefined;
  renderWith((_id, range) =>
    range === '24h'
      ? Promise.resolve(DAY)
      : new Promise<CameraHealth>((resolve) => {
          answerWeek = resolve;
        }),
  );
  await waitFor(() => {
    expect(spans()).toHaveLength(7);
  });
  await userEvent.click(screen.getByRole('radio', { name: '7 days' }));
  expect(screen.queryAllByTestId('health-span')).toHaveLength(0);
  expect(screen.queryByText('95.8%')).toBeNull();
  answerWeek(DAY);
  await waitFor(() => {
    expect(spans()).toHaveLength(7);
  });
});

test('aFailedRangeSaysSoInsteadOfTheOldOne', async () => {
  renderWith((_id, range) =>
    range === '24h' ? Promise.resolve(DAY) : Promise.reject(new Error('down')),
  );
  await waitFor(() => {
    expect(spans()).toHaveLength(7);
  });
  await userEvent.click(screen.getByRole('radio', { name: '30 days' }));
  expect(await screen.findByText("This camera's health could not be read")).toBeInTheDocument();
  expect(screen.queryAllByTestId('health-span')).toHaveLength(0);
});

test('manyNarrowSpansFoldIntoFewWithExactTotals', async () => {
  // A day of a camera that drops every few minutes: 480 spans of 3 minutes, recording and down in turn.
  const many: CameraHealth['spans'] = [];
  for (let i = 0; i < 480; i += 1) {
    many.push({
      from: iso(i * 0.05),
      to: iso((i + 1) * 0.05),
      state: i % 2 === 0 ? 'recording' : 'down',
    });
  }
  renderStrip({ ...DAY, spans: many });
  await waitFor(() => {
    expect(spans().length).toBeGreaterThan(0);
  });
  // Never more tab stops than the strip can show.
  expect(spans().length).toBeLessThanOrEqual(120);
  const first = spans()[0];
  if (first === undefined) throw new Error('no span');
  expect(first).toHaveAttribute('data-state', 'mixed');
  fireEvent.focus(first);
  const tip = await screen.findByRole('tooltip');
  // 27 minutes folded (the fold reaches 1/59 of the day), 12 down and 15 recording, said exactly.
  expect(tip).toHaveTextContent('Down12 min');
  expect(tip).toHaveTextContent('Recording15 min');
});
