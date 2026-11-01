import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { ChartCrosshair, TimeChart, type ChartSeries } from './TimeChart';

const START = Date.UTC(2026, 10, 1, 9, 0);
const STEP = 60_000;

const recording: ChartSeries = {
  key: 'rec',
  label: 'Recording',
  color: 1,
  values: [10, 20, null],
};
const detection: ChartSeries = { key: 'det', label: 'Detection', color: 2, values: [5, 6, 7] };
const load: ChartSeries = { key: 'load', label: 'Load average', color: 5, values: [1, 2, 3] };

afterEach(() => {
  vi.restoreAllMocks();
});

function rows(container: HTMLElement): string[] {
  return [...container.querySelectorAll('.tooltip .row')].map((row) => row.textContent);
}

test('TimeChart draws one path per area and a dashed line for the right scale', () => {
  const { container } = render(
    <TimeChart
      label="CPU"
      startMs={START}
      stepMs={STEP}
      areas={[recording, detection]}
      stacked
      line={load}
      leftUnit="%"
    />,
  );

  expect(container.querySelectorAll('path.area')).toHaveLength(2);
  const lines = container.querySelectorAll('path.line');
  expect(lines).toHaveLength(1);
  expect(lines[0]).toHaveAttribute('stroke-dasharray');
  expect(screen.getByText('right scale')).toBeInTheDocument();
  const chart = screen.getByRole('img', { name: 'CPU' });
  expect(chart).toHaveAttribute('tabindex', '0');
});

test('hovering one chart moves the crosshair of every chart in the same ChartCrosshair', () => {
  vi.spyOn(Element.prototype, 'getBoundingClientRect').mockReturnValue({
    left: 0,
    top: 0,
    right: 100,
    bottom: 100,
    width: 100,
    height: 100,
    x: 0,
    y: 0,
    toJSON: () => ({}),
  });
  const { container } = render(
    <ChartCrosshair>
      <TimeChart label="CPU" startMs={START} stepMs={STEP} areas={[recording]} leftUnit="%" />
      <TimeChart label="Disk" startMs={START} stepMs={STEP} areas={[detection]} leftUnit="MB/s" />
    </ChartCrosshair>,
  );
  expect(container.querySelectorAll('.crosshair')).toHaveLength(0);

  const plot = container.querySelector('.plot');
  if (!plot) throw new Error('no plot');
  fireEvent.mouseMove(plot, { clientX: 50 });

  expect(container.querySelectorAll('.crosshair')).toHaveLength(2);
  expect(rows(container)).toEqual(['Recording20%', 'Detection6 MB/s']);

  fireEvent.mouseLeave(plot);
  expect(container.querySelectorAll('.crosshair')).toHaveLength(0);
});

test('arrow keys move the crosshair and the tooltip names each series with its value', async () => {
  const user = userEvent.setup();
  const { container } = render(
    <TimeChart
      label="CPU"
      startMs={START}
      stepMs={STEP}
      areas={[recording, detection]}
      line={load}
      leftUnit="%"
    />,
  );

  await user.tab();
  expect(screen.getByRole('img', { name: 'CPU' })).toHaveFocus();

  await user.keyboard('{ArrowRight}');
  expect(container.querySelectorAll('.crosshair')).toHaveLength(1);
  expect(rows(container)).toEqual(['RecordingNot measured yet', 'Detection7%', 'Load average3']);

  await user.keyboard('{ArrowLeft}');
  expect(rows(container)).toEqual(['Recording20%', 'Detection6%', 'Load average2']);

  await user.keyboard('{ArrowLeft}{ArrowLeft}');
  expect(rows(container)).toEqual(['Recording10%', 'Detection5%', 'Load average1']);

  await user.keyboard('{Escape}');
  expect(container.querySelectorAll('.crosshair')).toHaveLength(0);
});
