import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { setBoxFormat, type BoxFormat } from '../time/boxTime';
import { ChartCrosshair, TimeChart, type ChartSeries } from './TimeChart';
import { cssClass } from '../test/cssClass';
import tipStyles from './ChartTooltip.module.css';
import styles from './TimeChart.module.css';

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
  setBoxFormat(null);
});

function rows(container: HTMLElement): string[] {
  return [
    ...container.querySelectorAll(
      `.${cssClass(tipStyles, 'tooltip')} .${cssClass(tipStyles, 'row')}`,
    ),
  ].map((row) => row.textContent);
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

  expect(container.querySelectorAll(`path.${cssClass(styles, 'area')}`)).toHaveLength(2);
  const lines = container.querySelectorAll(`path.${cssClass(styles, 'line')}`);
  expect(lines).toHaveLength(1);
  expect(lines[0]).toHaveAttribute('stroke-dasharray');
  expect(screen.getByText('right scale')).toBeInTheDocument();
  const chart = screen.getByRole('img', { name: 'CPU' });
  expect(chart).toHaveAttribute('tabindex', '0');
});

function stubBox() {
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
}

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
  expect(container.querySelectorAll(`.${cssClass(styles, 'crosshair')}`)).toHaveLength(0);

  const plot = container.querySelector(`.${cssClass(styles, 'plot')}`);
  if (!plot) throw new Error('no plot');
  fireEvent.pointerMove(plot, { clientX: 50, pointerType: 'mouse' });

  expect(container.querySelectorAll(`.${cssClass(styles, 'crosshair')}`)).toHaveLength(2);
  expect(rows(container)).toEqual(['Recording20%', 'Detection6 MB/s']);

  fireEvent.pointerLeave(plot, { pointerType: 'mouse' });
  expect(container.querySelectorAll(`.${cssClass(styles, 'crosshair')}`)).toHaveLength(0);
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
  expect(container.querySelectorAll(`.${cssClass(styles, 'crosshair')}`)).toHaveLength(1);
  expect(rows(container)).toEqual(['Detection7%', 'RecordingNot measured yet', 'Load average3']);

  await user.keyboard('{ArrowLeft}');
  expect(rows(container)).toEqual(['Recording20%', 'Detection6%', 'Load average2']);

  await user.keyboard('{ArrowLeft}{ArrowLeft}');
  expect(rows(container)).toEqual(['Recording10%', 'Detection5%', 'Load average1']);

  await user.keyboard('{Escape}');
  expect(container.querySelectorAll(`.${cssClass(styles, 'crosshair')}`)).toHaveLength(0);
});

test('a stacked chart lists its areas from the top of the stack down, the right-scale line last', async () => {
  const user = userEvent.setup();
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

  await user.tab();
  // The first press lands on the newest moment; two more reach the oldest.
  await user.keyboard('{ArrowLeft}{ArrowLeft}{ArrowLeft}');
  expect(rows(container)).toEqual(['Detection5%', 'Recording10%', 'Load average1']);

  const items = screen.getAllByRole('listitem').map((item) => item.textContent);
  expect(items).toEqual(['Detection', 'Recording', 'Load averageright scale']);
});

test('overlapping areas are listed as high as they are drawn at that moment: the highest first, a zero last', async () => {
  const user = userEvent.setup();
  const { container } = render(
    <TimeChart
      label="Load"
      startMs={START}
      stepMs={STEP}
      areas={[
        { key: 'cpu', label: 'CPU', color: 1, values: [17.5, 0, 20] },
        { key: 'accelerator', label: 'Accelerator', color: 2, values: [0, 40, 80] },
      ]}
      leftUnit="s/min"
    />,
  );

  await user.tab();
  await user.keyboard('{ArrowLeft}');
  expect(rows(container)).toEqual(['Accelerator80 s/min', 'CPU20 s/min']);
  await user.keyboard('{ArrowLeft}');
  expect(rows(container)).toEqual(['Accelerator40 s/min', 'CPU0 s/min']);
  await user.keyboard('{ArrowLeft}');
  expect(rows(container)).toEqual(['CPU17.5 s/min', 'Accelerator0 s/min']);
});

test('a stacked area of zero has no place in the stack: it is listed under the others and draws no line on them', async () => {
  const user = userEvent.setup();
  const { container } = render(
    <TimeChart
      label="CPU"
      startMs={START}
      stepMs={STEP}
      areas={[
        { key: 'rec', label: 'Recording', color: 1, values: [10, 10, 10, 10, 10] },
        { key: 'det', label: 'Detection', color: 2, values: [0, 0, 0, 0, 0] },
        { key: 'other', label: 'Other', color: 3, values: [4, 4, 4, 4, 4] },
      ]}
      stacked
      line={load}
      leftUnit="%"
    />,
  );

  await user.tab();
  await user.keyboard('{ArrowLeft}');
  expect(rows(container)).toEqual([
    'Other4%',
    'Recording10%',
    'Detection0%',
    'Load averageNot measured yet',
  ]);
  const edges = [...container.querySelectorAll(`path.${cssClass(styles, 'edge')}`)].map((edge) =>
    edge.getAttribute('d'),
  );
  expect(edges).toHaveLength(3);
  expect(edges[0]).not.toBe('');
  expect(edges[1]).toBe('');
  expect(edges[2]).not.toBe('');
});

test('a stacked area that rises from zero draws its line from the moment before', () => {
  const { container } = render(
    <TimeChart
      label="CPU"
      startMs={START}
      stepMs={STEP}
      areas={[
        { key: 'rec', label: 'Recording', color: 1, values: [10, 10, 10, 10, 10] },
        { key: 'det', label: 'Detection', color: 2, values: [0, 0, 0, 5, 5] },
      ]}
      stacked
      leftUnit="%"
    />,
  );

  // Five moments over a plot 1000 wide: the third is at 500.
  const edge = container.querySelectorAll(`path.${cssClass(styles, 'edge')}`)[1];
  expect(edge?.getAttribute('d')).toMatch(/^M500,/);
});

test('pointer events move and clear the crosshair, a finger keeps it until a tap outside', () => {
  stubBox();
  const { container } = render(
    <div>
      <ChartCrosshair>
        <TimeChart label="CPU" startMs={START} stepMs={STEP} areas={[recording]} leftUnit="%" />
      </ChartCrosshair>
      <button type="button">Elsewhere</button>
    </div>,
  );
  const plot = container.querySelector(`.${cssClass(styles, 'plot')}`);
  if (!plot) throw new Error('no plot');

  fireEvent.pointerDown(plot, { clientX: 0, pointerType: 'touch' });
  expect(rows(container)).toEqual(['Recording10%']);
  fireEvent.pointerMove(plot, { clientX: 100, pointerType: 'touch' });
  expect(rows(container)).toEqual(['RecordingNot measured yet']);
  fireEvent.pointerLeave(plot, { pointerType: 'touch' });
  expect(container.querySelectorAll(`.${cssClass(styles, 'crosshair')}`)).toHaveLength(1);

  fireEvent.pointerDown(plot, { clientX: 50, pointerType: 'touch' });
  expect(container.querySelectorAll(`.${cssClass(styles, 'crosshair')}`)).toHaveLength(1);
  fireEvent.pointerDown(screen.getByRole('button', { name: 'Elsewhere' }));
  expect(container.querySelectorAll(`.${cssClass(styles, 'crosshair')}`)).toHaveLength(0);

  fireEvent.pointerMove(plot, { clientX: 50, pointerType: 'mouse' });
  fireEvent.pointerCancel(plot);
  expect(container.querySelectorAll(`.${cssClass(styles, 'crosshair')}`)).toHaveLength(0);
});

test('one measured moment draws a dot and shows a single time', () => {
  const { container } = render(
    <TimeChart
      label="Disk"
      startMs={START}
      stepMs={STEP}
      areas={[{ key: 'w', label: 'Write', color: 1, values: [-3] }]}
      leftUnit="MB/s"
    />,
  );

  expect(container.querySelectorAll(`path.${cssClass(styles, 'point')}`)).toHaveLength(1);
  expect(container.querySelector(`path.${cssClass(styles, 'point')}`)?.getAttribute('d')).toBe(
    'M1000,100 h0',
  );
  expect(container.querySelectorAll(`.${cssClass(styles, 'axisTime')} span`)).toHaveLength(1);
});

test('the right scale has no labels while its line has no measured value', () => {
  const { container } = render(
    <TimeChart
      label="CPU"
      startMs={START}
      stepMs={STEP}
      areas={[detection]}
      line={{ ...load, values: [null, null, null] }}
      leftUnit="%"
    />,
  );

  expect(container.querySelector(`.${cssClass(styles, 'axisRight')}`)?.textContent).toBe('');
  expect(container.querySelector(`.${cssClass(styles, 'axisLeft')}`)?.textContent).toBe('10%5%0%');
});

test('a series with no measured value stays in the legend and says Not measured yet', () => {
  render(
    <TimeChart
      label="CPU"
      startMs={START}
      stepMs={STEP}
      areas={[recording, { ...detection, values: [null, null, null] }]}
      line={load}
      leftUnit="%"
    />,
  );

  const items = screen.getAllByRole('listitem').map((item) => item.textContent);
  expect(items).toEqual(['Recording', 'DetectionNot measured yet', 'Load averageright scale']);
});

function ticks(container: HTMLElement): string[] {
  return [...container.querySelectorAll(`.${cssClass(styles, 'axisTime')} > span`)].map((tick) =>
    // The day and the time are side by side, or one over the other on a narrow chart.
    [...tick.children].length > 0
      ? [...tick.children].map((part) => part.textContent).join(' ')
      : tick.textContent,
  );
}

function tipTime(container: HTMLElement, clientX: number): string {
  const plot = container.querySelector(`.${cssClass(styles, 'plot')}`);
  if (!plot) throw new Error('no plot');
  fireEvent.pointerMove(plot, { clientX, pointerType: 'mouse' });
  return container.querySelector(`.${cssClass(tipStyles, 'tipTime')}`)?.textContent ?? '';
}

function flat(key: string, count: number): ChartSeries {
  return { key, label: 'Load', color: 1, values: Array.from({ length: count }, () => 1) };
}

/** The server's time settings, as the app holds them once it has answered. */
function serverFormats(changes: Partial<BoxFormat> = {}): void {
  setBoxFormat({ zone: 'UTC', clockFormat: '24h', dateFormat: 'mdy', ...changes });
}

const WEEK_START = Date.UTC(2026, 10, 16, 14, 0);
const HOUR = 60 * 60_000;

test('a 7 d chart writes the day on its ticks, in its tooltip and in its name', () => {
  stubBox();
  serverFormats();
  const { container } = render(
    <TimeChart
      label="CPU"
      startMs={WEEK_START}
      stepMs={HOUR}
      areas={[flat('week', 169)]}
      leftUnit="%"
    />,
  );

  expect(ticks(container)).toEqual(['Nov 16, 14:00', 'Nov 20, 02:00', 'Nov 23, 14:00']);
  expect(screen.getByRole('img', { name: 'CPU, Nov 16, 14:00 to Nov 23, 14:00' })).toHaveAttribute(
    'tabindex',
    '0',
  );
  expect(tipTime(container, 0)).toBe('Nov 16, 14:00');
});

test('a 1 h chart keeps its times alone', () => {
  stubBox();
  serverFormats();
  const { container } = render(
    <TimeChart label="CPU" startMs={START} stepMs={STEP} areas={[flat('hour', 61)]} leftUnit="%" />,
  );

  expect(ticks(container)).toEqual(['09:00', '09:30', '10:00']);
  expect(container.querySelector(`.${cssClass(styles, 'tick')}`)).toBeNull();
  expect(screen.getByRole('img', { name: 'CPU' })).toBeInTheDocument();
  expect(tipTime(container, 100)).toBe('10:00');
});

test('a chart across midnight writes the day on each tick and in its tooltip', () => {
  stubBox();
  serverFormats();
  const { container } = render(
    <TimeChart
      label="CPU"
      startMs={Date.UTC(2026, 10, 21, 23, 30)}
      stepMs={STEP}
      areas={[flat('night', 61)]}
      leftUnit="%"
    />,
  );

  expect(ticks(container)).toEqual(['Nov 21, 23:30', 'Nov 22, 00:00', 'Nov 22, 00:30']);
  expect(tipTime(container, 100)).toBe('Nov 22, 00:30');
});

test("the times follow the server's 12-hour clock, day-first order and zone", () => {
  serverFormats({ clockFormat: '12h', dateFormat: 'dmy', zone: 'Asia/Tokyo' });
  // 14:30 to 15:30 UTC is within one UTC day, but 23:30 to 00:30 across midnight in Tokyo.
  const { container } = render(
    <TimeChart
      label="CPU"
      startMs={Date.UTC(2026, 10, 21, 14, 30)}
      stepMs={STEP}
      areas={[flat('tokyo', 61)]}
      leftUnit="%"
    />,
  );

  expect(ticks(container)).toEqual(['21 Nov, 11:30 PM', '22 Nov, 12:00 AM', '22 Nov, 12:30 AM']);
  expect(
    screen.getByRole('img', { name: 'CPU, 21 Nov, 11:30 PM to 22 Nov, 12:30 AM' }),
  ).toBeInTheDocument();
});

test('a day tick holds its day and its time apart, so a narrow chart can stack them', () => {
  serverFormats();
  const { container } = render(
    <TimeChart
      label="CPU"
      startMs={WEEK_START}
      stepMs={HOUR}
      areas={[flat('w', 169)]}
      leftUnit="%"
    />,
  );

  expect(
    container.querySelectorAll(`.${cssClass(styles, 'axisTime')} > .${cssClass(styles, 'tick')}`),
  ).toHaveLength(3);
  const [dayPart, timePart] = [
    ...(container.querySelector(`.${cssClass(styles, 'axisTime')} > .${cssClass(styles, 'tick')}`)
      ?.children ?? []),
  ];
  // The comma is its own span: the narrow layout hides it when the day sits over the time.
  expect(dayPart?.querySelector(`.${cssClass(styles, 'tickComma')}`)?.textContent).toBe(',');
  expect(dayPart?.textContent).toBe('Nov 16,');
  expect(timePart?.textContent).toBe('14:00');
});

test('a chart given its own time formats writes them whatever the server says', () => {
  serverFormats({ zone: 'Asia/Tokyo', clockFormat: '12h' });
  const { container } = render(
    <TimeChart
      label="CPU"
      startMs={WEEK_START}
      stepMs={HOUR}
      areas={[flat('fixed', 169)]}
      leftUnit="%"
      timeFormats={{ zone: 'UTC', clockFormat: '24h', dateFormat: 'dmy' }}
    />,
  );

  expect(ticks(container)).toEqual(['16 Nov, 14:00', '20 Nov, 02:00', '23 Nov, 14:00']);
});
