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
