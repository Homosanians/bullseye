import { useMemo, type JSX } from 'react';
import type { CameraFigures, MetricsSeries, SystemHardware } from '../../api/types';
import { Card } from '../../components/Card';
import { PressureStrip } from '../../components/PressureStrip';
import { TimeChart, type ChartSeries } from '../../components/TimeChart';
import { align, bytes, byKey, figure, latest, NOT_MEASURED, worstOf } from './systemWords';
import styles from './system.module.css';

const GIB = 1024 ** 3;
/** A pressure strip draws at most this many cells; each is the worst reading of its stretch. */
const PRESSURE_CELLS = 120;

/** A figure read at a glance in a chart card: its value over its label ("93%" over "used"). */
export interface HeaderFigure {
  key: string;
  label: string;
  /** Null is not measured yet. */
  value: number | null;
  format: (v: number) => string;
}

/** The chart cards' figures: the value above, its label under it; "Not measured yet" in small words. */
export function Figures({ items }: { items: readonly HeaderFigure[] }): JSX.Element {
  return (
    <dl className={styles.figures}>
      {items.map((item) => (
        <div key={item.key} className={styles.figure}>
          <dt className={styles.figureLabel}>{item.label}</dt>
          {item.value === null || !Number.isFinite(item.value) ? (
            <dd className={styles.figureMissing}>{NOT_MEASURED}</dd>
          ) : (
            <dd className={styles.figureValue}>{item.format(item.value)}</dd>
          )}
        </div>
      ))}
    </dl>
  );
}

interface SeriesSpec {
  key: string;
  label: string;
  color: ChartSeries['color'];
  /** Divides every value: bytes to GB. */
  scale?: number;
}

interface ChartSpec {
  title: string;
  areas: readonly SeriesSpec[];
  stacked?: boolean;
  line?: SeriesSpec;
  leftUnit: string;
  rightUnit?: string;
}

interface BuiltChart {
  startMs: number;
  stepMs: number;
  areas: ChartSeries[];
  line: ChartSeries | undefined;
}

/** One chart's series on one time axis, built once per answer: TimeChart memoises on their identity. */
function build(spec: ChartSpec, series: Map<string, MetricsSeries>): BuiltChart {
  const all = [...spec.areas, ...(spec.line ? [spec.line] : [])];
  const aligned = align(
    all.map((s) => series.get(s.key)),
    all.map((s) => s.scale ?? 1),
  );
  const chartSeries = all.map((s, k): ChartSeries => ({
    key: s.key,
    label: s.label,
    color: s.color,
    values: aligned.values[k] ?? [],
  }));
  return {
    startMs: aligned.startMs,
    stepMs: aligned.stepMs,
    areas: chartSeries.slice(0, spec.areas.length),
    line: spec.line ? chartSeries[spec.areas.length] : undefined,
  };
}

/*
 * The six charts. A series keeps its colour by what it is: the main or recording
 * figure 1, detection 2, the rest 3, a lost frame 4, the right scale's line 5.
 */
const CPU: ChartSpec = {
  title: 'CPU',
  stacked: true,
  areas: [
    { key: 'cpu.recording', label: 'Recording', color: 1 },
    { key: 'cpu.detection', label: 'Detection', color: 2 },
    { key: 'cpu.other', label: 'Other', color: 3 },
  ],
  line: { key: 'load.1', label: 'Load average', color: 5 },
  leftUnit: '%',
};
const MEMORY: ChartSpec = {
  title: 'Memory',
  stacked: true,
  areas: [
    { key: 'mem.used', label: 'Used', color: 1, scale: GIB },
    { key: 'mem.cache', label: 'Cache', color: 3, scale: GIB },
  ],
  line: { key: 'mem.swap', label: 'Swap', color: 5, scale: GIB },
  leftUnit: 'GB',
  rightUnit: 'GB',
};
const DISK: ChartSpec = {
  title: 'Disk',
  areas: [
    { key: 'disk.write', label: 'Write', color: 1, scale: 1e6 },
    { key: 'disk.read', label: 'Read', color: 2, scale: 1e6 },
  ],
  line: { key: 'disk.write_ms', label: 'Time a write', color: 5 },
  leftUnit: 'MB/s',
  rightUnit: 'ms',
};
const NETWORK: ChartSpec = {
  title: 'Network',
  areas: [
    { key: 'net.in', label: 'In from cameras', color: 1, scale: 1e6 },
    { key: 'net.out', label: 'Out to viewers', color: 2, scale: 1e6 },
  ],
  line: { key: 'net.packets', label: 'Packets/s', color: 5 },
  leftUnit: 'Mb/s',
};
const DETECTOR: ChartSpec = {
  title: 'Detector',
  areas: [
    { key: 'detector.inference', label: 'Inference', color: 2 },
    { key: 'detector.decode', label: 'Decode', color: 1 },
  ],
  line: { key: 'detector.capacity', label: 'Capacity used', color: 5 },
  leftUnit: 'ms',
  rightUnit: '%',
};
// Not stacked: skipping frames is detection's own budget, dropping one loses footage; each is read
// from zero (0% at the bottom).
const LOST: ChartSpec = {
  title: 'Lost frames',
  areas: [
    { key: 'lost.skipped', label: 'Skipped by detection', color: 2 },
    { key: 'lost.dropped', label: 'Dropped by recording', color: 4 },
  ],
  leftUnit: 'a minute',
};

const SPECS = [CPU, MEMORY, DISK, NETWORK, DETECTOR, LOST] as const;

const pct = (v: number) => `${figure(v)}%`;
const unit = (u: string) => (v: number) => `${figure(v)} ${u}`;

function sumOrNull(values: readonly (number | null)[]): number | null {
  const measured = values.filter((v): v is number => v !== null);
  return measured.length === 0 ? null : measured.reduce((a, b) => a + b, 0);
}

function figuresOf(
  title: string,
  series: Map<string, MetricsSeries>,
  hardware: SystemHardware,
  cameras: readonly CameraFigures[],
): HeaderFigure[] {
  const now = (key: string) => latest(series.get(key));
  switch (title) {
    case 'CPU':
      return [
        {
          key: 'used',
          label: 'used',
          value: sumOrNull([now('cpu.recording'), now('cpu.detection'), now('cpu.other')]),
          format: pct,
        },
        { key: 'load', label: 'load', value: now('load.1'), format: figure },
        { key: 'iowait', label: 'I/O wait', value: now('cpu.iowait'), format: pct },
      ];
    case 'Memory':
      return [
        {
          key: 'used',
          label: hardware.memoryBytes === null ? 'used' : `used of ${bytes(hardware.memoryBytes)}`,
          value: now('mem.used'),
          format: bytes,
        },
        { key: 'swap', label: 'swap', value: now('mem.swap'), format: bytes },
      ];
    case 'Disk': {
      const write = now('disk.write');
      return [
        {
          key: 'written',
          label: 'written',
          value: write === null ? null : write / 1e6,
          format: unit('MB/s'),
        },
        { key: 'write', label: 'a write', value: now('disk.write_ms'), format: unit('ms') },
        { key: 'iops', label: 'IOPS', value: now('disk.ops'), format: figure },
        { key: 'busy', label: 'busy', value: now('disk.busy'), format: pct },
      ];
    }
    case 'Network': {
      const into = now('net.in');
      const out = now('net.out');
      const errors = now('net.errors');
      return [
        { key: 'in', label: 'in', value: into === null ? null : into / 1e6, format: unit('Mb/s') },
        { key: 'out', label: 'out', value: out === null ? null : out / 1e6, format: unit('Mb/s') },
        { key: 'packets', label: 'packets/s', value: now('net.packets'), format: figure },
        // Errors and drops are shown only while there are some.
        ...(errors !== null && errors > 0
          ? [{ key: 'errors', label: 'errors and drops a minute', value: errors, format: figure }]
          : []),
      ];
    }
    case 'Detector':
      return [
        {
          key: 'inference',
          label: 'a frame',
          value: now('detector.inference'),
          format: unit('ms'),
        },
        {
          key: 'analysed',
          label: 'fps analysed',
          value: sumOrNull(cameras.filter((c) => c.detecting).map((c) => c.analysedFps)),
          format: figure,
        },
      ];
    default:
      return [
        { key: 'skipped', label: 'skipped a minute', value: now('lost.skipped'), format: figure },
        { key: 'dropped', label: 'dropped a minute', value: now('lost.dropped'), format: figure },
      ];
  }
}

const PRESSURE: Readonly<Record<string, { key: string; label: string }>> = {
  CPU: { key: 'psi.cpu', label: 'CPU pressure' },
  Memory: { key: 'psi.memory', label: 'Memory pressure' },
  Disk: { key: 'psi.io', label: 'I/O pressure' },
};

/** The chart grid: CPU, Memory, Disk, Network, Detector and Lost frames, sharing the page's crosshair. */
export function Charts({
  series,
  hardware,
  cameras,
}: {
  series: readonly MetricsSeries[];
  hardware: SystemHardware;
  cameras: readonly CameraFigures[];
}): JSX.Element {
  // What is drawn depends on the series alone: a new answer with the same series keeps the
  // charts' arrays (TimeChart memoises on them), whatever the verdicts or cameras say.
  const map = useMemo(() => byKey(series), [series]);
  const drawn = useMemo(
    () =>
      SPECS.map((spec) => {
        const pressure = PRESSURE[spec.title];
        const strip = pressure ? map.get(pressure.key) : undefined;
        return {
          spec,
          built: build(spec, map),
          pressure: pressure && {
            label: pressure.label,
            values: worstOf(strip?.values ?? [], PRESSURE_CELLS),
            now: latest(strip),
          },
        };
      }),
    [map],
  );
  // The header figures read the series, the hardware and the cameras.
  const figures = useMemo(
    () => SPECS.map((spec) => figuresOf(spec.title, map, hardware, cameras)),
    [map, hardware, cameras],
  );
  const charts = drawn.map((chart, i) => ({ ...chart, figures: figures[i] ?? [] }));

  return (
    <div className={styles.charts}>
      {charts.map(({ spec, built, pressure, figures }) => (
        <Card key={spec.title} title={spec.title}>
          <div className={styles.chartBody}>
            <Figures items={figures} />
            <TimeChart
              label={spec.title}
              startMs={built.startMs}
              stepMs={built.stepMs}
              areas={built.areas}
              line={built.line}
              stacked={spec.stacked}
              leftUnit={spec.leftUnit}
              rightUnit={spec.rightUnit}
            />
            {pressure && (
              <PressureStrip label={pressure.label} values={pressure.values} now={pressure.now} />
            )}
          </div>
        </Card>
      ))}
    </div>
  );
}
