/*
 * The mock's AI load (2026-11-15): `GET system/ai-load` and `GET system/ai-load/series`. Deterministic, like the rest of the
 * System mock: a point is a function of its row, its series and its minute.
 *
 * A row for every state the page draws:
 * - the detector, active: 3 cameras, one of them skipping frames for its rate cap and for a busy detector;
 * - Licence plates, active and far over its usual load, with two figures of its own (a counter and a gauge);
 * - Faces, stuck since 12 minutes ago;
 * - Vehicle colours, loaded (its models in memory, no job now);
 * - Sounds, failed (cut off after failures);
 * - each module's own row, from its folder (`modules/<id>/mockAiLoad.ts`), found by file so the core
 *   mock names no module.
 */
import type { AiLoad, AiLoadRecheck, AiLoadSource, MetricsSeries } from './types';

const MINUTE = 60_000;
const SLOTS = 1440;
const SPARK = 144;

/** A smooth day of values around `base`, quiet at night, with a few minutes not measured. */
function wave(seed: number, base: number, minute: number): number | null {
  if ((minute + seed) % 97 === 0) return null;
  const hour = ((minute / 60) % 24) / 24;
  const day = 0.55 + 0.45 * Math.sin((hour - 0.25) * 2 * Math.PI);
  const ripple = 0.15 * Math.sin((minute + seed * 13) / 7);
  return Math.max(0, Math.round(base * (day + ripple) * 100) / 100);
}

/** A row of the mock's AI load; a module's folder may give its own (`AI_LOAD_ROW`). */
export interface MockAiLoadRow {
  source: Omit<AiLoadSource, 'sparkStartUnixMs' | 'sparkStepMs' | 'spark'>;
  seed: number;
  /** Its usual load, seconds a minute; the spark and the series are drawn around it. */
  base: number;
  /** Its last 10 minutes, when they are far over the usual. */
  surge?: number;
}

/** The modules' own rows, found by file, by module id. */
const MODULE_ROWS: readonly MockAiLoadRow[] = Object.entries(
  import.meta.glob<{ AI_LOAD_ROW?: MockAiLoadRow }>('../modules/*/mockAiLoad.ts', { eager: true }),
)
  .sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
  .flatMap(([, module]) => (module.AI_LOAD_ROW ? [module.AI_LOAD_ROW] : []));

const NOTHING: Pick<
  AiLoadSource,
  | 'stuckSinceUnixMs'
  | 'memoryBytes'
  | 'skippedBusyPerMinute'
  | 'skippedRatePerMinute'
  | 'errorsPerMinute'
  | 'queue'
  | 'jobMsP50'
  | 'jobMsP95'
  | 'restarts'
  | 'overUsual'
  | 'figures'
  | 'cameras'
> = {
  stuckSinceUnixMs: null,
  memoryBytes: null,
  skippedBusyPerMinute: null,
  skippedRatePerMinute: null,
  errorsPerMinute: null,
  queue: null,
  jobMsP50: null,
  jobMsP95: null,
  restarts: null,
  overUsual: false,
  figures: [],
  cameras: [],
};

const AWAKE_GAPS = {
  frameGapMsP50: 201,
  frameGapMsP95: 262,
  frameGapMsMax: 410,
  lookbackFramesPerWake: 4,
  shadowEarlyPerMinute: 0.5,
  shadowEarlyMs: 400,
  shadowRescuedPerMinute: 0.2,
  shadowEarlyTotal: 41,
  shadowRescuedTotal: 12,
};

function rows(now: number): MockAiLoadRow[] {
  return [
    {
      seed: 1,
      base: 14,
      source: {
        ...NOTHING,
        id: 'detection',
        kind: 'detector',
        name: 'Detection',
        state: 'active',
        cpuSecondsPerMinute: 4.2,
        acceleratorSecondsPerMinute: 9.6,
        ratePerSecond: 11.5,
        rateUnit: 'frames',
        skippedPerMinute: 96,
        skippedBusyPerMinute: 36,
        skippedRatePerMinute: 60,
        jobMsP50: 23,
        cameras: [
          {
            id: 'front-door',
            name: 'Front door',
            analysedPerSecond: 5,
            skippedBusyPerMinute: 0,
            skippedRatePerMinute: 0,
            ...AWAKE_GAPS,
          },
          {
            id: 'yard',
            name: 'Yard',
            analysedPerSecond: 4.5,
            skippedBusyPerMinute: 36,
            skippedRatePerMinute: 60,
            ...AWAKE_GAPS,
          },
          {
            id: 'gantry',
            name: 'Gantry',
            analysedPerSecond: 2,
            skippedBusyPerMinute: 0,
            skippedRatePerMinute: 0,
            ...AWAKE_GAPS,
          },
        ],
      },
    },
    {
      seed: 2,
      base: 3,
      surge: 19,
      source: {
        ...NOTHING,
        id: 'reader',
        kind: 'module',
        name: 'Licence plates',
        state: 'active',
        cpuSecondsPerMinute: 7.5,
        acceleratorSecondsPerMinute: 11.2,
        backgroundSecondsPerMinute: 4.6,
        memoryBytes: 412 * 1024 ** 2,
        ratePerSecond: 0.4,
        rateUnit: 'jobs',
        skippedPerMinute: 2,
        errorsPerMinute: 0,
        queue: 37,
        jobMsP50: 840,
        jobMsP95: 1720,
        restarts: 0,
        overUsual: true,
        figures: [
          { id: 'reads', label: 'load.reads', unit: 'per_second', kind: 'counter', value: 0.3 },
          { id: 'ocr_ms', label: 'load.ocrMs', unit: 'ms', kind: 'gauge', value: 46 },
        ],
      },
    },
    {
      seed: 3,
      base: 1.5,
      source: {
        ...NOTHING,
        id: 'people',
        kind: 'module',
        name: 'Faces',
        state: 'stuck',
        stuckSinceUnixMs: now - 12 * MINUTE,
        cpuSecondsPerMinute: 0,
        acceleratorSecondsPerMinute: 0,
        memoryBytes: 268 * 1024 ** 2,
        ratePerSecond: 0,
        rateUnit: 'jobs',
        skippedPerMinute: 6,
        errorsPerMinute: 1,
        queue: 12,
        jobMsP50: 1300,
        jobMsP95: 30_000,
        restarts: 1,
      },
    },
    {
      seed: 4,
      base: 0.8,
      source: {
        ...NOTHING,
        id: 'colours',
        kind: 'module',
        name: 'Vehicle colours',
        state: 'loaded',
        cpuSecondsPerMinute: 0,
        acceleratorSecondsPerMinute: 0,
        memoryBytes: 96 * 1024 ** 2,
        ratePerSecond: 0,
        rateUnit: 'jobs',
        skippedPerMinute: 0,
        errorsPerMinute: 0,
        queue: 0,
        jobMsP50: 210,
        jobMsP95: 380,
        restarts: 0,
      },
    },
    {
      seed: 5,
      base: 0.4,
      source: {
        ...NOTHING,
        id: 'sounds',
        kind: 'module',
        name: 'Sounds',
        state: 'failed',
        cpuSecondsPerMinute: 0,
        acceleratorSecondsPerMinute: 0,
        memoryBytes: 0,
        ratePerSecond: 0,
        rateUnit: 'jobs',
        skippedPerMinute: 4,
        errorsPerMinute: 0,
        queue: 5,
        restarts: 3,
      },
    },
    // The modules' own rows (`modules/<id>/mockAiLoad.ts`), by module id: the core names none.
    ...MODULE_ROWS,
  ];
}

/** The row's load at a minute: its day around its usual, its surge in the last 10 minutes. */
function loadAt(row: MockAiLoadRow, minute: number, lastMinute: number): number | null {
  if (row.surge !== undefined && minute > lastMinute - 10) return row.surge;
  return row.base === 0 ? 0 : wave(row.seed, row.base, minute);
}

function seriesOf(row: MockAiLoadRow, metric: string, now: number): MetricsSeries {
  const last = Math.floor(now / MINUTE);
  const first = last - SLOTS + 1;
  const scale: Record<string, number> = {
    load: 1,
    cpu: 0.4,
    accelerator: 0.6,
    background: 0.25,
    rate: row.source.kind === 'detector' ? 0.8 : 0.02,
    skipped: 3,
    skipped_busy: 1,
    skipped_rate: 2,
    errors: 0.05,
    queue: 2,
    p50: 60,
    p95: 120,
    restarts: 0,
    memory: 0,
  };
  const values = Array.from({ length: SLOTS }, (_, i) => {
    const minute = first + i;
    if (metric === 'memory') return row.source.memoryBytes;
    if (metric === 'restarts') return row.source.restarts;
    if (metric.startsWith('own.')) return wave(row.seed + 7, 2, minute);
    const load = loadAt(row, minute, last);
    return load === null ? null : Math.round(load * (scale[metric] ?? 1) * 100) / 100;
  });
  return { key: `${row.source.id}.${metric}`, startUnixMs: first * MINUTE, stepMs: MINUTE, values };
}

const DETECTOR_METRICS = [
  'load',
  'cpu',
  'accelerator',
  'rate',
  'skipped',
  'skipped_busy',
  'skipped_rate',
  'p50',
];
const MODULE_METRICS = [
  'load',
  'cpu',
  'accelerator',
  'background',
  'memory',
  'rate',
  'skipped',
  'errors',
  'queue',
  'p50',
  'p95',
  'restarts',
];

/**
 * The second look at skipped moments, on and falling behind: about 2 more moments come in a minute
 * than it looks at, so the waiting count climbs through the day.
 */
export function recheckOf(now: number): AiLoadRecheck {
  return {
    waiting: 520,
    waitingSeconds: 2659,
    oldestUnixMs: now - 31 * 60 * MINUTE,
    looked: 39,
    found: 7,
    footageGone: 2,
    tooMany: 0,
    failed: 1,
    countsSinceUnixMs: now - 26 * 60 * MINUTE,
    behind: true,
    grewBy: 96,
    dropped: 0,
    behindHours: 3,
  };
}

const RECHECK_METRICS = [
  'waiting',
  'added',
  'looked',
  'too_many',
  'detector',
  'pace',
  'live_skips',
];

function recheckSeriesOf(metric: string, now: number): MetricsSeries {
  const last = Math.floor(now / MINUTE);
  const first = last - SLOTS + 1;
  const values = Array.from({ length: SLOTS }, (_, i) => {
    const minute = first + i;
    if (metric === 'waiting') return Math.round(520 - (SLOTS - 1 - i) * 0.3);
    if (metric === 'too_many') return 0;
    if (metric === 'live_skips') return minute % 53 === 0 ? 1 : 0;
    const busy = wave(11, 1, minute);
    if (busy === null) return null;
    if (metric === 'added') return Math.round(busy * 2.6 * 100) / 100;
    if (metric === 'looked') return Math.round(busy * 2.3 * 100) / 100;
    if (metric === 'pace') return Math.min(3, Math.round((3.2 - busy * 2) * 100) / 100);
    return Math.round(busy * 9 * 100) / 100;
  });
  return { key: `recheck.${metric}`, startUnixMs: first * MINUTE, stepMs: MINUTE, values };
}

/** The rows now, each with its day's sparkline in ten-minute means. */
export function aiLoadOf(now: number): AiLoad {
  return {
    nowUnixMs: now,
    recheck: recheckOf(now),
    sources: rows(now).map((row) => {
      const day = seriesOf(row, 'load', now);
      const per = SLOTS / SPARK;
      const spark = Array.from({ length: SPARK }, (_, i) => {
        const measured = day.values
          .slice(i * per, (i + 1) * per)
          .filter((v): v is number => v !== null);
        return measured.length === 0
          ? null
          : Math.round((measured.reduce((a, b) => a + b, 0) / measured.length) * 100) / 100;
      });
      return { ...row.source, sparkStartUnixMs: day.startUnixMs, sparkStepMs: per * MINUTE, spark };
    }),
  };
}

/** One row's series: every one of them, or the one asked; null for a row or series that is not there. */
export function aiLoadSeriesOf(
  now: number,
  source: string,
  metric: string | null,
): MetricsSeries[] | null {
  if (source === 'recheck') {
    if (metric !== null && !RECHECK_METRICS.includes(metric)) return null;
    return (metric === null ? RECHECK_METRICS : [metric]).map((each) => recheckSeriesOf(each, now));
  }
  const row = rows(now).find((each) => each.source.id === source);
  if (!row) return null;
  const metrics = [
    ...(row.source.kind === 'detector' ? DETECTOR_METRICS : MODULE_METRICS),
    ...row.source.figures.map((figure) => `own.${figure.id}`),
  ];
  if (metric !== null && !metrics.includes(metric)) return null;
  return (metric === null ? metrics : [metric]).map((each) => seriesOf(row, each, now));
}
