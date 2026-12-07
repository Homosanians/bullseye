import { act, fireEvent, render, screen } from '@testing-library/react';
import i18next from 'i18next';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { MOCK_REPLAY_ZONE, mockReplayMessages } from '../../api/mockReplay';
import type { ReplayValues } from '../../api/types';
import { ZoneClock } from '../zoneClock';
import { ReplayStrip } from './ReplayStrip';
import { ReplayTrace } from './replayTrace';
import { layoutStrip } from './stripLayout';
import { trackTip } from './stripTips';
import { cssClass } from '../../test/cssClass';
import tipStyles from '../../components/ChartTooltip.module.css';

const T0 = Date.UTC(2026, 10, 9, 12, 0, 0);
const VALUES: ReplayValues = {
  minScore: 0.5,
  minBoxHeight: 3,
  motionSensitivity: 50,
  rateFps: 5,
  labels: ['person', 'vehicle'],
  keepWeak: true,
};
const SPAN = { fromMs: T0, toMs: T0 + 30_000 };

/** The mock's canned trace, its first `seconds` batches (all of them by default). */
function mockTrace(seconds = Infinity): ReplayTrace {
  const trace = new ReplayTrace('sub', null);
  let batches = 0;
  for (const message of mockReplayMessages('replay-1', T0, VALUES)) {
    if (!message.records || batches >= seconds) continue;
    batches += 1;
    trace.add(message.records, message.reachedMs);
  }
  return trace;
}

const leftOf = (element: Element) => Number.parseFloat((element as HTMLElement).style.left);

const CLOCK = new ZoneClock('UTC', { clockFormat: '24h', dateFormat: 'dmy' });
const ZONES = [{ id: MOCK_REPLAY_ZONE, name: 'Dune', kind: 'zone' as const, points: [] }];

/** The strip's lanes, each 300 px wide from x 100, as a browser lays them out. */
function laneWidths() {
  for (const lane of document.querySelectorAll<HTMLElement>('[data-lane]')) {
    lane.getBoundingClientRect = () => ({
      x: 100,
      y: 0,
      left: 100,
      top: 0,
      right: 400,
      bottom: 20,
      width: 300,
      height: 20,
      toJSON: () => ({}),
    });
  }
}

/** The strip's chart tooltip (the lanes' (i) tips are tooltips too). */
const tipText = () =>
  document.querySelector(`.${cssClass(tipStyles, 'tooltip')}`)?.textContent ?? null;

test('hovering a track bar shows its label, number, scores, times, state and zones', () => {
  render(
    <ReplayStrip
      series={mockTrace().series()}
      span={SPAN}
      playheadMs={T0}
      onSeek={() => undefined}
      clock={CLOCK}
      zones={ZONES}
    />,
  );
  laneWidths();
  const bar = screen.getByRole('img', { name: 'Track 1, Confirmed, Reported' });
  // 6 s into the span: a fifth of the way along the 300 px lane, past x 100.
  fireEvent.pointerMove(bar, { clientX: 160 });
  expect(tipText()).toBe(
    [
      'Person, Track 1',
      'Best score0.65',
      'At 12:00:060.65',
      'Start12:00:02',
      'End12:00:09',
      'Length6.4 s',
      'StateConfirmed',
      'EventReported',
      'Entered Dune12:00:05',
    ].join(''),
  );
  fireEvent.pointerLeave(bar.closest('[data-lane]') as Element);
  expect(tipText()).toBeNull();
});

test('a clicked bar seeks and focuses the slider, its tip gone once the pointer leaves, and the arrows go on from there', async () => {
  const user = userEvent.setup();
  const onSeek = vi.fn();
  render(
    <ReplayStrip
      series={mockTrace().series()}
      span={SPAN}
      playheadMs={T0}
      onSeek={onSeek}
      clock={CLOCK}
    />,
  );
  laneWidths();
  const bar = screen.getByRole('img', { name: 'Track 1, Confirmed, Reported' });
  const slider = screen.getByRole('slider', { name: 'Analysis replay, along the span' });
  fireEvent.pointerDown(bar, { clientX: 160 });
  fireEvent.click(bar, { clientX: 160 });
  expect(onSeek).toHaveBeenLastCalledWith(T0 + 6_000);
  expect(slider).toHaveFocus();
  // The focus came from the pointer: no tip stays behind once it leaves.
  fireEvent.pointerLeave(bar.closest('[data-lane]') as Element);
  expect(tipText()).toBeNull();
  // The arrows work straight after the click, and the keyboard now shows its tip.
  await user.keyboard('{ArrowRight}');
  expect(onSeek).toHaveBeenLastCalledWith(T0 + 1_000);
  expect(tipText()).toMatch(/^12:00:00/);
});

test('a tap shows the tip and seeks; the tip stays when the finger lifts and clears after a tap outside', () => {
  const onSeek = vi.fn();
  render(
    <ReplayStrip
      series={mockTrace().series()}
      span={SPAN}
      playheadMs={T0}
      onSeek={onSeek}
      clock={CLOCK}
    />,
  );
  laneWidths();
  const bar = screen.getByRole('img', { name: 'Track 1, Confirmed, Reported' });
  fireEvent.pointerDown(bar, { clientX: 160, pointerType: 'touch' });
  fireEvent.click(bar, { clientX: 160 });
  expect(onSeek).toHaveBeenLastCalledWith(T0 + 6_000);
  expect(tipText()).toMatch(/^Person, Track 1/);
  fireEvent.pointerLeave(bar.closest('[data-lane]') as Element, { pointerType: 'touch' });
  expect(tipText()).toMatch(/^Person, Track 1/);
  fireEvent.pointerDown(document.body);
  expect(tipText()).toBeNull();
});

test('the strip is one tab stop: the bars are not, and Up and Down pick the tracks at the playhead', async () => {
  const user = userEvent.setup();
  render(
    <>
      <ReplayStrip
        series={mockTrace().series()}
        span={SPAN}
        playheadMs={T0 + 6_000}
        onSeek={() => undefined}
        clock={CLOCK}
        zones={ZONES}
      />
      <button type="button">After</button>
    </>,
  );
  const slider = screen.getByRole('slider', { name: 'Analysis replay, along the span' });
  for (const bar of document.querySelectorAll('[data-track]')) {
    expect(bar).not.toHaveAttribute('tabindex');
    expect(bar.tagName).not.toBe('BUTTON');
  }
  // From the slider, Tab leaves the strip: no bar is a stop.
  slider.focus();
  await user.tab();
  expect(screen.getByRole('button', { name: 'After' })).toHaveFocus();
  slider.focus();
  await user.keyboard('{ArrowDown}');
  expect(tipText()).toMatch(/^Person, Track 1Best score0\.65At 12:00:060\.65/);
  expect(document.querySelector('[data-picked]')).toHaveAttribute('data-track', '1');
  expect(slider).toHaveAccessibleDescription(/Person, Track 1/);
  // Escape goes back to the playhead's moment.
  await user.keyboard('{Escape}');
  expect(tipText()).toMatch(/^12:00:06Motion/);
  expect(document.querySelector('[data-picked]')).toBeNull();
});

test('zones since deleted are said once, as a deleted zone', () => {
  const track = mockTrace().series().tracks[0];
  if (track === undefined) throw new Error('no track');
  const zones = [
    { zoneId: 'gone-1', atMs: T0 + 5_000 },
    { zoneId: MOCK_REPLAY_ZONE, atMs: T0 + 6_000 },
    { zoneId: 'gone-2', atMs: T0 + 7_000 },
  ];
  const tip = trackTip({ ...track, zones }, T0 + 6_000, {
    t: i18next.getFixedT(null, 'core'),
    clock: CLOCK,
    zones: ZONES,
  });
  expect(tip.rows.filter((row) => row.name.startsWith('Entered'))).toEqual([
    { key: 'zone-', name: 'Entered a deleted zone', value: '12:00:05' },
    { key: `zone-${MOCK_REPLAY_ZONE}`, name: 'Entered Dune', value: '12:00:06' },
  ]);
});

test('hovering the score, detector and motion lanes shows the moment and its state', () => {
  render(
    <ReplayStrip
      series={mockTrace().series()}
      span={SPAN}
      playheadMs={T0}
      onSeek={() => undefined}
      clock={CLOCK}
    />,
  );
  laneWidths();
  const lane = (name: string) => document.querySelector(`[data-lane="${name}"]`) as Element;
  // 6 s in: track 1 walking past a parked vehicle, the detector woken by motion.
  fireEvent.pointerMove(lane('score'), { clientX: 160 });
  expect(tipText()).toBe('12:00:06Best score0.82LabelVehicle');
  fireEvent.pointerMove(lane('detector'), { clientX: 160 });
  expect(tipText()).toBe('12:00:06DetectorAwakeWoken byMotion');
  fireEvent.pointerMove(lane('motion'), { clientX: 160 });
  expect(tipText()).toBe('12:00:06MotionOver the wake line');
  // 26 s in: asleep, motion under the line.
  fireEvent.pointerMove(lane('detector'), { clientX: 360 });
  expect(tipText()).toBe('12:00:26DetectorAsleep');
  fireEvent.pointerMove(lane('motion'), { clientX: 360 });
  expect(tipText()).toBe('12:00:26MotionUnder the wake line');
  // In the gap (10 to 12 s): no footage.
  fireEvent.pointerMove(lane('score'), { clientX: 210 });
  expect(tipText()).toBe('12:00:11Best scoreNo footage');
  // Words only: never a middle dot, never a code.
  expect(tipText()).not.toMatch(/Â·|_/);
});

test('the strip with the keyboard shows the playhead moment in the same tooltip', () => {
  render(
    <ReplayStrip
      series={mockTrace().series()}
      span={SPAN}
      playheadMs={T0 + 6_000}
      onSeek={() => undefined}
      clock={CLOCK}
    />,
  );
  const strip = screen.getByRole('slider', { name: 'Analysis replay, along the span' });
  act(() => {
    strip.focus();
  });
  expect(tipText()).toBe(
    '12:00:06MotionOver the wake lineDetectorAwakeWoken byMotionBest score0.82LabelVehicle',
  );
  expect(strip).toHaveAccessibleDescription(/Best score 0\.82, Label Vehicle/);
});

test('the strip draws motion against the wake line, detector ticks, the best score against Least score, and track bars with confirm and report marks', () => {
  const series = mockTrace().series();
  render(<ReplayStrip series={series} span={SPAN} playheadMs={T0} onSeek={() => undefined} />);

  // Each lane by its name, its explanation behind an (i).
  for (const lane of ['Motion', 'Woken', 'Detector', 'Best score', 'Tracks']) {
    expect(screen.getByRole('button', { name: `More about ${lane}` })).toBeInTheDocument();
  }
  expect(screen.getByRole('button', { name: 'More about Best score' })).toHaveAccessibleDescription(
    'The best score of each frame the detector looked at, against Least score (dashed).',
  );

  const motion = document.querySelector('[data-lane="motion"]');
  expect(motion?.querySelector('[data-line="motion"]')).not.toBeNull();
  expect(motion?.querySelector('[data-line="wake"]')).not.toBeNull();

  const ticks = document.querySelectorAll('[data-lane="detector"] [data-tick]');
  expect(ticks).toHaveLength(series.detector.length);

  const score = document.querySelector('[data-lane="score"]');
  expect(score?.querySelector('[data-line="score"]')).not.toBeNull();
  expect(score?.querySelector('[data-line="least"]')?.getAttribute('points')).toMatch(/,50(\s|$)/);

  // The woken runs, each with its cause in words.
  const gate = [...document.querySelectorAll('[data-lane="gate"] [data-gate]')];
  expect(gate.map((band) => band.textContent)).toEqual(
    expect.arrayContaining(['Motion', 'Camera event', 'Camera moved', 'Always']),
  );

  // Tracks 1, 4 (track 1 relabelled), 2 and 3; the weak track only with the weak layer.
  const bars = [...document.querySelectorAll('[data-lane="tracks"] [data-track]')];
  expect(bars.map((bar) => bar.getAttribute('aria-label'))).toEqual([
    'Track 1, Confirmed, Reported',
    'Track 4, Confirmed, Reported',
    'Track 2, Confirmed, Reported',
    'Track 3, Confirmed',
  ]);
  const first = bars[0] as HTMLElement;
  expect(first.querySelector('[data-mark="confirmed"]')).not.toBeNull();
  expect(first.querySelector('[data-mark="reported"]')).not.toBeNull();
  expect(layoutStrip(series, SPAN, { weak: true }).tracks.some((track) => track.weak)).toBe(true);

  // Words only, never a code.
  expect(document.body.textContent).not.toMatch(/_/);
});

test('the strip fills in as batches arrive, with no words about it', () => {
  const { rerender } = render(
    <ReplayStrip
      series={mockTrace(3).series()}
      span={SPAN}
      playheadMs={T0}
      onSeek={() => undefined}
    />,
  );
  const early = document.querySelectorAll('[data-tick]').length;
  rerender(
    <ReplayStrip
      series={mockTrace().series()}
      span={SPAN}
      playheadMs={T0}
      onSeek={() => undefined}
    />,
  );
  expect(document.querySelectorAll('[data-tick]').length).toBeGreaterThan(early);
  expect(document.body.textContent).not.toMatch(/Loading|Waiting|â€¦|\.\.\.|%/);
});

test('tapping the strip seeks the player', async () => {
  const user = userEvent.setup();
  const onSeek = vi.fn();
  render(<ReplayStrip series={mockTrace().series()} span={SPAN} playheadMs={T0} onSeek={onSeek} />);
  const strip = screen.getByRole('slider', { name: 'Analysis replay, along the span' });
  laneWidths();
  // A third of the way along a lane: 10 s into the span.
  fireEvent.click(document.querySelector('[data-lane="detector"]') as Element, { clientX: 200 });
  expect(onSeek).toHaveBeenLastCalledWith(T0 + 10_000);

  // The keyboard: a second either way, Home and End the span's ends.
  strip.focus();
  await user.keyboard('{ArrowRight}');
  expect(onSeek).toHaveBeenLastCalledWith(T0 + 1_000);
  await user.keyboard('{End}');
  expect(onSeek).toHaveBeenLastCalledWith(T0 + 30_000);
  expect(strip).toHaveAttribute('aria-valuetext', '0 seconds in');
});

test('a gap shows as no footage', () => {
  render(
    <ReplayStrip
      series={mockTrace().series()}
      span={SPAN}
      playheadMs={T0}
      onSeek={() => undefined}
    />,
  );
  const gap = document.querySelector('[data-gap]') as HTMLElement;
  // From the last frame before it (9.9 s), 2.1 s long.
  expect(leftOf(gap)).toBeCloseTo(33, 0);
  expect(Number.parseFloat(gap.style.width)).toBeCloseTo(7, 0);
  // Its words whole, however narrow the gap: on their own pill, centred on it, kept inside the strip.
  const words = document.querySelector('[data-gap-words]') as HTMLElement;
  expect(words).toHaveTextContent('No footage');
  expect(words.style.left).toContain('36.5%');
  expect(words.style.left).toMatch(/^clamp\(/);
});

test("a woken run's cause shows whole or not at all", () => {
  // Every band too narrow for its words, as measured where it is drawn.
  const scroll = vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockReturnValue(80);
  const client = vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(40);
  try {
    render(
      <ReplayStrip
        series={mockTrace().series()}
        span={SPAN}
        playheadMs={T0}
        onSeek={() => undefined}
      />,
    );
    const bands = [...document.querySelectorAll('[data-gate]')];
    expect(bands.length).toBeGreaterThan(0);
    for (const band of bands) expect(band.textContent).toBe('');
  } finally {
    scroll.mockRestore();
    client.mockRestore();
  }
});

test('the strip shows no pre-roll', () => {
  // The replay read from T0; the span asked starts 3 s later (the pre-roll warmed the tracker).
  const span = { fromMs: T0 + 3_000, toMs: T0 + 30_000 };
  render(
    <ReplayStrip
      series={mockTrace().series()}
      span={span}
      playheadMs={span.fromMs}
      onSeek={() => undefined}
    />,
  );
  const placed = [
    ...document.querySelectorAll('[data-tick], [data-gate], [data-track], [data-gap]'),
  ];
  expect(placed.length).toBeGreaterThan(0);
  for (const element of placed) expect(leftOf(element)).toBeGreaterThanOrEqual(0);
  // The look-back before the motion wake (1.6 s) is in the pre-roll: not drawn.
  expect(screen.queryByText('Before motion')).toBeNull();
  // Track 1 began in the pre-roll: its bar starts at the span's start.
  expect(leftOf(document.querySelector('[data-track]') as Element)).toBe(0);
  const layout = layoutStrip(mockTrace().series(), span);
  expect(Math.min(...layout.motion.flat().map((point) => point.x))).toBeGreaterThanOrEqual(0);
});

test('the best score and motion break where there is no footage, the score also where the detector slept', () => {
  const layout = layoutStrip(mockTrace().series(), SPAN);
  const gap = layout.gaps[0];
  expect(gap).toBeDefined();
  const crosses = (pieces: { x: number }[][], from: number, to: number) =>
    pieces.some((piece) =>
      piece.some((point, index) => {
        const next = piece[index + 1];
        return next !== undefined && point.x < to && next.x > from;
      }),
    );
  // No piece of either line runs across the gap (9.9 to 12 s).
  expect(crosses(layout.motion, gap?.from ?? 0, gap?.to ?? 0)).toBe(false);
  expect(crosses(layout.score, gap?.from ?? 0, gap?.to ?? 0)).toBe(false);
  expect(layout.motion.length).toBeGreaterThan(1);
  // Asleep from 24 s: the score does not run on into it.
  const asleepFrom = 24 / 30;
  expect(crosses(layout.score, asleepFrom + 0.001, 1)).toBe(false);
  // Drawn as pieces.
  render(
    <ReplayStrip
      series={mockTrace().series()}
      span={SPAN}
      playheadMs={T0}
      onSeek={() => undefined}
    />,
  );
  expect(document.querySelectorAll('[data-line="score"]').length).toBe(layout.score.length);
});
